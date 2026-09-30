using Clinica.Crm;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ServiceMetricsTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-metrics-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-09-29T12:00:00Z");
    static readonly Agent[] Agents = [new("ana","Ana"),new("bia","Bia")];
    public ServiceMetricsTests() {
        Directory.CreateDirectory(dir); settings = new() { Demo=true,Database=Path.Combine(dir,"crm.db"),Agents=Agents,Inboxes=[new("sender","WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    static Message Incoming(double minutes=0) => new() { Id=Guid.NewGuid().ToString(),Direction="in",At=Start.AddMinutes(minutes) };
    static Message Out(double minutes,string? actor="ana",string status="simulated") => new() { Id=Guid.NewGuid().ToString(),Direction="out",At=Start.AddMinutes(minutes),AgentId=actor,Status=status };
    [Fact] public void FirstHumanReplyMustFollowAnIncomingAndIsChosenByTimeNotAppendOrder() {
        var c = new Conversation { Messages=[Out(-1),Incoming(),Out(5),Out(2,null),Out(1,"automation"),Out(3,"ana","failed"),Out(4,"bia")],ServiceClock=new(){Starts=[new(Start,"Recepção")]} };
        var m=Assert.Single(ServiceMetrics.Calculate(c,Agents)); Assert.Equal("bia",m.FirstReplyAgentId);Assert.Equal(Start.AddMinutes(4),m.FirstReplyAt);
        Assert.Equal(240d,m.ReceptionResponseSeconds);Assert.Equal(240d,m.PatientResponseSeconds);
    }
    [Theory][InlineData("failed")][InlineData("uncertain")][InlineData("sending")]
    public void UnconfirmedRepliesCannotClearWaitOrCountAsFirstResponse(string status) {
        var c=new Conversation{Messages=[Incoming(),Out(1,status:status)],ServiceClock=new(){Starts=[new(Start,"Recepção")]}};
        var m=Assert.Single(ServiceMetrics.Calculate(c,Agents));Assert.Null(m.FirstReplyAt);Assert.Null(m.ReceptionResponseSeconds);Assert.Equal(Start,Store.WaitingSince(c));
    }
    [Fact] public void HumanQueueAndPatientTimeAreSeparateAndLaterMessagesDoNotResetWait() {
        var c=new Conversation{AttendanceMode="waiting-human",Messages=[Incoming(),Out(1,"automation"),Incoming(8)],ServiceClock=new(){Starts=[new(Start.AddMinutes(5),"Recepção")]}};
        Assert.Equal(Start.AddMinutes(5),Store.WaitingSince(c));c.Messages.Add(Out(10));
        var m=Assert.Single(ServiceMetrics.Calculate(c,Agents));Assert.Equal(300d,m.ReceptionResponseSeconds);Assert.Equal(600d,m.PatientResponseSeconds);Assert.Null(Store.WaitingSince(c));
        c.Messages.Add(Incoming(12));c.Messages.Add(Incoming(14));Assert.Equal(Start.AddMinutes(12),Store.WaitingSince(c));
    }
    [Fact] public void LegacyHistoryWithoutAQueueClockIsExcludedFromReceptionAverage() {
        var c=new Conversation{Messages=[Incoming(),Out(5)]};var m=Assert.Single(ServiceMetrics.Calculate(c,Agents));
        Assert.Equal(300d,m.PatientResponseSeconds);Assert.Null(m.ReceptionResponseSeconds);Assert.Null(m.HumanReadyAt);
    }
    [Fact] public void HumanReplyBeforeIncomingAndAnIncomingInTheFutureAreNotAResponsePair() {
        var c=new Conversation{Messages=[Out(1),Incoming(2)]};Assert.Null(Assert.Single(ServiceMetrics.Calculate(c,Agents)).FirstReplyAt);
    }
    [Fact] public void FirstResponderKeepsAttributionAfterTransferAndQueueClockIsNotReset() {
        Receive("first");var c=Claim();var wait=Store.WaitingSince(c);Reply(c);
        c=store.Get(c.Id);c=store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Agendamento"));
        var m=Assert.Single(store.Metrics(c));Assert.Equal("bia",m.AgentId);Assert.Equal("ana",m.FirstReplyAgentId);Assert.Equal(wait,m.HumanReadyAt);Assert.Equal("Agendamento",m.Queue);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void ReopeningKeepsClosedMetricsAndNewCycleStartsWithoutAnOldReply(bool legacy) {
        Receive("first");var c=Claim();Reply(c);c=store.Get(c.Id);
        c=legacy?store.Change(c.Id,"ana","close",new(c.Version,null,null)):store.CloseService(c.Id,"ana",new(c.Version,"information","Dúvida administrativa respondida."));
        var closed=Assert.Single(store.Metrics(c));Assert.True(closed.Closed);Assert.Equal("Recepção",closed.Queue);
        c=store.Change(c.Id,"ana","reopen",new(c.Version,null,null));Assert.Null(Store.WaitingSince(c));
        Receive("second");c=store.Get(c.Id);var rows=store.Metrics(c);Assert.Equal(2,rows.Length);Assert.True(rows[0].Closed);Assert.Equal(closed,rows[0]);
        Assert.False(rows[1].Closed);Assert.Null(rows[1].FirstReplyAt);Assert.Equal(c.Messages.Last().At,rows[1].FirstIncomingAt);Assert.Equal(rows[1].FirstIncomingAt,Store.WaitingSince(c));
        Reply(c);rows=store.Metrics(new Store(settings).Get(c.Id));Assert.Equal("ana",rows[1].FirstReplyAgentId);Assert.NotNull(rows[1].ReceptionResponseSeconds);
    }
    [Fact] public void LateReceiptsUpdateTheOriginalCycleAndFailureRemovesItsResponse() {
        Receive("first");var c=Claim();var id=Reply(c,"uncertain");c=store.Get(c.Id);
        c=store.CloseService(c.Id,"ana",new(c.Version,"information","Resposta aguardando confirmação."));
        c=store.Change(c.Id,"ana","reopen",new(c.Version,null,null));Receive("second");store.Receipts([new(id,"delivered")]);
        var rows=store.Metrics(store.Get(c.Id));Assert.Equal("delivered",rows[0].FirstReplyStatus);Assert.Null(rows[1].FirstReplyAt);
        // A late failure on an accepted first response must not create a fabricated successful metric.
        var failed=new Conversation{Messages=[Incoming(),Out(1,status:"failed")],ServiceClock=new(){Starts=[new(Start,"Recepção")]}};
        Assert.Null(Assert.Single(ServiceMetrics.Calculate(failed,Agents)).ReceptionResponseSeconds);
    }
    [Fact] public void ClosedHistoricalQueueIsNotBorrowedFromTodaysQueue() {
        var at=Start.AddMinutes(5);var c=new Conversation{Queue="Financeiro",AgentId="bia",Messages=[Incoming(),Out(1),Incoming(6)],Resolutions=[new("information","Resumo","ana",at,null)]};
        var rows=ServiceMetrics.Calculate(c,Agents);Assert.Null(rows[0].Queue);Assert.Equal("ana",rows[0].AgentId);Assert.Equal("Financeiro",rows[1].Queue);
    }
    [Fact] public void ExistingLegacyCloseAuditAndClosedAtAreOneCycle() {
        var c=new Conversation{Closed=true,ClosedAt=Start.AddMinutes(5),Messages=[Incoming(),Out(1)],Audit=[new(Start.AddMinutes(5).AddMilliseconds(1),"Ana","Encerrou o atendimento")]};
        Assert.Single(ServiceMetrics.Calculate(c,Agents));
    }
    [Fact] public void MenuSelectionRecordsWaitAtHandoffAndRestartPreservesTheClock() {
        var flow=store.FlowConfig();flow.MenuEnabled=true;flow.Options=[new("1","Acupuntura","Recepção",null,"Acupuntura")];store.SaveFlow(flow,"ana",workspace);
        Receive("first");var c=store.List().Single();Assert.NotNull(c.Menu);Assert.Null(Store.WaitingSince(c));
        var job=store.Jobs().Single();store.TakeFlowJob(job.Id);var reserved=store.ReserveFlowMessage(job,new(){Text=job.Text,Interactive=job.Interactive});
        store.Complete(c.Id,reserved.Message.Id,new("simulated"));store.FinishJob(job.Id,"simulated","Fictício");
        var before=DateTimeOffset.UtcNow;store.Receive([new("choice","sender",c.Contact,c.Name,"1","TEXT",DateTimeOffset.UtcNow)]);c=store.Get(c.Id);
        var start=Assert.Single(c.ServiceClock.Starts);Assert.InRange(start.At,before,DateTimeOffset.UtcNow);Assert.Equal(start.At,Store.WaitingSince(c));
        c=store.TakeHuman(c.Id,"ana",c.Version);Assert.Equal(start.At,Store.WaitingSince(c));Reply(c);
        c=new Store(settings).Get(c.Id);Assert.Equal(start.At,Assert.Single(store.Metrics(c)).HumanReadyAt);Assert.Null(Store.WaitingSince(c));
    }
    [Fact] public void ReturningFromAutomationUsesTheLatestHandoffBeforeTheFirstHumanReply() {
        var c=new Conversation{Messages=[Incoming(),Out(8)],ServiceClock=new(){Starts=[new(Start.AddMinutes(1),"Recepção"),new(Start.AddMinutes(7),"Recepção")]}};
        Assert.Equal(60d,Assert.Single(ServiceMetrics.Calculate(c,Agents)).ReceptionResponseSeconds);
    }
    [Fact] public void WorkspaceClockSurvivesAConversationRewriteThatDoesNotKnowNewMetadata() {
        Receive("first");var c=Claim();var original=c.ServiceClock.Starts.Single();
        Assert.DoesNotContain("ServiceClock",JsonSerializer.Serialize(c));
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+settings.Database)){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="UPDATE conversations SET data=$data WHERE id=$id";
            cmd.Parameters.AddWithValue("$id",c.Id);cmd.Parameters.AddWithValue("$data",JsonSerializer.Serialize(c));cmd.ExecuteNonQuery();
        }
        Assert.Equal(original,new Store(settings).Get(c.Id).ServiceClock.Starts.Single());
    }
    [Fact] public void NewIncomingDoesNotResetAnOlderPendingWaitWithoutRecordedClockMetadata() {
        store.Receive([new("legacy-question","sender","5511999990001","Pessoa fictícia","Como consultar horários?","TEXT",DateTimeOffset.UtcNow.AddMinutes(-20))]);
        var c=store.List().Single();var original=Store.WaitingSince(c);
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+settings.Database)){
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText="DELETE FROM workspace WHERE kind='service-clock'";cmd.ExecuteNonQuery();
        }
        Receive("new-incoming");c=store.Get(c.Id);Assert.Empty(c.ServiceClock.Starts);Assert.Equal(original,Store.WaitingSince(c));
    }
    void Receive(string id) => store.Receive([new(id,"sender","5511999990001","Pessoa fictícia","Como consultar horários?","TEXT",DateTimeOffset.UtcNow)]);
    Conversation Claim(){var c=store.List().Single();return store.TakeHuman(c.Id,"ana",c.Version);}
    string Reply(Conversation c,string status="simulated"){var reply=new Reply(c.Version,Guid.NewGuid().ToString(),"A recepção confirma a disponibilidade.");store.Reserve(c.Id,"ana",reply);store.Complete(c.Id,reply.Id,new(status));return reply.Id;}
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
