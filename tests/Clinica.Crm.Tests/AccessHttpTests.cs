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
            ["CRM_DEMO"]="false",["CRM_DATA_DIR"]=dir,["CRM_AGENTS_FILE"]=Path.Combine(dir,"agents.json"),["META_WA_SENDER"]="5511000000001",["META_WA_TOKEN"]="token-sintetico-da-meta-0000",["META_WA_PHONE_NUMBER_ID"]="1098765432101",["META_WA_VERIFY_TOKEN"]="verificacao-sintetica-24-caracteres",["META_WA_APP_SECRET"]="segredo-sintetico-do-app",
            ["META_WA_TEST_RECIPIENT"]="5511999990001",["CRM_WEBHOOK_PASSWORD"]="fake-webhook-password-32-characters"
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
    [Fact] public async Task ClinicalDispatchListRespectsQueuesAndOmitsDocumentBytesAndMessageText() {
        foreach(var c in new[]{hidden,visible}) {
            var row=new Clinica.Crm.Contracts.ClinicDispatch(Guid.NewGuid().ToString("N"),1,c.Name,c.Contact,"EntregaAoPaciente","operador","queued","Na fila",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1),"private-payload", "atestado.pdf",[1,2,3]);
            store.TrackDispatch(row,c.Id,"accepted","Aceito");
        }
        using var a=await Client("attendant");var result=await a.GetFromJsonAsync<JsonElement>("/api/clinical-dispatches");
        Assert.Single(result.GetProperty("items").EnumerateArray());Assert.DoesNotContain(hidden.Contact,result.GetRawText());Assert.DoesNotContain("private-payload",result.GetRawText());
        using var admin=await Client("admin");Assert.Equal(2,(await admin.GetFromJsonAsync<JsonElement>("/api/clinical-dispatches")).GetProperty("items").GetArrayLength());
    }
    [Theory]
    [InlineData("")][InlineData("/media/unknown")][InlineData("/clinic-context")][InlineData("/ai-history")][InlineData("/booking")][InlineData("/booking/catalog")]
    public async Task DirectReadCannotBypassQueueVisibility(string suffix)
    {using var a=await Client("attendant");Assert.Equal(HttpStatusCode.Forbidden,(await a.GetAsync("/api/conversations/"+hidden.Id+suffix)).StatusCode);}
    [Theory]
    [InlineData("read")][InlineData("unread")][InlineData("claim")][InlineData("transfer")][InlineData("close")][InlineData("reply")][InlineData("notes")][InlineData("details")][InlineData("specialty")][InlineData("human")][InlineData("ai-suggestion")][InlineData("return-to-ai")]
    public async Task MutationsRejectKnownHiddenConversationIds(string action)
    {
        using var a=await Client("attendant");var response=await a.PostAsJsonAsync($"/api/conversations/{hidden.Id}/{action}",new{version=hidden.Version,id=Guid.NewGuid().ToString(),text="Teste",incomingCount=1,outcome="resolved",summary="Teste local",stage="Em conversa",priority="Normal",code=""});
        Assert.Equal(HttpStatusCode.Forbidden,response.StatusCode);Assert.Equal(hidden.Version,store.Get(hidden.Id).Version);Assert.DoesNotContain(hidden.Id,store.ReadMarkers("attendant").Keys);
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
        Assert.False(row.TryGetProperty("revision",out _));Assert.False(row.TryGetProperty("patientId",out _));
    }
    [Fact] public async Task PatientContextCombinesOnlyMatchingPhoneAndPreservesPatientIdentity()
    {
        var now=DateTimeOffset.UtcNow;
        store.SyncClinic(new(now,[],[
            new(1,10,"Pessoa A",visible.Contact,now.AddDays(1),"A","Acupuntura","Equipe","scheduled","r1","pending"),
            new(2,20,"Pessoa B",visible.Contact,now.AddDays(2),"B","BSV","Equipe","scheduled","r2","responded"),
            new(3,30,"Segredo",hidden.Contact,now.AddDays(3),"C","Outro","Equipe","scheduled","r3","pending")]));
        store.SyncRecall(new(now,[new("existing:10",10,"Pessoa A",visible.Contact,"existing","BSV",DateOnly.FromDateTime(now.AddDays(-90).Date),90,null,"r1",true,"",null,null),
            new("private",30,"Segredo",hidden.Contact,"existing","Retorno",DateOnly.FromDateTime(now.AddDays(-90).Date),90,null,"r2",true,"",null,null)]));
        using var client=await Client("attendant");var version=store.Get(visible.Id).Version;var jobs=store.Jobs().Count;
        var view=await client.GetFromJsonAsync<JsonElement>($"/api/conversations/{visible.Id}/clinic-context");
        Assert.True(view.GetProperty("sharedPhone").GetBoolean());Assert.Equal(2,view.GetProperty("patients").GetArrayLength());
        Assert.True(view.GetProperty("selectionRequired").GetBoolean());
        Assert.Equal(JsonValueKind.Null,view.GetProperty("selectedPatientId").ValueKind);
        Assert.Empty(view.GetProperty("appointments").EnumerateArray());Assert.Empty(view.GetProperty("recalls").EnumerateArray());
        Assert.DoesNotContain("Segredo",view.GetRawText());Assert.DoesNotContain(hidden.Contact,view.GetRawText());
        var selected=await client.GetFromJsonAsync<JsonElement>($"/api/conversations/{visible.Id}/clinic-context?patientId=10");
        Assert.False(selected.GetProperty("selectionRequired").GetBoolean());
        var appointment=Assert.Single(selected.GetProperty("appointments").EnumerateArray());
        Assert.Equal(10,appointment.GetProperty("patientId").GetInt32());
        Assert.Equal(10,Assert.Single(selected.GetProperty("recalls").EnumerateArray()).GetProperty("patientId").GetInt32());
        Assert.False(appointment.TryGetProperty("revision",out _));Assert.False(appointment.TryGetProperty("phone",out _));
        Assert.False(Assert.Single(selected.GetProperty("recalls").EnumerateArray()).TryGetProperty("key",out _));
        Assert.Equal(version,store.Get(visible.Id).Version);Assert.Equal(jobs,store.Jobs().Count);
    }
    [Fact] public async Task PatientContextReportsUnavailableAndOldSnapshotsWithoutPretendingThereAreNoPatients()
    {
        using var client=await Client("attendant");var empty=await client.GetFromJsonAsync<JsonElement>($"/api/conversations/{visible.Id}/clinic-context");
        Assert.True(empty.GetProperty("agendaStale").GetBoolean());Assert.Equal(JsonValueKind.Null,empty.GetProperty("agendaSync").ValueKind);
        store.SyncClinic(new(DateTimeOffset.UtcNow.AddHours(-1),[],[]));
        var old=await client.GetFromJsonAsync<JsonElement>($"/api/conversations/{visible.Id}/clinic-context");
        Assert.True(old.GetProperty("agendaStale").GetBoolean());Assert.NotEqual(JsonValueKind.Null,old.GetProperty("agendaSync").ValueKind);
    }
    [Fact] public async Task PatientContextDoesNotExposeTasksAssignedToOtherPeople()
    {
        workspace.SaveTask(new(){Id=Guid.NewGuid().ToString(),Title="Minha pendência",AgentId="attendant",ConversationId=visible.Id,DueAt=DateTimeOffset.UtcNow.AddDays(1)},"admin",store);
        workspace.SaveTask(new(){Id=Guid.NewGuid().ToString(),Title="Pendência da gestão",AgentId="admin",ConversationId=visible.Id,DueAt=DateTimeOffset.UtcNow.AddDays(1)},"admin",store);
        using var client=await Client("attendant");var view=await client.GetFromJsonAsync<JsonElement>($"/api/conversations/{visible.Id}/clinic-context");
        Assert.Equal("Minha pendência",Assert.Single(view.GetProperty("tasks").EnumerateArray()).GetProperty("title").GetString());
        Assert.DoesNotContain("Pendência da gestão",view.GetRawText());
    }
    [Fact] public async Task EligibleRecallStillShowsPausedWhenGlobalRoutineIsDisabled()
    {
        store.Change(hidden.Id,"finance","close",new(hidden.Version,null,null));
        var now=DateTimeOffset.UtcNow;
        store.SyncRecall(new(now,[new("existing:10",10,"Paciente de teste",hidden.Contact,"existing","BSV",DateOnly.FromDateTime(now.AddDays(-90).Date),90,null,"r1",true,"",null,null)]));
        using var client=await Client("finance");var view=await client.GetFromJsonAsync<JsonElement>($"/api/conversations/{hidden.Id}/clinic-context");
        Assert.False(view.GetProperty("recallEnabled").GetBoolean());
        var recall=Assert.Single(view.GetProperty("recalls").EnumerateArray());
        Assert.Equal("paused",recall.GetProperty("status").GetString());Assert.Contains("pausada",recall.GetProperty("reason").GetString());
        Assert.Empty(store.Jobs());
    }
    [Fact] public async Task AiAdministrationRequiresManagerAndCsrfWithoutExposingConnectionSecrets()
    {
        using var attendant=await Client("attendant");
        Assert.Equal(HttpStatusCode.Forbidden,(await attendant.GetAsync("/api/ai")).StatusCode);
        foreach(var path in new[]{"config","knowledge","test","connection","training","training/unknown/test"})
            Assert.Equal(HttpStatusCode.Forbidden,(await attendant.PostAsJsonAsync("/api/ai/"+path,new{question="Documentos",title="Teste",enabled=false})).StatusCode);
        using var admin=await Client("admin");
        var data=await admin.GetFromJsonAsync<JsonElement>("/api/ai");Assert.False(data.GetProperty("configured").GetBoolean());
        Assert.DoesNotContain("fake-key-for-tests",data.GetRawText());
        var saved=await admin.PostAsJsonAsync("/api/ai/knowledge",new AiKnowledge{Title="Documentos",Question="Quais documentos levar?",Answer="Conferir documentos com a recepção.",Status="draft"});
        Assert.Equal(HttpStatusCode.OK,saved.StatusCode);
        admin.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest,(await admin.PostAsJsonAsync("/api/ai/test",new AiQuestion("documentos"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await admin.PostAsJsonAsync("/api/ai/training",new AiTrainingCase())).StatusCode);
    }
    public void Dispose(){factory.Dispose();Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
