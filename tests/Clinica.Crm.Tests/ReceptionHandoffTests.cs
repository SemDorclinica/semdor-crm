using System.Text.Json;
using Clinica.Crm;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ReceptionHandoffTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "handoff-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    readonly HandoffClock clock = new(); readonly ReceptionSessions sessions;
    public ReceptionHandoffTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings, clock); workspace = new(settings); sessions = new(settings, clock);
    }
    Conversation Owned(int n = 1, string actor = "bia") {
        store.Receive([new("incoming-" + n, "sender", "551199999" + n.ToString("0000"), "Pessoa fictícia " + n, "Como consultar os canais oficiais?", "TEXT", clock.GetUtcNow().AddMinutes(-20))]);
        var c = store.List().Single(c => c.Contact.EndsWith(n.ToString("0000")));
        return store.Change(c.Id, actor, "claim", new(c.Version, null, null));
    }
    Change Move(Conversation c, string? target = null, string? queue = "Recepção", string? note = "Fim do plantão; conferir os canais solicitados.") => new(c.Version, target, queue, note);
    HandoffOverview Overview() => JsonSerializer.SerializeToElement(store.Operations(clock.GetUtcNow())).GetProperty("handoffs").Deserialize<HandoffOverview>()!;
    void Put<T>(string kind, string id, T value) {
        using var db = new SqliteConnection("Data Source=" + settings.Database); db.Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO workspace(kind,id,data) VALUES($kind,$id,$data)";
        cmd.Parameters.AddWithValue("$kind", kind); cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(value)); cmd.ExecuteNonQuery();
    }
    [Fact] public void OverviewReadsOnlyOpenAssignedDisconnectedConversationsAndDoesNotChangeThem() {
        var a = Owned(1); var b = Owned(2, "ana"); var closed = Owned(3);
        store.Change(closed.Id, "bia", "close", new(closed.Version, null, null));
        store.Receive([new("unowned", "sender", "5511999990999", "Pessoa fictícia", "Como consultar horários?", "TEXT", clock.GetUtcNow())]);
        var login = sessions.Start("ana"); sessions.Touch(login, "ana");
        var before = JsonSerializer.Serialize(store.List());
        var view = Overview(); var item = Assert.Single(view.Conversations);
        Assert.Equal(a.Id, item.Id); Assert.Equal(a.Version, item.Version); Assert.Equal("bia", item.AgentId);
        Assert.Equal(1, view.Total); Assert.Equal(100, view.Limit); Assert.Equal(before, JsonSerializer.Serialize(store.List()));
        var projection = JsonSerializer.Serialize(view); Assert.DoesNotContain("Como consultar", projection); Assert.DoesNotContain("551199999", projection); Assert.DoesNotContain(login, projection);
        sessions.End(login, "ana"); Assert.Equal(2, Overview().Total);
    }
    [Fact] public void OverviewUsesRecentSessionUnionAndNeverRedistributesOnExpiry() {
        var c = Owned(); var first = sessions.Start("bia"); var second = sessions.Start("bia");
        sessions.Touch(first, "bia"); sessions.Touch(second, "bia"); sessions.End(first, "bia");
        Assert.Empty(Overview().Conversations); clock.Advance(TimeSpan.FromSeconds(120));
        Assert.Equal(c.Id, Assert.Single(Overview().Conversations).Id); Assert.Equal("bia", store.Get(c.Id).AgentId); Assert.Equal(c.Version, store.Get(c.Id).Version);
    }
    [Fact] public void OverviewIsBoundedAndReportsTheUntruncatedTotal() {
        for (var n = 1; n <= 103; n++) Owned(n);
        var view = Overview(); Assert.Equal(103, view.Total); Assert.Equal(100, view.Conversations.Length);
        Assert.Equal(100, view.Conversations.Select(c => c.Id).Distinct().Count()); Assert.Equal(103, store.List().Count);
    }
    [Theory][InlineData("admin")][InlineData("supervisor")]
    public void ManagerCanRecoverWithoutImpersonatingOwnerAndKeepsAuthorship(string role) {
        var backupManager = workspace.Team().Single(p => p.Id == "bia"); backupManager.Role = "admin"; workspace.SaveTeam(backupManager, "ana");
        var p = workspace.Team().Single(p => p.Id == "ana"); p.Role = role; workspace.SaveTeam(p, "ana");
        var c = Owned(); var waiting = Store.WaitingSince(c); var messages = JsonSerializer.Serialize(c.Messages);
        var moved = store.Reassign(c.Id, "ana", Move(c));
        Assert.Null(moved.AgentId); Assert.Equal("waiting-human", moved.AttendanceMode); Assert.False(moved.Closed);
        Assert.Equal(waiting, Store.WaitingSince(moved)); Assert.Equal(messages, JsonSerializer.Serialize(moved.Messages));
        Assert.Equal(c.Version + 1, moved.Version); Assert.Equal("ana", Assert.Single(moved.Notes).AgentId);
        Assert.Equal("Ana", moved.Audit.Last().Actor); Assert.Contains("Bia", moved.Audit.Last().Action); Assert.Contains("fila sem responsável", moved.Audit.Last().Action);
        Assert.Equal(c.HumanTakenAt, moved.HumanTakenAt); Assert.Equal(c.HumanRequestedAt, moved.HumanRequestedAt);
    }
    [Theory][InlineData("bia")][InlineData("unconfigured")]
    public void AttendantAndUnknownActorCannotUseManagerCommandEvenForOwnedConversation(string actor) {
        var c = Owned(); Assert.Equal(403, Assert.Throws<CrmException>(() => store.Reassign(c.Id, actor, Move(c))).Status);
        Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.Get(c.Id).Notes);
    }
    [Fact] public void ReassignmentUsesCurrentRoleAndRejectsStaleVersion() {
        var c = Owned(); store.AddNote(c.Id, "bia", new(c.Version, Guid.NewGuid().ToString(), "Nota fictícia de continuidade."));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c))).Status);
        var fresh = store.Get(c.Id); var bia = workspace.Team().Single(p => p.Id == "bia"); bia.Role = "admin"; workspace.SaveTeam(bia, "ana");
        var ana = workspace.Team().Single(p => p.Id == "ana"); ana.Role = "attendant"; workspace.SaveTeam(ana, "bia");
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(fresh))).Status);
        Assert.Equal("bia", store.Get(c.Id).AgentId); Assert.Single(store.Get(c.Id).Notes);
    }
    [Theory][InlineData(null, null)][InlineData(null, "inexistente")][InlineData("unknown", "Recepção")]
    public void InvalidDestinationDoesNotPartiallyMove(string? actor, string? queue) {
        var c = Owned(); var before = JsonSerializer.Serialize(store.Get(c.Id));
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c, actor, queue))).Status);
        Assert.Equal(before, JsonSerializer.Serialize(store.Get(c.Id)));
    }
    [Fact] public void QueueMembershipAndCapacityAreCheckedInsideTheMove() {
        var first = Owned(1, "ana"); var c = Owned(2); var p = workspace.Team().Single(p => p.Id == "ana");
        p.Queues = ["Recepção"]; p.MaxOpenConversations = 1; workspace.SaveTeam(p, "ana");
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c, "ana", "Financeiro"))).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c, "ana"))).Status);
        Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.Get(c.Id).Notes);
        store.Change(first.Id, "ana", "transfer", new(first.Version, null, "Recepção"));
        var moved = store.Reassign(c.Id, "ana", Move(c, "ana")); Assert.Equal("ana", moved.AgentId); Assert.Equal("human", moved.AttendanceMode);
    }
    [Theory][InlineData(null)][InlineData("")][InlineData("    ")][InlineData("abc")]
    public void ManagerMustLeaveUsefulContext(string? note) {
        var c = Owned(); Assert.Equal(400, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c, note: note))).Status);
        Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.Get(c.Id).Notes);
    }
    [Fact] public void ExcessiveContextAndNoChangeAreRejected() {
        var c = Owned(); Assert.Equal(400, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c, note: new string('x', 2001)))).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c, "bia"))).Status);
        Assert.Equal(c.Version, store.Get(c.Id).Version);
    }
    // Todos escrevem (nov/2026): depois de reorganizada, quem tinha a conversa ainda responde, e ela segue com o novo dono.
    [Fact] public void HumanSendInProgressPreventsReassignmentAndOldOwnerStillWritesAfterIt() {
        var c = Owned(); var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "Orientação administrativa fictícia.");
        var reserved = store.Reserve(c.Id, "bia", reply); c = store.Get(c.Id);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c))).Status);
        store.Complete(c.Id, reserved.Message.Id, new("simulated")); c = store.Get(c.Id);
        var moved = store.Reassign(c.Id, "ana", Move(c, "ana"));
        Assert.True(store.Reserve(c.Id, "bia", new(moved.Version, Guid.NewGuid().ToString(), "Outra orientação fictícia.")).Created);
        Assert.Equal(2, store.Get(c.Id).Messages.Count(m => m.Direction == "out")); Assert.Equal("ana", store.Get(c.Id).AgentId);
    }
    [Fact] public void AutomaticSendClaimedByWorkerAlsoBlocksEvenBeforeMessageReservation() {
        var c = Owned(); Put("flowjob", "claimed", new ClinicFlowJob { Id = "claimed", ConversationId = c.Id, Kind = "reminder", State = "processing" });
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(c))).Status);
        Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.Get(c.Id).Notes);
    }
    [Fact] public void RecoveryCancelsQueuedReceptionRepliesWithoutPublishingOrTeachingInternalContext() {
        var c = Owned(); store.StartObservation(store.AiConfiguration().Version, "ana", workspace); c = store.Get(c.Id);
        var learning = JsonSerializer.Serialize(store.LearningState("ana", workspace)); var knowledge = JsonSerializer.Serialize(store.Knowledge());
        Put("flowjob", "queued", new ClinicFlowJob { Id = "queued", ConversationId = c.Id, Kind = "human-ack", State = "queued" });
        var moved = store.Reassign(c.Id, "ana", Move(c));
        Assert.Equal("skipped", store.Jobs().Single(j => j.Id == "queued").State);
        Assert.Equal(learning, JsonSerializer.Serialize(store.LearningState("ana", workspace))); Assert.Equal(knowledge, JsonSerializer.Serialize(store.Knowledge()));
        Assert.Empty(moved.Messages.Where(m => m.Direction == "out")); Assert.Equal("observer", store.AiConfiguration().Mode);
        var taken = store.TakeHuman(c.Id, "ana", moved.Version); Assert.Equal("ana", taken.AgentId); Assert.Equal("human", taken.AttendanceMode);
    }
    [Fact] public void ClosedOrAlreadyUnassignedConversationsAreNotRecoveredAgain() {
        var c = Owned(); var moved = store.Reassign(c.Id, "ana", Move(c));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(c.Id, "ana", Move(moved))).Status);
        var closed = Owned(2); store.Change(closed.Id, "bia", "close", new(closed.Version, null, null)); closed = store.Get(closed.Id);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reassign(closed.Id, "ana", Move(closed))).Status);
    }
    [Fact] public async Task CompetingManagersCannotOverwriteEachOtherOrExceedLastSlot() {
        var bia = workspace.Team().Single(p => p.Id == "bia"); bia.Role = "admin"; workspace.SaveTeam(bia, "ana");
        var ana = workspace.Team().Single(p => p.Id == "ana"); ana.MaxOpenConversations = 1; workspace.SaveTeam(ana, "ana");
        var a = Owned(1); var b = Owned(2); var other = new Store(settings, clock);
        async Task<int> MoveOne(Store instance, Conversation c) => await Task.Run(() => { try { instance.Reassign(c.Id, "ana", Move(c, "ana")); return 200; } catch (CrmException e) { return e.Status; } });
        var results = await Task.WhenAll(MoveOne(store, a), MoveOne(other, b)); Assert.Equal(new[] { 200, 409 }, results.Order().ToArray());
        Assert.Single(store.List().Where(c => c.AgentId == "ana")); Assert.Single(store.List().SelectMany(c => c.Notes));
        var remaining = store.List().Single(c => c.AgentId == "bia");
        async Task<int> Release(Store instance, string actor) => await Task.Run(() => { try { instance.Reassign(remaining.Id, actor, Move(remaining)); return 200; } catch (CrmException e) { return e.Status; } });
        var same = await Task.WhenAll(Release(store, "ana"), Release(other, "bia"));
        Assert.Equal(new[] { 200, 409 }, same.Order().ToArray());
    }
    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    sealed class HandoffClock : TimeProvider {
        DateTimeOffset now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
