using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed class AiConfig : WorkspaceItem
{
    public string AssistantName { get; set; } = "Jade";
    public bool Enabled { get; set; }
    public string Mode { get; set; } = "copilot";
    public int MaxTurns { get; set; } = 8;
    public string Greeting { get; set; } = "Olá! Sou a Jade, assistente virtual da Clínica Sem Dor. Como podemos ajudar?";
    public string[] HandoffTopics { get; set; } = ["reclamação", "reembolso", "não resolveu", "não ajudou"];
    public string Model { get; set; } = "qwen3:4b";
    public string Provider { get; set; } = "ollama";
    public string Instructions { get; set; } = "Seja acolhedor, objetivo e escreva em português brasileiro. Faça uma pergunta por vez.";
    public string HumanQueue { get; set; } = "Recepção";
    public string HandoffMessage { get; set; } = "Claro! A recepção vai continuar seu atendimento por aqui.";
}
public sealed class AiKnowledge : WorkspaceItem
{
    public string Title { get; set; } = "";
    public string Category { get; set; } = "Recepção";
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public string Status { get; set; } = "draft";
    public string SourceUrl { get; set; } = "";
    public string SourceNote { get; set; } = "";
}
public sealed class AiRun : WorkspaceItem
{
    public string? ConversationId { get; set; }
    public int? ConversationVersion { get; set; }
    public string ActorId { get; set; } = "";
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public bool Handoff { get; set; }
    public bool Simulated { get; set; }
    public string[] SourceIds { get; set; } = [];
    public string[] SourceTitles { get; set; } = [];
    public string Model { get; set; } = "";
    public string Provider { get; set; } = "";
    public bool ModelCalled { get; set; }
    public string ResponseKind { get; set; } = "answer";
    public AiMemoryItem[] Memory { get; set; } = [];
    public int? SimulationVersion { get; set; }
    public string[] ToolsUsed { get; set; } = [];
    public bool InboxSimulation { get; set; }
    public int CachedInputTokens { get; set; }
    public decimal? EstimatedCostUsd { get; set; }
    public string Feedback { get; set; } = "pending";
    public string FeedbackNote { get; set; } = "";
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public long DurationMs { get; set; }
    public bool Automatic { get; set; }
    public string Reason { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string? TrainingId { get; set; }
    public bool? ChecksPassed { get; set; }
    public string[] CheckFailures { get; set; } = [];
    public string SendStatus { get; set; } = "not-sent";
}
public sealed record AiQuestion(string Question, AiChat[]? History = null, int? SimulationVersion = null);
public sealed record AiSuggestion(int Version);
public sealed record AiFeedback(int Version, string Feedback, string Note);
public sealed record AttendanceChange(int Version);
public sealed record AiModelAnswer(string Answer, string[] SourceIds, bool Handoff, string Kind = "answer");

public sealed partial class Store
{
    public AiConfig AiConfiguration() { using var db = Open(); return AiConfiguration(db); }
    private AiConfig AiConfiguration(SqliteConnection db) => FlowRead<AiConfig>(db, "ai-config", "main") ?? new() { Id = "main" };
    public List<AiKnowledge> Knowledge() => new WorkspaceStore(settings).List<AiKnowledge>("ai-knowledge").OrderByDescending(k => k.UpdatedAt).ToList();
    public List<AiRun> AiRuns(string? actor = null) {
        using var db=Open();var jobs=FlowJobs(db);
        var access = new AccessPolicy(new WorkspaceStore(settings), this);
        return AiItems<AiRun>(db,"ai-run").Where(r => actor is null ||
            (r.SimulationVersion is null || r.ActorId == actor) && (r.ConversationId is null || access.CanRead(actor, Read(db, r.ConversationId))))
            .OrderByDescending(r=>r.UpdatedAt).Take(100).Select(r=>{
            if(r.Automatic&&!r.Handoff)r.SendStatus=jobs.FirstOrDefault(j=>j.AiRunId==r.Id)?.State??"not-sent";return r;
        }).ToList();
    }

    public AiConfig SaveAiConfig(AiConfig input, string actor, WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        if (settings.AiSuspended && input.Enabled) throw new CrmException(409, AiSuspensionNotice);
        if (settings.Production && input.Mode != "observer")
            throw new CrmException(409, "Nesta instalação a Jade observa e aprende com a recepção. O atendimento permanece humano.");
        if (input.Provider is not ("ollama" or "openai") || input.Provider == "openai" && input.Model != "gpt-6-luna"
            || !Regex.IsMatch(input.Model ?? "", @"^[a-zA-Z0-9][a-zA-Z0-9_./:-]{0,99}$") || input.Model!.Contains("..")
            || input.Model.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase)
            || input.Instructions is null || input.Instructions.Trim().Length is < 5 or > 1500
            || !Settings.Queues.Contains(input.HumanQueue) || input.HandoffMessage is null || input.HandoffMessage.Trim().Length is < 10 or > 700
            || input.Mode is not ("observer" or "copilot" or "automatic") || input.MaxTurns is < 2 or > 30
            || input.Greeting is null || input.Greeting.Trim().Length is < 10 or > 500
            || input.HandoffTopics is null || input.HandoffTopics.Length > 20 || input.HandoffTopics.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 100))
            throw new CrmException(400, "Confira o provedor, o modelo (GPT-6 Luna na OpenAI), as orientações e a fila de atendimento humano.");
        return Write(db => {
            var old = AiConfiguration(db);
            if (old.Version != input.Version) throw new CrmException(409, "A configuração de IA mudou. Atualize antes de salvar.");
            if(input.Enabled && input.Mode=="automatic" && !AiReadiness(input).Ready)throw new CrmException(409,"Publique conhecimento e exemplos, execute os testes e aprove todos com o treinamento atual antes de ativar o atendimento automático.");
            input.Id = "main"; input.AssistantName = "Jade"; input.Version++; input.UpdatedAt = DateTimeOffset.UtcNow; input.Audit = old.Audit;
            input.Audit.Add(new(input.UpdatedAt, actor, input.Mode == "observer" ? "Jade em observação: respostas e publicação de conhecimento bloqueadas" : !input.Enabled ? "Pausou a IA" : input.Mode == "automatic" ? "Habilitou atendimento automático por IA" : "Habilitou sugestões de IA com revisão humana"));
            FlowPut(db, "ai-config", "main", input);
            if (!input.Enabled || input.Mode != "automatic") foreach (var c in All(db).Where(c => c.AttendanceMode == "ai" && !c.Closed)) {
                HandoffAi(db, c, "Atendimento automático pausado pela gestão", input.Mode != "observer"); Save(db, c);
            }
            return input;
        });
    }
    public AiKnowledge SaveKnowledge(AiKnowledge input, string actor, WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        ValidateKnowledge(input);
        return Write(db => SaveKnowledge(db, input, actor));
    }
    private static void ValidateKnowledge(AiKnowledge input) {
        if (string.IsNullOrWhiteSpace(input.Id)) input.Id = Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(input.Id, "N", out _) || input.Title is null || input.Title.Trim().Length is < 3 or > 120
            || input.Category is null || input.Category.Trim().Length is < 2 or > 60 || input.Question is null || input.Question.Trim().Length is < 5 or > 500
            || input.Answer is null || input.Answer.Trim().Length is < 10 or > 3000 || input.Status is not ("draft" or "published" or "archived")
            || input.SourceNote is null || input.SourceNote.Length > 600 || input.SourceUrl is null || input.SourceUrl.Length > 700
            || input.SourceUrl.Length > 0 && (!Uri.TryCreate(input.SourceUrl, UriKind.Absolute, out var sourceUri) || sourceUri.Scheme != "https" || sourceUri.UserInfo.Length > 0))
            throw new CrmException(400, "Preencha título, categoria, pergunta e orientação aprovada nos limites indicados.");
        if (input.Status == "published" && input.Answer.Contains("PENDENTE DE CONFIRMAÇÃO DA CLÍNICA.", StringComparison.OrdinalIgnoreCase))
            throw new CrmException(400, "Este conteúdo ainda é uma pendência. Substitua o marcador pela resposta confirmada da clínica antes de publicar.");
    }
    private static AiKnowledge SaveKnowledge(SqliteConnection db, AiKnowledge input, string actor) {
            if (input.Status == "published" && FlowRead<AiConfig>(db, "ai-config", "main")?.Mode == "observer")
                throw new CrmException(409, "Jade está em observação. Salve o aprendizado como rascunho para revisão futura.");
            var old = FlowRead<AiKnowledge>(db, "ai-knowledge", input.Id);
            if ((old?.Version ?? 0) != input.Version) throw new CrmException(409, "Este conteúdo mudou. Atualize antes de salvar.");
            input.Title = input.Title.Trim(); input.Question = input.Question.Trim(); input.Answer = input.Answer.Trim();
            input.Version++; input.UpdatedAt = DateTimeOffset.UtcNow; input.Audit = old?.Audit ?? [];
            input.Audit.Add(new(input.UpdatedAt, actor, input.Status == "published" ? "Aprovou e publicou conteúdo para a IA" : input.Status == "archived" ? "Arquivou conteúdo" : "Salvou rascunho; indisponível para a IA"));
            FlowPut(db, "ai-knowledge", input.Id, input); return input;
    }
    public AiRun SaveAiRun(AiRun run, AiConfig config, AiKnowledge[] sources, int? conversationVersion, bool inboxSimulation = false) => Write(db => {
        if (AiConfiguration(db).Version != config.Version) throw new CrmException(409, "As orientações mudaram durante a geração. Gere novamente.");
        foreach (var source in sources) {
            var latest = FlowRead<AiKnowledge>(db, "ai-knowledge", source.Id);
            if (latest?.Status != "published" || latest.Version != source.Version) throw new CrmException(409, "O conhecimento mudou durante a geração. Gere novamente.");
        }
        if (run.Fingerprint.Length > 0 && run.Fingerprint != AiFingerprint(db, config)) throw new CrmException(409, "O treinamento mudou durante a geração. Teste novamente.");
        if (run.ConversationId is {} id) {
            var c = Read(db, id); Check(c, conversationVersion!.Value);
            if (inboxSimulation) {
                RequireDemoInbox(c, run.ActorId);
                if (!config.Enabled || config.Mode != "copilot" || c.Closed || c.AgentId is not null || c.AttendanceMode is "human" or "waiting-human")
                    throw new CrmException(409, "O teste mudou ou passou para atendimento humano. Atualize a conversa.");
                var incoming = LatestPatient(c) ?? throw new CrmException(409, "Não há mensagem de paciente para responder.");
                if (c.Messages.Any(m => m.Direction == "out" && m.ReplyToId == incoming.Id && m.AgentId == "automation"))
                    throw new CrmException(409, "Esta mensagem fictícia já recebeu resposta.");
                c.Messages.Add(new() { Id = Guid.NewGuid().ToString(), Direction = "out", AgentId = "automation", Type = "TEXT", Text = run.Answer,
                    At = DateTimeOffset.UtcNow, Status = "simulated", ReplyToId = incoming.Id });
                c.AiSessionStartedAt ??= incoming.At;
                run.InboxSimulation = true; run.SendStatus = "simulated";
                if (run.Handoff) {
                    c.AttendanceMode = "waiting-human"; c.HandoffReason = run.Reason; c.HumanRequestedAt = DateTimeOffset.UtcNow;
                    AddAiHandoffContext(c, run.Reason);
                }
                c.Audit.Add(new(DateTimeOffset.UtcNow, run.ActorId, run.ModelCalled ? "Jade respondeu na simulação local; nenhuma mensagem enviada ao telefone" : "Resposta da base ou memória na simulação local; nenhuma chamada ao modelo nem envio ao telefone"));
            } else {
                Owner(c, run.ActorId);
                c.Audit.Add(new(DateTimeOffset.UtcNow, run.ActorId, "Gerou sugestão de IA para revisão; nenhuma mensagem enviada"));
            }
            if (!new AccessPolicy(new WorkspaceStore(settings), this).CanRead(run.ActorId, c)) throw new CrmException(403, "O acesso à fila mudou.");
            Save(db, c); run.ConversationVersion = c.Version;
        }
        run.Id = Guid.NewGuid().ToString("N"); run.Version = 1; run.UpdatedAt = DateTimeOffset.UtcNow;
        SaveSimulation(db, run);
        FlowPut(db, "ai-run", run.Id, run); return run;
    });
    public AiRun ReviewAiRun(string id, AiFeedback input, string actor, WorkspaceStore workspace) => Write(db => {
        var run = FlowRead<AiRun>(db, "ai-run", id) ?? throw new CrmException(404, "Teste não encontrado.");
        if (run.ConversationId is {} conversationId) {
            var c = Read(db, conversationId);
            if (!new AccessPolicy(workspace, this).CanRead(actor, c)) throw new CrmException(403, "Atendimento fora das suas filas.");
            if (run.ActorId != actor && !workspace.Manager(actor) && !run.Automatic) throw new CrmException(403, "Revise suas próprias sugestões.");
            if (!run.Automatic && !run.InboxSimulation && input.Feedback == "approved" && (c.Version != run.ConversationVersion || c.Closed || c.AgentId != actor || c.AttendanceMode == "waiting-human"))
                throw new CrmException(409, "O atendimento mudou. Gere uma nova sugestão antes de aprovar.");
        } else workspace.RequireManager(actor);
        if (run.Version != input.Version) throw new CrmException(409, "A avaliação mudou. Atualize.");
        if (input.Feedback is not ("approved" or "rejected") || input.Note is null || input.Note.Length > 1000)
            throw new CrmException(400, "Avaliação inválida.");
        run.Version++; run.Feedback = input.Feedback; run.FeedbackNote = input.Note.Trim();
        run.Audit.Add(new(DateTimeOffset.UtcNow, actor, input.Feedback == "approved" ? "Aprovou a sugestão; não envia mensagens" : "Reprovou a sugestão"));
        FlowPut(db, "ai-run", id, run); return run;
    });

    public static string NormalizeReceptionText(string text) => new string(text.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
    // This identifies explicit mentions for a fixed emergency contact message; it does not diagnose or triage.
    internal static bool MentionsEmergency(string text) => Regex.IsMatch(NormalizeReceptionText(text), @"\b(dor no peito|nao consigo respirar|dificuldade para respirar|estou com falta de ar|estou tendo uma emergencia)\b");
    public static bool RequestsHuman(string text)
    {
        var value = Regex.Replace(NormalizeReceptionText(text), @"[^a-z0-9 ]", " ");
        value = Regex.Replace(value, @"\s+", " ").Trim();
        if (Regex.IsMatch(value, @"\b(nao quero|nao preciso|dispenso)( falar| conversar| atendimento| ser atendido| ser atendida)?( com| por)?( um| uma| o| a)? (humano|humana|atendente|recepcionista|pessoa|recepcao)\b")) return false;
        if (Regex.IsMatch(value, @"\bnao quero (falar com |conversar com |ser atendido por |ser atendida por |um |uma |o |a )*(robo|bot|ia|inteligencia artificial)\b")) return true;
        return Regex.IsMatch(value, @"^(humano|atendente|recepcionista|falar com humano|falar com atendente|falar com a recepcao)$")
            || Regex.IsMatch(value, @"\b(quero|preciso|prefiro|gostaria|desejo) (de )?(um |uma |o |a |atendimento )?(humano|humana|atendente|recepcionista|pessoa)\b")
            || Regex.IsMatch(value, @"\b(falar|conversar|atendido|atendida|atendimento)\s+(com|por)\s+(um |uma |o |a )?(humano|humana|atendente|recepcionista|pessoa|recepcao)\b");
    }
    private bool ApplyHumanRequest(SqliteConnection db, Conversation c, Incoming input)
    {
        if (DateTimeOffset.UtcNow - input.At > TimeSpan.FromHours(24)) return false;
        var button = input.Text == "HUMAN:" + c.Id;
        var menuHuman = false;
        if (c.Menu is {} pending) {
            var job = FlowRead<ClinicFlowJob>(db, "flowjob", pending.JobId);
            var prefix = "MENU:" + pending.JobId + ":";
            var key = input.Text.StartsWith(prefix, StringComparison.Ordinal) ? input.Text[prefix.Length..] : input.Text.Trim();
            menuHuman = job?.State is "accepted" or "delivered" or "seen" or "simulated"
                && pending.Options.Any(o => o.Key == key && (o.Human || RequestsHuman(o.Label)));
        }
        if (!button && !menuHuman && !RequestsHuman(input.Text) && !MentionsEmergency(input.Text)) return false;
        if (c.HumanRequestedAt is not null && c.AttendanceMode is "waiting-human" or "human") { c.Menu = null; return true; }
        var config = AiConfiguration(db);
        c.HumanRequestedAt = DateTimeOffset.UtcNow;
        var wasAutomated = c.AttendanceMode == "ai" || c.Menu is not null;
        c.AttendanceMode = c.HumanTakenAt is null ? "waiting-human" : "human";
        if (c.AgentId is null) c.Queue = config.HumanQueue;
        if (wasAutomated) StartHumanWait(db,c,c.HumanRequestedAt.Value,true);
        c.Menu = null; c.HandoffReason = MentionsEmergency(input.Text) ? "Mensagem menciona possível emergência" : "Paciente solicitou atendimento humano"; if(c.AiSessionStartedAt is not null)c.AiHandoffAt=DateTimeOffset.UtcNow; CancelReceptionAutomation(db, c); CancelAi(db, c);
        RouteDefaultSector(db, c);
        AddAiHandoffContext(c, c.HandoffReason);
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Paciente", "Pediu atendimento humano; menu interrompido e respostas automáticas suspensas"));
        EnqueueHumanAcknowledgement(db, c, c.HandoffReason == "Mensagem menciona possível emergência" ? AutomaticHandoffMessage(c.HandoffReason) : config.HandoffMessage, c.HandoffReason != "Mensagem menciona possível emergência"); return true;
    }
    private static void CancelReceptionAutomation(SqliteConnection db, Conversation c)
    {
        foreach (var job in FlowJobs(db).Where(j => j.ConversationId == c.Id && j.State == "queued" && j.Kind is "menu" or "route" or "human-ack")) {
            job.State = "skipped"; job.Description = "Atendimento humano tem prioridade"; FlowPut(db, "flowjob", job.Id, job);
        }
    }
    private static void MarkHumanTaken(SqliteConnection db, Conversation c)
    {
        if (c.AttendanceMode == "ai" || c.Menu is not null) StartHumanWait(db,c,DateTimeOffset.UtcNow,true);
        if(c.AttendanceMode=="ai"){c.AiHandoffAt=DateTimeOffset.UtcNow;c.HandoffReason="Equipe assumiu o atendimento";AddAiHandoffContext(c,c.HandoffReason);}
        c.AttendanceMode = "human"; c.HumanTakenAt = DateTimeOffset.UtcNow; c.Menu = null; CancelReceptionAutomation(db, c); CancelAi(db, c);
    }
    public Conversation TakeHuman(string id, string actor, int version) => Write(db => {
        var c = Read(db, id); Check(c, version);
        if (!new AccessPolicy(new WorkspaceStore(settings), this).CanRead(actor, c)) throw new CrmException(403, "Atendimento fora das suas filas.");
        if (c.Closed || c.AgentId is not null && c.AgentId != actor) throw new CrmException(409, "Esta conversa já tem outro responsável ou está encerrada.");
        if (c.Messages.Any(m => m.Status == "sending")) throw new CrmException(409, "Aguarde o envio em andamento.");
        if (c.AgentId != actor) { RequireSectorTurn(db,c,actor); RequireCapacity(db,actor,c.Id); }
        c.AgentId = actor; MarkHumanTaken(db, c);
        c.Audit.Add(new(DateTimeOffset.UtcNow, actor, "Assumiu o controle humano; respostas automáticas suspensas")); Save(db, c); return c;
    });
}

// The model can read published knowledge; the CRM controls every submission.
public sealed partial class ReceptionAi(Store store, Settings settings, IConfiguration environment, IHttpClientFactory clients)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private Uri? Endpoint {
        get {
            var raw = environment["CRM_OLLAMA_URL"];
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
                throw new CrmException(503, "Configure um endereço válido para o servidor de IA.");
            return new Uri(uri.ToString().TrimEnd('/') + "/");
        }
    }
    public bool Configured => ConfiguredFor(store.AiConfiguration());
    public bool ConfiguredFor(AiConfig config) => !settings.AiSuspended && (config.Provider == "openai" ? !string.IsNullOrWhiteSpace(environment["OPENAI_API_KEY"]) : Endpoint is not null);
    private HttpClient Client() {
        var client = clients.CreateClient("ollama"); client.BaseAddress = Endpoint;
        if (environment["CRM_OLLAMA_KEY"] is { Length: > 0 } key) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }
    public async Task<object> Connection(CancellationToken ct) {
        if (settings.AiSuspended) return new { connected = false, message = Store.AiSuspensionNotice, models = Array.Empty<string>() };
        if (store.AiConfiguration().Provider == "openai") return await OpenAiConnection(ct);
        if (!Configured) return new { connected = false, message = settings.Demo ? "Demonstração local: simulador de conhecimento, sem modelo conectado." : "Servidor de IA ainda não configurado.", models = Array.Empty<string>() };
        try {
            using var client = Client(); using var response = await client.GetAsync("api/tags", ct); response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var models = body.RootElement.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToArray();
            return new { connected = true, message = "Servidor de IA conectado. Nenhuma mensagem enviada.", models };
        } catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) {
            return new { connected = false, message = "Servidor de IA indisponível. O atendimento humano continua disponível.", models = Array.Empty<string>() };
        }
    }
    public static AiKnowledge[] Retrieve(string question, IEnumerable<AiKnowledge> knowledge) {
        var stop = new HashSet<string>(["como", "para", "qual", "quais", "voce", "voces", "quero", "gostaria", "favor", "sobre", "clinica", "semdor", "tenho", "preciso", "posso", "uma", "por", "com", "que", "sao", "dos", "das", "consulta", "consultas", "paciente", "atendimento", "ola"]);
        var words = Regex.Matches(Store.NormalizeReceptionText(question), @"[a-z0-9]{3,}").Select(m => m.Value).Where(w => !stop.Contains(w)).Distinct().ToArray();
        return knowledge.Where(k => k.Status == "published").Select(k => new { Item = k,
            Score = words.Count(w => Regex.IsMatch(Store.NormalizeReceptionText(k.Title + " " + k.Question), @"\b" + Regex.Escape(w) + @"\b")) * 3
                + words.Count(w => Regex.IsMatch(Store.NormalizeReceptionText(k.Answer), @"\b" + Regex.Escape(w) + @"\b")) })
            .Where(k => k.Score > 0).OrderByDescending(k => k.Score).ThenBy(k => k.Item.Id).Take(4).Select(k => k.Item).ToArray();
    }
    public async Task<AiRun> Generate(string actor, string question, string? conversationId, int? version, CancellationToken ct, AiChat[]? history = null) {
        var config = store.AiConfiguration();
        AiMemoryItem[] memory = [];
        if (conversationId is {} id) {
            var c = new AccessPolicy(new WorkspaceStore(settings), store).Require(actor, id);
            if (c.Version != version || c.Closed || c.AgentId != actor || c.AttendanceMode == "waiting-human") throw new CrmException(409, "Atualize e assuma o controle humano antes de pedir uma sugestão.");
            if (!config.Enabled) throw new CrmException(409, "Sugestões de IA estão pausadas pela gestão.");
            history = AiContext(c);
            memory = ReceptionMemory.FromConversation(c, DateTimeOffset.UtcNow);
        } else new WorkspaceStore(settings).RequireManager(actor);
        var prepared = await Prepare(config, question, history ?? [], false, ct, memory);
        prepared.Run.ActorId = actor; prepared.Run.ConversationId = conversationId;
        if (conversationId is not null) prepared.Run.Question = "Sugestão no atendimento";
        return store.SaveAiRun(prepared.Run, config, prepared.Sources, version);
    }
}
