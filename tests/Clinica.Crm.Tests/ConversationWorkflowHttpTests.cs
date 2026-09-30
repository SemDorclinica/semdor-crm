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

public sealed class ConversationWorkflowHttpTests : IDisposable {
    readonly ProductionFixture fixture=new(); readonly WebApplicationFactory<Program> factory;
    public ConversationWorkflowHttpTests(){
        fixture.Values["CRM_DEMO"]="true";fixture.Values["CRM_PROFILE"]="demo";fixture.Values["CRM_SEND_ENABLED"]="false";fixture.Values["CRM_AI_SUSPENDED"]="true";fixture.Values["AllowedHosts"]="localhost";
        factory=new WebApplicationFactory<Program>().WithWebHostBuilder(b=>{
            b.UseEnvironment("Development");foreach(var (key,value) in fixture.Values)b.UseSetting(key,value);
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s=>{s.RemoveAll<IHostedService>();s.AddSingleton<IStartupFilter,Loopback>();});
        });
    }
    async Task<HttpClient> Login(string actor){
        var client=factory.CreateClient(new(){AllowAutoRedirect=false});var session=await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrf").GetString());
        (await client.PostAsJsonAsync("/api/login",new Login(actor,""))).EnsureSuccessStatusCode();
        session=await client.GetFromJsonAsync<JsonElement>("/api/session");client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");client.DefaultRequestHeaders.Add("X-CSRF-TOKEN",session.GetProperty("csrf").GetString());return client;
    }
    Store Store=>factory.Services.GetRequiredService<Store>();
    Conversation Owned()=>Store.Start("ana",new(factory.Services.GetRequiredService<Settings>().Inboxes[0].Sender,"5511998899777","Paciente de teste"));
    [Fact] public async Task CrossQueueInvitationDoesNotLeakTranscriptAndAcceptanceGrantsDestinationAccess(){
        using var ana=await Login("ana");using var bia=await Login("bia");var c=Owned();
        var ws=factory.Services.GetRequiredService<WorkspaceStore>();var p=ws.Team().Single(p=>p.Id=="bia");p.Queues=["Agendamento"];ws.SaveTeam(p,"ana");
        var response=await ana.PostAsJsonAsync($"/api/conversations/{c.Id}/transfer-requests",new TransferRequest(c.Version,Guid.NewGuid().ToString(),"bia","Agendamento"));response.EnsureSuccessStatusCode();
        c=(await response.Content.ReadFromJsonAsync<Conversation>())!;Assert.Equal("ana",c.AgentId);
        Assert.Equal(HttpStatusCode.Forbidden,(await bia.GetAsync($"/api/conversations/{c.Id}")).StatusCode);
        var attention=await bia.GetFromJsonAsync<JsonElement>("/api/conversation-attention");var preview=Assert.Single(attention.GetProperty("transfers").EnumerateArray());Assert.False(preview.TryGetProperty("messages",out _));Assert.False(preview.TryGetProperty("contact",out _));
        (await bia.PostAsJsonAsync($"/api/transfers/{c.Transfers.Single().Id}/accept",new TransferDecision())).EnsureSuccessStatusCode();
        var visible=await bia.GetFromJsonAsync<Conversation>($"/api/conversations/{c.Id}");Assert.Equal("bia",visible!.AgentId);
    }
    [Fact] public async Task ExistingTransferHttpRouteAlsoRequiresAcceptance(){
        using var ana=await Login("ana");var c=Owned();var response=await ana.PostAsJsonAsync($"/api/conversations/{c.Id}/transfer",new Change(c.Version,"bia","Agendamento"));response.EnsureSuccessStatusCode();
        c=Store.Get(c.Id);Assert.Equal("ana",c.AgentId);Assert.Equal("pending",Assert.Single(c.Transfers).Status);
    }
    [Fact] public async Task WorkflowEndpointsRequireAntiforgeryAndOnlyOwnerCanSetFollowup(){
        using var ana=await Login("ana");using var bia=await Login("bia");var c=Owned();
        Assert.Equal(HttpStatusCode.Conflict,(await bia.PostAsJsonAsync($"/api/conversations/{c.Id}/followup",new FollowupChange(c.Version,"waiting-team"))).StatusCode);
        ana.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest,(await ana.PostAsJsonAsync($"/api/conversations/{c.Id}/followup",new FollowupChange(c.Version,"waiting-team"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await ana.PostAsJsonAsync("/api/conversation-view",new ConversationViewInput(Guid.NewGuid().ToString(),c.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await ana.PostAsJsonAsync("/api/transfers/missing/accept",new TransferDecision())).StatusCode);
    }
    [Fact] public async Task ViewingUsesCookieIdentityAndLogoutRemovesViewer(){
        using var ana=await Login("ana");using var bia=await Login("bia");var c=Owned();var ta=Guid.NewGuid().ToString();var tb=Guid.NewGuid().ToString();
        (await bia.PostAsJsonAsync("/api/conversation-view",new{tabId=tb,conversationId=c.Id,actor="ana"})).EnsureSuccessStatusCode();
        var r=await ana.PostAsJsonAsync("/api/conversation-view",new ConversationViewInput(ta,c.Id));r.EnsureSuccessStatusCode();
        var viewers=await r.Content.ReadFromJsonAsync<ConversationViewer[]>();Assert.Equal("bia",Assert.Single(viewers!).Id);Assert.Equal(c.Version,Store.Get(c.Id).Version);
        (await bia.PostAsJsonAsync("/api/logout",new{})).EnsureSuccessStatusCode();
        r=await ana.PostAsJsonAsync("/api/conversation-view",new ConversationViewInput(ta,c.Id));Assert.Empty((await r.Content.ReadFromJsonAsync<ConversationViewer[]>())!);
    }
    [Fact] public async Task AttentionAndViewsAreNotAvailableAnonymously(){
        using var client=factory.CreateClient(new(){AllowAutoRedirect=false});Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/conversation-attention")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.PostAsJsonAsync("/api/conversation-view",new ConversationViewInput(Guid.NewGuid().ToString(),null))).StatusCode);
    }
    sealed class Loopback:IStartupFilter{public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)=>app=>{app.Use((ctx,n)=>{ctx.Connection.RemoteIpAddress=IPAddress.Loopback;return n(ctx);});next(app);};}
    public void Dispose(){factory.Dispose();fixture.Dispose();}
}
