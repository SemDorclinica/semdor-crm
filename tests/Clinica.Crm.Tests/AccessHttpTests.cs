using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class AccessHttpTests : IDisposable
{
    readonly string dir=Path.Combine(Path.GetTempPath(),"crm-access-"+Guid.NewGuid());
    readonly WebApplicationFactory<Program> factory;
    readonly Store store;
    readonly WorkspaceStore workspace;
    readonly Conversation hidden;
    readonly Conversation visible;
    public AccessHttpTests()
    {
        Directory.CreateDirectory(dir);
        var agents=new[]{new Agent("admin","Gestão"),new Agent("attendant","Recepção"),new Agent("finance","Financeiro")};
        File.WriteAllText(Path.Combine(dir,"agents.json"),JsonSerializer.Serialize(agents.Select(a=>a with{PasswordHash=new PasswordHasher<Agent>().HashPassword(a,"test-password")})));
        factory=new WebApplicationFactory<Program>().WithWebHostBuilder(b=>{b.UseEnvironment("Development");b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>{
            ["CRM_DEMO"]="false",["CRM_DATA_DIR"]=dir,["CRM_AGENTS_FILE"]=Path.Combine(dir,"agents.json"),["INFOBIP_BASE_URL"]="https://example.api.infobip.com",
            ["INFOBIP_API_KEY"]="fake-key-for-tests",["INFOBIP_WHATSAPP_SENDER"]="5511000000001",["INFOBIP_TEST_RECIPIENT"]="5511999990001",["CRM_WEBHOOK_PASSWORD"]="fake-webhook-password-32-characters"
        }));});
        using var client=factory.CreateClient();store=factory.Services.GetRequiredService<Store>();workspace=factory.Services.GetRequiredService<WorkspaceStore>();
        var p=workspace.Team().Single(t=>t.Id=="attendant");p.Queues=["Recepção"];workspace.SaveTeam(p,"admin");
        var f=workspace.Team().Single(t=>t.Id=="finance");f.Queues=["Financeiro"];workspace.SaveTeam(f,"admin");
        store.Receive([new("in1","5511000000001","5511999990001","Financeiro fictício","Pergunta privada","TEXT",DateTimeOffset.UtcNow),new("in2","5511000000001","5511999990002","Recepção fictícia","Olá","TEXT",DateTimeOffset.UtcNow)]);
        var c=store.List().Single(t=>t.Contact=="5511999990001");c=store.Change(c.Id,"admin","claim",new(c.Version,null,null));hidden=store.Change(c.Id,"admin","transfer",new(c.Version,"finance","Financeiro"));
        visible=store.List().Single(t=>t.Contact=="5511999990002");
        workspace.SaveTask(new(){Id=Guid.NewGuid().ToString(),Title="Tarefa privada",AgentId="finance",ConversationId=hidden.Id,DueAt=DateTimeOffset.UtcNow.AddDays(1)},"admin",store);
    }
    async Task<HttpClient> Client(string user)
    {
        var client=factory.CreateClient(new(){AllowAutoRedirect=false});
        async Task Token(){var s=await client.GetFromJsonAsync<JsonElement>("/api/session");client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");client.DefaultRequestHeaders.Add("X-CSRF-TOKEN",s.GetProperty("csrf").GetString());}
        await Token();(await client.PostAsJsonAsync("/api/login",new Login(user,"test-password"))).EnsureSuccessStatusCode();await Token();return client;
    }
    [Fact] public async Task ListsAndWorkspaceHideOtherQueuesButManagerSeesBoth()
    {
        using var a=await Client("attendant");var cs=await a.GetFromJsonAsync<JsonElement>("/api/conversations");Assert.Equal(1,cs.GetArrayLength());Assert.Equal(visible.Id,cs[0].GetProperty("id").GetString());
        var ws=await a.GetFromJsonAsync<JsonElement>("/api/workspace");Assert.Single(ws.GetProperty("contacts").EnumerateArray());Assert.Empty(ws.GetProperty("tasks").EnumerateArray());Assert.DoesNotContain(hidden.Contact,ws.GetRawText());
        using var admin=await Client("admin");Assert.Equal(2,(await admin.GetFromJsonAsync<JsonElement>("/api/conversations")).GetArrayLength());
    }
    [Theory]
    [InlineData("")][InlineData("/media/unknown")]
    public async Task DirectReadCannotBypassQueueVisibility(string suffix)
    {using var a=await Client("attendant");Assert.Equal(HttpStatusCode.Forbidden,(await a.GetAsync("/api/conversations/"+hidden.Id+suffix)).StatusCode);}
    [Theory]
    [InlineData("read")][InlineData("claim")][InlineData("transfer")][InlineData("close")][InlineData("reply")][InlineData("notes")][InlineData("details")][InlineData("specialty")]
    public async Task MutationsRejectKnownHiddenConversationIds(string action)
    {
        using var a=await Client("attendant");var response=await a.PostAsJsonAsync($"/api/conversations/{hidden.Id}/{action}",new{version=hidden.Version,id=Guid.NewGuid().ToString(),text="Teste",incomingCount=1,outcome="resolved",summary="Teste local",stage="Em conversa",priority="Normal",code=""});
        Assert.Equal(HttpStatusCode.Forbidden,response.StatusCode);Assert.Equal(hidden.Version,store.Get(hidden.Id).Version);
    }
    [Fact] public async Task ContactTaskAndSharedReplyWritesCheckAccess()
    {
        using var a=await Client("attendant");
        Assert.Equal(HttpStatusCode.Forbidden,(await a.PostAsJsonAsync("/api/contacts",new ContactCard{Id=WorkspaceStore.ContactId(hidden.Contact),Phone=hidden.Contact,Name="Alterado"})).StatusCode);
        var task=workspace.List<CrmTask>("task").Single();task.AgentId="attendant";task.ConversationId=null;
        Assert.Equal(HttpStatusCode.Forbidden,(await a.PostAsJsonAsync("/api/tasks",task)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await a.PostAsJsonAsync("/api/quick-replies",new QuickReply{Id=Guid.NewGuid().ToString(),Title="Teste",Text="Teste"})).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await a.PostAsJsonAsync("/api/conversations",new NewConversation(hidden.Sender,hidden.Contact,"Teste"))).StatusCode);
    }
    [Fact] public async Task ChangingQueuesRevokesReadInExistingSession()
    {
        using var a=await Client("attendant");Assert.Equal(HttpStatusCode.OK,(await a.GetAsync("/api/conversations/"+visible.Id)).StatusCode);
        var p=workspace.Team().Single(t=>t.Id=="attendant");p.Queues=["Agendamento"];workspace.SaveTeam(p,"admin");
        Assert.Equal(HttpStatusCode.Forbidden,(await a.GetAsync("/api/conversations/"+visible.Id)).StatusCode);
        Assert.Empty((await a.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());
    }
    [Fact] public async Task PrivateAttachmentsAndUploadsRespectConversationAccess()
    {
        var media=factory.Services.GetRequiredService<MediaStore>();
        using var bytes=new MemoryStream(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\nexample"));
        var attachment=await media.Save(hidden.Id,"finance","teste.pdf",bytes,CancellationToken.None);
        using var a=await Client("attendant");
        Assert.Equal(HttpStatusCode.Forbidden,(await a.GetAsync("/api/attachments/"+attachment.Id)).StatusCode);
        using var form=new MultipartFormDataContent();form.Add(new StringContent("test"),"file");
        Assert.Equal(HttpStatusCode.Forbidden,(await a.PostAsync($"/api/conversations/{hidden.Id}/attachments",form)).StatusCode);
    }
    [Fact] public async Task AgendaShowsOnlyPatientsWithAccessibleConversationsForAttendant()
    {
        store.SyncClinic(new(DateTimeOffset.UtcNow,[],[
            new(1,1,"Paciente privado",hidden.Contact,DateTimeOffset.UtcNow.AddDays(1),"A","A","Profissional","Agendado","r1",""),
            new(2,2,"Paciente acessível",visible.Contact,DateTimeOffset.UtcNow.AddDays(1),"A","A","Profissional","Agendado","r2","")]));
        using var a=await Client("attendant");var clinic=await a.GetFromJsonAsync<JsonElement>("/api/clinic");
        var row=Assert.Single(clinic.GetProperty("appointments").EnumerateArray());Assert.Equal(2,row.GetProperty("id").GetInt32());
        Assert.DoesNotContain(hidden.Contact,clinic.GetRawText());
    }
    public void Dispose(){factory.Dispose();Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
