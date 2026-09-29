using Clinica.Crm.Contracts;

namespace Clinica.Crm;

public sealed record ContextPatient(int Id, string Name);
public sealed record ContextRecall(string Key, int PatientId, string Name, string Kind, string Modality,
    DateOnly Reference, int Days, string Status, string Reason, DateTimeOffset? LastContact, DateOnly? NextContact);
public sealed record ContextActivity(string Kind, string State, string Description, DateTimeOffset At, int? AppointmentId);
public sealed record ContextTask(string Id, string Title, string AgentId, DateTimeOffset DueAt);
public sealed record PatientContextView(string ConversationId, bool Configured, DateTimeOffset? AgendaSync,
    DateTimeOffset? RecallSync, bool AgendaStale, bool RecallStale, bool SharedPhone,
    bool RemindersEnabled, bool RecallEnabled, ContextPatient[] Patients, ClinicAppointment[] Appointments,
    ContextRecall[] Recalls, ContextActivity[] Activity, ContextTask[] Tasks);

// Phone association is displayed explicitly; it is not a verified patient identity.
public sealed class PatientContext(Store store, AccessPolicy access, IClinicConnector connector)
{
    public PatientContextView Get(string actor, string conversationId, DateTimeOffset now)
    {
        var conversation = access.Require(actor, conversationId);
        var agenda = store.ClinicData();
        var recall = store.RecallData();
        var appointments = (agenda?.Appointments ?? []).Where(a => a.Phone == conversation.Contact)
            .OrderBy(a => a.StartsAt).ToArray();
        var candidates = store.RecallForPhone(now, conversation.Contact);
        var patients = appointments.Select(a => new ContextPatient(a.PatientId, a.Name))
            .Concat(candidates.Select(r => new ContextPatient(r.Candidate.PatientId, r.Candidate.Name)))
            .DistinctBy(p => p.Id).OrderBy(p => p.Name).ToArray();
        var config = store.RecallConfig();
        var rows = candidates.Select(r => new ContextRecall(r.Candidate.Key, r.Candidate.PatientId,
            r.Candidate.Name, r.Candidate.Kind, r.Candidate.Modality, r.Candidate.Reference, r.Candidate.Days,
            r.Status == "eligible" && !config.Enabled ? "paused" : r.Status,
            r.Status == "eligible" && !config.Enabled ? "Rotina automática de recall pausada" : r.Reason,
            r.Candidate.LastContact, r.Candidate.NextContact)).ToArray();
        var activity = store.Jobs().Where(j => j.ConversationId == conversationId && j.Kind is
            "reminder" or "decision" or "notice" or "reschedule" or "recall" or "recall-notice")
            .Take(30).Select(j => new ContextActivity(j.Kind, j.State, j.Description, j.At, j.Appointment?.Id)).ToArray();
        var tasks = access.Tasks(actor).Where(t => t.ConversationId == conversationId && !t.Done)
            .OrderBy(t => t.DueAt).Select(t => new ContextTask(t.Id, t.Title, t.AgentId, t.DueAt)).ToArray();
        return new(conversationId, connector.Configured, agenda?.SyncedAt, recall?.SyncedAt,
            agenda is null || now - agenda.SyncedAt > TimeSpan.FromMinutes(5),
            recall is null || now - recall.SyncedAt > TimeSpan.FromMinutes(5), patients.Length > 1,
            store.FlowConfig().RemindersEnabled, config.Enabled, patients, appointments, rows, activity, tasks);
    }
}
