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
        Assert.Throws<CrmException>(()=>store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Não autorizado")));
        Assert.True(store.Reserve(c.Id,"bia",new(c.Version,Guid.NewGuid().ToString(),"Vamos agendar.")).Created);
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
    [Fact] public void ProviderFormatAcceptsCompactTimezoneAndUserIdWithoutPhone()
    {
        using var json=JsonDocument.Parse("""{"results":[{"from":"AR.123456","to":"447860088970","integrationType":"WHATSAPP","receivedAt":"2026-01-01T12:00:00.000+0000","messageId":"wamid-1","message":{"type":"TEXT","text":"Olá"},"contact":{"name":"Exemplo"}}]}""");
        var item=Webhooks.ParseIncoming(json.RootElement).Single();Assert.Equal("AR.123456",item.Contact);Assert.Equal(TimeSpan.Zero,item.At.Offset);
    }
    [Fact] public async Task ProviderTimeoutRemainsUncertainWithoutRetry()
    {
        var handler=new Handler(_=>throw new TaskCanceledException());
        var sender=new InfobipSender(new Settings{SendEnabled=true,TestRecipient="contact",BaseUrl="https://test.api.infobip.com",ApiKey="fake"},new HttpClient(handler));
        var result=await sender.Send(new Conversation{Contact="contact",Sender="sender"},new Message{Id="id",Text="Teste"});
        Assert.Equal("uncertain",result.Status);Assert.Equal(1,handler.Calls);
    }
    [Fact] public async Task DemoDoesNotCallProviderAndAcceptedIsNotDelivered()
    {
        var handler=new Handler(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"messageId":"id","status":{"groupName":"PENDING"}}""",Encoding.UTF8,"application/json")});
        var demo=new InfobipSender(settings,new HttpClient(handler));Assert.Equal("simulated",(await demo.Send(new(),new())).Status);Assert.Equal(0,handler.Calls);
        var real=new InfobipSender(new Settings{SendEnabled=true,TestRecipient="contact",BaseUrl="https://test.api.infobip.com",ApiKey="fake"},new HttpClient(handler));
        Assert.Equal("accepted",(await real.Send(new Conversation{Contact="contact"},new Message{Id="id"})).Status);
    }
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> response) : HttpMessageHandler
    { public int Calls; protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Calls++;return Task.FromResult(response(request));} }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
