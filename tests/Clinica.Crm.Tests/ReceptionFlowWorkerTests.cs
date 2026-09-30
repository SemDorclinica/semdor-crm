using Clinica.Crm;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class ReceptionFlowWorkerTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "fast-reception-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public ReceptionFlowWorkerTests() {
        Directory.CreateDirectory(dir); settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"),
            Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings); store.StartObservation(0, "ana", workspace); store.ReceptionPreset(0, "ana", workspace);
    }
    void Receive() => store.Receive([new("first", "sender", "5511999990001", "Pessoa fictícia", "Boa noite", "TEXT", DateTimeOffset.UtcNow)]);
    ReceptionFlowWorker Worker(Sender sender) => new(store, sender, NullLogger<ReceptionFlowWorker>.Instance);
    [Fact] public async Task FastWorkerSendsMenuWithoutDependingOnClinicOrModelAndConcurrentTicksSendOnce() {
        Receive(); var sender = new Sender(); var worker = Worker(sender);
        await Task.WhenAll(worker.Tick(default), worker.Tick(default)); await worker.Tick(default);
        Assert.Equal(1, sender.Calls); var c = store.List().Single(); Assert.Single(c.Messages.Where(m => m.Direction == "out"));
        Assert.True(c.Messages.Last().Interactive!.UsesList); Assert.Equal("simulated", store.Jobs().Single().State);
        Assert.Empty(store.AiJobs());
    }
    [Theory] [InlineData("failed")][InlineData("uncertain")]
    public async Task FailedOrAmbiguousMenuReleasesPatientToReceptionAndIsNotAutomaticallyRetried(string status) {
        Receive(); var sender = new Sender(status); var worker = Worker(sender); await worker.Tick(default);
        store.RecoverFlowJobs(); await worker.Tick(default);
        var c = store.List().Single(); Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.Menu); Assert.Equal(1, sender.Calls);
        Assert.Equal(status, store.Jobs().Single().State);
    }
    [Fact] public async Task ClaimBeforeFastSendCancelsMenuAndPreservesPatientMessage() {
        Receive(); var c = store.List().Single(); store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        var sender = new Sender(); await Worker(sender).Tick(default);
        Assert.Equal(0, sender.Calls); Assert.Single(store.List().Single().Messages); Assert.Equal("skipped", store.Jobs().Single().State);
    }
    [Fact] public async Task ProviderExceptionDoesNotLeaveASendingLockOrTriggerAnotherSubmission() {
        Receive(); var sender = new Sender("throw"); var worker = Worker(sender); await worker.Tick(default); await worker.Tick(default);
        var c = store.List().Single(); Assert.Equal("uncertain", c.Messages.Last().Status); Assert.Equal(1, sender.Calls);
        Assert.Equal("waiting-human", c.AttendanceMode); Assert.Equal("human", store.TakeHuman(c.Id, "ana", c.Version).AttendanceMode);
    }
    [Fact] public async Task LaterDeliveryFailureReleasesThePatientFromAnAcceptedMenu() {
        Receive(); var sender = new Sender("accepted"); await Worker(sender).Tick(default); var c = store.List().Single();
        Assert.NotNull(c.Menu); store.Receipts([new(c.Messages.Last().Id, "failed")]); c = store.Get(c.Id);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
    }
    sealed class Sender(string status = "simulated") : IMessageSender {
        public int Calls; public Task<SendResult> Send(Conversation c, Message m) { Calls++; if(status=="throw")throw new HttpRequestException("Falha fictícia");return Task.FromResult(new SendResult(status)); }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
