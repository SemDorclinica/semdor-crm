using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed record ReceptionDispatchOptions(int Concurrency = 4, int DeadlineSeconds = 20) {
    public static ReceptionDispatchOptions Read(IConfiguration config) {
        static int Value(IConfiguration config, string key, int fallback, int min, int max) {
            if (config[key] is not {Length: > 0} raw) return fallback;
            if (!int.TryParse(raw, out var n) || n < min || n > max) throw new InvalidOperationException(key + " fora do limite permitido.");
            return n;
        }
        return new(Value(config, "CRM_RECEPTION_CONCURRENCY", 4, 1, 16), Value(config, "CRM_RECEPTION_SEND_TIMEOUT_SECONDS", 20, 5, 30));
    }
}

// Dispatches distinct conversations independently; each conversation keeps one send at a time.
public sealed class ReceptionFlowWorker : BackgroundService {
    readonly Store store;
    readonly IMessageSender sender;
    readonly ILogger<ReceptionFlowWorker> logger;
    readonly ReceptionDispatchOptions options;
    readonly OperationPulse? pulse;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Dictionary<string, Task> inFlight = new();
    /// <summary>
    /// A volta é de 500 ms (envio rápido do menu), mas a REPETIÇÃO da distribuição por setor — o paciente que escolheu o setor
    /// quando ninguém dele estava conectado — não precisa disso: a escolha já distribui na hora, e a repetição só espera alguém
    /// entrar. Nov/2026, CPU em produção: verificar a cada 500 ms lia ~19 MB de conversas duas vezes por segundo.
    /// </summary>
    public static readonly TimeSpan IntervaloDaDistribuicaoPendente = TimeSpan.FromSeconds(15);
    long proximaDistribuicao; // Environment.TickCount64; 0 = a primeira volta já distribui
    public ReceptionFlowWorker(Store store, IMessageSender sender, ILogger<ReceptionFlowWorker> logger, ReceptionDispatchOptions? options = null, OperationPulse? pulse = null) {
        this.store = store; this.sender = sender; this.logger = logger; this.options = options ?? new(); this.pulse = pulse;
        if (this.options.Concurrency is < 1 or > 16 || this.options.DeadlineSeconds is < 1 or > 30) throw new ArgumentOutOfRangeException(nameof(options));
    }
    public static bool Handles(string kind) => kind is "menu" or "route" or "human-ack" or "ack" or "ai-reply";
    protected override async Task ExecuteAsync(CancellationToken ct) {
        try {
            while (!ct.IsCancellationRequested) {
                try { await (pulse is null ? Tick(ct, false) : pulse.Observe(WorkerRoutine.Reception, () => Tick(ct, false), ct)); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception) { logger.LogWarning("Processamento da recepção interrompido; dados de atendimento omitidos."); }
                // A completed send frees a slot immediately. New input is also checked every 500 ms.
                var tasks = await Flights();
                await Task.WhenAny(tasks.Append(Task.Delay(TimeSpan.FromMilliseconds(500), ct)));
            }
        } finally {
            pulse?.Stop(WorkerRoutine.Reception);
            // Each in-flight send has the shutdown token and a deadline; persist its uncertain outcome.
            await Task.WhenAll(await Flights());
        }
    }
    async Task<Task[]> Flights() {
        await gate.WaitAsync();
        try { return inFlight.Values.ToArray(); } finally { gate.Release(); }
    }
    public async Task Tick(CancellationToken ct, bool waitForCompletion = true) {
        if (!await gate.WaitAsync(0, ct)) return;
        Task[] waiting;
        try {
            if (Environment.TickCount64 >= proximaDistribuicao) {
                proximaDistribuicao = Environment.TickCount64 + (long)IntervaloDaDistribuicaoPendente.TotalMilliseconds;
                store.AssignPendingSpecialtyConversations();
            }
            try { store.EncerrarInativas(); }
            catch (Exception) { logger.LogWarning("Encerramento por inatividade interrompido; dados de atendimento omitidos."); }
            foreach (var pair in inFlight.Where(p => p.Value.IsCompleted).ToArray()) {
                try { await pair.Value; } catch { logger.LogWarning("Conclusão de envio da recepção requer conferência; dados omitidos."); }
                inFlight.Remove(pair.Key);
            }
            foreach (var pending in store.PendingReceptionJobs(inFlight.Keys.ToArray())) {
                ct.ThrowIfCancellationRequested();
                if (inFlight.Count >= options.Concurrency) break;
                var job = store.TakeFlowJob(pending.Id); if (job is null) continue;
                var task = SendJob(job, ct);
                if (task.IsCompleted) await task;
                else inFlight.Add(job.ConversationId, task);
            }
            waiting = inFlight.Values.ToArray();
        } finally { gate.Release(); }
        if (waitForCompletion) await Task.WhenAll(waiting);
    }
    async Task SendJob(ClinicFlowJob job, CancellationToken ct) {
        try {
            var message = new Message { Text = job.Text, Interactive = job.Interactive, Type = job.Interactive is null ? "TEXT" : "INTERACTIVE" };
            var reservation = store.ReserveFlowMessage(job, message);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(options.DeadlineSeconds));
            var result = await sender.Send(reservation.Conversation, reservation.Message, deadline.Token).WaitAsync(deadline.Token);
            store.Complete(job.ConversationId, job.MessageId, result);
            store.FinishJob(job.Id, result.Status, result.Error ?? "Mensagem " + result.Status);
            if (result.Status is "failed" or "uncertain") store.ReceptionDeliveryFailed(job);
        }
        catch (CrmException ex) {
            store.FinishJob(job.Id, "blocked", ex.Message); store.ReceptionDeliveryFailed(job);
        }
        catch (Exception) {
            // A provider may have received the message. Never repeat this submission automatically.
            store.MarkInterruptedReceptionSend(job);
            logger.LogWarning("Envio da recepção sem resposta do provedor dentro do prazo; dados omitidos.");
            store.FinishJob(job.Id, "uncertain", "Envio não confirmado a tempo. " + MetaCloudSender.SemConfirmacao);
            store.ReceptionDeliveryFailed(job);
        }
    }
}
public sealed partial class Store {
    public void MarkInterruptedReceptionSend(ClinicFlowJob job) {
        var c = Get(job.ConversationId);
        if (c.Messages.Any(m => m.Id == job.MessageId && m.Direction == "out" && m.Status == "sending"))
            Complete(job.ConversationId, job.MessageId, new("uncertain", "Envio não confirmado a tempo. " + MetaCloudSender.SemConfirmacao));
    }
    private bool FlowMessageInFlight(SqliteConnection db, string conversationId, string exceptId) {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM workspace WHERE kind='flowjob' AND id<>$id AND json_extract(data,'$.ConversationId')=$conversation AND json_extract(data,'$.State')='processing' AND json_extract(data,'$.Kind') IN ('menu','route','human-ack','ack','ai-reply','reminder','recall')";
        cmd.Parameters.AddWithValue("$id", exceptId); cmd.Parameters.AddWithValue("$conversation", conversationId);
        return (long)cmd.ExecuteScalar()! > 0;
    }
    public List<ClinicFlowJob> PendingReceptionJobs(string[]? excludedConversations = null) {
        using var db = Open(); using var cmd = db.CreateCommand();
        var excluded = excludedConversations ?? [];
        if (excluded.Length > 16) throw new ArgumentOutOfRangeException(nameof(excludedConversations));
        var parameters = excluded.Select((id, i) => { var key = "$excluded" + i; cmd.Parameters.AddWithValue(key, id); return key; }).ToArray();
        cmd.CommandText = """
            SELECT data FROM (
                SELECT data,ROW_NUMBER() OVER(PARTITION BY json_extract(data,'$.ConversationId') ORDER BY json_extract(data,'$.At'),id) AS position
                FROM workspace WHERE kind='flowjob' AND json_extract(data,'$.State')='queued'
                AND json_extract(data,'$.Kind') IN ('menu','route','human-ack','ack','ai-reply')
            """ + (parameters.Length > 0 ? " AND json_extract(data,'$.ConversationId') NOT IN (" + string.Join(',', parameters) + ")" : "") + "\n) WHERE position=1 ORDER BY json_extract(data,'$.At') LIMIT 25";
        using var reader = cmd.ExecuteReader(); var jobs = new List<ClinicFlowJob>();
        while (reader.Read()) jobs.Add(System.Text.Json.JsonSerializer.Deserialize<ClinicFlowJob>(reader.GetString(0))!);
        return jobs;
    }
    public void ReceptionDeliveryFailed(ClinicFlowJob job) {
        if (job.Kind == "ai-reply") { AiDeliveryFailed(job); return; }
        if (job.Kind != "menu") return;
        Write(db => {
            var c = Read(db, job.ConversationId);
            if (c.Menu?.JobId == job.Id && c.AgentId is null && !c.Closed) {
                HandoffAi(db, c, "Menu indisponível; recepção precisa continuar", false); Save(db, c);
            }
            return true;
        });
    }
}
