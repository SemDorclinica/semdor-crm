using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class PatientSelectionTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-patient-selection-" + Guid.NewGuid());
    readonly WebApplicationFactory<Program> factory;
    readonly Store store;
    readonly WorkspaceStore workspace;
    readonly Conversation conversation;
    readonly DateTimeOffset now = DateTimeOffset.UtcNow;
    const string OtherPhone = "5511999990002";
    public PatientSelectionTests()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string,string?> {
                ["CRM_DEMO"]="true", ["CRM_DATA_DIR"]=dir, ["CRM_AGENTS_FILE"]="",
                ["CRM_CLINIC_URL"]="", ["CRM_CLINIC_KEY"]=""
            }));
            b.ConfigureServices(s=>{s.RemoveAll<IHostedService>();s.AddSingleton<IStartupFilter,Loopback>();});
        });
        using var client = factory.CreateClient();
        store = factory.Services.GetRequiredService<Store>();
        workspace = factory.Services.GetRequiredService<WorkspaceStore>();
        var settings = factory.Services.GetRequiredService<Settings>();
        store.Receive([new("fictional-incoming",settings.Inboxes[0].Sender,"5511999990001",
            "Contato fictício","Dúvida administrativa fictícia","TEXT",now)]);
        conversation = store.List().Single();
        Seed();
    }
    ClinicAppointment Appointment(int id, int patient, string phone) => new(id, patient,
        "Pessoa fictícia " + patient, phone, now.AddDays(id), "A", "Acupuntura", "Equipe fictícia",
        "scheduled", "internal-revision-" + id, "pending");
    RecallCandidate Candidate(int patient, string phone) => new("internal-key-" + patient, patient,
        "Pessoa fictícia " + patient, phone, "existing", "Retorno", DateOnly.FromDateTime(now.AddDays(-90).Date),
        90, 900 + patient, "internal-recall-revision", true, "", null, null);
    void Seed()
    {
        store.SyncClinic(new(now, [], [Appointment(1,10,conversation.Contact), Appointment(2,20,conversation.Contact),
            Appointment(3,30,OtherPhone)]));
        store.SyncRecall(new(now, [Candidate(10,conversation.Contact), Candidate(20,conversation.Contact), Candidate(30,OtherPhone)]));
    }
    async Task<HttpClient> Client(string actor="ana")
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        (await client.PostAsJsonAsync("/api/login", new Login(actor,""))).EnsureSuccessStatusCode();
        return client;
    }
    string Endpoint(string query="") => $"/api/conversations/{conversation.Id}/clinic-context" + query;

    [Fact] public async Task SharedPhoneDoesNotMixIndividualRecordsBeforeSelection()
    {
        using var client = await Client();
        var view = await client.GetFromJsonAsync<JsonElement>(Endpoint());
        Assert.True(view.GetProperty("selectionRequired").GetBoolean());
        Assert.Equal(2, view.GetProperty("patients").GetArrayLength());
        Assert.Empty(view.GetProperty("appointments").EnumerateArray());
        Assert.Empty(view.GetProperty("recalls").EnumerateArray());
        Assert.Empty(view.GetProperty("activity").EnumerateArray());
        Assert.DoesNotContain("internal-", view.GetRawText());
    }
    [Theory] [InlineData(10,1)] [InlineData(20,2)]
    public async Task SelectionSeparatesAppointmentsAndRecallsWithoutChangingTheConversation(int patient, int appointment)
    {
        var before = store.Get(conversation.Id);
        using var client = await Client();
        var view = await client.GetFromJsonAsync<JsonElement>(Endpoint("?patientId=" + patient));
        Assert.True(view.GetProperty("sharedPhone").GetBoolean());
        Assert.False(view.GetProperty("selectionRequired").GetBoolean());
        Assert.Equal(patient, view.GetProperty("selectedPatientId").GetInt32());
        var row = Assert.Single(view.GetProperty("appointments").EnumerateArray());
        Assert.Equal(appointment, row.GetProperty("id").GetInt32());
        Assert.Equal(patient, Assert.Single(view.GetProperty("recalls").EnumerateArray()).GetProperty("patientId").GetInt32());
        Assert.DoesNotContain("internal-", view.GetRawText());
        Assert.False(row.TryGetProperty("phone",out _));
        Assert.False(row.TryGetProperty("revision",out _));
        Assert.False(row.TryGetProperty("specialtyCode",out _));
        var after = store.Get(conversation.Id);
        Assert.Equal(before.Version,after.Version);
        Assert.Equal(before.AgentId,after.AgentId);
        Assert.Equal(before.SpecialtyCode,after.SpecialtyCode);
        Assert.Equal(before.AttendanceMode,after.AttendanceMode);
    }
    [Theory] [InlineData("?patientId=0",HttpStatusCode.BadRequest)]
    [InlineData("?patientId=-1",HttpStatusCode.BadRequest)] [InlineData("?patientId=30",HttpStatusCode.NotFound)]
    [InlineData("?patientId=999999",HttpStatusCode.NotFound)] [InlineData("?patientId=abc",HttpStatusCode.BadRequest)]
    public async Task InvalidOrOtherPhonesPatientCannotBeSelected(string query, HttpStatusCode status)
    {
        using var client=await Client();var result=await client.GetAsync(Endpoint(query));
        Assert.Equal(status,result.StatusCode);
        Assert.DoesNotContain("Pessoa fictícia 30",await result.Content.ReadAsStringAsync());
    }
    [Fact] public async Task ARecallOnlyPatientStillRequiresSeparationFromTheAppointmentPatient()
    {
        store.SyncClinic(new(now,[],[Appointment(1,10,conversation.Contact)]));
        using var client=await Client();var view=await client.GetFromJsonAsync<JsonElement>(Endpoint("?patientId=20"));
        Assert.Equal(2,view.GetProperty("patients").GetArrayLength());
        Assert.Empty(view.GetProperty("appointments").EnumerateArray());
        Assert.Equal(20,Assert.Single(view.GetProperty("recalls").EnumerateArray()).GetProperty("patientId").GetInt32());
    }
    [Fact] public async Task ASingleAssociatedPatientRemainsVisibleWithoutImplyingVerifiedIdentity()
    {
        store.SyncClinic(new(now,[],[Appointment(1,10,conversation.Contact)]));
        store.SyncRecall(new(now,[Candidate(10,conversation.Contact)]));
        using var client=await Client();var view=await client.GetFromJsonAsync<JsonElement>(Endpoint());
        Assert.False(view.GetProperty("sharedPhone").GetBoolean());
        Assert.Equal(10,view.GetProperty("selectedPatientId").GetInt32());
        Assert.Single(view.GetProperty("appointments").EnumerateArray());
        Assert.Single(view.GetProperty("recalls").EnumerateArray());
    }
    [Fact] public async Task ExistingSessionLosesPatientContextWhenQueuePermissionIsRevoked()
    {
        var profile=workspace.Team().Single(t=>t.Id=="bia");profile.Role="attendant";
        profile.Queues=[conversation.Queue];workspace.SaveTeam(profile,"ana");
        using var client=await Client("bia");
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync(Endpoint("?patientId=10"))).StatusCode);
        profile=workspace.Team().Single(t=>t.Id=="bia");profile.Queues=["Financeiro"];workspace.SaveTeam(profile,"ana");
        Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync(Endpoint("?patientId=10"))).StatusCode);
    }
    [Fact] public async Task SelectionMustBeRevalidatedWhenSourcePhoneChanges()
    {
        using var client=await Client();
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync(Endpoint("?patientId=20"))).StatusCode);
        store.SyncClinic(new(now,[],[Appointment(1,10,conversation.Contact),Appointment(2,20,OtherPhone)]));
        store.SyncRecall(new(now,[Candidate(10,conversation.Contact),Candidate(20,OtherPhone)]));
        Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync(Endpoint("?patientId=20"))).StatusCode);
    }
    void PutJob(ClinicFlowJob job)
    {
        using var db=new SqliteConnection("Data Source="+Path.Combine(dir,"crm.db"));db.Open();
        using var cmd=db.CreateCommand();cmd.CommandText="INSERT INTO workspace VALUES('flowjob',$id,$json)";
        cmd.Parameters.AddWithValue("$id",job.Id);cmd.Parameters.AddWithValue("$json",JsonSerializer.Serialize(job));cmd.ExecuteNonQuery();
    }
    [Fact] public async Task ActivityIsAttributedToTheSelectedPatientAndUnknownAttributionIsExcluded()
    {
        PutJob(new(){Id="fixture-a",Kind="reschedule",ConversationId=conversation.Id,State="attention",Description="Acompanhamento A",Appointment=Appointment(1,10,conversation.Contact)});
        PutJob(new(){Id="fixture-b",Kind="recall-notice",ConversationId=conversation.Id,State="done",Description="Acompanhamento B",RecallNotice=new("fixture",20,null,"fixture",now)});
        PutJob(new(){Id="fixture-unknown",Kind="decision",ConversationId=conversation.Id,State="done",Description="Sem identificação"});
        using var client=await Client();
        var a=await client.GetFromJsonAsync<JsonElement>(Endpoint("?patientId=10"));
        var b=await client.GetFromJsonAsync<JsonElement>(Endpoint("?patientId=20"));
        Assert.Equal("Acompanhamento A",Assert.Single(a.GetProperty("activity").EnumerateArray()).GetProperty("description").GetString());
        Assert.Equal("Acompanhamento B",Assert.Single(b.GetProperty("activity").EnumerateArray()).GetProperty("description").GetString());
    }
    [Fact] public async Task AgendaProjectionKeepsContactActionButOmitsBridgeFieldsForManagementToo()
    {
        using var client=await Client();var view=await client.GetFromJsonAsync<JsonElement>("/api/clinic");
        var rows=view.GetProperty("appointments").EnumerateArray().ToArray();Assert.Equal(3,rows.Length);
        Assert.All(rows,row=>{Assert.False(row.TryGetProperty("revision",out _));Assert.False(row.TryGetProperty("patientId",out _));
            Assert.False(row.TryGetProperty("caseId",out _));Assert.NotEmpty(row.GetProperty("phone").GetString()!);});
    }
    [Fact] public async Task AgendaAndRecallAreReadFromOneDatabaseSnapshotDuringSourceUpdates()
    {
        using var writer=new SqliteConnection("Data Source="+Path.Combine(dir,"crm.db"));writer.Open();
        void Update(int version)
        {
            using var tx=writer.BeginTransaction();
            foreach(var pair in new[]{("clinic",JsonSerializer.Serialize(new ClinicSnapshot(now.AddTicks(version),[],[Appointment(1,10,conversation.Contact)]))),
                ("recall",JsonSerializer.Serialize(new RecallSnapshot(now.AddTicks(version),[Candidate(10,conversation.Contact)])))}) {
                using var cmd=writer.CreateCommand();cmd.CommandText="UPDATE workspace SET data=$json WHERE kind=$kind AND id='snapshot'";
                cmd.Parameters.AddWithValue("$kind",pair.Item1);cmd.Parameters.AddWithValue("$json",pair.Item2);cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        Update(0);
        var context=factory.Services.GetRequiredService<PatientContext>();
        var writes=Task.Run(()=>{for(var i=1;i<=40;i++)Update(i);});
        for(var i=0;i<100;i++) {
            var view=context.Get("ana",conversation.Id,now);
            Assert.Equal(view.AgendaSync,view.RecallSync);
            Assert.Single(view.Appointments);Assert.Single(view.Recalls);
        }
        await writes;
    }
    // O host do teste solta o crm.db.lock um instante DEPOIS do Dispose no runner Windows; apagar
    // a pasta na hora falhava o teste por limpeza, não pelo que ele confere. Tenta por até ~2 s.
    public void Dispose(){factory.Dispose();SqliteConnection.ClearAllPools();
        for(var i=0;Directory.Exists(dir);i++){try{Directory.Delete(dir,true);}catch(IOException) when(i<20){Thread.Sleep(100);}}}
    sealed class Loopback : IStartupFilter {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
            app.Use((context,following)=>{context.Connection.RemoteIpAddress=IPAddress.Loopback;return following();});next(app);
        };
    }
}
