namespace Clinica.Crm.Contracts;

public sealed record Specialty(string Code, string Name, bool Active = true);
public sealed record ClinicAppointment(int Id, int PatientId, string Name, string Phone, DateTimeOffset StartsAt,
    string SpecialtyCode, string SpecialtyName, string Professional, string Status, string Revision, string Confirmation);
public sealed record ClinicSnapshot(DateTimeOffset SyncedAt, Specialty[] Specialties, ClinicAppointment[] Appointments);
public sealed record ClinicDecision(string CommandId, int AppointmentId, string Revision, string Phone, string Decision, string MessageId);
public sealed record ClinicDecisionResult(string Status, string Description);
public sealed record RecallCandidate(string Key, int PatientId, string Name, string Phone, string Kind,
    string Modality, DateOnly Reference, int Days, int? CaseId, string Revision, bool Consent,
    string BlockReason, DateTimeOffset? LastContact, DateOnly? NextContact);
public sealed record RecallSnapshot(DateTimeOffset SyncedAt, RecallCandidate[] Candidates);
public sealed record RecallNotice(string CommandId, int PatientId, int? CaseId, string MessageId, DateTimeOffset SentAt);
