using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class ReceptionOperationsHttpTests : IDisposable {
    readonly ProductionFixture fixture=new();readonly WebApplicationFactory<Program> factory;readonly Store store;readonly Settings settings;
    public ReceptionOperationsHttpTests(){fixture.Values["CRM_DEMO"]="true";fixture.Values["CRM_PROFILE"]="demo";fixture.Values["CRM_SEND_ENABLED"]="false";fixture.Values["AllowedHosts"]="localhost";factory=new WebApplicationFactory<Program>().WithWebHostBuilder(b=>{b.UseEnvironment("Development");foreach(var (k,v) in fixture.Values)b.UseSetting(k,v);b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(fixture.Values));b.ConfigureServices(s=>{s.RemoveAll<IHostedService>();s.AddSingleton<IStartupFilter,Loopback>();});});using var client=factory.CreateClient();store=factory.Services.GetRequiredService<Store>();settings=factory.Services.GetRequiredService<Settings>();}
    async Task<HttpClient> Login(string actor){var c=factory.CreateClient(new(){AllowAutoRedirect=false});var session=await c.GetFromJsonAsync<JsonElement>("/api/session");c.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrf").GetString());(await c.PostAsJsonAsync("/api/login",new Login(actor,""))).EnsureSuccessStatusCode();session=await c.GetFromJsonAsync<JsonElement>("/api/session");c.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");c.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrf").GetString());return c;}
    [Fact]public async Task HoursRequireManagerAndStaleConfigurationCannotOverwritePersistedSchedule(){using var anonymous=factory.CreateClient(new(){AllowAutoRedirect=false});Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync("/api/reception/hours")).StatusCode);using var bia=await Login("bia");Assert.Equal(HttpStatusCode.Forbidden,(await bia.GetAsync("/api/reception/hours")).StatusCode);Assert.Equal(HttpStatusCode.Forbidden,(await bia.PostAsJsonAsync("/api/reception/hours",new ReceptionHours())).StatusCode);using var ana=await Login("ana");var empty=await ana.GetFromJsonAsync<JsonElement>("/api/reception/hours");Assert.False(empty.GetProperty("config").GetProperty("enabled").GetBoolean());Assert.Empty(empty.GetProperty("config").GetProperty("windows").EnumerateArray());var saved=await ana.PostAsJsonAsync("/api/reception/hours",new ReceptionHours{Enabled=true,Windows=[new(1,480,720),new(1,780,1080)],ClosedDates=[new(2026,12,25)]});saved.EnsureSuccessStatusCode();Assert.Equal(HttpStatusCode.Conflict,(await ana.PostAsJsonAsync("/api/reception/hours",new ReceptionHours())).StatusCode);Assert.Equal(2,store.Hours().Windows.Length);var clinic=await bia.GetFromJsonAsync<JsonElement>("/api/clinic");Assert.Equal(JsonValueKind.Null,clinic.GetProperty("receptionHours").ValueKind);}
    [Fact]public async Task ClaimAndTakeoverAreLimitedOnHttpAndTeamLoadsAreScopedToOwnAccount(){using var ana=await Login("ana");var workspace=await ana.GetFromJsonAsync<JsonElement>("/api/workspace");var profile=workspace.GetProperty("team").EnumerateArray().Single(p=>p.GetProperty("id").GetString()=="bia").Deserialize<TeamProfile>(new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;profile.MaxOpenConversations=1;(await ana.PostAsJsonAsync("/api/team",profile)).EnsureSuccessStatusCode();for(var n=1;n<=2;n++)store.Receive([new("in-"+n,settings.Inboxes[0].Sender,"551199999000"+n,"Pessoa fictícia","Como consultar os canais oficiais?","TEXT",DateTimeOffset.UtcNow)]);var conversations=store.List();using var bia=await Login("bia");(await bia.PostAsJsonAsync("/api/conversations/"+conversations[0].Id+"/claim",new Change(conversations[0].Version,null,null))).EnsureSuccessStatusCode();var path="/api/conversations/"+conversations[1].Id;Assert.Equal(HttpStatusCode.Conflict,(await bia.PostAsJsonAsync(path+"/claim",new Change(conversations[1].Version,null,null))).StatusCode);Assert.Equal(HttpStatusCode.Conflict,(await bia.PostAsJsonAsync(path+"/human",new AttendanceChange(conversations[1].Version))).StatusCode);workspace=await bia.GetFromJsonAsync<JsonElement>("/api/workspace");var load=Assert.Single(workspace.GetProperty("teamCapacity").EnumerateArray());Assert.Equal("bia",load.GetProperty("id").GetString());Assert.True(load.GetProperty("reached").GetBoolean());Assert.Equal(1,load.GetProperty("active").GetInt32());Assert.Null(store.Get(conversations[1].Id).AgentId);}
    [Fact]public async Task OnlyAdministratorCanChangeLimitsAndInvalidLimitDoesNotPersist(){using var ana=await Login("ana");var workspace=await ana.GetFromJsonAsync<JsonElement>("/api/workspace");var profile=workspace.GetProperty("team").EnumerateArray().Single(p=>p.GetProperty("id").GetString()=="bia").Deserialize<TeamProfile>(new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;using var bia=await Login("bia");profile.MaxOpenConversations=2;Assert.Equal(HttpStatusCode.Forbidden,(await bia.PostAsJsonAsync("/api/team",profile)).StatusCode);profile.MaxOpenConversations=201;Assert.Equal(HttpStatusCode.BadRequest,(await ana.PostAsJsonAsync("/api/team",profile)).StatusCode);workspace=await ana.GetFromJsonAsync<JsonElement>("/api/workspace");Assert.Equal(0,workspace.GetProperty("team").EnumerateArray().Single(p=>p.GetProperty("id").GetString()=="bia").GetProperty("maxOpenConversations").GetInt32());}
    [Fact] public async Task SpecialtyEditsRequireManagerCsrfAndCurrentCatalogVersion() {
        using var anonymous=factory.CreateClient(new(){AllowAutoRedirect=false});
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync("/api/clinic/specialties")).StatusCode);
        using var bia=await Login("bia");Assert.Equal(HttpStatusCode.Forbidden,(await bia.GetAsync("/api/clinic/specialties")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await bia.PostAsJsonAsync("/api/clinic/specialties",new SpecialtyEdit(0,null,"Psicologia"))).StatusCode);
        using var ana=await Login("ana");var token=ana.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();ana.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest,(await ana.PostAsJsonAsync("/api/clinic/specialties",new SpecialtyEdit(0,null,"Psicologia"))).StatusCode);
        ana.DefaultRequestHeaders.Add("X-CSRF-TOKEN",token);
        var response=await ana.PostAsJsonAsync("/api/clinic/specialties",new SpecialtyEdit(0,null,"Psicologia"));response.EnsureSuccessStatusCode();
        var saved=await response.Content.ReadFromJsonAsync<SpecialtyEditResult>();Assert.Equal(1,saved!.Version);
        Assert.Contains(saved.Items,s=>s.Code==saved.EditedCode&&s.Name=="Psicologia");
        Assert.Equal(HttpStatusCode.Conflict,(await ana.PostAsJsonAsync("/api/clinic/specialties",new SpecialtyEdit(0,saved.EditedCode,"Outro nome"))).StatusCode);
        var catalog=await ana.GetFromJsonAsync<SpecialtyCatalog>("/api/clinic/specialties");Assert.Equal(1,catalog!.Version);
        Assert.Equal("Psicologia",catalog.Items.Single(s=>s.Code==saved.EditedCode).Name);
    }
    public void Dispose(){factory.Dispose();fixture.Dispose();}
    sealed class Loopback:IStartupFilter{public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)=>app=>{app.Use((c,n)=>{c.Connection.RemoteIpAddress=IPAddress.Loopback;return n();});next(app);};}
}
