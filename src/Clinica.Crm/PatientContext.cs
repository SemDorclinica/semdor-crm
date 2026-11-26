using Clinica.Crm.Contracts;

namespace Clinica.Crm;

public sealed record ContextPatient(int Id, string Name);
public sealed record ContextAppointment(int Id, int PatientId, string Name, DateTimeOffset StartsAt,
    string SpecialtyName, string Professional, string Status, string Confirmation, string Answer = "")
{
    // A resposta ao lembrete (confirmou / não vem) vai junto: a aba Agenda da conversa a mostra no horário (26/11/2026).
    public static ContextAppointment From(ClinicAppointment a) => new(a.Id, a.PatientId, a.Name,
        a.StartsAt, a.SpecialtyName, a.Professional, a.Status, a.Confirmation, a.Answer);
}
// The agenda needs the phone to open a conversation, but not a bridge revision or patient identifier.
public sealed record ReceptionAppointment(int Id, string Name, string Phone, DateTimeOffset StartsAt,
    string SpecialtyCode, string SpecialtyName, string Professional, string Status, string Confirmation,
    string Answer = "", DateTimeOffset? AnsweredAt = null, DateTimeOffset? NotifiedAt = null)
{
    // A resposta ao lembrete vai junto: é ela que a agenda do dia mostra na linha (confirmou,
    // não vem, sem resposta), para a recepção correr atrás assim que abre o dia.
    public static ReceptionAppointment From(ClinicAppointment a) => new(a.Id, a.Name, a.Phone,
        a.StartsAt, a.SpecialtyCode, a.SpecialtyName, a.Professional, a.Status, a.Confirmation,
        a.Answer, a.AnsweredAt, a.NotifiedAt);
}
public sealed record ContextRecall(int PatientId, string Name, string Kind, string Modality,
    DateOnly Reference, int Days, string Status, string Reason, DateTimeOffset? LastContact, DateOnly? NextContact);
public sealed record ContextActivity(string Kind, string State, string Description, DateTimeOffset At, int? AppointmentId);
public sealed record ContextTask(string Id, string Title, string AgentId, DateTimeOffset DueAt);
public sealed record PatientContextView(string ConversationId, bool Configured, DateTimeOffset? AgendaSync,
    DateTimeOffset? RecallSync, bool AgendaStale, bool RecallStale, bool SharedPhone,
    bool RemindersEnabled, bool RecallEnabled, ContextPatient[] Patients, ContextAppointment[] Appointments,
    ContextRecall[] Recalls, ContextActivity[] Activity, ContextTask[] Tasks,
    int? SelectedPatientId, bool SelectionRequired);

internal sealed record ClinicContextSnapshot(Conversation Conversation, ClinicSnapshot? Agenda,
    RecallSnapshot? Recall, RecallConfig RecallConfig, bool RemindersEnabled,
    RecallPreview[] Candidates, ClinicFlowJob[] Jobs);

public sealed partial class Store
{
    internal ClinicContextSnapshot ContextSnapshot(string id, DateTimeOffset now)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        var conversation = Read(db, id);
        return new(conversation, FlowRead<ClinicSnapshot>(db, "clinic", "snapshot"),
            FlowRead<RecallSnapshot>(db, "recall", "snapshot"), RecallConfig(db),
            FlowConfig(db).RemindersEnabled, RecallPreview(db, now, conversation.Contact).ToArray(),
            FlowJobs(db).Where(j => j.ConversationId == id).OrderByDescending(j => j.At).ToArray());
    }
}

// Phone association is displayed explicitly; it is not a verified patient identity.
public sealed class PatientContext(Store store, AccessPolicy access, IClinicConnector connector)
{
    public PatientContextView Get(string actor, string conversationId, DateTimeOffset now, int? patientId = null)
    {
        var snapshot = store.ContextSnapshot(conversationId, now);
        var conversation = snapshot.Conversation;
        if (!access.CanRead(actor, conversation)) throw new CrmException(403, "Este atendimento pertence a uma fila fora do seu acesso.");
        if (patientId is <= 0) throw new CrmException(400, "Selecione um paciente válido.");
        var agenda = snapshot.Agenda;
        var recall = snapshot.Recall;
        var appointments = (agenda?.Appointments ?? []).Where(a => a.Phone == conversation.Contact)
            .OrderBy(a => a.StartsAt).ToArray();
        var candidates = snapshot.Candidates;
        var patients = appointments.Select(a => new ContextPatient(a.PatientId, a.Name))
            .Concat(candidates.Select(r => new ContextPatient(r.Candidate.PatientId, r.Candidate.Name)))
            .DistinctBy(p => p.Id).OrderBy(p => p.Name).ToArray();
        if (patientId is not null && !patients.Any(p => p.Id == patientId))
            throw new CrmException(404, "Paciente não encontrado entre os registros deste telefone. Atualize o contexto.");
        var selected = patientId ?? (patients.Length == 1 ? patients[0].Id : (int?)null);
        var selectionRequired = patients.Length > 1 && selected is null;
        var config = snapshot.RecallConfig;
        var rows = candidates.Where(r => r.Candidate.PatientId == selected).Select(r => new ContextRecall(r.Candidate.PatientId,
            r.Candidate.Name, r.Candidate.Kind, r.Candidate.Modality, r.Candidate.Reference, r.Candidate.Days,
            r.Status == "eligible" && !config.Enabled ? "paused" : r.Status,
            r.Status == "eligible" && !config.Enabled ? "Rotina automática de recall pausada" : r.Reason,
            r.Candidate.LastContact, r.Candidate.NextContact)).ToArray();
        var activity = snapshot.Jobs.Where(j => selected is not null
            && (j.Appointment?.PatientId == selected || j.Recall?.PatientId == selected || j.RecallNotice?.PatientId == selected)
            && j.Kind is
            "reminder" or "booked" or "decision" or "notice" or "reschedule" or "recall" or "recall-notice")
            .Take(30).Select(j => new ContextActivity(j.Kind, j.State, j.Description, j.At, j.Appointment?.Id)).ToArray();
        var tasks = access.Tasks(actor).Where(t => t.ConversationId == conversationId && !t.Done)
            .OrderBy(t => t.DueAt).Select(t => new ContextTask(t.Id, t.Title, t.AgentId, t.DueAt)).ToArray();
        return new(conversationId, connector.Configured, agenda?.SyncedAt, recall?.SyncedAt,
            agenda is null || now - agenda.SyncedAt > TimeSpan.FromMinutes(5),
            recall is null || now - recall.SyncedAt > TimeSpan.FromMinutes(5), patients.Length > 1,
            snapshot.RemindersEnabled, config.Enabled, patients,
            appointments.Where(a => a.PatientId == selected).Select(ContextAppointment.From).ToArray(),
            rows, activity, tasks, selected, selectionRequired);
    }
}
