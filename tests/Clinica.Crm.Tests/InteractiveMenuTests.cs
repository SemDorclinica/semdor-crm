using Clinica.Crm;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class InteractiveMenuTests : IDisposable
{
    readonly string dir=Path.Combine(Path.GetTempPath(),"crm-buttons-"+Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public InteractiveMenuTests(){Directory.CreateDirectory(dir);settings=new(){Demo=true,Database=Path.Combine(dir,"test.db"),Agents=[new("ana","Ana"),new("bia","Bia")],Inboxes=[new("sender","WhatsApp")]};store=new(settings);workspace=new(settings);}
    void Configure(int count=3,bool interactive=true){var c=store.FlowConfig();c.MenuEnabled=true;c.InteractiveMenuEnabled=interactive;c.Greeting="Olá! Escolha uma opção.";c.Options=Enumerable.Range(1,count).Select(i=>new MenuOption(i.ToString(),"Opção "+i,"Agendamento",null,"")).ToArray();store.SaveFlow(c,"ana",workspace);}
    Incoming Input(string text,string contact="5511999990001")=>new(Guid.NewGuid().ToString(),"sender",contact,"Pessoa fictícia",text,"TEXT",DateTimeOffset.UtcNow);
    async Task SendMenu(){var worker=new ClinicFlowWorker(store,new NoClinic(),new DemoSender(),new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);}
    [Fact] public async Task InteractiveMenuRemainsBlockedOutsideSession(){Configure();store.Receive([Input("Olá")]);var job=store.Jobs().Single();var c=store.List().Single();using var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+settings.Database);db.Open();using var command=db.CreateCommand();c.LastIncoming=DateTimeOffset.UtcNow.AddHours(-25);command.CommandText="UPDATE conversations SET data=$d WHERE id=$i";command.Parameters.AddWithValue("$d",JsonSerializer.Serialize(c));command.Parameters.AddWithValue("$i",c.Id);command.ExecuteNonQuery();await SendMenu();Assert.Equal("blocked",store.Jobs().Single().State);Assert.Single(store.Get(c.Id).Messages);}
    [Fact] public void StopBlocksMarketingTemplatesButPreservesRequestedService(){store.Receive([Input("PARAR")]);var c=store.List().Single();c=store.Change(c.Id,"ana","claim",new(c.Version,null,null));var template=new TemplateSelection("campanha","pt_BR",["Pessoa"]);var input=new Reply(c.Version,Guid.NewGuid().ToString(),"",Template:template);var blocked=Assert.Throws<CrmException>(()=>store.Reserve(c.Id,"ana",input,new(){Type="TEMPLATE",Text="Convite",Template=template,TemplateCategory="MARKETING"}));Assert.Equal(409,blocked.Status);Assert.True(store.Reserve(c.Id,"ana",input with {Id=Guid.NewGuid().ToString()},new(){Type="TEMPLATE",Text="Agendamento solicitado",Template=template,TemplateCategory="UTILITY"}).Created);}
    sealed class Capture:HttpMessageHandler{public string Url="",Body="";protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){Url=r.RequestUri!.ToString();Body=await r.Content!.ReadAsStringAsync(ct);return new(HttpStatusCode.OK){Content=new StringContent("{\"messageId\":\"message\",\"status\":{\"groupName\":\"PENDING\"}}",Encoding.UTF8,"application/json")};}}
    sealed class DemoSender:IMessageSender{public Task<SendResult> Send(Conversation c,Message m)=>Task.FromResult(new SendResult("simulated"));}
    sealed class NoClinic:IClinicConnector{public bool Configured=>false;public Task<Clinica.Crm.Contracts.ClinicSnapshot> Snapshot(CancellationToken ct)=>throw new NotSupportedException();public Task<Clinica.Crm.Contracts.ClinicDecisionResult> Decide(Clinica.Crm.Contracts.ClinicDecision c,CancellationToken ct)=>throw new NotSupportedException();}
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
