using System.Text.Json;
using Clinica.Crm;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class OperationClock : TimeProvider {
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}
public sealed class OperationPulseTests {
    readonly OperationClock clock = new();
    [Fact] public async Task FailureStalenessRecoveryAndStoppingDescribeActualCycles() {
        var pulse = new OperationPulse(clock); Assert.Equal("not-started", pulse.Read(WorkerRoutine.Reception).State);
        await pulse.Observe(WorkerRoutine.Reception, () => Task.CompletedTask, default); Assert.Equal("ok", pulse.Read(WorkerRoutine.Reception).State);
        clock.Now = clock.Now.AddSeconds(21); Assert.Equal("stale", pulse.Read(WorkerRoutine.Reception).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pulse.Observe(WorkerRoutine.Reception, () => throw new InvalidOperationException("CANARY-PRIVATE-EXCEPTION"), default));
        Assert.Equal("degraded", pulse.Read(WorkerRoutine.Reception).State); Assert.Equal(1, pulse.Read(WorkerRoutine.Reception).Failures);
        await pulse.Observe(WorkerRoutine.Reception, () => Task.CompletedTask, default); Assert.Equal("ok", pulse.Read(WorkerRoutine.Reception).State);
        pulse.Stop(WorkerRoutine.Reception); Assert.Equal("stopped", pulse.Read(WorkerRoutine.Reception).State);
        Assert.DoesNotContain("CANARY", JsonSerializer.Serialize(pulse.Read(WorkerRoutine.Reception)));
    }
    [Fact] public async Task AStuckCycleDoesNotRefreshItsOwnHeartbeat() {
        var pulse = new OperationPulse(clock); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = pulse.Observe(WorkerRoutine.Reception, () => release.Task, default); Assert.Equal("working", pulse.Read(WorkerRoutine.Reception).State);
        clock.Now = clock.Now.AddSeconds(21); Assert.Equal("stale", pulse.Read(WorkerRoutine.Reception).State);
        release.SetResult(); await running; Assert.Equal("ok", pulse.Read(WorkerRoutine.Reception).State);
    }
    [Fact] public async Task CancellationStopsTheRoutineWithoutReportingAnApplicationFailure() {
        var pulse = new OperationPulse(clock); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pulse.Observe(WorkerRoutine.Reception, () => Task.FromCanceled(cts.Token), cts.Token));
        Assert.Equal("stopped", pulse.Read(WorkerRoutine.Reception).State); Assert.Equal(0, pulse.Read(WorkerRoutine.Reception).Failures);
    }
    [Fact] public void FailureReferencesAreGeneratedBoundedExpireAndNeverStoreRawPaths() {
        var pulse = new OperationPulse(clock);
        var references = Enumerable.Range(0, 70).Select(_ => pulse.RecordFailure("/api/conversations/CANARY-PRIVATE-PHONE?secret=CANARY-SECRET")).ToArray();
        Assert.Equal(70, references.Distinct().Count()); Assert.All(references, r => Assert.True(Guid.TryParseExact(r, "N", out _)));
        Assert.Equal(50, pulse.RecentFailures().Length); Assert.All(pulse.RecentFailures(), i => Assert.Equal("central", i.Area));
        Assert.DoesNotContain("CANARY", JsonSerializer.Serialize(pulse.RecentFailures()));
        clock.Now = clock.Now.AddMinutes(31); Assert.Empty(pulse.RecentFailures());
    }
}
public sealed class OperationalHealthTests : IDisposable {
    readonly ProductionFixture fixture = new();
    readonly OperationClock clock = new();
    readonly Settings settings; readonly Store store; readonly OperationPulse pulse; readonly OperationalHealth health;
    public OperationalHealthTests() {
        settings = Settings.Read(fixture.Config(), fixture.Environment()); store = new(settings); pulse = new(clock); health = new(settings, pulse, clock, fixture.Config());
    }
    Task Live() => pulse.Observe(WorkerRoutine.Reception, () => Task.CompletedTask, default);
    Conversation Conversation() {
        store.Receive([new(Guid.NewGuid().ToString(), settings.Inboxes[0].Sender, "5511999990777", "CANARY-PRIVATE-NAME", "CANARY-PRIVATE-TEXT", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); return store.TakeHuman(c.Id, "ana", c.Version);
    }
    void Job(ClinicFlowJob job) {
        using var db = new SqliteConnection("Data Source=" + settings.Database); db.Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO workspace(kind,id,data) VALUES('flowjob',$id,$data)"; cmd.Parameters.AddWithValue("$id", job.Id); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(job)); cmd.ExecuteNonQuery();
    }
    [Fact] public async Task ReadinessNeedsBothAnExistingSchemaAndFreshReceptionButNotOllamaOrProviderCalls() {
        Assert.False(health.Ready()); await Live(); Assert.True(health.Ready());
        var report = health.Inspect(); Assert.True(report.Ready); Assert.Contains(report.Checks, c => c.Code == "jade" && c.Detail.Contains("Somente observação"));
        Assert.Contains(report.Checks, c => c.Code == "sending" && c.State == "warning");
        pulse.Stop(WorkerRoutine.Reception); Assert.False(health.Ready()); Assert.Contains(health.Inspect().Alerts, a => a.Code == "RECEPTION_INACTIVE");
    }
    // Instalação só com SMS e envio ainda pausado: o painel não pode dizer que a central
    // "atende por SMS" enquanto nenhum SMS sai.
    [Fact] public async Task SmsOnlyWithSendingPausedStillWarns() {
        await Live();
        Assert.Equal("warning", new OperationalHealth(new Settings { Database = settings.Database, Production = true, WhatsAppOff = true, SendEnabled = false }, pulse, clock, fixture.Config()).Inspect().Checks.Single(c => c.Code == "sending").State);
        Assert.Equal("info", new OperationalHealth(new Settings { Database = settings.Database, Production = true, WhatsAppOff = true, SendEnabled = true }, pulse, clock, fixture.Config()).Inspect().Checks.Single(c => c.Code == "sending").State);
    }
    [Fact] public async Task MissingDatabaseCannotBeSilentlyRecreatedOrReportedReady() {
        await Live(); var missing = Path.Combine(fixture.Root, "must-not-create.db");
        var report = new OperationalHealth(new() { Database = missing }, pulse, clock, new ConfigurationBuilder().Build());
        Assert.False(report.Ready()); Assert.False(File.Exists(missing)); Assert.Contains(report.Inspect().Alerts, a => a.Code == "STORAGE_UNAVAILABLE");
        Assert.False(File.Exists(missing));
    }
    [Fact] public async Task MissingSchemaIsNotAHealthyEmptyDatabase() {
        await Live(); using var db = new SqliteConnection("Data Source=" + settings.Database); db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "DROP TABLE incoming"; cmd.ExecuteNonQuery();
        Assert.False(health.Ready()); Assert.False(health.Inspect().Ready);
    }
    [Fact] public async Task CorruptDatabaseDoesNotExposeItsPathOrContentInTheReport() {
        await Live(); var corrupt = Path.Combine(fixture.Root, "synthetic-corrupt.db"); File.WriteAllText(corrupt, "CANARY-PRIVATE-DATABASE-CONTENT");
        var broken = new OperationalHealth(new() { Database = corrupt }, pulse, clock, fixture.Config());
        Assert.False(broken.Ready()); var report = broken.Inspect(); Assert.False(report.Ready);
        Assert.DoesNotContain("CANARY", JsonSerializer.Serialize(report)); Assert.DoesNotContain(fixture.Root, JsonSerializer.Serialize(report));
    }
    [Fact] public async Task AgendaRequiresValidConfigurationRecentSnapshotAndActiveRoutineWithoutARequestToTheClinic() {
        await Live(); fixture.Values["CRM_CLINIC_URL"] = "https://private-agenda.example"; fixture.Values["CRM_CLINIC_KEY"] = new string('x', 32);
        var probe = new OperationalHealth(settings, pulse, clock, fixture.Config());
        store.SyncClinic(new(clock.Now, [], [])); await pulse.Observe(WorkerRoutine.Clinic, () => Task.CompletedTask, default);
        Assert.Equal("ok", probe.Inspect().Checks.Single(c => c.Code == "clinic").State);
        clock.Now = clock.Now.AddMinutes(6); await Live(); Assert.Equal("warning", probe.Inspect().Checks.Single(c => c.Code == "clinic").State);
        store.SyncClinic(new(clock.Now.AddHours(1), [], [])); await pulse.Observe(WorkerRoutine.Clinic, () => Task.CompletedTask, default);
        Assert.Equal("warning", probe.Inspect().Checks.Single(c => c.Code == "clinic").State);
        fixture.Values["CRM_CLINIC_URL"] = "https://private-agenda.example?secret=CANARY";
        Assert.Equal("warning", new OperationalHealth(settings, pulse, clock, fixture.Config()).Inspect().Checks.Single(c => c.Code == "clinic").State);
        Assert.DoesNotContain("private-agenda", JsonSerializer.Serialize(probe.Inspect()));
    }
    [Fact] public async Task AnUncertainSendWithAnAssociatedJobIsCountedOnceWithoutExposingPatientData() {
        await Live(); var c = Conversation(); var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "CANARY-PRIVATE-ANSWER");
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new("uncertain", "CANARY-PRIVATE-PROVIDER-ERROR"));
        Job(new() { Id = Guid.NewGuid().ToString(), Kind = "menu", State = "uncertain", ConversationId = c.Id, MessageId = reply.Id, Description = "CANARY-PRIVATE-JOB" });
        var report = health.Inspect(); Assert.Equal(1, Assert.Single(report.Alerts.Where(a => a.Code == "DELIVERY_UNCERTAIN")).Count);
        var json = JsonSerializer.Serialize(report);
        foreach (var secret in new[] { "CANARY", c.Contact, c.Id, c.Sender, settings.ApiKey, settings.Database, settings.BaseUrl }) Assert.DoesNotContain(secret, json);
        Assert.Equal("uncertain", store.Get(c.Id).Messages.Last().Status);
    }
    [Fact] public async Task UncertainJobsWithoutRecordedMessagesAndOverdueSendsRemainVisible() {
        await Live(); var c = Conversation(); var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "Orientação fictícia para ensaio."); store.Reserve(c.Id, "ana", reply);
        Job(new() { Id = Guid.NewGuid().ToString(), Kind = "menu", State = "uncertain", ConversationId = c.Id, MessageId = reply.Id });
        Job(new() { Id = Guid.NewGuid().ToString(), Kind = "route", State = "uncertain", ConversationId = c.Id });
        clock.Now = DateTimeOffset.UtcNow.AddSeconds(46); await Live();
        Assert.Equal(2, health.Inspect().Alerts.Single(a => a.Code == "DELIVERY_UNCERTAIN").Count);
        Assert.Equal("sending", store.Get(c.Id).Messages.Last().Status);
    }
    [Fact] public async Task FailedMessagesInClosedConversationsDoNotKeepTheActiveServiceAlertOpen() {
        await Live(); var c = Conversation(); var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "Orientação fictícia para ensaio."); store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new("failed"));
        Assert.Contains(health.Inspect().Alerts, a => a.Code == "DELIVERY_FAILED"); c = store.Get(c.Id); store.Change(c.Id, "ana", "close", new(c.Version, null, null));
        Assert.DoesNotContain(health.Inspect().Alerts, a => a.Code == "DELIVERY_FAILED");
    }
    [Fact] public async Task QueueAndClinicAlertsDistinguishFreshJobsAndNeverChangeTheirState() {
        await Live(); var c = Conversation();
        foreach (var job in new[] {
            new ClinicFlowJob { Id = "old", Kind = "menu", ConversationId = c.Id, At = clock.Now.AddMinutes(-3) },
            new ClinicFlowJob { Id = "fresh", Kind = "route", ConversationId = c.Id, At = clock.Now },
            new ClinicFlowJob { Id = "sync", Kind = "notice", ConversationId = c.Id, State = "blocked" }
        }) Job(job);
        var report = health.Inspect(); Assert.Equal(1, report.Alerts.Single(a => a.Code == "RECEPTION_QUEUE_DELAYED").Count);
        Assert.Equal(1, report.Alerts.Single(a => a.Code == "CLINIC_RECONCILIATION").Count);
        Assert.Equal("queued", store.Jobs().Single(j => j.Id == "old").State); Assert.Equal("blocked", store.Jobs().Single(j => j.Id == "sync").State);
    }
    [Fact] public async Task ARealBackgroundWorkerPublishesActivityAndStopWithoutSendingMessages() {
        using var worker = new ReceptionFlowWorker(store, new NoSender(), NullLogger<ReceptionFlowWorker>.Instance, pulse: pulse);
        await worker.StartAsync(default); Assert.True(health.Ready());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await worker.StopAsync(deadline.Token);
        Assert.Equal("stopped", pulse.Read(WorkerRoutine.Reception).State); Assert.False(health.Ready());
    }
    sealed class NoSender : IMessageSender { public Task<SendResult> Send(Conversation c, Message m) => throw new InvalidOperationException("No outbound calls allowed."); }
    public void Dispose() => fixture.Dispose();
}
