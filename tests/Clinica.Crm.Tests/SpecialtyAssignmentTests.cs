using Clinica.Crm;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class SpecialtyAssignmentTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "specialty-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    readonly ReceptionSessions sessions; readonly PresenceClock clock = new(); int number;
    public SpecialtyAssignmentTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia"), new("caio", "Caio")], Inboxes = [new("sender", "Teste")] };
        store = new(settings, clock); workspace = new(settings); sessions = new(settings, clock);
        var config = store.ReceptionPreset(0, "ana", workspace);
        config.Options = [new("1", "Acupuntura", "Recepção", "ana", "Acupuntura", CoverAgentIds: ["bia"])];
        store.SaveFlow(config, "ana", workspace);
    }
    void Connect(string actor) { var id = sessions.Start(actor); sessions.Touch(id, actor); }
    void Profile(string actor, Action<TeamProfile> change) { var p = workspace.Team().Single(p => p.Id == actor); change(p); workspace.SaveTeam(p, "ana"); }
    Conversation Choose() {
        var phone = "551199999" + (++number).ToString("0000");
        Incoming Input(string text) => new(Guid.NewGuid().ToString(), "sender", phone, "Pessoa fictícia", text, "TEXT", DateTimeOffset.UtcNow);
        store.Receive([Input("Quais os horários?")]); var c = store.List().Single(c => c.Contact == phone);
        var job = store.Jobs().Single(j => j.ConversationId == c.Id && j.Kind == "menu");
        Assert.NotNull(store.TakeFlowJob(job.Id));
        var reservation = store.ReserveFlowMessage(job, new() { Text = job.Text, Interactive = job.Interactive });
        store.Complete(c.Id, reservation.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Teste");
        var choice = Input(job.Interactive!.Choices.Single().Id); store.Receive([choice, choice]); return store.Get(c.Id);
    }
    [Fact] public void DayOffRoutesToConfiguredCoverRegardlessOfLegacyGroupAndOwnerCanRead() {
        Connect("ana"); Connect("bia");
        Profile("ana", p => p.DaysOff = [ReceptionSchedule.LocalDate(clock.GetUtcNow())]); Profile("bia", p => p.Queues = ["Financeiro"]);
        var c = Choose(); Assert.Equal("bia", c.AgentId); Assert.Equal("human", c.AttendanceMode); Assert.Equal("Acupuntura", c.ReceptionTopic);
        Assert.Contains(c.Audit, a => a.Action.Contains("cobertura"));
        var access = new AccessPolicy(workspace, store); Assert.True(access.CanRead("bia", c)); Assert.Contains(access.Conversations("bia"), x => x.Id == c.Id);
    }
    [Fact] public void AvailablePreferredOwnerWinsAndFutureDayOffDoesNotExcludeHer() {
        Connect("ana"); Connect("bia"); Profile("ana", p => p.DaysOff = [ReceptionSchedule.LocalDate(clock.GetUtcNow()).AddDays(1)]);
        Assert.Equal("ana", Choose().AgentId); Assert.Equal("ana", Choose().AgentId);
    }
    [Theory] [InlineData("paused")] [InlineData("disconnected")] [InlineData("full")]
    public void UnavailablePreferredOwnerUsesCover(string reason) {
        if (reason != "disconnected") Connect("ana"); Connect("bia");
        if (reason == "paused") workspace.SetAvailability("ana", false);
        if (reason == "full") { Assert.Equal("ana", Choose().AgentId); Profile("ana", p => p.MaxOpenConversations = 1); }
        Assert.Equal("bia", Choose().AgentId);
    }
    [Fact] public void WithoutPreferenceBalancesOnlyConfiguredMembersAndHonorsCapacity() {
        Connect("ana"); Connect("bia"); Connect("caio");
        var config = store.FlowConfig(); config.Options[0] = config.Options[0] with { AgentId = null, CoverAgentIds = ["ana", "bia"] }; store.SaveFlow(config, "ana", workspace);
        Profile("ana", p => p.MaxOpenConversations = 1);
        Assert.Equal("ana", Choose().AgentId); Assert.Equal("bia", Choose().AgentId); Assert.Equal("bia", Choose().AgentId);
        Assert.DoesNotContain(store.List(), c => c.AgentId == "caio");
    }
    [Fact] public async Task WorkerAssignsPendingPatientWhenCoverConnectsWithoutAnotherMessage() {
        Connect("caio"); var c = Choose(); Assert.Null(c.AgentId); Assert.Equal("waiting-human", c.AttendanceMode);
        var messageCount = c.Messages.Count; Connect("bia");
        await new ReceptionFlowWorker(store, new NoSend(), NullLogger<ReceptionFlowWorker>.Instance).Tick(CancellationToken.None);
        var assigned = store.Get(c.Id); Assert.Equal("bia", assigned.AgentId); Assert.Equal(messageCount, assigned.Messages.Count);
        Assert.Equal(0, store.AssignPendingSpecialtyConversations());
    }
    [Fact] public void SemNinguemParaReceberAVarreduraNaoRecarregaTudoACadaVolta() {
        // Nov/2026, CPU em produção: de madrugada, com conversa esperando setor e ninguém conectado, cada volta de 500 ms
        // desserializava todas as conversas duas vezes. Agora só tenta de novo quando algo de que a distribuição depende muda.
        Connect("caio"); var first = Choose(); Choose(); Assert.Null(first.AgentId);
        var antes = store.TentativasCompletasDeDistribuicao;
        for (var i = 0; i < 5; i++) Assert.Equal(0, store.AssignPendingSpecialtyConversations());
        Assert.Equal(antes + 1, store.TentativasCompletasDeDistribuicao);
        Profile("bia", p => p.MaxOpenConversations = 1); Connect("bia");
        Assert.Equal(1, store.AssignPendingSpecialtyConversations());
        Assert.Equal(0, store.AssignPendingSpecialtyConversations()); Assert.Equal(0, store.AssignPendingSpecialtyConversations());
        var tentativas = store.TentativasCompletasDeDistribuicao;
        var dela = store.List().Single(c => c.AgentId == "bia"); store.Change(dela.Id, "bia", "close", new(dela.Version, null, null));
        Assert.Equal(1, store.AssignPendingSpecialtyConversations()); // fechar libera vaga: a assinatura mudou e ela recebe a outra
        Assert.Equal(tentativas + 1, store.TentativasCompletasDeDistribuicao);
        Assert.Equal(0, store.AssignPendingSpecialtyConversations()); // ninguém mais esperando: nem a assinatura é calculada
        Assert.Equal(tentativas + 1, store.TentativasCompletasDeDistribuicao);
    }
    [Fact] public void ReturningPreferredOwnerDoesNotStealConversationFromCover() {
        Connect("bia"); var c = Choose(); Assert.Equal("bia", c.AgentId); Connect("ana");
        Assert.Equal(0, store.AssignPendingSpecialtyConversations()); Assert.Equal("bia", store.Get(c.Id).AgentId);
    }
    [Fact] public void PendingBatchHonorsCapacityAndResumesAfterAnotherPatientIsClosed() {
        var first = Choose(); Choose(); Choose(); Profile("bia", p => p.MaxOpenConversations = 1); Connect("bia");
        Assert.Equal(1, store.AssignPendingSpecialtyConversations()); Assert.Single(store.List().Where(c => c.AgentId == "bia"));
        Assert.Equal(0, store.AssignPendingSpecialtyConversations());
        var assigned = store.List().Single(c => c.AgentId == "bia");
        store.Change(assigned.Id, "bia", "close", new(assigned.Version, null, null));
        Assert.Equal(1, store.AssignPendingSpecialtyConversations());
        Assert.Single(store.List().Where(c => !c.Closed && c.AgentId == "bia"));
        Assert.Contains(store.List(), c => c.AgentId is null);
    }
    [Fact] public void InvalidCoverAndDuplicateTimeOffAreRejectedWithoutChangingConfig() {
        var config = store.FlowConfig(); config.Options[0] = config.Options[0] with { CoverAgentIds = ["missing"] };
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveFlow(config, "ana", workspace)).Status);
        Assert.Equal(new[] { "bia" }, store.FlowConfig().Options[0].CoverAgentIds);
        var p = workspace.Team().Single(p => p.Id == "ana"); var day = ReceptionSchedule.LocalDate(clock.GetUtcNow()); p.DaysOff = [day, day];
        Assert.Equal(400, Assert.Throws<CrmException>(() => workspace.SaveTeam(p, "ana")).Status); Assert.Empty(workspace.Team().Single(p => p.Id == "ana").DaysOff);
    }
    [Fact] public void TimeOffUsesBrasiliaDateAcrossUtcMidnight() {
        Assert.Equal(new DateOnly(2026, 9, 30), ReceptionSchedule.LocalDate(DateTimeOffset.Parse("2026-10-01T01:00:00Z")));
        Assert.Equal(new DateOnly(2026, 10, 1), ReceptionSchedule.LocalDate(DateTimeOffset.Parse("2026-10-01T03:00:00Z")));
    }
    sealed class NoSend : IMessageSender { public Task<SendResult> Send(Conversation c, Message m) => throw new InvalidOperationException("No provider send expected."); }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
