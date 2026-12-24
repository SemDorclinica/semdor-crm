using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed class AiJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ConversationId { get; set; } = "";
    public string IncomingId { get; set; } = "";
    public string State { get; set; } = "queued";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SessionStartedAt { get; set; }
}

public sealed partial class Store
{
    public static Message? LatestPatient(Conversation c) => c.Messages.Where(m => m.Direction == "in").OrderBy(m => m.At).LastOrDefault();
    public List<AiJob> AiJobs() { using var db = Open(); return AiItems<AiJob>(db, "ai-job"); }
    static void CancelAi(SqliteConnection db, Conversation c) => CancelAi(db, new HashSet<string> { c.Id });
    /// <summary>Cancela o que a IA tinha na fila destas conversas, lendo a fila UMA vez. Quem cancela em muitas conversas passa
    /// todas juntas: chamado uma por uma na partida, relia a fila inteira a cada conversa (198 s em 23/12/2026).</summary>
    static void CancelAi(SqliteConnection db, IReadOnlySet<string> conversas) {
        foreach (var job in AiItems<AiJob>(db, "ai-job").Where(j => conversas.Contains(j.ConversationId) && j.State is "queued" or "processing")) {
            job.State = "skipped"; FlowPut(db, "ai-job", job.Id, job);
        }
        foreach (var job in FlowJobs(db).Where(j => conversas.Contains(j.ConversationId) && j.Kind == "ai-reply" && j.State is "queued" or "processing")) {
            job.State = "skipped"; job.Description = "Nova mensagem ou controle humano invalidou a resposta"; FlowPut(db, "flowjob", job.Id, job);
        }
    }
    static void AddAiHandoffContext(Conversation c, string reason) {
        if (c.AiSessionStartedAt is not {} started) return;
        var questions = c.Messages.Where(m => m.Direction == "in" && m.At >= started && m.Type == "TEXT").OrderBy(m => m.At).TakeLast(3)
            .Select(m => m.Text.Length > 350 ? m.Text[..350] + "…" : m.Text);
        var memory = ReceptionMemory.FromConversation(c, DateTimeOffset.UtcNow);
        var context = memory.Length == 0 ? "" : "\nRelatos anteriores desta conversa (confirmar se ainda se aplicam):\n" + string.Join("\n", memory.Select(m => m.Topic + ": " + m.Statement));
        c.Notes.Add(new(Guid.NewGuid().ToString(), "Passagem da IA para a recepção\nMotivo: " + reason + "\nÚltimas mensagens do paciente:\n" + string.Join("\n", questions) + context, "automation", DateTimeOffset.UtcNow));
    }
    // A transfer initiated by the CRM must not claim that the patient asked for a person.
    internal static string AutomaticHandoffMessage(string reason) => reason switch {
        "Mensagem menciona possível emergência" => "Se você está com uma possível emergência, procure atendimento de urgência ou ligue para o SAMU 192. Não aguarde uma resposta da clínica para buscar ajuda. Vou também encaminhar a conversa à recepção.",
        "Resposta automática repetiria a orientação anterior" => "Já passei essa orientação. Para avançarmos na sua dúvida, vou encaminhar à recepção.",
        "Sem informação administrativa suficiente" => "Ainda não tenho essa informação confirmada na base da clínica. Vou encaminhar sua dúvida à recepção para que a equipe confirme por aqui.",
        "Pergunta clínica requer atendimento humano" => "Essa dúvida precisa ser avaliada pela equipe. Vou encaminhar seu atendimento à recepção para dar continuidade por aqui.",
        "Servidor de IA indisponível ou resposta não validada" => "Não consegui preparar uma resposta agora. Vou encaminhar seu atendimento à recepção para que a equipe continue por aqui.",
        _ => "Vou encaminhar seu atendimento à recepção para que a equipe dê continuidade por aqui."
    };
    void HandoffAi(SqliteConnection db, Conversation c, string reason, bool notify = true) {
        if (c.Closed || c.AttendanceMode is "human" or "waiting-human") return;
        c.AttendanceMode = "waiting-human"; c.HandoffReason = reason; c.HumanRequestedAt ??= DateTimeOffset.UtcNow;
        c.AiHandoffAt = DateTimeOffset.UtcNow;
        if (c.AgentId is null) c.Queue = AiConfiguration(db).HumanQueue;
        StartHumanWait(db,c,c.AiHandoffAt.Value,true);
        c.Menu = null; CancelReceptionAutomation(db, c); CancelAi(db, c); AddAiHandoffContext(c, reason);
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Assistente virtual", "Encaminhou para atendimento humano: " + reason));
        // Com a IA suspensa (CRM_AI_SUSPENDED), a IA não fala com o paciente — nem para dizer que passou adiante (nov/2026).
        if (notify && !settings.AiSuspended) EnqueueHumanAcknowledgement(db, c, AutomaticHandoffMessage(reason), reason != "Mensagem menciona possível emergência");
    }
    internal static string ReceptionAnswerKey(string answer) => Regex.Replace(NormalizeReceptionText(answer), @"[^a-z0-9]+", " ").Trim();
    internal static bool RepeatsReceptionAnswer(string answer, string previous) {
        var key = ReceptionAnswerKey(answer); var old = ReceptionAnswerKey(previous);
        return key.Length >= 20 && (key == old || (" " + old + " ").Contains(" " + key + " ", StringComparison.Ordinal));
    }
    void EnqueueHumanAcknowledgement(SqliteConnection db, Conversation c, string text, bool useHours = true) {
        var job = new ClinicFlowJob { ConversationId = c.Id, Kind = "human-ack" };
        var boundary = ServiceMetrics.LastClosure(c);
        var lastHuman = c.Messages.Where(ServiceMetrics.HumanSent).Select(m => (DateTimeOffset?)m.At).Order().LastOrDefault();
        if (lastHuman is not null && (boundary is null || lastHuman > boundary)) boundary = lastHuman;
        if (c.Messages.Any(previous => previous.Direction == "out" && previous.AgentId == "automation"
            && previous.Status is "accepted" or "delivered" or "seen" or "simulated" or "sending" or "uncertain"
            && (boundary is null || previous.At > boundary) && DateTimeOffset.UtcNow - previous.At < TimeSpan.FromHours(24)
            && RepeatsReceptionAnswer(text,previous.Text))) {
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Aviso de encaminhamento já enviado; repetição suprimida")); return;
        }
        job.Text = text; FlowPut(db,"flowjob",job.Id,job);
    }
    bool ApplyAutomaticIncoming(SqliteConnection db, Conversation c, Incoming input) {
        var config = AiConfiguration(db);
        if (!config.Enabled || config.Mode != "automatic" || c.AgentId is not null || c.AttendanceMode is "human" or "waiting-human") return false;
        if (input.At < c.LastIncoming || DateTimeOffset.UtcNow - input.At >= TimeSpan.FromHours(24)) return true;
        if (c.AttendanceMode != "ai") {
            c.AttendanceMode = "ai"; c.AiSessionStartedAt = input.At; c.AiTurnCount = 0; c.Queue = config.HumanQueue;
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Assistente virtual iniciou o atendimento administrativo"));
        }
        c.Menu = null; CancelReceptionAutomation(db, c); CancelAi(db, c);
        if (!AiReadiness(config).Ready) { HandoffAi(db, c, "Treinamento atualizado precisa de novos testes e revisão"); return true; }
        if (input.Type != "TEXT" || input.Text.Trim().Length is < 2 or > 2000) { HandoffAi(db, c, "Mensagem requer leitura ou escuta pela recepção"); return true; }
        if (c.AiTurnCount >= config.MaxTurns) { HandoffAi(db, c, "Limite de respostas automáticas atingido"); return true; }
        var job = new AiJob { ConversationId = c.Id, IncomingId = input.Id, SessionStartedAt = c.AiSessionStartedAt };
        FlowPut(db, "ai-job", job.Id, job); return true;
    }
    static bool CurrentAiInput(Conversation c, AiJob job, AiConfig config) => !c.Closed && c.AgentId is null && c.AttendanceMode == "ai"
        && config.Enabled && config.Mode == "automatic" && c.AiSessionStartedAt == job.SessionStartedAt && LatestPatient(c)?.Id == job.IncomingId;
    public AiJob? TakeAiJob(string id) => Write(db => {
        var job = FlowRead<AiJob>(db, "ai-job", id); if (job?.State != "queued") return null;
        var c = Read(db, job.ConversationId); var config = AiConfiguration(db);
        if (!CurrentAiInput(c, job, config)) { job.State = "skipped"; FlowPut(db, "ai-job", id, job); return null; }
        if (DateTimeOffset.UtcNow - job.At > TimeSpan.FromMinutes(2) || DateTimeOffset.UtcNow - c.LastIncoming >= TimeSpan.FromHours(24)) {
            HandoffAi(db, c, "A IA não respondeu dentro do prazo"); Save(db, c); return null;
        }
        job.State = "processing"; FlowPut(db, "ai-job", id, job); return job;
    });
    public void RequeueAi(AiJob job) => Write(db => {
        var latest = FlowRead<AiJob>(db, "ai-job", job.Id)!; var c = Read(db, job.ConversationId);
        if (latest.State == "processing" && CurrentAiInput(c, job, AiConfiguration(db))) { latest.State = "queued"; FlowPut(db, "ai-job", job.Id, latest); } return true;
    });
    public void FailAi(AiJob job, string reason) => Write(db => {
        var latest = FlowRead<AiJob>(db, "ai-job", job.Id)!; var c = Read(db, job.ConversationId);
        if (latest.State == "processing" && CurrentAiInput(c, job, AiConfiguration(db))) { HandoffAi(db, c, reason); Save(db, c); } return true;
    });
    public AiRun? PlanAiReply(AiJob job, AiConfig config, AiRun run) => Write(db => {
        var latest = FlowRead<AiJob>(db, "ai-job", job.Id)!; var c = Read(db, job.ConversationId); var currentConfig = AiConfiguration(db);
        if (latest.State != "processing" || !CurrentAiInput(c, job, currentConfig)) return null;
        if (config.Version != currentConfig.Version || run.Fingerprint != AiFingerprint(db, config) || !AiReadiness(config).Ready) {
            HandoffAi(db, c, "O treinamento mudou durante o atendimento"); Save(db, c); return null;
        }
        // Compare with the last submitted reply even after a human-to-AI return resets model context.
        var previous = c.Messages.Where(m => m.Direction == "out").OrderBy(m => m.At).LastOrDefault();
        var previousJob = previous is null ? null : FlowJobs(db).FirstOrDefault(j => j.Kind == "ai-reply" && j.MessageId == previous.Id);
        var previousRun = previousJob?.AiRunId is {} runId ? FlowRead<AiRun>(db, "ai-run", runId) : null;
        if (!run.Handoff && previous is { AgentId: "automation", Status: "accepted" or "delivered" or "seen" or "simulated" }
            && DateTimeOffset.UtcNow - previous.At < TimeSpan.FromHours(24) && previousRun is not null && RepeatsReceptionAnswer(run.Answer, previousRun.Answer)) {
            run.Handoff = true; run.Reason = "Resposta automática repetiria a orientação anterior"; run.Answer = AutomaticHandoffMessage(run.Reason);
        }
        run.Id = Guid.NewGuid().ToString("N"); run.Version = 1; run.UpdatedAt = DateTimeOffset.UtcNow; run.ActorId = "automation";
        run.ConversationId = c.Id; run.Question = "Resposta automática no atendimento"; run.Automatic = true;
        FlowPut(db, "ai-run", run.Id, run); latest.State = "done"; FlowPut(db, "ai-job", latest.Id, latest);
        if (run.Handoff) HandoffAi(db, c, run.Reason);
        else {
            run.SendStatus="queued";FlowPut(db,"ai-run",run.Id,run);
            var text = (c.AiTurnCount == 0 ? config.Greeting.Trim() + "\n\n" : "") + run.Answer + "\n\nPara atendimento humano, escreva HUMANO.";
            var reply = EnqueueText(db, c, "ai-reply", text); reply.ConfigVersion = config.Version;
            reply.AiFingerprint = run.Fingerprint; reply.AiIncomingId = job.IncomingId; reply.AiSessionStartedAt = job.SessionStartedAt; reply.AiRunId = run.Id;
            if (text.Length <= 1024) reply.Interactive = new(text, [new("HUMAN:" + c.Id, "Falar com atendente")]);
            FlowPut(db, "flowjob", reply.Id, reply); c.Audit.Add(new(DateTimeOffset.UtcNow, "Assistente virtual", "Preparou resposta administrativa; envio aguardando verificação"));
        }
        Save(db, c); return run;
    });
    void ValidateAiSend(SqliteConnection db, ClinicFlowJob job, Conversation c, bool reserving = true) {
        var config = AiConfiguration(db); var latest = FlowRead<ClinicFlowJob>(db, "flowjob", job.Id);
        if (latest?.State != (reserving ? "processing" : "queued") || c.Closed || c.AgentId is not null || c.AttendanceMode != "ai"
            || !config.Enabled || config.Mode != "automatic" || config.Version != job.ConfigVersion || job.AiFingerprint != AiFingerprint(db, config)
            || LatestPatient(c)?.Id != job.AiIncomingId || c.AiSessionStartedAt != job.AiSessionStartedAt || c.AiTurnCount >= config.MaxTurns)
            throw new CrmException(409, "Resposta automática invalidada antes do envio.");
        if (c.Messages.Any(m => m.Status is "sending" or "uncertain" && m.Direction == "out")) throw new CrmException(409, "Envio anterior exige conferência humana.");
    }
    public void AiDeliveryFailed(ClinicFlowJob job) => Write(db => {
        var c = Read(db, job.ConversationId);
        if (c.AttendanceMode == "ai" && c.AiSessionStartedAt == job.AiSessionStartedAt) { HandoffAi(db, c, "Entrega da resposta automática requer conferência", false); Save(db, c); }
        return true;
    });
    public void RecoverAiJobs() => Write(db => {
        foreach (var job in AiItems<AiJob>(db, "ai-job").Where(j => j.State == "processing")) { job.State = "queued"; FlowPut(db, "ai-job", job.Id, job); }
        foreach (var c in All(db).Where(c => c.AttendanceMode == "ai" && c.Messages.Any(m => m.AgentId == "automation" && m.Status == "uncertain"))) {
            HandoffAi(db, c, "Envio interrompido; confira a entrega antes de continuar", false); Save(db, c);
        } return true;
    });
    public Conversation ReturnToAi(string id, string actor, int version, WorkspaceStore workspace) => Write(db => {
        var c = Read(db, id); Check(c, version);
        if (!new AccessPolicy(workspace, this).CanRead(actor, c)) throw new CrmException(403, "Atendimento fora das suas filas.");
        if (c.Closed || c.AgentId is not null && c.AgentId != actor || c.AgentId is null && !workspace.Manager(actor)) throw new CrmException(409, "Somente o responsável pode devolver um atendimento aberto à IA.");
        if (c.Messages.Any(m => m.Status is "sending" or "uncertain" && m.Direction == "out")) throw new CrmException(409, "Confira o envio em andamento antes de devolver à IA.");
        var config = AiConfiguration(db); if (!config.Enabled || config.Mode != "automatic") throw new CrmException(409, "O atendimento automático está pausado.");
        if(!AiReadiness(config).Ready)throw new CrmException(409,"Execute e revise os testes do treinamento atual antes de devolver à IA.");
        CancelAi(db, c); CancelReceptionAutomation(db, c); c.Menu = null; c.AgentId = null; c.AttendanceMode = "ai";
        c.HumanTakenAt = null; c.HumanRequestedAt = null; c.HandoffReason = ""; c.AiTurnCount = 0; c.AiSessionStartedAt = DateTimeOffset.UtcNow;
        c.AiHandoffAt=null;
        c.Audit.Add(new(DateTimeOffset.UtcNow, actor, "Devolveu à assistente virtual; aguardando nova mensagem do paciente")); Save(db, c); return c;
    });
}

public sealed partial class ReceptionAi
{
    internal static AiChat[] AiContext(Conversation c) => c.Messages.OrderBy(m => m.At)
        .SkipWhile(m => m.At < (c.Messages.Where(x => x.Direction == "in" && ReceptionMemory.RequestsForget(x.Text)).Select(x => (DateTimeOffset?)x.At).Max() ?? DateTimeOffset.MinValue))
        .Where(m => (c.AiSessionStartedAt is null || m.At >= c.AiSessionStartedAt)
        && m.Type is "TEXT" or "INTERACTIVE" && (m.Direction == "in" || m.Direction == "out" && m.AgentId == "automation" && m.Status is "accepted" or "delivered" or "seen" or "simulated"))
        .OrderBy(m => m.At).Where(m => m.Id != Store.LatestPatient(c)?.Id).TakeLast(8)
        .Select(m => new AiChat(m.Direction == "in" ? "user" : "assistant", m.Text.Length > 1500 ? m.Text[..1500] : m.Text)).ToArray();
    public async Task ProcessAutomatic(AiJob job, CancellationToken ct) {
        var c = store.Get(job.ConversationId); var config = store.AiConfiguration(); var question = Store.LatestPatient(c);
        if (question?.Id != job.IncomingId) return;
        var prepared = await Prepare(config, question.Text, AiContext(c), true, ct, ReceptionMemory.FromConversation(c, DateTimeOffset.UtcNow));
        store.PlanAiReply(job, config, prepared.Run);
    }
}

public sealed class AiReceptionWorker(Store store, ReceptionAi ai, ILogger<AiReceptionWorker> logger) : BackgroundService
{
    readonly SemaphoreSlim tickGate = new(1, 1);
    protected override async Task ExecuteAsync(CancellationToken ct) {
        store.RecoverAiJobs();
        while (!ct.IsCancellationRequested) {
            try { await Tick(ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Rotina da IA interrompida; dados do paciente e credenciais omitidos."); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch (OperationCanceledException) { break; }
        }
    }
    public async Task Tick(CancellationToken ct) {
        if (!await tickGate.WaitAsync(0, ct)) return;
        try {
            foreach (var pending in store.AiJobs().Where(j => j.State == "queued" && DateTimeOffset.UtcNow - j.At >= TimeSpan.FromSeconds(2)).OrderBy(j => j.At).Take(10)) {
                var job = store.TakeAiJob(pending.Id); if (job is null) continue;
                try { await ai.ProcessAutomatic(job, ct); }
                catch (CrmException e) when (e.Status == 429) { store.RequeueAi(job); break; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { store.FailAi(job, "Servidor de IA indisponível ou resposta não validada"); }
            }
        } finally { tickGate.Release(); }
    }
}
