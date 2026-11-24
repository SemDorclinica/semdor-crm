using Clinica.Crm;
using Xunit;

// Fixtures clean SQLite's process-wide connection pool when deleting their temp files.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Clinica.Crm.Tests;

public sealed class WorkspaceTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-features-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    public WorkspaceTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir,"test.db"), Agents = [new("ana","Ana"),new("bia","Bia")], Inboxes = [new("sender","Número de teste")] };
        store = new(settings); workspace = new(settings);
    }
    Incoming Input(string id, string phone="5511999990001", string text="Quero agendar", DateTimeOffset? at=null) => new(id,"sender",phone,"Contato de teste",text,"TEXT",at??DateTimeOffset.UtcNow);
    Conversation Claimed(DateTimeOffset? at=null)
    {
        store.Receive([Input("first",at:at)]); var c = store.List().Single();
        return store.Change(c.Id,"ana","claim",new(c.Version,null,null));
    }
    [Fact] public void NotesArePrivateIdempotentAndPreservedAcrossTransfer()
    {
        var c=Claimed(); var input=new InternalNote(c.Version,Guid.NewGuid().ToString(),"Ligar amanhã");
        c=store.AddNote(c.Id,"ana",input); Assert.Single(c.Messages); Assert.Single(c.Notes);
        Assert.Single(store.AddNote(c.Id,"ana",input).Notes);
        Assert.Throws<CrmException>(()=>store.AddNote(c.Id,"bia",input));
        c=store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Agendamento"));
        Assert.Single(c.Notes); Assert.Equal(2, store.AddNote(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Todos escrevem (nov/2026)")).Notes.Count);
    }
    [Fact] public void ReopeningRetainsHistoryAndCannotResetWhatsAppWindow()
    {
        var c=Claimed(DateTimeOffset.UtcNow.AddHours(-25));var last=c.LastIncoming;
        c=store.Change(c.Id,"ana","close",new(c.Version,null,null));Assert.NotNull(c.ClosedAt);
        Assert.Throws<CrmException>(()=>store.Change(c.Id,"bia","reopen",new(c.Version-1,null,null)));
        c=store.Change(c.Id,"bia","reopen",new(c.Version,null,null));Assert.Equal("bia",c.AgentId);Assert.False(c.Closed);Assert.Null(c.ClosedAt);Assert.Single(c.Messages);Assert.Equal(last,c.LastIncoming);
        Assert.Throws<CrmException>(()=>store.Reserve(c.Id,"bia",new(c.Version,Guid.NewGuid().ToString(),"Fora da janela")));
    }
    [Fact] public void SharedContactUpdateSurvivesRestartAndStaleVersionCannotOverwrite()
    {
        store.Receive([Input("first")]);var p=workspace.Contacts(store.List()).Single();p.Tags=["Retorno","retorno"];p.Campaign="Indicação";p.OwnerId="ana";
        p=workspace.SaveContact(p,"ana",store.List());Assert.Single(p.Tags);
        var saved=new WorkspaceStore(settings).Contacts(store.List()).Single();Assert.Equal("Indicação",saved.Campaign);Assert.Single(saved.Audit);
        saved.Version=0;saved.Name="Sobrescrever";Assert.Throws<CrmException>(()=>workspace.SaveContact(saved,"bia",store.List()));
        Assert.Equal("Contato de teste",workspace.Contacts(store.List()).Single().Name);
    }
    [Fact] public void TaskCompletionAndQuickReplyArchivalAreVersionCheckedAndReversible()
    {
        var c=Claimed();var task=workspace.SaveTask(new(){Id=Guid.NewGuid().ToString(),Title="Retorno",AgentId="ana",ConversationId=c.Id,DueAt=DateTimeOffset.UtcNow.AddHours(1),Priority="Alta"},"ana",store);
        var oldVersion=task.Version;task.Done=true;task=workspace.SaveTask(task,"bia",store);Assert.True(workspace.List<CrmTask>("task").Single().Done);
        task.Version=oldVersion;Assert.Throws<CrmException>(()=>workspace.SaveTask(task,"ana",store));
        var quick=workspace.SaveQuickReply(new(){Id=Guid.NewGuid().ToString(),Title="Boas-vindas",Text="Olá, {{nome}}"},"ana");quick.Archived=true;quick=workspace.SaveQuickReply(quick,"ana");quick.Archived=false;workspace.SaveQuickReply(quick,"bia");Assert.False(workspace.List<QuickReply>("quick").Single().Archived);
    }
    RoutingRule Rule(string name,int order,string queue,string assignment="queue",bool enabled=true) => new(){Id=Guid.NewGuid().ToString(),Name=name,Keywords=["agendar"],Order=order,Queue=queue,Assignment=assignment,Enabled=enabled};
    [Fact] public void FirstEnabledMatchingRuleRoutesOnlyNewOrReopenedConversations()
    {
        workspace.SaveRule(Rule("Pausada",1,"Financeiro",enabled:false),"ana");
        workspace.SaveRule(Rule("Agendamento",2,"Agendamento"),"ana");
        workspace.SaveRule(Rule("Posterior",3,"Financeiro"),"ana");
        Assert.Equal(1,store.Receive([Input("first")]));var c=store.List().Single();Assert.Equal("Agendamento",c.Queue);Assert.Single(c.Audit);
        Assert.Equal(0,store.Receive([Input("first")]));c=store.Change(c.Id,"ana","claim",new(c.Version,null,null));
        c=store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Recepção"));store.Receive([Input("second")]);c=store.Get(c.Id);Assert.Equal("Recepção",c.Queue);Assert.Equal("bia",c.AgentId);
        c=store.Change(c.Id,"bia","close",new(c.Version,null,null));store.Receive([Input("third")]);c=store.Get(c.Id);Assert.Equal("Agendamento",c.Queue);Assert.Null(c.AgentId);Assert.Equal(3,c.Messages.Count);
    }
    [Fact] public void BalancedRoutingUsesUpdatedWorkloadWithinTheSameBatch()
    {
        var sessions = new ReceptionSessions(settings); foreach (var actor in settings.Agents) { var id = sessions.Start(actor.Id); sessions.Touch(id, actor.Id); }
        workspace.SaveRule(Rule("Distribuição",1,"Recepção","balanced"),"ana");
        store.Receive([Input("a","5511999990001"),Input("b","5511999990002")]);
        Assert.Equal(2,store.List().Select(c=>c.AgentId).Distinct().Count());
        Assert.All(store.List(),c=>Assert.Contains(c.AgentId,new[]{"ana","bia"}));
    }
    [Fact] public void InvalidRoutingTaskAndContactInputsAreRejectedWithoutPersistence()
    {
        var rule=Rule("Inválida",1,"Recepção","agent");rule.AgentId="missing";
        Assert.Throws<CrmException>(()=>workspace.SaveRule(rule,"ana"));Assert.Empty(workspace.List<RoutingRule>("rule"));
        Assert.Throws<CrmException>(()=>workspace.SaveTask(new(){Id=Guid.NewGuid().ToString(),Title="Tarefa",AgentId="ana",DueAt=DateTimeOffset.UtcNow,ConversationId="missing"},"ana",store));Assert.Empty(workspace.List<CrmTask>("task"));
        Assert.Throws<CrmException>(()=>workspace.SaveContact(new(){Name="Teste",Phone="5511999990001",OwnerId="missing"},"ana",[]));Assert.Empty(workspace.List<ContactCard>("contact"));
    }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
