using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ReceptionPresenceTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-presence-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace; readonly ReceptionSessions sessions;
    readonly PresenceClock clock = new(); int number;
    public ReceptionPresenceTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "Teste")] };
        store = new(settings, clock); workspace = new(settings); sessions = new(settings, clock);
    }
    void Rule(string assignment = "balanced", string? actor = null) => workspace.SaveRule(new() { Id = Guid.NewGuid().ToString(), Name = "Regra fictícia", Enabled = true, Assignment = assignment, AgentId = actor }, "ana");
    Conversation Receive() {
        number++; var phone = "551199999" + number.ToString("0000");
        store.Receive([new("in-" + number, "sender", phone, "Pessoa fictícia", "Como consultar os canais oficiais?", "TEXT", clock.GetUtcNow())]);
        return store.List().Single(c => c.Contact == phone);
    }
    string Connect(string actor) { var id = sessions.Start(actor); sessions.Touch(id, actor); return id; }
    bool Connected(string actor) => store.TeamConnections().Single(p => p.Id == actor).Connected;

    [Fact] public void ManualAvailabilityAndLoginAloneDoNotProveAConnectedBrowser() {
        Rule(); Assert.True(workspace.Team().Single(p => p.Id == "ana").Available); Assert.Null(Receive().AgentId);
        var id = sessions.Start("ana"); Assert.True(sessions.Valid(id, "ana")); Assert.False(Connected("ana")); Assert.Null(Receive().AgentId);
        sessions.Touch(id, "ana"); Assert.Equal("ana", Receive().AgentId);
    }
    [Fact] public void ClosingOrLosingTheBrowserExpiresAtTheBoundaryAndKeepsOwnedConversations() {
        Rule(); var id = Connect("ana"); var owned = Receive(); Assert.Equal("ana", owned.AgentId);
        clock.Advance(TimeSpan.FromSeconds(119)); Assert.True(Connected("ana")); Assert.Equal("ana", Receive().AgentId);
        clock.Advance(TimeSpan.FromSeconds(1)); Assert.False(Connected("ana")); Assert.Null(Receive().AgentId);
        Assert.Equal("ana", store.Get(owned.Id).AgentId); Assert.True(sessions.Valid(id, "ana"));
        sessions.Touch(id, "ana"); Assert.Equal("ana", Receive().AgentId);
    }
    [Fact] public void HeartbeatDoesNotResumeManualPauseOrChangeTeamVersions() {
        Rule(); var id = Connect("ana"); var paused = workspace.SetAvailability("ana", false);
        for (var i = 0; i < 4; i++) { clock.Advance(TimeSpan.FromSeconds(30)); sessions.Touch(id, "ana"); }
        var profile = workspace.Team().Single(p => p.Id == "ana");
        Assert.Equal(paused.Version, profile.Version); Assert.False(profile.Available); Assert.True(Connected("ana")); Assert.Null(Receive().AgentId);
        workspace.SetAvailability("ana", true); Assert.Equal("ana", Receive().AgentId);
    }
    [Fact] public void LogoutRevokesOnlyItsOwnLoginAndLateHeartbeatCannotRecreateIt() {
        Rule(); var first = Connect("ana"); var second = Connect("ana");
        sessions.End(first, "ana"); Assert.False(sessions.Valid(first, "ana")); Assert.True(Connected("ana")); Assert.Equal("ana", Receive().AgentId);
        Assert.Equal(401, Assert.Throws<CrmException>(() => sessions.Touch(first, "ana")).Status);
        sessions.End(second, "ana"); Assert.False(Connected("ana")); Assert.Null(Receive().AgentId);
    }
    [Fact] public void OneExpiredLoginDoesNotHideAnotherConnectedLogin() {
        var first = Connect("ana"); clock.Advance(TimeSpan.FromSeconds(100)); Connect("ana"); clock.Advance(TimeSpan.FromSeconds(20));
        Assert.True(Connected("ana")); sessions.End(first, "ana"); Assert.True(Connected("ana"));
    }
    [Fact] public void SessionCannotBeTouchedOrEndedByAnotherActor() {
        var id = Connect("ana"); Assert.Equal(401, Assert.Throws<CrmException>(() => sessions.Touch(id, "bia")).Status);
        sessions.End(id, "bia"); Assert.True(sessions.Valid(id, "ana")); Assert.True(Connected("ana")); Assert.False(Connected("bia"));
        Assert.Equal(403, Assert.Throws<CrmException>(() => sessions.Start("missing")).Status);
    }
    [Fact] public void ExpiredAuthenticationRequiresANewLoginAndIsNotRevivedByHeartbeat() {
        var id = Connect("ana"); clock.Advance(TimeSpan.FromHours(2)); Assert.False(sessions.Valid(id, "ana")); Assert.False(Connected("ana"));
        Assert.Equal(401, Assert.Throws<CrmException>(() => sessions.Touch(id, "ana")).Status);
        Assert.True(sessions.Valid(Connect("ana"), "ana")); Assert.False(sessions.Valid(id, "ana"));
    }
    [Fact] public void StartupRequiresFreshPresenceButKeepsValidAuthentication() {
        Rule(); var id = Connect("ana"); sessions.ResetPresence();
        Assert.True(sessions.Valid(id, "ana")); Assert.False(Connected("ana")); Assert.Null(Receive().AgentId);
        sessions.Touch(id, "ana"); Assert.Equal("ana", Receive().AgentId);
    }
    [Fact] public void FutureSeenTimeAfterClockRollbackDoesNotProveConnection() {
        var id = Connect("ana"); clock.Advance(TimeSpan.FromSeconds(-1)); Assert.False(Connected("ana"));
        sessions.Touch(id, "ana"); Assert.True(Connected("ana"));
    }
    [Fact] public void SeparateStoreConnectionsSeeCommittedPresenceAndRevocation() {
        Rule(); var id = Connect("ana"); var other = new Store(settings, clock); var otherSessions = new ReceptionSessions(settings, clock);
        Assert.True(other.TeamConnections().Single(p => p.Id == "ana").Connected);
        otherSessions.End(id, "ana"); Assert.Null(Receive().AgentId); Assert.False(sessions.Valid(id, "ana"));
    }
    [Fact] public void DisconnectionDoesNotPreventAnExplicitManualClaim() {
        Rule(); var c = Receive(); c = store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        Assert.Equal("ana", c.AgentId); Assert.False(Connected("ana"));
    }
    void ChooseMenu(Conversation c) {
        var job = store.Jobs().Single(j => j.ConversationId == c.Id && j.Kind == "menu"); store.TakeFlowJob(job.Id);
        var reserved = store.ReserveFlowMessage(job, new() { Text = job.Text }); store.Complete(c.Id, reserved.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Fictício");
        store.Receive([new("choice-" + c.Id, "sender", c.Contact, c.Name, "1", "TEXT", clock.GetUtcNow())]);
    }
    // Caixa única (dez/2026): a opção da saudação só põe a conversa no filtro dela. Nem com a pessoa
    // conectada a escolha entrega a conversa a alguém (um responsável gravado numa config antiga não vale mais).
    [Fact] public void FixedRulesRequireFreshPresenceAndMenuDestinationsAssignNobody() {
        Rule("agent", "bia"); Assert.Null(Receive().AgentId);
        var flow = store.FlowConfig(); flow.MenuEnabled = true; flow.Options = [new("1", "Agendamento", "Recepção", "bia", "")]; store.SaveFlow(flow, "ana", workspace);
        var offline = Receive(); ChooseMenu(offline); Assert.Null(store.Get(offline.Id).AgentId); Assert.Equal("waiting-human", store.Get(offline.Id).AttendanceMode);
        Connect("bia"); var online = Receive(); ChooseMenu(online);
        Assert.Null(store.Get(online.Id).AgentId); Assert.Contains(Store.IdDaEtiquetaDoSetor("Agendamento"), store.Get(online.Id).Labels);
    }
    [Fact] public async Task ConcurrentLogoutAndHeartbeatLeaveTheSessionRevokedRegardlessOfOrder() {
        var other = new ReceptionSessions(settings, clock);
        for (var i = 0; i < 10; i++) {
            var id = Connect("ana"); using var start = new ManualResetEventSlim();
            var heartbeat = Task.Run(() => { start.Wait(); try { sessions.Touch(id, "ana"); } catch (CrmException e) { Assert.Equal(401, e.Status); } });
            var logout = Task.Run(() => { start.Wait(); other.End(id, "ana"); }); start.Set(); await Task.WhenAll(heartbeat, logout);
            Assert.False(sessions.Valid(id, "ana")); Assert.False(Connected("ana"));
        }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}

public sealed class PresenceClock : TimeProvider {
    DateTimeOffset at = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => at;
    public void Advance(TimeSpan duration) => at += duration;
}
