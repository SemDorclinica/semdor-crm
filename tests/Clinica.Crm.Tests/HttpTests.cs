using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class HttpTests : IDisposable
{
    readonly string dir=Path.Combine(Path.GetTempPath(),"crm-http-"+Guid.NewGuid());
    readonly WebApplicationFactory<Program> factory;
    const string HookPassword="fake-webhook-password-32-characters";
    public HttpTests()
    {
        Directory.CreateDirectory(dir);var a=new Agent("ana","Ana");
        File.WriteAllText(Path.Combine(dir,"agents.json"),JsonSerializer.Serialize(new[]{a with{PasswordHash=new PasswordHasher<Agent>().HashPassword(a,"test-password")}}));
        factory=new WebApplicationFactory<Program>().WithWebHostBuilder(b=>{
            b.UseEnvironment("Development");
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(new Dictionary<string,string?>{
                ["CRM_DEMO"]="false",["CRM_WEBHOOK_PORT"]="5188",["CRM_DATA_DIR"]=dir,["CRM_AGENTS_FILE"]=Path.Combine(dir,"agents.json"),
                ["INFOBIP_BASE_URL"]="https://example.api.infobip.com",["INFOBIP_API_KEY"]="fake-key-for-tests",
                ["INFOBIP_WHATSAPP_SENDER"]="447860088970",["INFOBIP_TEST_RECIPIENT"]="5511999990001",["CRM_WEBHOOK_PASSWORD"]=HookPassword
            }));
        });
    }
    HttpClient Client()=>factory.CreateClient(new WebApplicationFactoryClientOptions{AllowAutoRedirect=false});
    static async Task Token(HttpClient client)
    {
        using var json=JsonDocument.Parse(await client.GetStringAsync("/api/session"));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");client.DefaultRequestHeaders.Add("X-CSRF-TOKEN",json.RootElement.GetProperty("csrf").GetString());
    }
    [Fact] public async Task AnonymousCannotReadConversationsOrSubmitLoginWithoutCsrf()
    {
        using var client=Client();Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync("/api/login",new Login("ana","test-password"))).StatusCode);
    }
    [Fact] public async Task TunnelListenerExposesOnlyAuthenticatedWebhookPosts()
    {
        using var client=Client();
        foreach(var path in new[]{"/","/health","/api/session","/api/conversations","/webhooks/infobip/incoming"})
        {
            var response=await factory.Server.SendAsync(ctx=>{ctx.Connection.LocalPort=5188;ctx.Request.Method="GET";ctx.Request.Path=path;});
            Assert.Equal(404,response.Response.StatusCode);
        }
        var hook=await factory.Server.SendAsync(ctx=>{ctx.Connection.LocalPort=5188;ctx.Request.Method="POST";ctx.Request.Path="/webhooks/infobip/incoming";});
        Assert.Equal(401,hook.Response.StatusCode);
    }
    [Fact] public async Task WebhookRequiresAuthAndReplayedBatchIsDeduplicated()
    {
        using var client=Client();var body=new{results=new[]{new{from="5511999990001",to="447860088970",integrationType="WHATSAPP",messageId="test-message",receivedAt=DateTimeOffset.UtcNow,message=new{type="TEXT",text="Olá"},contact=new{name="Exemplo"}}}};
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.PostAsJsonAsync("/webhooks/infobip/incoming",body)).StatusCode);
        client.DefaultRequestHeaders.Authorization=new("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes("crm:"+HookPassword)));
        Assert.Equal(HttpStatusCode.OK,(await client.PostAsJsonAsync("/webhooks/infobip/incoming",body)).StatusCode);
        var second=await client.PostAsJsonAsync("/webhooks/infobip/incoming",body);using var json=JsonDocument.Parse(await second.Content.ReadAsStringAsync());Assert.Equal(0,json.RootElement.GetProperty("received").GetInt32());
        client.DefaultRequestHeaders.Authorization=null;await Token(client);
        Assert.Equal(HttpStatusCode.OK,(await client.PostAsJsonAsync("/api/login",new Login("ana","test-password"))).StatusCode);
        await Token(client);var conversations=await client.GetFromJsonAsync<JsonElement>("/api/conversations");Assert.Equal(1,conversations.GetArrayLength());
        var c=conversations[0];var id=c.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK,(await client.PostAsJsonAsync($"/api/conversations/{id}/claim",new Change(c.GetProperty("version").GetInt32(),null,null))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,(await client.PostAsJsonAsync($"/api/conversations/{id}/reply",new Reply(2,Guid.NewGuid().ToString(),"Real desabilitado"))).StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync("/api/logout",new{})).StatusCode);
    }
    [Fact] public async Task WrongPasswordCannotLoginAndSimulationNotAvailableInLiveMode()
    {
        using var client=Client();await Token(client);Assert.Equal(HttpStatusCode.Unauthorized,(await client.PostAsJsonAsync("/api/login",new Login("ana","wrong"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await client.PostAsJsonAsync("/api/login",new Login("ana","test-password"))).StatusCode);await Token(client);
        Assert.Equal(HttpStatusCode.NotFound,(await client.PostAsJsonAsync("/api/demo/incoming",new{})).StatusCode);
    }
    public void Dispose(){factory.Dispose();Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
