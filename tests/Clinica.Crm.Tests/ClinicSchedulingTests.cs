using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ClinicSchedulingTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-scheduling-" + Guid.NewGuid());
    readonly Store store;
    readonly AccessPolicy access;
    readonly Connector connector;
    readonly ClinicScheduling scheduling;
    readonly string id;
    public ClinicSchedulingTests() {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); access = new(new WorkspaceStore(settings), store);
        store.Receive([new("incoming", "sender", "5511999990001", "Pessoa fictícia", "Quero remarcar", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); id = c.Id; store.TakeHuman(id, "ana", c.Version);
        connector = new(); scheduling = Service();
    }
    ClinicScheduling Service(bool enabled = true) => new(store, access, connector, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["CRM_SCHEDULING_ENABLED"] = enabled ? "true" : "false" }).Build());
    Task<SchedulingView> Slots() => scheduling.Slots(id, "ana", new(store.Get(id).Version, 10, 20, DateTimeOffset.UtcNow.AddDays(1)), default);
    [Fact] public async Task HumanRescheduleHasDurableReceiptAndDoesNotSendMessages() {
        var offer = await Slots(); var request = new RescheduleRequest(offer.Id, offer.Slots[0], true);
        var result = await scheduling.Reschedule(id, "ana", request, default);
        Assert.Equal("completed", result.State); Assert.NotNull(result.Result);
        Assert.Equal(result.Result, (await Service().Reschedule(id, "ana", request, default)).Result);
        Assert.Equal(1, connector.Calls); Assert.Single(store.Get(id).Messages);
        Assert.Contains(store.Get(id).Audit, a => a.Action.Contains("Nenhuma mensagem enviada"));
    }
    [Fact] public async Task TimeoutPreservesCommandForRecoveryEvenAfterServiceRestart() {
        var offer = await Slots(); var request = new RescheduleRequest(offer.Id, offer.Slots[0], true); connector.Fail = true;
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Reschedule(id, "ana", request, default));
        Assert.Equal("uncertain", store.SchedulingHistory(id).Single().State);
        var another = await Slots();
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Reschedule(id, "ana", new(another.Id, another.Slots[0], true), default));
        connector.Fail = false;
        Assert.Equal("completed", (await Service().Reschedule(id, "ana", request, default)).State);
        Assert.Equal(2, connector.Calls); Assert.Single(connector.Commands.Select(c => c.CommandId).Distinct());
    }
    [Fact] public async Task CannotSubmitWithoutConfirmationOrChangeAnExistingCommand() {
        var offer = await Slots();
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Reschedule(id, "ana", new(offer.Id, offer.Slots[0], false), default));
        await scheduling.Reschedule(id, "ana", new(offer.Id, offer.Slots[0], true), default);
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Reschedule(id, "ana", new(offer.Id, offer.Slots[0].AddHours(1), true), default));
        Assert.Equal(1, connector.Calls);
    }
    [Fact] public async Task RequiresOwnerAndPatientBelongingToConversation() {
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Slots(id, "bia", new(store.Get(id).Version, 10, 20, DateTimeOffset.UtcNow.AddDays(1)), default));
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Slots(id, "ana", new(store.Get(id).Version, 10, 21, DateTimeOffset.UtcNow.AddDays(1)), default));
        Assert.Empty(store.SchedulingHistory(id));
    }
    [Fact] public async Task DisabledIntegrationDoesNotCallClinic() {
        Assert.False(Service(false).Enabled);
        await Assert.ThrowsAsync<CrmException>(() => Service(false).Slots(id, "ana", new(store.Get(id).Version, 10, 20, DateTimeOffset.UtcNow.AddDays(1)), default));
        Assert.Empty(store.SchedulingHistory(id));
    }
    [Fact] public async Task MessageDraftIsRefusedIfClinicChangedAfterReceipt() {
        var offer = await Slots(); await scheduling.Reschedule(id, "ana", new(offer.Id, offer.Slots[0], true), default);
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Draft(id, "ana", offer.Id, default));
        Assert.Single(store.Get(id).Messages);
    }
    [Fact] public async Task StaffCancelNeedsReasonAndPatientAndRepeatsTheSameCommand() {
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Cancel(id, "ana", new(10, 20, " ", true), default));
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Cancel(id, "ana", new(10, 20, "Paciente pediu", false), default));
        await Assert.ThrowsAsync<CrmException>(() => scheduling.Cancel(id, "bia", new(10, 20, "Paciente pediu", true), default));
        Assert.Empty(connector.Cancels);
        Assert.Equal("cancelled", (await scheduling.Cancel(id, "ana", new(10, 20, "Paciente pediu", true), default)).Status);
        await scheduling.Cancel(id, "ana", new(10, 20, "Paciente pediu", true), default);
        Assert.Single(connector.Cancels.Select(c => c.CommandId).Distinct());
        Assert.Equal("Paciente pediu", connector.Cancels[0].Reason);
        Assert.Single(store.Get(id).Messages);
        Assert.Contains(store.Get(id).Audit, a => a.Action.Contains("Cancelou na clínica o horário #10"));
    }
    sealed class Connector : IClinicConnector {
        public bool Configured => true;
        public int Calls; public bool Fail; public List<ClinicReschedule> Commands = []; public List<ClinicCancel> Cancels = [];
        public Task<ClinicCancelResult> Cancel(ClinicCancel input, CancellationToken ct) { Cancels.Add(input); return Task.FromResult(new ClinicCancelResult(input.AppointmentId, "cancelled", [])); }
        readonly ClinicAppointment appointment = new(10, 20, "Pessoa fictícia", "5511999990001", DateTimeOffset.UtcNow.AddDays(3), "", "", "Profissional", "scheduled", new string('A',64), "pending");
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], [appointment]));
        public Task<ClinicSlots> Slots(ClinicSlotQuery input, CancellationToken ct) => Task.FromResult(new ClinicSlots("Vagas de teste", [DateTimeOffset.UtcNow.AddDays(2)]));
        public Task<ClinicDecisionResult> Decide(ClinicDecision input, CancellationToken ct) => throw new NotImplementedException();
        public Task<ClinicRescheduleResult> Reschedule(ClinicReschedule input, CancellationToken ct) {
            Calls++; Commands.Add(input); if(Fail) throw new HttpRequestException("Resposta perdida");
            return Task.FromResult(new ClinicRescheduleResult(input.AppointmentId, input.PatientId, appointment.StartsAt, input.StartsAt, "new-revision"));
        }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
