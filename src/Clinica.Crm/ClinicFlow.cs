using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed record MenuOption(string Key, string Label, string Queue, string? AgentId, string SpecialtyCode, bool Human = false, string? SubmenuId = null, string Description = "", string[]? CoverAgentIds = null, string Group = "");
public sealed record MenuPage(string Id, string Title, string Greeting, MenuOption[] Options);
public sealed class ClinicFlowConfig : WorkspaceItem
{
    public bool MenuEnabled { get; set; }
    public bool InteractiveMenuEnabled { get; set; } = true;
    public bool AlwaysUseList { get; set; }
    public bool RouteBySpecialty { get; set; }
    public MenuPage[] Submenus { get; set; } = [];
    public string Greeting { get; set; } = "Olá! Bem-vindo(a) à Clínica SemDor. Como podemos ajudar? Responda com o número da opção.";
    public MenuOption[] Options { get; set; } = [new("1", "Agendar uma consulta", "Agendamento", null, ""), new("2", "Remarcar ou cancelar", "Agendamento", null, ""), new("3", "Falar com a recepção", "Recepção", null, "")];
    public bool RemindersEnabled { get; set; }
    public string Sender { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string TemplateLanguage { get; set; } = "pt_BR";
    /// <summary>A partir de que hora (de Brasília) do DIA da sessão o pedido de confirmação sai (5 a 12).
    /// 0 = o modo anterior: 24 horas antes da sessão.</summary>
    public int ReminderHour { get; set; } = 6;
    /// <summary>Os minutos da hora do pedido de confirmação (0–59): 16 + 30 = 16:30.</summary>
    public int ReminderMinute { get; set; }
    /// <summary>O pedido de confirmação sai na VÉSPERA da sessão (26/10/2026, pedido da clínica: véspera às 16:30), e não
    /// no dia. Na véspera a hora vai de 12:00 a 20:00.</summary>
    public bool ReminderDayBefore { get; set; }
    /// <summary>Mensagem ao marcar: o paciente recebe a data e a hora assim que a clínica marca o horário.</summary>
    public bool BookingEnabled { get; set; }
    public string BookingTemplateName { get; set; } = "";
    /// <summary>Pedir a guia ao confirmar (dez/2026): quando o paciente confirma a presença e ainda deve guia de
    /// convênio à clínica, a resposta automática pede a foto dela pela conversa. Desligado, a resposta é a de sempre.</summary>
    public bool GuideRequestEnabled { get; set; }
}
public sealed class ClinicFlowJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "menu";
    public string ConversationId { get; set; } = "";
    public string State { get; set; } = "queued";
    public string Description { get; set; } = "Aguardando processamento";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Text { get; set; } = "";
    public string MessageId { get; set; } = Guid.NewGuid().ToString();
    public string Token { get; set; } = "";
    public ClinicAppointment? Appointment { get; set; }
    public ClinicDecision? Decision { get; set; }
    public RecallCandidate? Recall {get;set;}
    public InteractiveMenu? Interactive {get;set;}
    public RecallNotice? RecallNotice {get;set;}
    /// <summary>Um PARAR só (fase 3 Recepção×CRM): o pedido de revogar a autorização de mensagens na clínica.</summary>
    public ConsentOptOut? ConsentOptOut {get;set;}
    public ClinicContactNotice? ContactNotice {get;set;}
    public int ConfigVersion {get;set;}
    public string Channel {get;set;}="";
    public string RoutingTopic { get; set; } = "";
    public string RoutingGroup { get; set; } = "";
    public DateTimeOffset? RespondedAt {get;set;}
    public string AiFingerprint { get; set; } = "";
    public string AiIncomingId { get; set; } = "";
    public DateTimeOffset? AiSessionStartedAt { get; set; }
    public string? AiRunId { get; set; }
    public int ReceptionHoursVersion { get; set; }
    public bool? ReceptionOpen { get; set; }
    /// <summary>A remarcação pelo paciente (PatientOffers): o id da mensagem na fila da clínica, ou o da entrada tocada.</summary>
    public string PatientMessageId { get; set; } = "";
    /// <summary>A clínica já soube o resultado deste envio.</summary>
    public bool ClinicAcked { get; set; }
}
public sealed record PendingMenu(DateTimeOffset At, MenuOption[] Options, string JobId, string PageId = "root", int ConfigVersion = 0, int InvalidAttempts = 0);

public sealed partial class Store
{
    static T? FlowRead<T>(SqliteConnection db, string kind, string id)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind=$k AND id=$i";
        cmd.Parameters.AddWithValue("$k", kind); cmd.Parameters.AddWithValue("$i", id);
        return cmd.ExecuteScalar() is string raw ? JsonSerializer.Deserialize<T>(raw) : default;
    }
    static void FlowPut<T>(SqliteConnection db, string kind, string id, T value)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO workspace VALUES($k,$i,$d) ON CONFLICT(kind,id) DO UPDATE SET data=$d";
        cmd.Parameters.AddWithValue("$k", kind); cmd.Parameters.AddWithValue("$i", id); cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(value)); cmd.ExecuteNonQuery();
    }
    static List<ClinicFlowJob> FlowJobs(SqliteConnection db)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind='flowjob'";
        using var r = cmd.ExecuteReader(); var jobs = new List<ClinicFlowJob>();
        while (r.Read()) jobs.Add(JsonSerializer.Deserialize<ClinicFlowJob>(r.GetString(0))!); return jobs;
    }
    public ClinicFlowConfig FlowConfig() { using var db = Open(); return FlowConfig(db); }
    ClinicFlowConfig FlowConfig(SqliteConnection db) => FlowRead<ClinicFlowConfig>(db,"flow","main") ?? new() { Id="main", Sender=settings.Inboxes.FirstOrDefault()?.Sender??"" };
    public ClinicSnapshot? ClinicData() { using var db=Open(); return FlowRead<ClinicSnapshot>(db,"clinic","snapshot"); }
    public Specialty[] Specialties() => SpecialtyCatalog().Items;
    public ClinicFlowConfig SaveFlow(ClinicFlowConfig input, string actor, WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        ValidateReceptionMenu(input);
        if (input.Greeting is null || input.Greeting.Trim().Length is < 5 or > 700 || input.Options is null || input.Options.Length is <1 or >9 || input.Options.Any(o=>o is null)
            || input.Options.Select(o=>o.Key).Distinct().Count()!=input.Options.Length
            || input.Options.Any(o=>!Regex.IsMatch(o.Key??"", "^[1-9]$") || string.IsNullOrWhiteSpace(o.Label) || o.Label.Length>80 || !Settings.Queues.Contains(o.Queue)
                || o.AgentId is not null && !settings.Agents.Any(a=>a.Id==o.AgentId)
                || !string.IsNullOrEmpty(o.SpecialtyCode) && !Specialties().Any(s=>s.Active&&s.Code==o.SpecialtyCode)))
            throw new CrmException(400,"Confira a saudação, opções únicas de 1 a 9, filas, atendentes e especialidades.");
        if (!settings.Inboxes.Any(i=>i.Sender==input.Sender) || input.TemplateName is null || input.TemplateName.Length>100 || !Regex.IsMatch(input.TemplateLanguage??"", "^[a-z]{2}(_[A-Z]{2})?$"))
            throw new CrmException(400,"Confira o número e o modelo de lembrete.");
        if(input.RemindersEnabled && !Regex.IsMatch(input.TemplateName,"^[a-z0-9_]{1,100}$")) throw new CrmException(400,"Informe o nome do modelo aprovado para os lembretes.");
        if(input.ReminderMinute is <0 or >59) throw new CrmException(400,"Minutos do pedido de confirmação inválidos.");
        if(input.ReminderDayBefore ? input.ReminderHour is <12 or >20 || input.ReminderHour==20 && input.ReminderMinute>0
            : input.ReminderHour is not 0 and (<5 or >12)) throw new CrmException(400,input.ReminderDayBefore
                ? "Na véspera, escolha a hora do pedido de confirmação entre 12:00 e 20:00." : "Escolha a hora do pedido de confirmação entre 05:00 e 12:00.");
        if(!input.ReminderDayBefore && input.ReminderHour==0) input.ReminderMinute=0;
        if(input.BookingTemplateName is null || input.BookingTemplateName.Length>100 || input.BookingEnabled && !Regex.IsMatch(input.BookingTemplateName,"^[a-z0-9_]{1,100}$"))
            throw new CrmException(400,"Informe o nome do modelo aprovado para a mensagem ao marcar.");
        return Write(db=> { var old=FlowConfig(db); if(old.Version!=input.Version)throw new CrmException(409,"A configuração mudou. Atualize antes de salvar.");
            input.Id="main";input.Version++;input.UpdatedAt=DateTimeOffset.UtcNow;input.Audit=old.Audit;
            input.Audit.Add(new(input.UpdatedAt,settings.Agents.Single(a=>a.Id==actor).Name,"Atualizou menu e lembretes"));
            FlowPut(db,"flow","main",input);return input; });
    }
    public List<ClinicFlowJob> Jobs() { using var db=Open();return FlowJobs(db).OrderByDescending(j=>j.At).ToList(); }
    public void SyncClinic(ClinicSnapshot snapshot) => Write(db=>{FlowPut(db,"clinic","snapshot",snapshot);return true;});
    // Runs in the same transaction as inbound deduplication. No HTTP calls here.
    bool ApplyPatientFlow(SqliteConnection db, Conversation c, Incoming input, bool newSession)
    {
        if (DateTimeOffset.UtcNow-input.At>TimeSpan.FromHours(24)) return false;
        if (input.Type!="TEXT") {
            // Áudio, foto ou documento com o menu esperando: a recepção lê ou escuta, em silêncio (nov/2026).
            if(c.Menu is not null && c.AgentId is null) { HandoffAi(db,c,"Mensagem requer leitura ou escuta pela recepção",false);return true; }
            return ApplyAutomaticIncoming(db,c,input) || newSession && ApplyReceptionMenu(db,c,input,true);
        }
        var text=input.Text.Trim();
        // O toque num horário oferecido pela recepção (PatientOffers): vai à clínica, que responde.
        if(ApplyOfferChoice(db,c,input,text))return true;
        var decision=Regex.Match(text,@"^(CONFIRMAR|CANCELAR|REMARCAR)\s+([A-F0-9]{12})$",RegexOptions.IgnoreCase);
        if(decision.Success)
        {
            var reminder=FlowJobs(db).FirstOrDefault(j=>j.Kind=="reminder" && j.Token==decision.Groups[2].Value.ToUpperInvariant() && j.ConversationId==c.Id);
            if(reminder?.Appointment is not {} ap || ap.StartsAt<=DateTimeOffset.UtcNow || reminder.State is not ("accepted" or "delivered" or "seen" or "simulated" or "uncertain")) return false;
            if(c.AttendanceMode=="ai")HandoffAi(db,c,"Resposta a um lembrete segue o fluxo da agenda",false);
            if(decision.Groups[1].Value.Equals("REMARCAR",StringComparison.OrdinalIgnoreCase)) {
                PlanejarRemarcacao(db,c,reminder.Token,ap,input.Id,null);return true;
            }
            var action=decision.Groups[1].Value.ToUpperInvariant()=="CONFIRMAR"?"confirm":"cancel";
            // One decision per reminder. Opposite/later responses need human review.
            if(FlowJobs(db).Any(j=>j.Kind=="decision"&&j.Token==reminder.Token))return true;
            var command=new ClinicDecision(Guid.NewGuid().ToString("N"),ap.Id,ap.Revision,c.Contact,action,input.Id);
            var job=new ClinicFlowJob{Kind="decision",ConversationId=c.Id,Token=reminder.Token,Appointment=ap,Decision=command,Description=action=="confirm"?"Confirmação recebida; atualização da agenda pendente":"Cancelamento solicitado; atualização da agenda pendente"};
            FlowPut(db,"flowjob",job.Id,job);c.Audit.Add(new(DateTimeOffset.UtcNow,"Paciente",job.Description));return true;
        }
        if(ApplyFreeTextAfterReminder(db,c,input,text))return true;
        if(ApplyRecallResponse(db,c,input)){if(c.AttendanceMode=="ai")HandoffAi(db,c,"Resposta de recall requer continuidade pela recepção",false);return true;}
        if(ApplyAutomaticIncoming(db,c,input))return true;
        return ApplyReceptionMenu(db,c,input,newSession);
    }
    /// <summary>
    /// O paciente pediu para remarcar (o botão do lembrete, ou o texto livre que a IA leu — @SemDor fase 2):
    /// o pedido entra na agenda da clínica como "Não vem — remarcar" e vira pedido no # Recepção. Uma vez
    /// por lembrete. <paramref name="preferencia"/> é o que a IA leu ("sexta à tarde"); nulo no botão.
    /// </summary>
    static void PlanejarRemarcacao(SqliteConnection db,Conversation c,string token,ClinicAppointment ap,string messageId,string? preferencia)
    {
        if(FlowJobs(db).Any(j=>j.Kind=="reschedule"&&j.Token==token))return;
        var temPreferencia=!string.IsNullOrWhiteSpace(preferencia);
        var request=new ClinicFlowJob{Kind="reschedule",State="attention",Token=token,ConversationId=c.Id,Appointment=ap,
            Description=temPreferencia?$"Paciente pediu remarcação (preferência: {preferencia}); horário original mantido até a equipe combinar o novo":"Paciente pediu remarcação; horário original mantido até a equipe combinar o novo"};
        FlowPut(db,"flowjob",request.Id,request);c.Menu=null;if(c.AgentId is null)c.Queue="Agendamento";
        // The clinic agenda must show it too ("Não vem — remarcar"), not only this inbox.
        if(!FlowJobs(db).Any(j=>j.Kind=="decision"&&j.Token==token)){
            var asked=new ClinicFlowJob{Kind="decision",ConversationId=c.Id,Token=token,Appointment=ap,
                Decision=new(Guid.NewGuid().ToString("N"),ap.Id,ap.Revision,c.Contact,"reschedule",messageId,temPreferencia?preferencia:null),Description="Pedido de remarcação; registro na agenda da clínica pendente"};
            FlowPut(db,"flowjob",asked.Id,asked);}
        c.Audit.Add(new(DateTimeOffset.UtcNow,"Paciente",request.Description));
        EnqueueText(db,c,"ack","Recebemos seu pedido de remarcação. Nossa equipe vai combinar um novo horário com você. Seu horário atual permanece reservado até a alteração ser concluída.");
    }

    /// <summary>
    /// O texto livre que chega logo depois do lembrete (@SemDor fase 2): com a IA ligada, vira um job
    /// que a IA lê fora da transação (sem HTTP aqui). Só quando o lembrete deste horário já saiu, a
    /// sessão ainda não aconteceu e nada foi decidido para ele; o resto segue o fluxo de sempre.
    /// </summary>
    bool ApplyFreeTextAfterReminder(SqliteConnection db,Conversation c,Incoming input,string text)
    {
        if(!settings.SemDorAi||text.Length is 0 or > 1000||text.StartsWith("MENU:",StringComparison.Ordinal))return false;
        var reminder=FlowJobs(db).Where(j=>j.Kind=="reminder"&&j.ConversationId==c.Id&&j.Appointment is {} a&&a.StartsAt>DateTimeOffset.UtcNow
                &&j.State is "accepted" or "delivered" or "seen" or "simulated"&&DateTimeOffset.UtcNow-j.At<TimeSpan.FromHours(30))
            .OrderByDescending(j=>j.At).FirstOrDefault();
        if(reminder is null||FlowJobs(db).Any(j=>j.Token==reminder.Token&&j.Kind is "decision" or "reschedule" or "ai-intent"))return false;
        var job=new ClinicFlowJob{Kind="ai-intent",ConversationId=c.Id,Token=reminder.Token,Appointment=reminder.Appointment,Text=text,PatientMessageId=input.Id,
            Description="Mensagem do paciente depois do lembrete; leitura pelo @SemDor pendente"};
        FlowPut(db,"flowjob",job.Id,job);
        return true;
    }

    /// <summary>
    /// O que a IA leu: remarcação vira o mesmo pedido do botão, com a preferência; qualquer outra coisa
    /// (e a IA desligada ou falhando) segue a fila normal da recepção, como se a IA não existisse.
    /// Confirmar e cancelar NÃO são aplicados a partir de texto: pedem o toque explícito no botão.
    /// </summary>
    public void FreeTextRead(ClinicFlowJob job,LeituraDoPaciente? leitura) => Write(db=>{
        var latest=FlowRead<ClinicFlowJob>(db,"flowjob",job.Id)!;if(latest.State=="done")return true;
        var c=Read(db,job.ConversationId);
        if(leitura?.Intencao=="remarcar"&&job.Appointment is {} ap){
            PlanejarRemarcacao(db,c,job.Token,ap,job.PatientMessageId,leitura.Preferencia);
            latest.Description="O @SemDor leu um pedido de remarcação"+(leitura.Preferencia.Length>0?" (preferência: "+leitura.Preferencia+")":"");
        } else {
            Route(db,c,job.Text);
            latest.Description=leitura is null?"Leitura pelo @SemDor indisponível; mensagem segue para a recepção":"Mensagem segue para a recepção (o @SemDor não leu remarcação)";
        }
        latest.State="done";FlowPut(db,"flowjob",job.Id,latest);
        c.Audit.Add(new(DateTimeOffset.UtcNow,"@SemDor",latest.Description));Save(db,c);return true;
    });

    static ClinicFlowJob EnqueueText(SqliteConnection db,Conversation c,string kind,string text)
    {var j=new ClinicFlowJob{Kind=kind,ConversationId=c.Id,Text=text};FlowPut(db,"flowjob",j.Id,j);return j;}
    static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>
    /// O pedido de confirmação sai NO DIA da sessão, a partir de <see cref="ClinicFlowConfig.ReminderHour"/>
    /// (06:00 por padrão) — ou, com <paramref name="vespera"/>, NA VÉSPERA a partir de hora:minuto (a clínica pediu
    /// 16:30 em 26/10/2026: a sessão de segunda recebe no domingo). Puro, com teste. Sessão que começa em menos de uma hora não recebe: pedir
    /// confirmação de quem já está a caminho é ruído. "notified" ainda recebe — ser AVISADO (pelo
    /// balcão, ou pelo SMS da véspera que o Clinica mandava até a fase 3 de out/2026) não é resposta;
    /// quem já RESPONDEU (ou foi dispensado) não recebe. Desde a fase 3 este pedido é a ÚNICA
    /// confirmação automática: não depende de nenhum aviso anterior.
    /// </summary>
    public static bool PedeConfirmacaoAgora(ClinicAppointment ap, DateTimeOffset now, int hora, int minuto = 0, bool vespera = false)
    {
        if (hora == 0) return ap.Status == "scheduled" && ap.Confirmation == "pending" && ap.StartsAt > now && ap.StartsAt <= now.AddHours(24);
        if (ap.Status != "scheduled" || ap.Confirmation is not ("pending" or "notified") || ap.StartsAt <= now.AddHours(1)) return false;
        var agora = TimeZoneInfo.ConvertTime(now, Brasilia); var sessao = TimeZoneInfo.ConvertTime(ap.StartsAt, Brasilia);
        var naHora = agora.Hour * 60 + agora.Minute >= hora * 60 + minuto;
        return (vespera ? sessao.Date == agora.Date.AddDays(1) : sessao.Date == agora.Date) && naHora;
    }

    /// <summary>
    /// Na hora de ENVIAR o pedido de confirmação, relida a agenda: o horário ainda é o mesmo (revisão),
    /// continua marcado e futuro, e ninguém respondeu. "notified" (alguém avisou antes) ainda recebe —
    /// a mesma regra de <see cref="PedeConfirmacaoAgora"/>; antes, o envio descartava todo paciente
    /// que tinha recebido o SMS, e o WhatsApp do dia não saía para ninguém. Puro, com teste.
    /// </summary>
    /// <summary>
    /// O aviso de agendamento já diz ao paciente o horário ATUAL? Só então o pedido de confirmação do mesmo dia seria
    /// a segunda mensagem sobre o mesmo fato e pode ser pulado. Nov/2026, caso real: o aviso ficou "blocked" (número
    /// de origem antigo) e o horário foi remarcado para o dia seguinte — o pulo antigo olhava só se EXISTIA um aviso,
    /// e o paciente ficou sem mensagem nenhuma. Conta o aviso que SAIU (accepted/delivered/seen/simulated) ou que ainda
    /// VAI SAIR (queued/planned/processing: é planejado na mesma volta), e sempre com o MESMO início — remarcado
    /// depois, o aviso disse o horário velho. blocked/failed/skipped/uncertain/attention não contam. Puro, com teste.
    /// </summary>
    public static bool AvisoDeMarcacaoDizOHorario(ClinicAppointment atual, IEnumerable<ClinicFlowJob> jobs) =>
        jobs.Any(j => j.Kind == "booked" && j.Appointment is { } avisado && avisado.Id == atual.Id && avisado.StartsAt == atual.StartsAt
            && j.State is "accepted" or "delivered" or "seen" or "simulated" or "queued" or "planned" or "processing");

    /// <summary>A reserva sem ficha vem no snapshot com Id negativo (ClinicSnapshot.Reservations).</summary>
    public static bool ReservaDoSnapshot(ClinicAppointment ap) => ap.Id < 0;

    /// <summary>O lembrete já saiu (ou vai sair) para a reserva deste telefone neste horário. Puro, com teste.</summary>
    public static bool JaLembradoPelaReserva(ClinicAppointment ap, IEnumerable<ClinicFlowJob> jobs) =>
        jobs.Any(j => j.Kind == "reminder" && j.Appointment is { } r && ReservaDoSnapshot(r) && r.Phone == ap.Phone && r.StartsAt == ap.StartsAt
            && j.State is not ("blocked" or "failed" or "skipped"));

    public static bool LembreteAindaVale(ClinicAppointment? atual, ClinicAppointment planejado, DateTimeOffset now) =>
        atual is not null && atual.Status == "scheduled" && atual.Revision == planejado.Revision && atual.StartsAt > now
        && atual.Confirmation is "pending" or "notified";

    /// <summary>
    /// A mensagem ao marcar sai para o horário marcado há no máximo 2 horas (pela hora da marcação na
    /// clínica) e ainda futuro. A janela é o que impede a primeira ligação de mandar mensagem para a
    /// agenda inteira de 32 dias. Sem a hora da marcação (ponte antiga), nada sai. Puro, com teste.
    /// </summary>
    public static bool AvisaMarcacaoAgora(ClinicAppointment ap, DateTimeOffset now) =>
        ap.Status == "scheduled" && ap.CreatedAt is { } criado && now - criado <= TimeSpan.FromHours(2) && now >= criado.AddMinutes(-5)
        && ap.StartsAt > now.AddHours(1);

    public void PlanReminders(DateTimeOffset now) => Write(db=>
    {
        var config=FlowConfig(db);var snapshot=FlowRead<ClinicSnapshot>(db,"clinic","snapshot");
        if(!config.RemindersEnabled && !config.BookingEnabled || snapshot is null || now-snapshot.SyncedAt>TimeSpan.FromMinutes(5))return false;
        var jobs=FlowJobs(db);
        List<Conversation> conversas=SmsChannel.Is(config.Sender)?[]:All(db).Where(c=>c.Sender==config.Sender).ToList();
        // As reservas sem ficha (nov/2026, decisão do dono) recebem o MESMO pedido de confirmação — e só ele: a mensagem
        // de agendamento feito não sai para reserva (ReservaDoSnapshot).
        foreach(var ap in snapshot.Appointments.Concat(snapshot.Reservations??[]))
        {
            if(!Regex.IsMatch(ap.Phone,"^[0-9]{10,15}$") || !settings.AllowsRecipient(ap.Phone))continue;
            // A reserva que virou paciente vira um agendamento novo no MESMO horário: quem já recebeu o lembrete pela
            // reserva não recebe o segundo.
            if(!ReservaDoSnapshot(ap) && JaLembradoPelaReserva(ap,jobs))continue;
            // O número é conferido ANTES do WhatsApp (NumeroWhatsApp): fixo ou já recusado pela
            // Meta não recebe o modelo. Com conversa, o motivo fica num envio bloqueado que a
            // recepção vê; sem conversa, a rodada do Clinica já mostra o paciente como não avisado.
            var conversa=conversas.FirstOrDefault(c=>c.Contact==ap.Phone);
            var problema=SmsChannel.Is(config.Sender)?null:NumeroWhatsApp.Problema(ap.Phone,conversa);
            if(problema is not null && conversa is null)continue;
            ClinicFlowJob Planejar(string kind,string description){
                var job=PlanFlowJob(db,config,ap,kind,description);
                if(problema is not null){job.State="blocked";job.Description=problema;FlowPut(db,"flowjob",job.Id,job);}
                return job;}
            // Uma mensagem ao marcar por HORÁRIO: remarcar não repete o aviso.
            if(config.BookingEnabled && !ReservaDoSnapshot(ap) && AvisaMarcacaoAgora(ap,now) && !jobs.Any(j=>j.Kind=="booked" && j.Appointment?.Id==ap.Id))
                jobs.Add(Planejar("booked","Mensagem de agendamento aguardando envio"));
            if(!config.RemindersEnabled || !PedeConfirmacaoAgora(ap,now,config.ReminderHour,config.ReminderMinute,config.ReminderDayBefore))continue;
            if(jobs.Any(j=>j.Kind=="reminder" && j.Appointment?.Id==ap.Id && j.Appointment.Revision==ap.Revision))continue;
            // Marcado HOJE e já avisado: a mensagem ao marcar acabou de dizer o horário; o pedido de
            // confirmação no mesmo dia seria a segunda mensagem sobre o mesmo fato.
            // Nov/2026: só vale o aviso que SAIU (ou ainda vai sair) com o MESMO horário — ver AvisoDeMarcacaoDizOHorario.
            if(ap.CreatedAt is {} marcado && TimeZoneInfo.ConvertTime(marcado,Brasilia).Date==TimeZoneInfo.ConvertTime(now,Brasilia).Date && AvisoDeMarcacaoDizOHorario(ap,jobs))continue;
            jobs.Add(Planejar("reminder",config.ReminderDayBefore?"Pedido de confirmação da véspera aguardando envio":"Pedido de confirmação do dia aguardando envio"));
        }
        return true;
    });
    ClinicFlowJob PlanFlowJob(SqliteConnection db, ClinicFlowConfig config, ClinicAppointment ap, string kind, string description)
    {
        var c=All(db).FirstOrDefault(c=>c.Contact==ap.Phone && c.Sender==config.Sender)??new Conversation{Sender=config.Sender,Contact=ap.Phone,Name=ap.Name,Queue="Agendamento"};
        if(c.SpecialtyCode.Length==0)c.SpecialtyCode=ap.SpecialtyCode;
        var job=new ClinicFlowJob{Kind=kind,ConversationId=c.Id,Appointment=ap,Token=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)),Description=description};
        Save(db,c);FlowPut(db,"flowjob",job.Id,job);return job;
    }
    public ClinicFlowJob? TakeFlowJob(string id) => Write(db=>
    {
        var job=FlowRead<ClinicFlowJob>(db,"flowjob",id);if(job?.State!="queued")return null;
        var config=FlowConfig(db);var c=Read(db,job.ConversationId);
        if (!ReceptionHoursCurrent(db,job)) {
            job.State="skipped";job.Description="Expediente mudou antes do envio; recepção precisa continuar";FlowPut(db,"flowjob",id,job);
            if(c.Menu?.JobId==job.Id){HandoffAi(db,c,job.Description,false);Save(db,c);}return null;
        }
        if(job.Kind is not ("decision" or "notice" or "recall-notice" or "consent-optout" or "contact-notice" or "reschedule")
            && (c.Messages.Any(m=>m.Status=="sending") || FlowMessageInFlight(db,c.Id,job.Id))) return null;
        if(job.Kind=="ai-reply") {
            try { ValidateAiSend(db,job,c,false); }
            catch(CrmException) {
                job.State="skipped";job.Description="Resposta automática desatualizada ou atendimento assumido";FlowPut(db,"flowjob",id,job);
                if(c.AttendanceMode=="ai"&&LatestPatient(c)?.Id==job.AiIncomingId){HandoffAi(db,c,"Resposta automática invalidada; recepção precisa continuar");Save(db,c);}return null;
            }
        }
        if(job.Kind is "menu" or "route" && !ReceptionJobCurrent(job,c,config)
            || job.Kind=="reminder"&&!config.RemindersEnabled || job.Kind=="booked"&&!config.BookingEnabled) {job.State="skipped";job.Description="Automação pausada ou atendimento já assumido";FlowPut(db,"flowjob",id,job);return null;}
        if(job.Kind=="human-ack" && (c.Closed || c.Messages.Any(m=>ServiceMetrics.HumanSent(m)&&m.At>job.At) || c.AttendanceMode=="human"&&c.HumanTakenAt<job.At&&c.AgentId is null)) {job.State="skipped";job.Description="Equipe já assumiu o atendimento";FlowPut(db,"flowjob",id,job);return null;}
        if(job.Kind is not ("decision" or "notice" or "recall-notice" or "consent-optout" or "contact-notice" or "offer-choice" or "ai-intent") && settings.SendRestriction(c.Contact,c.Sender) is {} restriction)
        {job.State="blocked";job.Description=restriction;FlowPut(db,"flowjob",id,job);if(job.Kind=="ai-reply"){HandoffAi(db,c,job.Description,false);Save(db,c);}return null;}
        if(job.Kind is "menu" or "route" or "ack" or "human-ack" && DateTimeOffset.UtcNow-c.LastIncoming>=TimeSpan.FromHours(24))
        {job.State="blocked";job.Description="Janela de atendimento expirada";FlowPut(db,"flowjob",id,job);return null;}
        job.State="processing";FlowPut(db,"flowjob",id,job);return job;
    });
    public void FinishJob(string id,string state,string description) => Write(db=>{var j=FlowRead<ClinicFlowJob>(db,"flowjob",id)!;if(j.State=="seen"||j.State=="delivered"&&state!="seen")return true;j.State=state;j.Description=description;FlowPut(db,"flowjob",id,j);if(j.AiRunId is {} runId&&FlowRead<AiRun>(db,"ai-run",runId) is {} run){run.SendStatus=state;FlowPut(db,"ai-run",runId,run);}return true;});
    public void RetryDecision(string id,string actor,WorkspaceStore workspace)
    {workspace.RequireManager(actor);Write(db=>{var j=FlowRead<ClinicFlowJob>(db,"flowjob",id)??throw new CrmException(404,"Ação não encontrada.");
        if(j.Kind is not ("decision" or "notice" or "recall-notice" or "consent-optout" or "contact-notice" or "offer-choice")||j.State is not("blocked" or "uncertain"))throw new CrmException(409,"Esta ação não pode ser repetida. Envios de mensagens exigem conferência no provedor.");
        j.State="queued";j.Description="Nova tentativa de sincronização solicitada pela gestão";FlowPut(db,"flowjob",id,j);return true;});}
    public void PlanSentNotice(ClinicFlowJob reminder) => Write(db=>{
        var j=new ClinicFlowJob{Id="notice-"+reminder.Id,Kind="notice",ConversationId=reminder.ConversationId,Appointment=reminder.Appointment,
            Decision=new(reminder.Id,reminder.Appointment!.Id,reminder.Appointment.Revision,Read(db,reminder.ConversationId).Contact,"notified",reminder.MessageId)};
        if(FlowRead<ClinicFlowJob>(db,"flowjob",j.Id) is null)FlowPut(db,"flowjob",j.Id,j);return true;
    });
    public void RecoverFlowJobs() => Write(db=>{foreach(var j in FlowJobs(db).Where(j=>j.State=="processing")){j.State=j.Kind is "decision" or "notice" or "recall-notice" or "consent-optout" or "contact-notice" or "offer-choice" or "ai-intent"?"queued":"uncertain";j.Description="Processamento interrompido; confira o resultado antes de reenviar";FlowPut(db,"flowjob",j.Id,j);}return true;});
    public (Conversation Conversation,Message Message) ReserveFlowMessage(ClinicFlowJob job,Message prepared) => Write(db=>
    {
        var c=Read(db,job.ConversationId);var config=FlowConfig(db);
        var latest=FlowRead<ClinicFlowJob>(db,"flowjob",job.Id);
        if(latest?.State!="processing" || latest.MessageId!=job.MessageId || c.Messages.Any(m=>m.Status=="sending") || FlowMessageInFlight(db,c.Id,job.Id))
            throw new CrmException(409,"O envio mudou ou outro envio desta conversa está em andamento.");
        if (!ReceptionHoursCurrent(db,latest)) throw new CrmException(409,"O expediente mudou antes do envio. A recepção precisa continuar.");
        if(job.Kind=="ai-reply")ValidateAiSend(db,job,c);
        if(job.Kind=="recall")ValidateRecallSend(db,job);
        if(job.Kind is "menu" or "route" && !ReceptionJobCurrent(job,c,config)||job.Kind=="reminder"&&!config.RemindersEnabled||job.Kind=="booked"&&!config.BookingEnabled
            ||job.Kind=="human-ack"&&(c.Closed||c.AttendanceMode=="human"))
            throw new CrmException(409,"Automação pausada ou conversa assumida antes do envio.");
        if(SmsChannel.Is(c)){prepared.Text=SmsChannel.Prepare(SmsChannel.Render(prepared));prepared.Type="TEXT";prepared.Template=null;prepared.Interactive=null;}
        else if(prepared.Template is null && DateTimeOffset.UtcNow-c.LastIncoming>=TimeSpan.FromHours(24))throw new CrmException(409,"Janela de atendimento expirada.");
        prepared.Id=job.MessageId;prepared.AgentId="automation";prepared.Direction="out";prepared.At=DateTimeOffset.UtcNow;prepared.Status="sending";
        using var cmd=db.CreateCommand();cmd.CommandText="INSERT INTO outgoing VALUES($i,$c)";cmd.Parameters.AddWithValue("$i",prepared.Id);cmd.Parameters.AddWithValue("$c",c.Id);cmd.ExecuteNonQuery();
        if(job.Kind=="ai-reply")c.AiTurnCount++;
        c.Messages.Add(prepared);Save(db,c);return(c,prepared);
    });
    public void DecisionApplied(ClinicFlowJob job,ClinicDecisionResult result) => Write(db=>
    {
        var latest=FlowRead<ClinicFlowJob>(db,"flowjob",job.Id)!;if(latest.State=="done")return true;
        latest.State="done";latest.Description=result.Description;FlowPut(db,"flowjob",job.Id,latest);
        var c=Read(db,job.ConversationId);c.Audit.Add(new(DateTimeOffset.UtcNow,"Agenda da clínica",result.Description));
        // The message says what the clinic actually did: the canonical bridge does not cancel by
        // itself (the reception calls to reschedule); the patient already got the reschedule ack.
        // A guia é pedida com a conta MAIS RECENTE da clínica (o snapshot), e só na falta dela com a do lembrete.
        var atual=FlowRead<ClinicSnapshot>(db,"clinic","snapshot")?.Appointments.FirstOrDefault(a=>a.Id==latest.Appointment?.Id)??latest.Appointment;
        var ack=RespostaDaDecisao(result.Status,FlowConfig(db).GuideRequestEnabled&&atual?.PendingGuides>0);
        if(ack is not null)EnqueueText(db,c,"ack",ack);Save(db,c);return true;
    });
    /// <summary>
    /// O que o paciente lê depois de responder ao lembrete. Diz o que a clínica FEZ; nulo = nada a dizer.
    /// Com <paramref name="pedirGuia"/> (o paciente confirmou e ainda deve guia de convênio), a confirmação
    /// pede a foto da guia pela conversa: é o momento em que ele está com o telefone na mão e a janela de
    /// 24 horas do WhatsApp está aberta — sem modelo novo e sem mensagem a mais. Puro, com teste.
    /// </summary>
    public static string? RespostaDaDecisao(string status,bool pedirGuia) => status switch
    {
        "confirmed"=>"Sua intenção de comparecer foi registrada. Esperamos você no horário combinado."
            +(pedirGuia?" Para o atendimento pelo convênio, envie por aqui a foto da guia autorizada.":""),
        "cancelled"=>"Seu agendamento foi cancelado. Para marcar outro horário, fale com nossa equipe.",
        "cancel-requested"=>"Recebemos seu pedido de cancelamento. Nossa equipe vai confirmar o cancelamento com você em breve.",
        _=>null
    };
    public Conversation SetSpecialty(string id,string actor,int version,string code,WorkspaceStore workspace) => Write(db=>
    {var c=Read(db,id);CheckTeam(c,version);if(c.AgentId!=actor&&!workspace.Manager(actor))throw new CrmException(403,"Somente o responsável ou a gestão pode alterar a especialidade.");
        if(code is null)throw new CrmException(400,"Especialidade inválida.");
        if(code.Length>0&&!Specialties().Any(s=>s.Code==code&&s.Active))throw new CrmException(400,"Especialidade não disponível no catálogo.");
        c.SpecialtyCode=code;c.Audit.Add(new(DateTimeOffset.UtcNow,actor,"Especialidade do atendimento: "+code));Save(db,c);return c;});
}
public sealed record SpecialtyChange(int Version,string Code);
