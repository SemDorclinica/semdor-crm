using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// Reception messages do not wait for clinic/recall synchronization or an Ollama inference.
public sealed class ReceptionFlowWorker(Store store, IMessageSender sender, ILogger<ReceptionFlowWorker> logger) : BackgroundService {
    readonly SemaphoreSlim gate = new(1, 1);
    public static bool Handles(string kind) => kind is "menu" or "route" or "human-ack" or "ack" or "ai-reply";
    protected override async Task ExecuteAsync(CancellationToken ct) {
        while (!ct.IsCancellationRequested) {
            try { await Tick(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Processamento da recepção interrompido; dados de atendimento omitidos."); }
            try { await Task.Delay(TimeSpan.FromMilliseconds(500), ct); } catch (OperationCanceledException) { break; }
        }
    }
    public async Task Tick(CancellationToken ct) {
        if (!await gate.WaitAsync(0, ct)) return;
        try {
            foreach (var pending in store.PendingReceptionJobs()) {
                ct.ThrowIfCancellationRequested();
                var job = store.TakeFlowJob(pending.Id); if (job is null) continue;
                try {
                    var message = new Message { Text = job.Text, Interactive = job.Interactive, Type = job.Interactive is null ? "TEXT" : "INTERACTIVE" };
                    var reservation = store.ReserveFlowMessage(job, message);
                    var result = await sender.Send(reservation.Conversation, reservation.Message);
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
                    store.FinishJob(job.Id, "uncertain", "Resultado não confirmado. Confira a Infobip antes de reenviar.");
                    store.ReceptionDeliveryFailed(job);
                }
            }
        } finally { gate.Release(); }
    }
}
public sealed partial class Store {
    public void MarkInterruptedReceptionSend(ClinicFlowJob job) {
        var c = Get(job.ConversationId);
        if (c.Messages.Any(m => m.Id == job.MessageId && m.Direction == "out" && m.Status == "sending"))
            Complete(job.ConversationId, job.MessageId, new("uncertain", "Envio interrompido; confira a Infobip antes de reenviar."));
    }
    public List<ClinicFlowJob> PendingReceptionJobs() {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT data FROM workspace WHERE kind='flowjob' AND json_extract(data,'$.State')='queued'
            AND json_extract(data,'$.Kind') IN ('menu','route','human-ack','ack','ai-reply')
            ORDER BY json_extract(data,'$.At') LIMIT 25
            """;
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
