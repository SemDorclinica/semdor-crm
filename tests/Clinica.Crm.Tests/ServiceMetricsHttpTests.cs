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

public sealed class ServiceMetricsHttpTests : IDisposable {
    readonly ProductionFixture fixture=new();readonly WebApplicationFactory<Program> factory;
    readonly Store store;readonly Settings settings;readonly WorkspaceStore workspace;
    public ServiceMetricsHttpTests(){
        fixture.Values["CRM_DEMO"]="true";fixture.Values["CRM_PROFILE"]="demo";fixture.Values["CRM_SEND_ENABLED"]="false";
        fixture.Values["AllowedHosts"]="localhost";
        factory=new WebApplicationFactory<Program>().WithWebHostBuilder(b=>{
            b.UseEnvironment("Development");
            foreach(var (key,value) in fixture.Values)b.UseSetting(key,value);
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s=>{s.RemoveAll<IHostedService>();s.AddSingleton<IStartupFilter,Loopback>();});
        });
        using var client=factory.CreateClient();store=factory.Services.GetRequiredService<Store>();settings=factory.Services.GetRequiredService<Settings>();workspace=factory.Services.GetRequiredService<WorkspaceStore>();
    }
    async Task<HttpClient> Login(string actor){
        var c=factory.CreateClient(new(){AllowAutoRedirect=false});var session=await c.GetFromJsonAsync<JsonElement>("/api/session");
        c.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrf").GetString());(await c.PostAsJsonAsync("/api/login",new Login(actor,""))).EnsureSuccessStatusCode();
        session=await c.GetFromJsonAsync<JsonElement>("/api/session");c.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");c.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrf").GetString());return c;
    }
    Conversation Receive(string id){store.Receive([new(id,settings.Inboxes[0].Sender,"5511999990001","Pessoa fictícia","Como consultar os canais oficiais?","TEXT",DateTimeOffset.UtcNow)]);return store.List().Single();}
    [Fact] public async Task AuthorizedProjectionPreservesTheActualResponderAfterTransferAndDoesNotExposeClockStorage(){
        var team=workspace.Team().Single(t=>t.Id=="bia");team.Queues=["Financeiro"];workspace.SaveTeam(team,"ana");
        var c=Receive("first");c=store.TakeHuman(c.Id,"ana",c.Version);
        using var anonymous=factory.CreateClient(new(){AllowAutoRedirect=false});Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync("/api/conversations")).StatusCode);
        using var bia=await Login("bia");Assert.Empty((await bia.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());
        using var ana=await Login("ana");(await ana.PostAsJsonAsync("/api/conversations/"+c.Id+"/reply",new Reply(c.Version,Guid.NewGuid().ToString(),"Exemplo fictício: a recepção confirma os canais oficiais."))).EnsureSuccessStatusCode();
        c=store.Get(c.Id);store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Financeiro"));
        var row=Assert.Single((await bia.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());var metric=Assert.Single(row.GetProperty("services").EnumerateArray());
        Assert.Equal("bia",metric.GetProperty("agentId").GetString());Assert.Equal("ana",metric.GetProperty("firstReplyAgentId").GetString());
        Assert.Equal("simulated",metric.GetProperty("firstReplyStatus").GetString());Assert.True(metric.GetProperty("receptionResponseSeconds").GetDouble()>=0);
        var detail=await bia.GetFromJsonAsync<JsonElement>("/api/conversations/"+c.Id);Assert.False(detail.TryGetProperty("serviceClock",out _));
    }
    [Fact] public async Task ProjectionReturnsClosedAndReopenedCyclesWithTheirOriginalQueueAndResponsibility(){
        var c=Receive("first");c=store.TakeHuman(c.Id,"ana",c.Version);store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Orientação fictícia enviada pela recepção."));
        c=store.Get(c.Id);store.Complete(c.Id,c.Messages.Last().Id,new("simulated"));c=store.Get(c.Id);
        c=store.CloseService(c.Id,"ana",new(c.Version,"information","Dúvida administrativa respondida."));c=store.Change(c.Id,"ana","reopen",new(c.Version,null,null));Receive("second");
        c=store.Get(c.Id);store.Change(c.Id,"ana","transfer",new(c.Version,"bia","Agendamento"));
        using var client=await Login("ana");var row=Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());var rows=row.GetProperty("services").EnumerateArray().ToArray();
        Assert.Equal(2,rows.Length);Assert.True(rows[0].GetProperty("closed").GetBoolean());Assert.Equal("Recepção",rows[0].GetProperty("queue").GetString());Assert.Equal("ana",rows[0].GetProperty("agentId").GetString());
        Assert.False(rows[1].GetProperty("closed").GetBoolean());Assert.Equal("Agendamento",rows[1].GetProperty("queue").GetString());Assert.Equal("bia",rows[1].GetProperty("agentId").GetString());
        Assert.Equal(JsonValueKind.Null,row.GetProperty("firstReplyAt").ValueKind);Assert.Equal(JsonValueKind.Null,rows[1].GetProperty("receptionResponseSeconds").ValueKind);
    }
    [Fact] public async Task HttpProjectionDistinguishesZeroOutsideHoursFromUnknownAndDoesNotExposeCalendarStorage(){
        var h=store.Hours();h.Enabled=true;h.Windows=[new((int)DateTimeOffset.UtcNow.DayOfWeek,0,1440)];
        h.ClosedDates=[DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow,"America/Sao_Paulo").DateTime)];
        store.SaveHours(h,"ana",workspace);var c=Receive("known-closed");using var client=await Login("ana");
        var row=Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());
        Assert.Equal(0d,row.GetProperty("waitingBusinessSeconds").GetDouble());Assert.False(row.TryGetProperty("calendarHistory",out _));
        c=store.TakeHuman(c.Id,"ana",c.Version);
        (await client.PostAsJsonAsync("/api/conversations/"+c.Id+"/reply",new Reply(c.Version,Guid.NewGuid().ToString(),"Exemplo fictício: a recepção confere os canais oficiais."))).EnsureSuccessStatusCode();
        row=Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());
        var metric=Assert.Single(row.GetProperty("services").EnumerateArray());Assert.Equal(0d,metric.GetProperty("businessResponseSeconds").GetDouble());
        Assert.True(metric.GetProperty("receptionResponseSeconds").GetDouble()>=0);Assert.Equal("ana",metric.GetProperty("firstReplyAgentId").GetString());
        Assert.Equal(JsonValueKind.Null,row.GetProperty("waitingBusinessSeconds").ValueKind);
    }
    [Fact] public async Task EnablingHoursAfterTheWaitStartedDoesNotInventItsEarlierBusinessTime(){
        var c=Receive("unknown-hours");using var client=await Login("ana");
        var row=Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());
        Assert.Equal(JsonValueKind.Null,row.GetProperty("waitingBusinessSeconds").ValueKind);
        var h=store.Hours();h.Enabled=true;h.Windows=Enumerable.Range(0,7).Select(day=>new ReceptionWindow(day,0,1440)).ToArray();store.SaveHours(h,"ana",workspace);
        c=store.TakeHuman(c.Id,"ana",c.Version);
        (await client.PostAsJsonAsync("/api/conversations/"+c.Id+"/reply",new Reply(c.Version,Guid.NewGuid().ToString(),"Orientação administrativa fictícia."))).EnsureSuccessStatusCode();
        row=Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/conversations")).EnumerateArray());var metric=Assert.Single(row.GetProperty("services").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,metric.GetProperty("businessResponseSeconds").ValueKind);Assert.True(metric.GetProperty("receptionResponseSeconds").GetDouble()>=0);
    }
    public void Dispose(){factory.Dispose();fixture.Dispose();}
    sealed class Loopback : IStartupFilter {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
            app.Use((context,following)=>{context.Connection.RemoteIpAddress=IPAddress.Loopback;return following();});next(app);
        };
    }
}
