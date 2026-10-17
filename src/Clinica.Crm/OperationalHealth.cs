using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Clinica.Crm;

public sealed record HealthCheck(string Code, string Label, string State, string Detail);
public sealed record OperationalAlert(string Code, string Level, string Title, string Detail, long Count);
public sealed record OperationalFacts(long FailedOpen, long UncertainMessages, long StalledSending, long QueuedReception,
    long OldQueuedReception, long DelayedClinic, long UncertainJobs, long LearningPending, long LearningQueued, DateTimeOffset? ClinicSyncedAt,
    string JadeMode, bool LearningEnabled);
public sealed record OperationalReport(DateTimeOffset CheckedAt, string Profile, bool Ready, string State,
    HealthCheck[] Checks, OperationalAlert[] Alerts, RequestIncident[] Incidents);

public sealed class OperationalHealth(Settings settings, OperationPulse pulse, TimeProvider clock, IConfiguration config) {
    static bool Fresh(RoutineHealth routine) => routine.State is "ok" or "working";
    public bool Ready() => Storage(out _) && Fresh(pulse.Read(WorkerRoutine.Reception));
    bool Storage(out OperationalFacts? facts, bool detailed = false) {
        facts = null;
        try {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
                DataSource = settings.Database, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 1, Pooling = false
            }.ToString());
            db.Open(); using var tx = db.BeginTransaction(deferred: true); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('conversations','incoming','outgoing','workspace','read_markers')";
            if ((long)cmd.ExecuteScalar()! != 5) return false;
            // Read actual tables without creating a replacement database or probing external services.
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM incoming LIMIT 1)+EXISTS(SELECT 1 FROM outgoing LIMIT 1)"; _ = cmd.ExecuteScalar();
            if (!detailed) return true;
            cmd.Parameters.AddWithValue("$old", clock.GetUtcNow().AddMinutes(-2).ToString("O"));
            cmd.Parameters.AddWithValue("$sending", clock.GetUtcNow().AddSeconds(-45).ToString("O"));
            long Count(string sql) { cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture); }
            const string messages = " FROM conversations c,json_each(c.data,'$.Messages') m WHERE json_extract(m.value,'$.Direction')='out'";
            var failed = Count("SELECT COUNT(*)" + messages + " AND json_extract(c.data,'$.Closed')=0 AND json_extract(m.value,'$.Status')='failed'");
            var uncertain = Count("SELECT COUNT(*)" + messages + " AND json_extract(m.value,'$.Status')='uncertain'");
            var sending = Count("SELECT COUNT(*)" + messages + " AND json_extract(m.value,'$.Status')='sending' AND julianday(json_extract(m.value,'$.At'))<julianday($sending)");
            const string jobs = " FROM workspace WHERE kind='flowjob'";
            const string reception = " AND json_extract(data,'$.Kind') IN ('menu','route','human-ack','ack','ai-reply') AND json_extract(data,'$.State')='queued'";
            var queued = Count("SELECT COUNT(*)" + jobs + reception);
            var oldQueued = Count("SELECT COUNT(*)" + jobs + reception + " AND julianday(json_extract(data,'$.At'))<julianday($old)");
            var delayedClinic = Count("SELECT COUNT(*)" + jobs + " AND json_extract(data,'$.Kind') IN ('decision','notice','recall-notice') AND json_extract(data,'$.State') IN ('blocked','uncertain')");
            var uncertainJobs = Count("SELECT COUNT(*) FROM workspace j WHERE kind='flowjob' AND json_extract(j.data,'$.State')='uncertain'"
                + " AND json_extract(j.data,'$.Kind') NOT IN ('decision','notice','recall-notice')"
                + " AND NOT EXISTS(SELECT 1 FROM conversations c,json_each(c.data,'$.Messages') m WHERE c.id=json_extract(j.data,'$.ConversationId')"
                + " AND json_extract(m.value,'$.Id')=json_extract(j.data,'$.MessageId') AND json_extract(m.value,'$.Direction')='out'"
                + " AND (json_extract(m.value,'$.Status')='uncertain' OR json_extract(m.value,'$.Status')='sending' AND julianday(json_extract(m.value,'$.At'))<julianday($sending)))");
            var pending = Count("SELECT COUNT(*) FROM workspace WHERE kind='ai-learning' AND json_extract(data,'$.Status')='pending'");
            var learningQueued = Count("SELECT COUNT(*) FROM workspace WHERE kind='ai-learning' AND json_extract(data,'$.Status')='queued'");
            cmd.CommandText = "SELECT json_extract(data,'$.SyncedAt') FROM workspace WHERE kind='clinic' AND id='snapshot'";
            var at = cmd.ExecuteScalar() as string;
            cmd.CommandText = "SELECT json_extract(data,'$.Mode') FROM workspace WHERE kind='ai-config' AND id='main'";
            var mode = cmd.ExecuteScalar() as string;
            cmd.CommandText = "SELECT json_extract(data,'$.Enabled') FROM workspace WHERE kind='ai-learning-config' AND id='main'";
            var learning = cmd.ExecuteScalar();
            facts = new(failed, uncertain, sending, queued, oldQueued, delayedClinic, uncertainJobs, pending, learningQueued,
                DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null,
                mode is "observer" or "copilot" or "automatic" ? mode : "unknown", learning is long enabled && enabled == 1);
            return true;
        } catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }
    public OperationalReport Inspect() {
        var now = clock.GetUtcNow(); var storage = Storage(out var facts, true); var reception = pulse.Read(WorkerRoutine.Reception); var clinic = pulse.Read(WorkerRoutine.Clinic);
        var checks = new List<HealthCheck>(); var alerts = new List<OperationalAlert>(); var incidents = pulse.RecentFailures();
        checks.Add(new("storage", "Banco do CRM", storage ? "ok" : "error", storage ? "Conexão e tabelas disponíveis. Verificação completa de integridade é feita pelo procedimento de backup." : "Não foi possível ler o banco. Confira o serviço e o armazenamento privado."));
        checks.Add(new("reception", "Rotina da recepção", Fresh(reception) ? "ok" : "error", Fresh(reception) ? "A rotina está em execução." : "A rotina não confirmou atividade recente. Confira o processo antes de reiniciá-lo."));
        checks.Add(!settings.Demo && !settings.WhatsAppEnabled ? new("sending", "WhatsApp", settings.SendEnabled ? "info" : "warning", settings.SendEnabled ? "WhatsApp desligado nesta instalação: a central atende por SMS e telefone." : "WhatsApp desligado e envios reais pausados na instalação: nenhum SMS sai até CRM_SEND_ENABLED=true.") : new("sending", "WhatsApp", settings.Demo ? "info" : settings.SendEnabled ? "info" : "warning", settings.Demo ? "Envios simulados, sem entrega ao telefone." : !settings.SendEnabled ? "Envios reais pausados na instalação." : settings.Production ? "Envio habilitado para o número configurado. Esta checagem não consulta a Infobip." : "Piloto limitado ao destinatário de teste. Esta checagem não consulta a Infobip."));
        var clinicConfigured = ClinicConnector.HasConfiguration(config);
        var recentClinic = facts?.ClinicSyncedAt is {} at && at <= now.AddMinutes(1) && now - at <= TimeSpan.FromMinutes(5);
        checks.Add(new("clinic", "Agenda da clínica", clinicConfigured && recentClinic && Fresh(clinic) ? "ok" : "warning", !clinicConfigured ? "Integração ainda não configurada." : recentClinic && Fresh(clinic) ? "Snapshot recente recebido da integração." : "Snapshot recente indisponível; confira a agenda antes de agir."));
        checks.Add(new("jade", "Jade", "info", facts?.JadeMode == "observer"
            ? "Somente observação. " + (facts.LearningEnabled ? "Coleta de respostas humanas ativa; " + facts.LearningPending + " sugestões para revisar." : "Coleta de aprendizado pausada.")
            : "Confira o modo da Jade na seção IA e treinamento. O Ollama não é consultado nesta checagem."));
        if (!storage) alerts.Add(new("STORAGE_UNAVAILABLE", "error", "Armazenamento indisponível", "Confira o processo e os dados persistentes. Não crie um banco vazio para substituir o atual.", 1));
        if (!Fresh(reception)) alerts.Add(new("RECEPTION_INACTIVE", "error", "Rotina da recepção precisa de conferência", "A fila pode estar parada. Confira logs e envios em andamento antes de reiniciar.", 1));
        if (facts is {}) {
            if (facts.UncertainMessages + facts.UncertainJobs + facts.StalledSending > 0) alerts.Add(new("DELIVERY_UNCERTAIN", "warning", "Envios com resultado a conferir", "Consulte os identificadores no atendimento e na Infobip antes de reenviar.", facts.UncertainMessages + facts.UncertainJobs + facts.StalledSending));
            if (facts.FailedOpen > 0) alerts.Add(new("DELIVERY_FAILED", "warning", "Falhas em atendimentos abertos", "Confira a conversa e a recusa do provedor. Este aviso não executa nova tentativa.", facts.FailedOpen));
            if (facts.OldQueuedReception > 0) alerts.Add(new("RECEPTION_QUEUE_DELAYED", "warning", "Mensagens da recepção aguardam processamento", "Há trabalhos na fila há mais de dois minutos. Confira a rotina e a política de envio.", facts.OldQueuedReception));
            if (facts.DelayedClinic > 0) alerts.Add(new("CLINIC_RECONCILIATION", "warning", "Atualizações da agenda aguardam conferência", "Confira a agenda da clínica e o registro antes de repetir a sincronização.", facts.DelayedClinic));
            if (facts.LearningQueued > 0) alerts.Add(new("LEARNING_QUEUE", "info", "Aprendizados aguardam espaço para revisão", "As referências permanecem guardadas. Revise as sugestões pendentes para liberar a fila.", facts.LearningQueued));
        }
        if (incidents.Length > 0) alerts.Add(new("REQUEST_FAILURES", "warning", "Falhas recentes na central", "Use o código mostrado no erro para localizar o registro. Histórico local dos últimos 30 minutos, limitado a 50 ocorrências.", incidents.Length));
        var ready = storage && Fresh(reception);
        return new(now, settings.Profile, ready, !ready ? "unavailable" : alerts.Count > 0 ? "attention" : "ok", checks.ToArray(), alerts.ToArray(), incidents);
    }
}
