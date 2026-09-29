using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ServiceWorkflowTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "crm-workflow-"+Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    public ServiceWorkflowTests()
    {
        Directory.CreateDirectory(directory);
        settings=new(){Demo=true,Database=Path.Combine(directory,"crm.db"),Agents=[new("ana","Ana"),new("bia","Bia")],Inboxes=[new("5511000000001","Teste")]};
        store=new(settings);workspace=new(settings);
    }
    Conversation Owned()
    {
        store.Receive([new("incoming",settings.Inboxes[0].Sender,"5511999990001","Exemplo","Olá","TEXT",DateTimeOffset.UtcNow.AddMinutes(-30))]);
        var c=store.List().Single();return store.Change(c.Id,"ana","claim",new(c.Version,null,null));
    }
    [Fact] public void FollowupAndClosureAreAtomicAndVersionPreventsDuplicateTasks()
    {
        var c=Owned();var input=new ServiceClose(c.Version,"followup","Aguardando horários solicitados","Consultar horários",DateTimeOffset.UtcNow.AddHours(2),"bia");
        var closed=store.CloseService(c.Id,"ana",input);
        Assert.True(closed.Closed);Assert.Equal(c.Stage,closed.Stage);
        var result=Assert.Single(closed.Resolutions);var task=Assert.Single(workspace.List<CrmTask>("task"));
        Assert.Equal(result.TaskId,task.Id);Assert.Equal(c.Id,task.ConversationId);Assert.Equal("bia",task.AgentId);
        Assert.Throws<CrmException>(()=>store.CloseService(c.Id,"ana",input));Assert.Single(workspace.List<CrmTask>("task"));
    }
    [Fact] public void InvalidFollowupLeavesConversationOpenAndCreatesNoTask()
    {
        var c=Owned();
        foreach(var input in new[]{new ServiceClose(c.Version,"followup","Resumo válido"),new(c.Version,"followup","Resumo válido","Ligar para o paciente",DateTimeOffset.UtcNow.AddDays(-1),"bia"),new(c.Version,"invalid","Resumo válido"),new(c.Version,"resolved","")})
            Assert.Throws<CrmException>(()=>store.CloseService(c.Id,"ana",input));
        Assert.False(store.Get(c.Id).Closed);Assert.Empty(workspace.List<CrmTask>("task"));Assert.Empty(store.Get(c.Id).Resolutions);
    }
    [Fact] public void OnlyOwnerCanCloseAndFollowupRequiresEligibleAssignee()
    {
        var c=Owned();Assert.Throws<CrmException>(()=>store.CloseService(c.Id,"bia",new(c.Version,"resolved","Solicitação resolvida")));
        var p=workspace.Team().Single(t=>t.Id=="bia");p.Queues=["Financeiro"];workspace.SaveTeam(p,"ana");
        Assert.Throws<CrmException>(()=>store.CloseService(c.Id,"ana",new(c.Version,"followup","Resumo válido","Consultar horários",DateTimeOffset.UtcNow.AddHours(1),"bia")));
        Assert.Empty(workspace.List<CrmTask>("task"));
    }
    [Fact] public void ResolutionSurvivesReopeningAndNewCycleWaitStartsAfterClosure()
    {
        var c=Owned();var closed=store.CloseService(c.Id,"ana",new(c.Version,"resolved","Dúvida respondida"));
        Assert.Null(Store.WaitingSince(closed));
        var reopened=store.Change(c.Id,"ana","reopen",new(closed.Version,null,null));
        Assert.Single(reopened.Resolutions);Assert.Null(Store.WaitingSince(reopened));
        var at=DateTimeOffset.UtcNow.AddSeconds(1);
        store.Receive([new("next-cycle",c.Sender,c.Contact,c.Name,"Outra dúvida","TEXT",at)]);
        Assert.Equal(at,Store.WaitingSince(store.Get(c.Id)));
    }
    [Fact] public void RobotFailedMessagesAndNotesDoNotClearHumanWait()
    {
        var start=DateTimeOffset.UtcNow.AddHours(-1);
        var c=new Conversation{Messages=[new(){Direction="in",At=start},new(){Direction="out",AgentId="automation",Status="accepted",At=start.AddMinutes(1)},new(){Direction="out",AgentId="ana",Status="failed",At=start.AddMinutes(2)}],Notes=[new("n","Nota","ana",start.AddMinutes(3))]};
        Assert.Equal(start,Store.WaitingSince(c));
        c.Messages.Add(new(){Direction="out",AgentId="ana",Status="delivered",At=start.AddMinutes(5)});
        Assert.Null(Store.WaitingSince(c));
        c.Messages.Add(new(){Direction="in",At=start.AddMinutes(7)});c.Messages.Add(new(){Direction="in",At=start.AddMinutes(9)});
        Assert.Equal(start.AddMinutes(7),Store.WaitingSince(c));
    }
    [Fact] public void TransferKeepsContextInternalAndRejectsIneligibleDestination()
    {
        var c=Owned();var p=workspace.Team().Single(t=>t.Id=="bia");p.Queues=["Agendamento"];workspace.SaveTeam(p,"ana");
        Assert.Throws<CrmException>(()=>store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Financeiro","Precisamos de horários")));
        Assert.Empty(store.Get(c.Id).Notes);
        var moved=store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Agendamento","Paciente aguarda opções de horário."));
        Assert.Single(moved.Messages);Assert.Contains("opções",Assert.Single(moved.Notes).Text);Assert.Equal("ana",moved.Notes[0].AgentId);
    }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(directory,true);}
}
