using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Clinica.Crm;

// One SQLite file per installation. Every state transition uses a database write transaction,
// so optimistic versions and duplicate detection also work across separate connections.
public sealed partial class Store
{
    private readonly string connectionString;
    private readonly Settings settings;
    private readonly TimeProvider presenceClock;
    public Store(Settings settings, TimeProvider? time = null)
    {
        this.settings = settings;
        presenceClock = time ?? TimeProvider.System;
        connectionString = new SqliteConnectionStringBuilder { DataSource = settings.Database, DefaultTimeout = 10 }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS conversations(id TEXT PRIMARY KEY, sender TEXT NOT NULL, contact TEXT NOT NULL, data TEXT NOT NULL, UNIQUE(sender,contact));
            CREATE TABLE IF NOT EXISTS incoming(sender TEXT NOT NULL, message_id TEXT NOT NULL, PRIMARY KEY(sender,message_id));
            CREATE TABLE IF NOT EXISTS outgoing(id TEXT PRIMARY KEY, conversation_id TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS workspace(kind TEXT NOT NULL,id TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(kind,id));
            CREATE TABLE IF NOT EXISTS read_markers(actor TEXT NOT NULL,conversation_id TEXT NOT NULL,count INTEGER NOT NULL,PRIMARY KEY(actor,conversation_id));
            CREATE INDEX IF NOT EXISTS crm_flow_state_at ON workspace(json_extract(data,'$.State'),json_extract(data,'$.At')) WHERE kind='flowjob';
            """;
        cmd.ExecuteNonQuery();
        Write(db => { EnsureCalendar(db); return true; });
        RecoverClinicalEmails();
        if (settings.AiSuspended) SuspendAiForIntegrationPhase();
        else if (settings.Production) InitializeProductionObserver();
        // After a process interruption, never automatically resend an ambiguous submission.
        Write(db => { foreach (var c in All(db)) { var changed = false;
            // Interrompido não se reenvia sozinho (pode ter saído): fica na conferência, e sem recibo vira falha (ConfirmacaoDoEnvio).
            foreach (var m in c.Messages.Where(m => m.Status == "sending")) { m.Status = "uncertain"; m.Error = "Envio interrompido. Confira no provedor antes de tentar novamente."; changed = true;
                if (FlowRead<ConferenciaDoEnvio>(db, "send-check", m.Id) is null) FlowPut(db, "send-check", m.Id, new ConferenciaDoEnvio(c.Id, m.Id, 2, DateTimeOffset.UtcNow, false)); }
            if (changed) Save(db, c, bump: false);
        } return true; });
    }
    private SqliteConnection Open() { var db = new SqliteConnection(connectionString); db.Open(); return db; }
    private T Write<T>(Func<SqliteConnection,T> action)
    {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: false);
        var result = action(db); tx.Commit(); return result;
    }
    private static List<Conversation> All(SqliteConnection db)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM conversations";
        var result = new List<Conversation>();
        using (var rows = cmd.ExecuteReader()) while (rows.Read()) result.Add(JsonSerializer.Deserialize<Conversation>(rows.GetString(0))!);
        LoadServiceClocks(db, result);
        return result;
    }
    private static Conversation Read(SqliteConnection db, string id)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM conversations WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        var c = cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Conversation>(json)! : throw new CrmException(404, "Conversa não encontrada.");
        c.ServiceClock = FlowRead<ServiceClock>(db, "service-clock", id) ?? new();
        OrdemDaConversa.Ordenar(c.Messages); // a regra única da ordem (também na gravação)
        return c;
    }
    /// <summary>A <c>Version</c> sobe a cada gravação (a IA e a automação usam isso para não aprovar rascunho velho). O
    /// "alguém da equipe mexeu" (nov/2026, pedido da direção) é a <c>TeamVersion</c>: só ação de gente ou da automação
    /// (assumir, transferir, encerrar, responder, nota…) a move. Mensagem do paciente que só chega, "entregue", "lido",
    /// a conclusão de um envio e o eco do celular gravam com <paramref name="bump"/> falso: antes, cada recibo da Meta
    /// derrubava o clique da secretária com "Alguém mexeu nesta conversa".</summary>
    /// <param name="mantemAtividade">Resolver e reabrir não são atividade da conversa: o <c>UpdatedAt</c> (que ordena a lista dos apps
    /// e mostra a hora da linha) fica onde estava, senão a resolvida salta ao topo da busca (Design, dez/2026).</param>
    private static void Save(SqliteConnection db, Conversation c, bool bump = true, bool mantemAtividade = false)
    {
        var atividade = c.UpdatedAt;
        NormalizeConversationWorkflow(c);
        OrdemDaConversa.Ordenar(c.Messages); // a regra única da ordem (também na leitura)
        c.Version++;
        if (bump) c.TeamVersion = c.Version;
        c.UpdatedAt = mantemAtividade ? atividade : DateTimeOffset.UtcNow;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO conversations VALUES($id,$sender,$contact,$data) ON CONFLICT(id) DO UPDATE SET data=$data";
        cmd.Parameters.AddWithValue("$id", c.Id); cmd.Parameters.AddWithValue("$sender", c.Sender);
        cmd.Parameters.AddWithValue("$contact", c.Contact); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(c, ArmazenamentoJson)); cmd.ExecuteNonQuery();
    }
    /// <summary>NÚMERO APOSENTADO FORA DA TELA (23/11/2026, troca para o número oficial): em produção, a caixa de entrada
    /// mostra só as conversas dos números configurados (inboxes e SMS). As do número antigo continuam no banco, encerradas,
    /// para auditoria e backup, mas não aparecem para a equipe.</summary>
    public bool NaCaixa(string sender) => !settings.Production || settings.KnownSender(sender);
    public List<Conversation> List() { using var db = Open(); using var tx = db.BeginTransaction(deferred:true); return All(db).OrderByDescending(c => c.UpdatedAt).ToList(); }
    public Conversation Get(string id) { using var db = Open(); using var tx = db.BeginTransaction(deferred:true); return Read(db, id); }
    public Dictionary<string,int> ReadMarkers(string actor)
    {
        using var db=Open();using var cmd=db.CreateCommand();cmd.CommandText="SELECT conversation_id,count FROM read_markers WHERE actor=$actor";cmd.Parameters.AddWithValue("$actor",actor);
        using var rows=cmd.ExecuteReader();var result=new Dictionary<string,int>();while(rows.Read())result[rows.GetString(0)]=rows.GetInt32(1);return result;
    }
    public void MarkRead(string id,string actor,int count) => Write(db =>
    {
        var c=Read(db,id);if(count<0||count>c.Messages.Count(m=>m.Direction=="in"))throw new CrmException(400,"Contagem inválida.");
        var antes=ReadMarker(db,actor,id);
        using var cmd=db.CreateCommand();cmd.CommandText="INSERT INTO read_markers VALUES($a,$c,$n) ON CONFLICT(actor,conversation_id) DO UPDATE SET count=MAX(count,$n)";
        cmd.Parameters.AddWithValue("$a",actor);cmd.Parameters.AddWithValue("$c",id);cmd.Parameters.AddWithValue("$n",count);cmd.ExecuteNonQuery();
        if(count>antes)StampReadMarker(db,actor,id);return true;
    });
    /// <summary>
    /// "Marcar como não lida" (POST /api/conversations/{id}/unread): só para QUEM pede, a última mensagem
    /// recebida volta a contar como não lida (marca = recebidas − 1). É a única escrita que DESCE a marca;
    /// o próximo <see cref="MarkRead"/> (abrir a conversa) a sobe de novo. Como a marca, não muda a versão
    /// da conversa nem entra no histórico (Audit): é estado da tela de cada pessoa, não fato do atendimento.
    /// </summary>
    public void MarkUnread(string id,string actor) => Write(db =>
    {
        var recebidas=Read(db,id).Messages.Count(m=>m.Direction=="in");
        if(recebidas==0)throw new CrmException(400,"Não há mensagem recebida para marcar como não lida.");
        var antes=ReadMarker(db,actor,id);
        using var cmd=db.CreateCommand();cmd.CommandText="INSERT INTO read_markers VALUES($a,$c,$n) ON CONFLICT(actor,conversation_id) DO UPDATE SET count=$n";
        cmd.Parameters.AddWithValue("$a",actor);cmd.Parameters.AddWithValue("$c",id);cmd.Parameters.AddWithValue("$n",recebidas-1);cmd.ExecuteNonQuery();
        if(antes!=recebidas-1)StampReadMarker(db,actor,id);return true;
    });
    static int ReadMarker(SqliteConnection db,string actor,string id)
    {
        using var cmd=db.CreateCommand();cmd.CommandText="SELECT count FROM read_markers WHERE actor=$a AND conversation_id=$c";
        cmd.Parameters.AddWithValue("$a",actor);cmd.Parameters.AddWithValue("$c",id);return cmd.ExecuteScalar() is long n?(int)n:0;
    }
    // A hora em que a marca de leitura de uma pessoa mudou, para o "?desde=" da lista (ListaDesde.cs). Fica
    // FORA de read_markers (o DeploymentCheck confere as colunas dela) e fora da conversa (não muda UpdatedAt
    // nem a Version de ninguém): uma linha por pessoa e conversa, regravada a cada mudança.
    const string KindReadMarkerAt = "read-marker-at";
    public sealed record ReadMarkerChange(string Actor, string ConversationId, DateTimeOffset At);
    static void StampReadMarker(SqliteConnection db,string actor,string id) =>
        FlowPut(db,KindReadMarkerAt,id+"\n"+actor,new ReadMarkerChange(actor,id,DateTimeOffset.UtcNow));
    /// <summary>Quando a marca de leitura DESTA pessoa mudou em cada conversa (só as que já mudaram).</summary>
    public Dictionary<string,DateTimeOffset> ReadMarkerChanges(string actor)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT data FROM workspace WHERE kind=$k AND json_extract(data,'$.Actor')=$a";
        cmd.Parameters.AddWithValue("$k",KindReadMarkerAt);cmd.Parameters.AddWithValue("$a",actor);
        using var rows=cmd.ExecuteReader();var result=new Dictionary<string,DateTimeOffset>();
        while(rows.Read())if(JsonSerializer.Deserialize<ReadMarkerChange>(rows.GetString(0)) is { } m)result[m.ConversationId]=m.At;
        return result;
    }
    public Conversation Start(string actor, NewConversation input) => Write(db =>
    {
        // A recepção digita o celular como fala ao telefone: (22) 99942-2253. Sem o 55 o
        // provedor lê "22" como o DDI de outro país e o SMS não chega a ninguém.
        input = input with { Contact = BrazilianPhone(input.Contact) };
        if(ComZeroNaFrente(input.Contact))throw new CrmException(400,ZeroNaFrente);
        if(!settings.KnownSender(input.Sender)||string.IsNullOrWhiteSpace(input.Name)||input.Name.Length>120||input.Contact is null||input.Contact.Length is <10 or >15||input.Contact.Any(c=>!char.IsAsciiDigit(c)))throw new CrmException(400,"Preencha nome, telefone com DDI e número de origem válido.");
        if(!settings.AllowsRecipient(input.Contact))throw new CrmException(409,"Este número compartilhado está em teste. Use o destinatário de teste configurado.");
        if(SmsChannel.Is(input.Sender)&&!SmsChannel.Mobile(input.Contact))throw new CrmException(400,"SMS só chega a celular. Confira o número (DDI, DDD e 9 dígitos).");
        using var cmd=db.CreateCommand();cmd.CommandText="SELECT id FROM conversations WHERE sender=$s AND contact=$c";cmd.Parameters.AddWithValue("$s",input.Sender);cmd.Parameters.AddWithValue("$c",input.Contact);
        if(cmd.ExecuteScalar() is string existing){var previous=Read(db,existing);if(!new AccessPolicy(new WorkspaceStore(settings),this).CanRead(actor,previous))throw new CrmException(403,"Este atendimento está fora das suas filas.");return previous;}
        var profile=new WorkspaceStore(settings).Team().Single(t=>t.Id==actor);
        RequireCapacity(db,actor);
        var c=new Conversation{Sender=input.Sender,Contact=input.Contact,Name=input.Name.Trim(),AgentId=actor,Queue=profile.Queues.First()};
        c.Audit.Add(new(DateTimeOffset.UtcNow,settings.Agents.Single(a=>a.Id==actor).Name,SmsChannel.Is(c)?"Criou um atendimento por SMS.":"Criou um novo atendimento. Aguardando envio de modelo ou mensagem do contato."));Save(db,c);return c;
    });
    public static readonly string[] Stages = ["Novo contato", "Em conversa", "Agendamento", "Confirmado", "Concluído"];
    public static readonly string[] Priorities = ["Normal", "Alta", "Urgente"];
    public Conversation Details(string id, string actor, ConversationDetails input) => Write(db =>
    {
        var c = Read(db, id); CheckTeam(c, input.Version); Owner(c, actor);
        if (!Stages.Contains(input.Stage) || !Priorities.Contains(input.Priority)) throw new CrmException(400, "Etapa ou prioridade inválida.");
        c.Audit.Add(new(DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name,
            $"Etapa: {c.Stage} → {input.Stage}. Prioridade: {c.Priority} → {input.Priority}."));
        c.Stage = input.Stage; c.Priority = input.Priority; Save(db, c); return c;
    });
    public Conversation AddNote(string id, string actor, InternalNote input) => Write(db =>
    {
        var c = Read(db, id);
        if (!Guid.TryParseExact(input.Id, "D", out _) || string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 4000)
            throw new CrmException(400, "Preencha uma nota de até 4.000 caracteres.");
        var previous = c.Notes.FirstOrDefault(n => n.Id == input.Id);
        if (previous is not null)
        {
            if (previous.AgentId != actor || previous.Text != input.Text) throw new CrmException(409, "Identificador de nota já utilizado.");
            return c;
        }
        CheckTeam(c, input.Version); // Todos escrevem (nov/2026): nota interna também não pede ser o responsável.
        c.Notes.Add(new(input.Id, input.Text, actor, DateTimeOffset.UtcNow));
        c.Audit.Add(new(DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name, "Adicionou uma nota interna"));
        Save(db, c); return c;
    });
    /// <summary>Marca a mensagem como já recebida; falso quando ela já tinha chegado (a Meta repete webhook).</summary>
    public bool ClaimIncoming(string sender, string messageId) => Write(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT OR IGNORE INTO incoming VALUES($s,$m)";
        cmd.Parameters.AddWithValue("$s", sender); cmd.Parameters.AddWithValue("$m", messageId);
        return cmd.ExecuteNonQuery() > 0;
    });
    public int Receive(IReadOnlyList<Incoming> batch) => Write(db =>
    {
        var added = 0;
        foreach (var item in batch)
        {
            if (!settings.KnownSender(item.Sender)) throw new CrmException(400, "Remetente não configurado.");
            using var dedup = db.CreateCommand(); dedup.CommandText = "INSERT OR IGNORE INTO incoming VALUES($s,$m)";
            dedup.Parameters.AddWithValue("$s", item.Sender); dedup.Parameters.AddWithValue("$m", item.Id);
            if (dedup.ExecuteNonQuery() == 0) continue;
            // BSUID (nov/2026): com o id do usuário e o telefone juntos, a conversa que só tinha o id vira a do telefone.
            var existingId = ConversaDoContato(db, item.Sender, item.Contact, item.UserId);
            var c = existingId is string id ? Read(db, id) : new Conversation { Sender = item.Sender, Contact = item.Contact,
                Name = SmsChannel.Is(item.Sender) && item.Name == item.Contact ? KnownName(db, item.Contact) ?? item.Name : item.Name };
            if (item.UserId is not null) c.UserId = item.UserId;
            var antes = (c.Closed, c.AgentId, c.Queue, c.AttendanceMode);
            var route = existingId is null || c.Closed;
            var boundary = ServiceMetrics.LastClosure(c);
            var firstIncomingInCycle = c.Closed || !c.Messages.Any(m => m.Direction == "in" && (boundary is null || m.At > boundary));
            if (item.At >= (c.FollowupChangedAt ?? DateTimeOffset.MinValue) && c.FollowupState != "needs-reply") {
                c.FollowupState = "needs-reply"; c.ResumeAt = null;
                c.Audit.Add(new(presenceClock.GetUtcNow(), "Sistema", "Nova mensagem do paciente: acompanhamento retomado"));
            }
            c.Messages.Add(new Message { Id = item.Id, Text = item.DisplayText ?? item.Text, ActionId = item.DisplayText is null ? null : item.Text, Type = item.Type, At = item.At, MediaUrl = item.MediaUrl, FileName = item.FileName, Sticker = item.Sticker,
                Animated = item.Animated, ReplyToId = OrdemDaConversa.Citacao(c, item.ReplyTo),
                ReactionTo = item.ReactionTo is null ? null : ReagirDoPaciente(c, item) });
            if (item.At > c.LastIncoming) c.LastIncoming = item.At;
            VoltarParaAAtender(c, item.At);
            if (item.Anuncio is not null) MarcarAnuncio(db, c, item.Anuncio, "Anúncio da Meta");
            if(c.AttendanceMode=="ai"&&item.At>=c.LastIncoming)CancelAi(db,c);
            if (c.Closed) { c.ReturnAgentId = c.AgentId; c.Closed = false; c.ClosedAt = null; c.AgentId = null; c.AttendanceMode = "assisted"; c.HumanRequestedAt = null; c.HumanTakenAt = null; c.AiSessionStartedAt = null; c.AiHandoffAt = null; c.AiTurnCount = 0; c.HandoffReason = ""; c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Reaberta após nova mensagem")); }
            // A resposta a quem cuida da retenção volta para ela antes do menu (RetentionRouting); os botões
            // do lembrete continuam valendo, e as regras de palavra-chave não a tiram de lá.
            var retention = route && ReturnToRetention(db, c, item);
            if (!ApplyCallbackRequest(db, c, item) && !ApplyHumanRequest(db, c, item) && !ApplyPatientFlow(db, c, item, route) && route && !retention) Route(db, c, item.Text);
            if (firstIncomingInCycle && c.Menu is null && c.AttendanceMode != "ai") StartHumanWait(db, c, item.At);
            // Só a mensagem chegando não é "alguém mexeu": a versão sobe se a conversa reabriu, mudou de dono, de fila ou de modo.
            Save(db, c, bump: existingId is null || antes != (c.Closed, c.AgentId, c.Queue, c.AttendanceMode)); added++;
        }
        return added;
    });
    private void Route(SqliteConnection db, Conversation c, string text)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind='rule'";
        var rules = new List<RoutingRule>();
        using (var rows = cmd.ExecuteReader()) while (rows.Read()) rules.Add(JsonSerializer.Deserialize<RoutingRule>(rows.GetString(0))!);
        var rule = rules.Where(r => r.Enabled && Settings.Queues.Contains(r.Queue))
            .OrderBy(r => r.Order).ThenBy(r => r.Id, StringComparer.Ordinal)
            .FirstOrDefault(r => r.Keywords.Length == 0 || r.Keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)));
        if (rule is null) return;
        c.Queue = rule.Queue;
        var eligible = EligibleTeam(db,c);
        c.AgentId = rule.Assignment == "agent" && eligible.Any(a => a.Id == rule.AgentId) ? rule.AgentId : null;
        if (rule.Assignment == "balanced")
        {
            var workload = All(db).Where(x => !x.Closed && x.Id != c.Id).ToList();
            c.AgentId = eligible.OrderBy(a => workload.Count(x => x.AgentId == a.Id)).ThenBy(a => a.Id, StringComparer.Ordinal).FirstOrDefault()?.Id;
        }
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Automação", $"Regra {rule.Name}: encaminhou para {c.Queue} / {settings.Agents.FirstOrDefault(a => a.Id == c.AgentId)?.Name ?? "fila sem responsável"}"));
    }
    private static void Check(Conversation c, int version)
    { if (c.Version != version) throw new CrmException(409, "A conversa mudou. Atualize e tente novamente."); }
    /// <summary>O 409 das ações da equipe: passa se quem clica já via a última ação de gente, mesmo que depois dela
    /// tenham chegado mensagem do paciente ou recibos. A IA e a automação continuam no <see cref="Check"/> estrito.</summary>
    private static void CheckTeam(Conversation c, int version)
    {
        var piso = c.TeamVersion == 0 ? c.Version : c.TeamVersion;
        if (version < piso || version > c.Version) throw new CrmException(409, "A conversa mudou. Atualize e tente novamente.");
    }
    private static void Owner(Conversation c, string actor)
    { if (c.Closed || c.AgentId != actor) throw new CrmException(409, "Assuma uma conversa aberta antes de alterar ou responder."); }
    public Conversation Change(string id, string actor, string action, Change input) => Write(db =>
    {
        var c = Read(db, id); CheckTeam(c, input.Version);
        if(!new AccessPolicy(new WorkspaceStore(settings),this).CanRead(actor,c))throw new CrmException(403,"Atendimento fora das suas filas.");
        if (c.Messages.Any(m => m.Status == "sending")) throw new CrmException(409, "Aguarde o envio em andamento.");
        string note;
        switch (action)
        {
            case "claim":
                if (c.Closed || c.AgentId is not null) throw new CrmException(409, "Esta conversa já tem responsável ou está encerrada.");
                RequireCapacity(db,actor,c.Id);
                c.AgentId = actor; MarkHumanTaken(db, c); note = "Assumiu o atendimento humano; respostas automáticas suspensas"; break;
            case "transfer":
                Owner(c, actor);
                if (!Settings.Queues.Contains(input.Queue)) throw new CrmException(400, "Escolha uma fila válida.");
                if (input.AgentId is not null && !settings.Agents.Any(a => a.Id == input.AgentId)) throw new CrmException(400, "Atendente inválido.");
                if(input.AgentId is not null && !new WorkspaceStore(settings).Team().Any(t=>t.Id==input.AgentId && t.Queues.Contains(input.Queue!)))throw new CrmException(400,"O atendente não está habilitado na fila de destino.");
                if(input.AgentId is not null && input.AgentId!=c.AgentId)RequireCapacity(db,input.AgentId,c.Id);
                var context = (input.Note ?? "").Trim();
                if(context.Length>2000)throw new CrmException(400,"O contexto da transferência deve ter até 2.000 caracteres.");
                if(context.Length>0)c.Notes.Add(new(Guid.NewGuid().ToString(),"Transferência: "+context,actor,DateTimeOffset.UtcNow));
                var previousQueue = c.Queue;
                c.AgentId = input.AgentId; c.Queue = input.Queue!;
                c.Menu = null; CancelReceptionAutomation(db, c); CancelAi(db,c);
                note = $"Transferiu de {previousQueue} / {settings.Agents.Single(a => a.Id == actor).Name} para {c.Queue} / {settings.Agents.FirstOrDefault(a => a.Id == c.AgentId)?.Name ?? "fila sem responsável"}"; break;
            case "close": Owner(c, actor); c.Closed = true; c.ClosedAt = DateTimeOffset.UtcNow; RecordServiceClosure(db,c,c.ClosedAt.Value); CancelAi(db,c); note = "Encerrou o atendimento"; break;
            case "reopen":
                if (!c.Closed) throw new CrmException(409, "Esta conversa já está aberta.");
                RequireCapacity(db,actor,c.Id);
                c.Closed = false; c.ClosedAt = null; c.AgentId = actor; MarkHumanTaken(db, c); note = "Reabriu e assumiu o atendimento humano"; break;
            default: throw new CrmException(400, "Ação inválida.");
        }
        c.Audit.Add(new(action == "close" ? c.ClosedAt!.Value : DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name, note)); Save(db, c); return c;
    });
    public (Conversation Conversation, Message Message, bool Created) Reserve(string id, string actor, Reply input, Message? prepared = null) => Write(db =>
    {
        var c = Read(db, id);
        if (!Guid.TryParseExact(input.Id, "D", out _) || input.Text is null || (string.IsNullOrWhiteSpace(input.Text) && (prepared is null || prepared.Type == "TEXT")) || input.Text.Length > 4096)
            throw new CrmException(400, "Mensagem inválida (limite de 4.096 caracteres).");
        var sms = SmsChannel.Is(c);
        if (sms && (input.Template is not null || input.AttachmentId is not null || input.HumanChoice || input.ReplyToId is not null))
            throw new CrmException(400, "SMS envia somente texto: sem modelos, anexos, botões ou citações.");
        var text = sms ? SmsChannel.Prepare(input.Text) : input.Text;
        var old = c.Messages.FirstOrDefault(m => m.Direction == "out" && m.Id == input.Id);
        if (old is not null)
        {
            if (input.HumanChoice != (old.Interactive?.Choices.Any(o => o.Id == "HUMAN:" + c.Id) == true)) throw new CrmException(409, "Identificador de envio já utilizado com outro tipo de mensagem.");
            if (old.AgentId != actor || old.Text != (input.Template is not null ? prepared?.Text : text) || old.AttachmentId != input.AttachmentId || old.ReplyToId != input.ReplyToId || JsonSerializer.Serialize(old.Template) != JsonSerializer.Serialize(input.Template)) throw new CrmException(409, "Identificador de envio já utilizado.");
            return (c, old, false);
        }
        // A TRAVA DA CONVERSA (TravaDaConversa.cs): decidida AQUI, na mesma transação do envio — de dois envios ao mesmo tempo,
        // o segundo encontra a trava do primeiro. Vem antes da versão: "Fulana está respondendo" diz mais que "alguém mexeu".
        TravarParaResponder(db, c.Id, actor);
        CheckTeam(c, input.Version); TakeForSending(db, c, actor);
        if(prepared?.TemplateCategory=="MARKETING" && FlowRead<RecallOptOut>(db,"recall-optout",c.Contact) is not null)
            throw new CrmException(409,"Este contato pediu para não receber marketing e convites de retorno. Mensagens de atendimento continuam disponíveis.");
        if (prepared?.Template is null && !sms && DateTimeOffset.UtcNow - c.LastIncoming >= TimeSpan.FromHours(24))
            throw new CrmException(409, "A janela de 24 horas terminou. Use um modelo aprovado do WhatsApp ou continue por SMS.");
        if (c.Messages.Any(m => m.Status == "sending") || FlowMessageInFlight(db,c.Id,"")) throw new CrmException(409, "Aguarde o envio em andamento.");
        using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT OR IGNORE INTO outgoing VALUES($id,$c)";
        cmd.Parameters.AddWithValue("$id", input.Id); cmd.Parameters.AddWithValue("$c", c.Id);
        if (cmd.ExecuteNonQuery() == 0) throw new CrmException(409, "Identificador já utilizado em outra conversa.");
        var message = prepared ?? new Message { Text = text };
        message.Id=input.Id;message.Direction="out";message.AgentId=actor;message.At=OrdemDaConversa.CarimboDoEnvio(c,DateTimeOffset.UtcNow);message.Status="sending";message.ContactRecordedByApp=input.ContactRecordedByApp;
        MarkHumanTaken(db, c); MarkRetention(c, actor, input.ContactRecordedByApp, message.At);
        c.Messages.Add(message); Save(db, c); return (c, message, true);
    });
    /// <summary>Escrever é assumir (out/2026, pedido da direção): sem o botão "Reabrir". Conversa concluída
    /// reabre com quem escreve; conversa sem responsável fica com quem escreve. Conversa de outra pessoa:
    /// todos escrevem (nov/2026) e ela segue com o responsável. Escrever nunca é barrado (dez/2026, caixa
    /// única): nem vez do setor nem limite de atendimentos — quem responde o WhatsApp é uma pessoa só.
    /// Se o envio falhar na validação, a transação desfaz tudo.</summary>
    void TakeForSending(SqliteConnection db, Conversation c, string actor) {
        if (!c.Closed && c.AgentId == actor) return;
        if (!c.Closed && c.AgentId is not null)
        {
            // Todos escrevem (nov/2026, decisão da direção): quem não é o responsável também responde. A conversa
            // continua com o responsável (o "Minhas" dele não muda) e a auditoria diz quem respondeu por ele.
            c.Audit.Add(new(DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name,
                "Respondeu na conversa de " + (settings.Agents.FirstOrDefault(a => a.Id == c.AgentId)?.Name ?? "outra pessoa")));
            return;
        }
        var reopened = c.Closed;
        if (reopened) { c.ReturnAgentId = c.AgentId; c.Closed = false; c.ClosedAt = null; }
        c.AgentId = actor; MarkHumanTaken(db, c);
        c.Audit.Add(new(DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name,
            reopened ? "Reabriu ao escrever para o paciente" : "Assumiu ao escrever para o paciente"));
    }
    public void Complete(string id, string messageId, SendResult result) => Write(db =>
    {
        var c = Read(db, id); var m = c.Messages.Single(m => m.Id == messageId && m.Direction == "out");
        if (m.Status is "sending" or "uncertain") { m.Status = result.Status; m.Error = result.Error; m.ProviderId ??= result.ProviderId; Save(db, c, bump: false);
            // Sem confirmação: o webhook ainda pode resolver; senão, um reenvio só (ConfirmacaoDoEnvio).
            if (result.Status == "uncertain") ConferirDepois(db, c, m, podeReenviar: true, DateTimeOffset.UtcNow); }
        else if (m.ProviderId is null && result.ProviderId is not null) { m.ProviderId = result.ProviderId; Save(db, c, bump: false); }
        GuardarWamid(db, c.Id, m);
        if (result.Status is "accepted" or "delivered" or "seen" or "simulated") PlanContactNotice(db, c, m);
        CaptureLearning(db, c, m);
        return true;
    });
    public void Receipts(IReadOnlyList<Receipt> batch) => Write(db =>
    {
        foreach (var recibo in batch)
        {
            // O nosso id (biz_opaque_callback_data) e, sem ele, o wamid guardado (dez/2026).
            var nosso = recibo.Id is { Length: > 0 } ? recibo.Id : MensagemPeloWamid(db, recibo.ProviderId);
            if (nosso is null) continue;
            var item = recibo with { Id = nosso };
            using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT conversation_id FROM outgoing WHERE id=$id"; cmd.Parameters.AddWithValue("$id", item.Id);
            if (cmd.ExecuteScalar() is not string id) continue;
            var c = Read(db, id); var m = c.Messages.Single(m => m.Direction == "out" && m.Id == item.Id);
            // O wamid chega em todo recibo: guardado, a reação e a citação a esta mensagem passam a funcionar.
            var guardouId = m.ProviderId is null && item.ProviderId is not null;
            if (guardouId) { m.ProviderId = item.ProviderId; GuardarWamid(db, c.Id, m); }
            if (m.Status == "seen" || (m.Status == "delivered" && item.Status != "seen")) { if (guardouId) Save(db, c, bump: false); continue; }
            // "sent" da Meta (dez/2026): saiu. Tira do relógio (e da falha que o CRM declarou por falta de confirmação);
            // não desfaz uma falha que a própria Meta mandou.
            if (item.Status == "accepted") {
                if (m.Status is "sending" or "uncertain" || FalhaPorFaltaDeConfirmacao(m)) { m.Status = "accepted"; m.Error = null; Save(db, c, bump: false); PlanContactNotice(db, c, m); }
                else if (guardouId) Save(db, c, bump: false);
                continue;
            }
            if (item.Status is "delivered" or "seen" or "failed") {
                m.Status = item.Status; m.Error = item.Status == "failed" ? item.Reason ?? "O provedor informou falha na entrega." : null; Save(db,c,bump:false);
                CaptureLearning(db, c, m);
                foreach(var job in FlowJobs(db).Where(j=>j.MessageId==item.Id&&j.Kind is "reminder" or "booked" or "recall" or "menu" or "route" or "ack" or "human-ack" or "ai-reply")) {
                    job.State=item.Status;job.Description=item.Status=="seen"?"Lida pelo paciente":item.Status=="delivered"?"Entregue ao paciente":item.Reason??"O provedor informou falha na entrega";FlowPut(db,"flowjob",job.Id,job);
                    if(job.Kind=="ai-reply"&&item.Status=="failed"){HandoffAi(db,c,"Falha na entrega da resposta automática",false);Save(db,c);}
                    if(job.Kind=="menu"&&item.Status=="failed"&&c.Menu?.JobId==job.Id){HandoffAi(db,c,"Menu indisponível; recepção precisa continuar",false);Save(db,c);}
                    if(job.Kind=="recall"&&item.Status=="failed"&&!SmsChannel.Is(c))RecallSmsFallback(db,job,"entrega não concluída");
                }
            }
        }
        return true;
    });
    /// <summary>Só dígitos; tira o 0 de discagem (<see cref="SemZeroDeTronco"/>); DDD + número
    /// (10 ou 11 dígitos) ganha o 55. O resto passa como veio e a validação de sempre decide.</summary>
    public static string BrazilianPhone(string? phone)
    {
        var d = SemZeroDeTronco(SmsChannel.Digits(phone));
        return d.Length is 10 or 11 ? "55" + d : d;
    }

    /// <summary>
    /// O 0 DE DISCAGEM (out/2026 — um celular gravado como "022998999334" foi à Meta assim e nunca
    /// chegou; o certo era 5522998999334). Quem disca DDD no Brasil põe um 0 na frente, às vezes
    /// com o código da operadora ("0 15 22 ..."). Tira o 0 e, com 12 ou 13 dígitos depois dele, os
    /// 2 da operadora. "00" é ligação internacional e fica como veio (o envio recusa, ver
    /// <see cref="ZeroNaFrente"/>). A mesma regra mora no Clinica, que grava o telefone.
    /// </summary>
    public static string SemZeroDeTronco(string digitos)
    {
        if (digitos.Length < 11 || digitos[0] != '0' || digitos[1] == '0') return digitos;
        var semZero = digitos[1..];
        return semZero.Length is 12 or 13 ? semZero[2..] : semZero;
    }

    /// <summary>Destino que ainda começa com 0 depois de normalizado: nenhum provedor entrega.</summary>
    public const string ZeroNaFrente = "O telefone começa com 0 (prefixo de discagem ou de operadora) e nenhum provedor entrega assim. Corrija para DDD + celular (ou DDI + número), sem o 0.";
    public static bool ComZeroNaFrente(string? contato) => contato is { Length: > 0 } && contato[0] == '0';
}
