using System.Collections.Concurrent;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ReceptionDispatchTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "reception-dispatch-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public ReceptionDispatchTests() {
        Directory.CreateDirectory(dir); settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"),
            Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings); store.StartObservation(0, "ana", workspace); store.ReceptionPreset(0, "ana", workspace);
    }
    Conversation Receive(int i) {
        var phone = "551199990" + i.ToString("0000");
        store.Receive([new("incoming-" + i, "sender", phone, "Pessoa fictícia", "Boa noite", "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Contact == phone);
    }
    ReceptionFlowWorker Worker(IMessageSender sender, int concurrency = 4, int timeout = 20) => new(store, sender, NullLogger<ReceptionFlowWorker>.Instance, new(concurrency, timeout));
    [Fact] public void ConfigurationUsesBoundedDefaultsAndExplicitLimits() {
        Assert.Equal(new ReceptionDispatchOptions(4, 20), ReceptionDispatchOptions.Read(new ConfigurationBuilder().Build()));
        foreach (var pair in new[] { (1, 5), (16, 30) }) {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["CRM_RECEPTION_CONCURRENCY"] = pair.Item1.ToString(), ["CRM_RECEPTION_SEND_TIMEOUT_SECONDS"] = pair.Item2.ToString() }).Build();
            Assert.Equal(new ReceptionDispatchOptions(pair.Item1, pair.Item2), ReceptionDispatchOptions.Read(config));
        }
    }
    [Theory]
    [InlineData("CRM_RECEPTION_CONCURRENCY", "0")][InlineData("CRM_RECEPTION_CONCURRENCY", "17")][InlineData("CRM_RECEPTION_CONCURRENCY", "invalid")]
    [InlineData("CRM_RECEPTION_SEND_TIMEOUT_SECONDS", "4")][InlineData("CRM_RECEPTION_SEND_TIMEOUT_SECONDS", "31")]
    public void InvalidConfigurationIsRejectedBeforeStartingDispatch(string key, string value) {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
        Assert.Contains(key, Assert.Throws<InvalidOperationException>(() => ReceptionDispatchOptions.Read(config)).Message);
    }
    [Fact] public async Task SlowSendDoesNotBlockANewConversationInOtherAvailableSlots() {
        var slow = Receive(1); var sender = new GatedSender(); var worker = Worker(sender);
        await worker.Tick(default, false); Assert.Single(sender.Sends);
        sender.CompleteNext = true; var fast = Receive(2); await worker.Tick(default, false);
        Assert.Equal("simulated", store.Get(fast.Id).Messages.Last().Status);
        Assert.Equal("sending", store.Get(slow.Id).Messages.Last().Status);
        sender.ReleaseAll(); await worker.Tick(default);
        Assert.Equal(2, sender.Sends.Count); Assert.Equal("simulated", store.Get(slow.Id).Messages.Last().Status);
    }
    [Fact] public async Task DispatcherBoundsConcurrencyAndSendsEachConversationOnlyOnce() {
        for (var i = 1; i <= 32; i++) Receive(i);
        var sender = new GatedSender(); var worker = Worker(sender);
        await Task.WhenAll(worker.Tick(default, false), worker.Tick(default, false));
        Assert.Equal(4, sender.Sends.Count); Assert.Equal(4, sender.Active);
        sender.CompleteNext = true; sender.ReleaseAll();
        for (var i = 0; i < 12 && store.PendingReceptionJobs().Count > 0; i++) await worker.Tick(default);
        await worker.Tick(default);
        Assert.Equal(32, sender.Sends.Count); Assert.Equal(32, sender.Sends.Select(x => x.MessageId).Distinct().Count());
        Assert.InRange(sender.MaximumActive, 1, 4); Assert.Empty(store.PendingReceptionJobs());
        Assert.All(store.List(), c => Assert.Single(c.Messages.Where(m => m.Direction == "out")));
    }
    [Fact] public async Task DifferentWorkersDoNotOverlapTwoJobsInTheSameConversation() {
        var c = Receive(1); c = store.TakeHuman(c.Id, "ana", c.Version);
        var first = QueueAck(c.Id, "Primeiro aviso fictício", DateTimeOffset.UtcNow);
        var second = QueueAck(c.Id, "Segundo aviso fictício", DateTimeOffset.UtcNow.AddMilliseconds(1));
        var sender = new GatedSender(); var one = Worker(sender); var two = Worker(sender);
        await one.Tick(default, false); await two.Tick(default, false);
        Assert.Single(sender.Sends); Assert.Equal(first.MessageId, sender.Sends.Single().MessageId);
        Assert.Equal("queued", store.Jobs().Single(j => j.Id == second.Id).State);
        sender.CompleteNext = true; sender.ReleaseAll(); await one.Tick(default); await two.Tick(default);
        Assert.Equal(new[] { first.MessageId, second.MessageId }, sender.Sends.Select(x => x.MessageId));
        Assert.Equal(1, sender.MaximumActive);
    }
    [Fact] public void SelectedAutomationAndManualReplyCannotReserveTwoConcurrentSends() {
        var c = Receive(1); c = store.TakeHuman(c.Id, "ana", c.Version);
        var job = QueueAck(c.Id, "Aviso fictício", DateTimeOffset.UtcNow); Assert.NotNull(store.TakeFlowJob(job.Id));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reserve(c.Id, "ana", new(c.Version, Guid.NewGuid().ToString(), "Resposta humana fictícia"))).Status);
        var sent = store.ReserveFlowMessage(job, new() { Text = job.Text });
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReserveFlowMessage(job, new() { Text = job.Text })).Status);
        store.Complete(c.Id, sent.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Ensaio fictício");
        c = store.Get(c.Id); Assert.True(store.Reserve(c.Id, "ana", new(c.Version, Guid.NewGuid().ToString(), "Resposta humana fictícia")).Created);
    }
    [Fact] public void HumanTakeoverAfterJobSelectionInvalidatesMenuBeforeSubmission() {
        var c = Receive(1); var job = store.TakeFlowJob(store.Jobs().Single().Id)!;
        Assert.Equal("human", store.TakeHuman(c.Id, "ana", c.Version).AttendanceMode);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReserveFlowMessage(job, new() { Text = job.Text, Interactive = job.Interactive })).Status);
        Assert.Empty(store.Get(c.Id).Messages.Where(m => m.Direction == "out"));
    }
    [Fact] public async Task HostDrainsABurstWhileOneConversationWaitsWithoutResendingMessages() {
        var slow = Receive(1); var sender = new GatedSender(); var worker = Worker(sender);
        await worker.StartAsync(default); await sender.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sender.CompleteNext = true;
        for (var i = 2; i <= 101; i++) Receive(i);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try {
            // The provider callback starts before Complete/FinishJob persist the result.
            // Wait for durable completion rather than treating submission as completion.
            while (sender.Sends.Count < 101 || store.PendingReceptionJobs().Count > 0
                || store.List().Any(c => c.Id != slow.Id && c.Messages.Last().Status != "simulated")
                || store.Jobs().Any(j => j.ConversationId != slow.Id && j.State != "simulated"))
                await Task.Delay(20, limit.Token);
            Assert.Equal("sending", store.Get(slow.Id).Messages.Last().Status);
            Assert.Equal(101, sender.Sends.Select(x => x.MessageId).Distinct().Count());
            Assert.InRange(sender.MaximumActive, 2, 4);
            Assert.All(store.List().Where(c => c.Id != slow.Id), c => Assert.Equal("simulated", c.Messages.Last().Status));
        } finally { await worker.StopAsync(default); sender.ReleaseAll(); worker.Dispose(); }
    }
    [Fact] public async Task DeadlineReleasesSendingLockAndLateSuccessDoesNotResubmitOrPublish() {
        var c = Receive(1); var sender = new GatedSender(); var worker = Worker(sender, timeout: 1);
        await worker.Tick(default);
        Assert.Equal("uncertain", store.Get(c.Id).Messages.Last().Status);
        Assert.Equal("waiting-human", store.Get(c.Id).AttendanceMode); Assert.Null(store.Get(c.Id).Menu);
        sender.ReleaseAll(); await worker.Tick(default);
        Assert.Single(sender.Sends); Assert.Empty(store.Knowledge());
        c = store.Get(c.Id); Assert.Equal("human", store.TakeHuman(c.Id, "ana", c.Version).AttendanceMode);
    }
    [Fact] public async Task HostPollsNewInputWhileAProviderCallIsStillWaitingAndShutdownPersistsUncertainty() {
        var slow = Receive(1); var sender = new GatedSender(); var worker = Worker(sender);
        await worker.StartAsync(default); await sender.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sender.CompleteNext = true; var fast = Receive(2);
        await sender.FastCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("sending", store.Get(slow.Id).Messages.Last().Status);
        await worker.StopAsync(default);
        Assert.Equal("simulated", store.Get(fast.Id).Messages.Last().Status);
        Assert.Equal("uncertain", store.Get(slow.Id).Messages.Last().Status); Assert.Null(store.Get(slow.Id).Menu);
        sender.ReleaseAll(); worker.Dispose();
    }
    [Fact] public async Task CancelledDispatchDoesNotTakeOrSubmitQueuedWork() {
        Receive(1); var sender = new GatedSender(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Worker(sender).Tick(cts.Token, false));
        Assert.Empty(sender.Sends); Assert.Equal("queued", store.Jobs().Single().State);
    }
    ClinicFlowJob QueueAck(string conversationId, string text, DateTimeOffset at) {
        var job = new ClinicFlowJob { Kind = "ack", ConversationId = conversationId, Text = text, At = at };
        using var db = new SqliteConnection("Data Source=" + settings.Database); db.Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO workspace VALUES('flowjob',$id,$data)";
        cmd.Parameters.AddWithValue("$id", job.Id); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(job)); cmd.ExecuteNonQuery(); return job;
    }
    sealed class GatedSender : IMessageSender {
        public readonly ConcurrentQueue<(string ConversationId, string MessageId)> Sends = new();
        readonly ConcurrentBag<TaskCompletionSource<SendResult>> gates = new();
        public readonly TaskCompletionSource FirstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource FastCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool CompleteNext; public int Active, MaximumActive;
        public async Task<SendResult> Send(Conversation c, Message m) {
            var complete = CompleteNext;
            var active = Interlocked.Increment(ref Active); int previous;
            do { previous = MaximumActive; if (previous >= active) break; } while (Interlocked.CompareExchange(ref MaximumActive, active, previous) != previous);
            Sends.Enqueue((c.Id, m.Id)); FirstStarted.TrySetResult();
            try {
                if (complete) { FastCompleted.TrySetResult(); return new("simulated"); }
                var gate = new TaskCompletionSource<SendResult>(TaskCreationOptions.RunContinuationsAsynchronously); gates.Add(gate);
                return await gate.Task;
            } finally { Interlocked.Decrement(ref Active); }
        }
        public void ReleaseAll() { foreach (var gate in gates) gate.TrySetResult(new("simulated")); }
    }
    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
