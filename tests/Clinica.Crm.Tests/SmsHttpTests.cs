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

public sealed class SmsHttpTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-smshttp-" + Guid.NewGuid());
    readonly WebApplicationFactory<Program> factory;
    const string HookPassword = "fake-webhook-password-32-characters";
    const string LeadToken = "lead-token-for-tests-0123456789";
    public SmsHttpTests()
    {
        Directory.CreateDirectory(dir); var a = new Agent("ana", "Ana");
        File.WriteAllText(Path.Combine(dir, "agents.json"), JsonSerializer.Serialize(new[] { a with { PasswordHash = new PasswordHasher<Agent>().HashPassword(a, "test-password") } }));
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> {
                ["CRM_DEMO"] = "false", ["CRM_WEBHOOK_PORT"] = "5188", ["CRM_DATA_DIR"] = dir, ["CRM_AGENTS_FILE"] = Path.Combine(dir, "agents.json"),
                ["META_WA_TOKEN"] = "token-sintetico-da-meta-0000", ["META_WA_PHONE_NUMBER_ID"] = "1098765432101", ["META_WA_VERIFY_TOKEN"] = "verificacao-sintetica-24-caracteres", ["META_WA_APP_SECRET"] = "segredo-sintetico-do-app",
                ["META_WA_SENDER"] = "447860088970", ["META_WA_TEST_RECIPIENT"] = "5511999990001", ["CRM_WEBHOOK_PASSWORD"] = HookPassword,
                ["CRM_SMS_PROVIDER"] = "zenvia", ["CRM_SMS_FROM"] = "SemDor", ["CRM_SMS_TOKEN"] = "fake-zenvia-token", ["CRM_LEAD_TOKEN"] = LeadToken
            }));
        });
    }
    HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    static async Task Token(HttpClient client)
    {
        using var json = JsonDocument.Parse(await client.GetStringAsync("/api/session"));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", json.RootElement.GetProperty("csrf").GetString());
    }
    async Task<HttpClient> LoggedIn()
    {
        var client = Client(); await Token(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/login", new Login("ana", "test-password"))).StatusCode);
        await Token(client); return client;
    }
    [Fact] public async Task SmsWebhookRequiresAuthAndOpensAnSmsConversationWithCallback()
    {
        using var hook = Client();
        var body = new[] { new { id = "mo-1", from = "5511999990001", text = "Me liga por favor", receivedAt = DateTimeOffset.UtcNow } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await hook.PostAsJsonAsync("/webhooks/sms/incoming", body)).StatusCode);
        hook.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("crm:" + HookPassword)));
        Assert.Equal(HttpStatusCode.OK, (await hook.PostAsJsonAsync("/webhooks/sms/incoming", body)).StatusCode);
        using var replay = JsonDocument.Parse(await (await hook.PostAsJsonAsync("/webhooks/sms/incoming", body)).Content.ReadAsStringAsync());
        Assert.Equal(0, replay.RootElement.GetProperty("received").GetInt32());
        using var client = await LoggedIn();
        var conversations = await client.GetFromJsonAsync<JsonElement>("/api/conversations");
        Assert.Equal("sms", conversations[0].GetProperty("channel").GetString());
        var callbacks = await client.GetFromJsonAsync<JsonElement>("/api/callbacks");
        Assert.Equal("sms", callbacks[0].GetProperty("item").GetProperty("origin").GetString());
        var channels = await client.GetFromJsonAsync<JsonElement>("/api/channels");
        Assert.True(channels.GetProperty("sms").GetProperty("enabled").GetBoolean());
        Assert.Equal("Zenvia", channels.GetProperty("sms").GetProperty("provider").GetString());
    }
    [Fact] public async Task TunnelExposesSmsAndLeadWebhooksOnly()
    {
        foreach (var path in new[] { "/webhooks/sms/incoming", "/webhooks/leads" })
        {
            var response = await factory.Server.SendAsync(ctx => { ctx.Connection.LocalPort = 5188; ctx.Request.Method = "POST"; ctx.Request.Path = path; });
            Assert.Equal(401, response.Response.StatusCode);
        }
        var api = await factory.Server.SendAsync(ctx => { ctx.Connection.LocalPort = 5188; ctx.Request.Method = "POST"; ctx.Request.Path = "/api/callbacks"; });
        Assert.Equal(404, api.Response.StatusCode);
    }
    [Fact] public async Task LeadWebhookNeedsItsOwnTokenAndFeedsTheCallbackQueue()
    {
        using var site = Client();
        var lead = new LeadInput("Paula", "11999990001", "Quer conhecer o tratamento", "Instagram outubro", "Instagram", true, "afternoon");
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.PostAsJsonAsync("/webhooks/leads", lead)).StatusCode);
        site.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("crm:" + HookPassword)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.PostAsJsonAsync("/webhooks/leads", lead)).StatusCode);
        site.DefaultRequestHeaders.Authorization = null; site.DefaultRequestHeaders.Add("X-CRM-Lead-Token", LeadToken);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsJsonAsync("/webhooks/leads", lead)).StatusCode);
        using var client = await LoggedIn();
        var item = (await client.GetFromJsonAsync<JsonElement>("/api/callbacks"))[0].GetProperty("item");
        var id = item.GetProperty("id").GetString();
        var attempt = await client.PostAsJsonAsync($"/api/callbacks/{id}/attempt", new CallbackAttemptInput(item.GetProperty("version").GetInt32(), "answered", "Falou com a Paula"));
        Assert.Equal(HttpStatusCode.OK, attempt.StatusCode);
        var version = (await attempt.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("item").GetProperty("version").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/callbacks/{id}/close", new CallbackClose(version, "scheduled", null))).StatusCode);
        var summary = await client.GetFromJsonAsync<JsonElement>("/api/callbacks/summary?days=7");
        Assert.Equal(1, summary.GetProperty("scheduled").GetInt32());
        Assert.Equal("Instagram outubro", summary.GetProperty("byCampaign")[0].GetProperty("key").GetString());
    }
    public void Dispose() { factory.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch (IOException) { } }
}
