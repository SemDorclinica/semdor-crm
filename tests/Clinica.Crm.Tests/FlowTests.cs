using System.Net;
using System.Text;
using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class FlowTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-tests-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    public FlowTests()
    {
        Directory.CreateDirectory(dir);
        settings = new Settings { Demo = true, Database = Path.Combine(dir,"test.db"), Agents = [new("ana","Ana"),new("bia","Bia")], Inboxes=[new("sender1","Recepção"),new("sender2","Agendamento")] };
        store = new Store(settings);
    }
    Incoming Input(string id="msg1", string sender="sender1", DateTimeOffset? at=null) => new(id,sender,"contact","Pessoa de teste","Olá","TEXT",at??DateTimeOffset.UtcNow);
    Conversation Create() { store.Receive([Input()]); return store.List().Single(); }
    Conversation Claim() { var c=Create();return store.Change(c.Id,"ana","claim",new(c.Version,null,null)); }
    [Fact] public void DuplicateWebhookAndTwoNumbersAreIndependent()
    {
        Assert.Equal(1,store.Receive([Input()]));Assert.Equal(0,store.Receive([Input()]));
        Assert.Equal(1,store.Receive([Input(sender:"sender2")]));Assert.Equal(2,store.List().Count);
        Assert.All(store.List(),c=>Assert.Single(c.Messages));
    }
    [Fact] public async Task OnlyOneAgentCanClaimVersion()
    {
        var c=Create();
        var attempts=await Task.WhenAll(new[]{"ana","bia"}.Select(a=>Task.Run(()=>{
            try{store.Change(c.Id,a,"claim",new(c.Version,null,null));return true;}catch(CrmException e){Assert.Equal(409,e.Status);return false;}
        })));
        Assert.Single(attempts.Where(a=>a));
    }
    [Fact] public void TransferPreservesHistoryAndRemovesPreviousOwnersWriteAccess()
    {
        var c=Claim();var r=store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Olá, podemos ajudar."));
        store.Complete(c.Id,r.Message.Id,new("simulated"));c=store.Get(c.Id);
        c=store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Agendamento"));
        Assert.Equal(2,c.Messages.Count);Assert.Equal("bia",c.AgentId);
        Assert.Contains("Recepção / Ana para Agendamento / Bia",c.Audit.Last().Action);
        // Todos escrevem (nov/2026): quem transferiu ainda responde; a conversa continua com quem recebeu.
        var r2=store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Complemento de quem transferiu."));Assert.True(r2.Created);Assert.Equal("bia",store.Get(c.Id).AgentId);
        store.Complete(c.Id,r2.Message.Id,new("simulated"));c=store.Get(c.Id);
        // A trava da conversa (dez/2026, TravaDaConversa.cs): quem enviou por último (Ana) segura a conversa por 15 min, e
        // transferir não passa a trava — ninguém fura. Quem recebeu lê e deixa nota; responde quando a trava vencer.
        var travada=Assert.Throws<CrmException>(()=>store.Reserve(c.Id,"bia",new(c.Version,Guid.NewGuid().ToString(),"Vamos agendar.")));
        Assert.Equal((409,TravaDaConversa.Codigo),(travada.Status,(travada.Corpo as Clinica.Crm.Contracts.AppLockedError)?.Code));
    }
    [Fact] public void RepeatedSendIdDoesNotReserveAgain()
    {
        var c=Claim();var input=new Reply(c.Version,Guid.NewGuid().ToString(),"Resposta");
        Assert.True(store.Reserve(c.Id,"ana",input).Created);Assert.False(store.Reserve(c.Id,"ana",input).Created);
        Assert.Throws<CrmException>(()=>store.Reserve(c.Id,"ana",input with {Text="Outro texto"}));
    }
    [Fact] public void ExpiredWindowBlocksFreeform()
    {
        store.Receive([Input(at:DateTimeOffset.UtcNow.AddHours(-25))]);var c=store.List().Single();
        c=store.Change(c.Id,"ana","claim",new(c.Version,null,null));
        Assert.Throws<CrmException>(()=>store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Fora da janela")));
    }
    [Fact] public void ReceiptBeforeSendResponseCannotRegressAndReopenPreservesMessages()
    {
        var c=Claim();var r=store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Teste"));
        store.Receipts([new(r.Message.Id,"seen")]);store.Complete(c.Id,r.Message.Id,new("accepted"));
        store.Receipts([new(r.Message.Id,"delivered"),new(r.Message.Id,"failed")]);
        c=store.Get(c.Id);Assert.Equal("seen",c.Messages.Last().Status);
        store.Change(c.Id,"ana","close",new(c.Version,null,null));store.Receive([Input("msg2")]);
        c=store.Get(c.Id);Assert.False(c.Closed);Assert.Null(c.AgentId);Assert.Equal(3,c.Messages.Count);
    }
    [Fact] public void InvalidBatchRollsBackAndStateSurvivesRestart()
    {
        Assert.Throws<CrmException>(()=>store.Receive([Input(),Input("msg2","unknown")]));Assert.Empty(store.List());
        var c=Claim();var r=store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Teste"));
        var restarted=new Store(settings);Assert.Equal("uncertain",restarted.Get(c.Id).Messages.Last().Status);
        Assert.False(restarted.Reserve(c.Id,"ana",new(c.Version,r.Message.Id,"Teste")).Created);
    }
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> response) : HttpMessageHandler
    { public int Calls; protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Calls++;return Task.FromResult(response(request));} }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
