using Clinica.Crm.Contracts;

namespace Clinica.Crm;

public sealed record SlotRequest(int Version, int AppointmentId, int PatientId, DateTimeOffset From);
public sealed record StaffCancelRequest(int AppointmentId, int PatientId, string Reason, bool PatientConfirmed);
public sealed record RescheduleRequest(string OfferId, DateTimeOffset StartsAt, bool PatientConfirmed);
public sealed record SchedulingView(string Id, int AppointmentId, int PatientId, string State, string Criterion,
    DateTimeOffset[] Slots, DateTimeOffset ExpiresAt, DateTimeOffset? Selected, ClinicRescheduleResult? Result);
public sealed class SchedulingOffer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ConversationId { get; set; } = "";
    public string Actor { get; set; } = "";
    public ClinicAppointment Appointment { get; set; } = null!;
    public ClinicSlots Slots { get; set; } = null!;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(10);
    public string State { get; set; } = "ready";
    public ClinicReschedule? Command { get; set; }
    public ClinicRescheduleResult? Result { get; set; }
    public SchedulingView View() => new(Id, Appointment.Id, Appointment.PatientId, State, Slots.Criterion, Slots.StartsAt, ExpiresAt, Command?.StartsAt, Result);
}

public sealed partial class Store
{
    internal void SaveSchedulingOffer(SchedulingOffer offer, int version) => Write(db => {
        var c = Read(db, offer.ConversationId); CheckTeam(c, version); Owner(c, offer.Actor);
        FlowPut(db, "scheduling", offer.Id, offer); return true;
    });
    public SchedulingView[] SchedulingHistory(string id) { using var db = Open(); return AiItems<SchedulingOffer>(db, "scheduling")
        .Where(x => x.ConversationId == id).OrderByDescending(x => x.State is "uncertain" or "submitting").ThenByDescending(x => x.ExpiresAt).Take(20).Select(x => x.View()).ToArray(); }
    internal SchedulingOffer ReserveReschedule(string id, string actor, RescheduleRequest input) => Write(db => {
        var c = Read(db, id); Owner(c, actor);
        if (c.Closed || c.AttendanceMode == "waiting-human") throw new CrmException(409, "Assuma o atendimento humano antes de remarcar.");
        var offer = FlowRead<SchedulingOffer>(db, "scheduling", input.OfferId) ?? throw new CrmException(404, "Consulta de vagas não encontrada.");
        if (offer.ConversationId != id || offer.Appointment.Phone != c.Contact) throw new CrmException(403, "Vagas de outro atendimento.");
        if (offer.Command is not null) {
            if (offer.Command.StartsAt != input.StartsAt) throw new CrmException(409, "Este pedido já foi enviado com outro horário. Confira seu resultado.");
            return offer;
        }
        if (!input.PatientConfirmed) throw new CrmException(400, "Confirme o paciente e o horário combinado antes de remarcar.");
        if (offer.ExpiresAt < DateTimeOffset.UtcNow || !offer.Slots.StartsAt.Contains(input.StartsAt)) throw new CrmException(409, "Vagas vencidas ou horário inválido. Consulte novamente.");
        if (AiItems<SchedulingOffer>(db, "scheduling").Any(x => x.Appointment.Id == offer.Appointment.Id && x.State is "submitting" or "uncertain"))
            throw new CrmException(409, "Há uma remarcação com resultado pendente. Confira ou retome esse pedido antes de criar outro.");
        offer.Command = new(offer.Id, offer.Appointment.Id, offer.Appointment.PatientId, offer.Appointment.Revision, c.Contact, input.StartsAt, actor);
        offer.State = "submitting";
        c.Audit.Add(new(DateTimeOffset.UtcNow, actor, "Confirmou paciente e solicitou remarcação do horário #" + offer.Appointment.Id + "; aguardando a clínica"));
        Save(db, c); FlowPut(db, "scheduling", offer.Id, offer); return offer;
    });
    internal void RecordStaffCancel(string conversationId, string actor, ClinicAppointment appointment, string reason) => Write(db => {
        var c = Read(db, conversationId);
        c.Audit.Add(new(DateTimeOffset.UtcNow, actor, "Cancelou na clínica o horário #" + appointment.Id + " (" + reason + "). Nenhuma mensagem enviada ao paciente."));
        Save(db, c);
        var snapshot = FlowRead<ClinicSnapshot>(db, "clinic", "snapshot");
        if (snapshot is not null) FlowPut(db, "clinic", "snapshot", snapshot with { Appointments = snapshot.Appointments.Select(a => a.Id == appointment.Id ? a with { Status = "Cancelado" } : a).ToArray() });
        // O lembrete planejado deste horário não sai mais: avisar de uma sessão cancelada é a pior mensagem possível.
        foreach (var job in FlowJobs(db).Where(j => j.Appointment?.Id == appointment.Id && j.Kind is "reminder" or "booked" or "reschedule" && j.State is "queued" or "planned" or "attention")) {
            job.State = job.Kind is "reminder" or "booked" ? "skipped" : "done"; job.Description = "Horário cancelado pela equipe no CRM"; FlowPut(db, "flowjob", job.Id, job);
        }
        return true;
    });
    internal SchedulingView FinishReschedule(string offerId, ClinicRescheduleResult? result, string state) => Write(db => {
        var offer = FlowRead<SchedulingOffer>(db, "scheduling", offerId)!;
        if (offer.Result is not null) return offer.View();
        offer.State = state; offer.Result = result; FlowPut(db, "scheduling", offer.Id, offer);
        var c = Read(db, offer.ConversationId);
        c.Audit.Add(new(DateTimeOffset.UtcNow, offer.Command!.Actor, result is null
            ? state == "conflict" ? "A clínica recusou a remarcação. Consulte vagas atualizadas." : "Resultado da remarcação incerto. Retome o mesmo pedido para conciliar."
            : "Clínica confirmou remarcação do horário #" + result.AppointmentId + ". Nenhuma mensagem enviada ao paciente."));
        Save(db, c);
        if (result is not null) {
            var snapshot = FlowRead<ClinicSnapshot>(db, "clinic", "snapshot");
            if (snapshot is not null) FlowPut(db, "clinic", "snapshot", snapshot with { Appointments = snapshot.Appointments.Select(a => a.Id == result.AppointmentId && a.Revision == offer.Appointment.Revision
                ? a with { StartsAt = result.StartsAt, Revision = result.Revision, Confirmation = "pending", Answer = "", AnsweredAt = null } : a).ToArray() }); // a resposta ("não vem") era do horário antigo
            foreach (var job in FlowJobs(db).Where(j => j.ConversationId == c.Id && j.Kind == "reschedule" && j.State == "attention" && j.Appointment?.Id == result.AppointmentId)) {
                job.State = "done"; job.Description = "Remarcação confirmada pela clínica; comunicação ao paciente pendente de envio humano."; FlowPut(db, "flowjob", job.Id, job);
            }
        }
        return offer.View();
    });
}

public sealed class ClinicScheduling(Store store, AccessPolicy access, IClinicConnector clinic, IConfiguration environment)
{
    readonly SemaphoreSlim gate = new(1, 1);
    public bool Enabled => environment["CRM_SCHEDULING_ENABLED"] == "true" && clinic.Configured;
    void RequireEnabled() { if (!Enabled) throw new CrmException(409, "Remarcação integrada ainda não habilitada nesta instalação."); }
    public async Task<SchedulingView> Slots(string id, string actor, SlotRequest input, CancellationToken ct) {
        RequireEnabled(); var c = access.Require(actor, id);
        if (c.AgentId != actor || c.Closed || c.Version != input.Version) throw new CrmException(409, "Atualize e assuma a conversa antes de consultar vagas.");
        var snapshot = await clinic.Snapshot(ct);
        var appointment = snapshot.Appointments.SingleOrDefault(a => a.Id == input.AppointmentId && a.PatientId == input.PatientId && a.Phone == c.Contact)
            ?? throw new CrmException(409, "Confirme o paciente e atualize a agenda deste telefone.");
        var slots = await clinic.Slots(new(appointment.Id, appointment.PatientId, appointment.Revision, appointment.Phone, input.From), ct);
        var offer = new SchedulingOffer { ConversationId = id, Actor = actor, Appointment = appointment, Slots = slots };
        access.Require(actor, id); store.SaveSchedulingOffer(offer, input.Version); return offer.View();
    }
    public async Task<SchedulingView> Reschedule(string id, string actor, RescheduleRequest input, CancellationToken ct) {
        RequireEnabled(); access.Require(actor, id);
        if (!await gate.WaitAsync(0, ct)) throw new CrmException(429, "Há outra remarcação em processamento. Tente novamente em instantes.");
        try {
            var offer = store.ReserveReschedule(id, actor, input);
            if (offer.Result is not null) return offer.View();
            if (offer.State == "conflict") throw new CrmException(409, "Este pedido foi recusado. Consulte novas vagas.");
            try {
                var result = await clinic.Reschedule(offer.Command!, ct);
                if (result.AppointmentId != offer.Appointment.Id || result.PatientId != offer.Appointment.PatientId || result.StartsAt != offer.Command!.StartsAt)
                    throw new CrmException(502, "Resposta inesperada da clínica. Retome o pedido para conciliar.");
                return store.FinishReschedule(offer.Id, result, "completed");
            } catch (Exception e) when (e is HttpRequestException or OperationCanceledException or CrmException or System.Text.Json.JsonException) {
                store.FinishReschedule(offer.Id, null, e is CrmException { Status: 409 } ? "conflict" : "uncertain");
                throw new CrmException(e is CrmException { Status: 409 } ? 409 : 502, e is CrmException { Status: 409 }
                    ? "A clínica recusou a alteração. Consulte novas vagas."
                    : "A resposta da clínica não foi confirmada. Retome o mesmo pedido para conferir o resultado; não crie outra remarcação.");
            }
        } finally { gate.Release(); }
    }
    // Cancelar a pedido do paciente é ato da secretária, com motivo, dentro da conversa.
    // O comando é derivado do horário e da revisão: o segundo clique (ou a resposta perdida)
    // repete o MESMO cancelamento na clínica, nunca um segundo.
    public async Task<ClinicCancelResult> Cancel(string id, string actor, StaffCancelRequest input, CancellationToken ct) {
        RequireEnabled(); var c = access.Require(actor, id);
        if (c.AgentId != actor || c.Closed) throw new CrmException(409, "Assuma a conversa antes de cancelar.");
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length is < 3 or > 300) throw new CrmException(400, "Escreva o motivo do cancelamento.");
        if (!input.PatientConfirmed) throw new CrmException(400, "Confirme que falou com o paciente antes de cancelar.");
        var snapshot = await clinic.Snapshot(ct);
        var appointment = snapshot.Appointments.SingleOrDefault(a => a.Id == input.AppointmentId && a.PatientId == input.PatientId && a.Phone == c.Contact)
            ?? throw new CrmException(409, "Horário não encontrado para este telefone. Atualize a agenda.");
        if (appointment.Status != "scheduled") throw new CrmException(409, "Este horário não está mais marcado na clínica.");
        var command = new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("cancel:" + appointment.Id + ":" + appointment.Revision))[..16]).ToString("N");
        var result = await clinic.Cancel(new(command, appointment.Id, appointment.PatientId, appointment.Revision, appointment.Phone, reason, actor), ct);
        store.RecordStaffCancel(id, actor, appointment, reason);
        return result;
    }
    public async Task<object> Draft(string id, string actor, string offerId, CancellationToken ct) {
        RequireEnabled(); var c = access.Require(actor, id);
        if (c.AgentId != actor || c.Closed) throw new CrmException(409, "Assuma a conversa antes de preparar a mensagem.");
        var result = store.SchedulingHistory(id).SingleOrDefault(o => o.Id == offerId)?.Result ?? throw new CrmException(409, "Aguarde a confirmação da remarcação.");
        var snapshot = await clinic.Snapshot(ct);
        if (!snapshot.Appointments.Any(a => a.Id == result.AppointmentId && a.PatientId == result.PatientId && a.Phone == c.Contact && a.Status == "scheduled" && a.Revision == result.Revision))
            throw new CrmException(409, "O horário mudou novamente na clínica. Consulte a agenda atual antes de preparar a mensagem.");
        var time = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(result.StartsAt, "America/Sao_Paulo");
        return new { text = $"A remarcação foi registrada para {time:dd/MM/yyyy 'às' HH:mm}. Podemos ajudar com mais alguma informação?" };
    }
}
