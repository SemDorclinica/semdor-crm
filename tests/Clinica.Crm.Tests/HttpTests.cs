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
                ["META_WA_TOKEN"]="token-sintetico-da-meta-0000",["META_WA_PHONE_NUMBER_ID"]="1098765432101",["META_WA_VERIFY_TOKEN"]="verificacao-sintetica-24-caracteres",["META_WA_APP_SECRET"]="segredo-sintetico-do-app",
                ["META_WA_SENDER"]="447860088970",["META_WA_TEST_RECIPIENT"]="5511999990001",["CRM_WEBHOOK_PASSWORD"]=HookPassword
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
        foreach(var path in new[]{"/","/health","/api/session","/api/conversations","/webhooks/sms/incoming"})
        {
            var response=await factory.Server.SendAsync(ctx=>{ctx.Connection.LocalPort=5188;ctx.Request.Method="GET";ctx.Request.Path=path;});
            Assert.Equal(404,response.Response.StatusCode);
        }
        var hook=await factory.Server.SendAsync(ctx=>{ctx.Connection.LocalPort=5188;ctx.Request.Method="POST";ctx.Request.Path="/webhooks/sms/incoming";});
        Assert.Equal(401,hook.Response.StatusCode);
    }
    [Fact] public async Task WebhookRequiresAuthAndReplayedBatchIsDeduplicated()
    {
        // O webhook da Meta é autenticado pela assinatura do corpo (X-Hub-Signature-256), não pela senha Basic.
        using var client=Client();
        var body="{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"messages\",\"value\":{\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"447860088970\",\"phone_number_id\":\"1098765432101\"},\"contacts\":[{\"profile\":{\"name\":\"Exemplo\"},\"wa_id\":\"5511999990001\"}],\"messages\":[{\"from\":\"5511999990001\",\"id\":\"test-message\",\"timestamp\":\""+DateTimeOffset.UtcNow.ToUnixTimeSeconds()+"\",\"type\":\"text\",\"text\":{\"body\":\"Olá\"}}]}}]}]}";
        HttpRequestMessage Hook(string? assinatura){var r=new HttpRequestMessage(HttpMethod.Post,"/webhooks/meta"){Content=new StringContent(body,Encoding.UTF8,"application/json")};if(assinatura is not null)r.Headers.Add("X-Hub-Signature-256",assinatura);return r;}
        var valida="sha256="+Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes("segredo-sintetico-do-app"),Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.SendAsync(Hook(null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await client.SendAsync(Hook("sha256="+new string('0',64)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await client.SendAsync(Hook(valida))).StatusCode);
        var second=await client.SendAsync(Hook(valida));using var json=JsonDocument.Parse(await second.Content.ReadAsStringAsync());Assert.Equal(0,json.RootElement.GetProperty("received").GetInt32());
        await Token(client);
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
