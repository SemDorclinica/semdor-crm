using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using Clinica.Crm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ProductionHttpTests : IDisposable {
    readonly ProductionFixture fixture = new();
    readonly Sender sender = new();
    public ProductionHttpTests() { _ = new Store(Settings.Read(fixture.Config(),fixture.Environment())); }
    WebApplicationFactory<Program>? factory;
    WebApplicationFactory<Program> Factory() => factory ??= new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
        b.UseEnvironment("Production");
        // Minimal hosting reads key configuration during CreateBuilder. Provide
        // host settings before entry-point code, as real environment variables do.
        foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
        b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
        b.ConfigureServices(s => {
            s.RemoveAll<IHostedService>();
            s.RemoveAll<IMessageSender>(); s.AddSingleton<IMessageSender>(sender);
        });
    });
    HttpClient Client() => Factory().CreateClient(new() { BaseAddress = new("https://crm.example"), AllowAutoRedirect = false });
    static async Task Token(HttpClient client) {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
    }
    static async Task<HttpResponseMessage> Login(HttpClient client) {
        await Token(client);
        var response = await client.PostAsJsonAsync("/api/login", new Login("ana", "test-password")); response.EnsureSuccessStatusCode();
        await Token(client); return response;
    }
    [Fact] public async Task ProductionLoginUsesSecureCookieAndPersistentEncryptedKeysAcrossRestart() {
        string cookie;
        using (var client = Client()) {
            using var login = await Login(client);
            var cookies = login.Headers.GetValues("Set-Cookie"); var auth = Assert.Single(cookies.Where(c => c.StartsWith("clinica.crm.production=")));
            Assert.Contains("secure", auth); Assert.Contains("httponly", auth); Assert.Contains("samesite=strict", auth);
            cookie = auth.Split(';')[0];
            var session = await client.GetFromJsonAsync<JsonElement>("/api/session"); Assert.Equal("production", session.GetProperty("profile").GetString());
            (await client.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
            Assert.True(factory!.Services.GetRequiredService<Store>().TeamConnections().Single(p => p.Id == "ana").Connected);
        }
        var files = Directory.GetFiles(fixture.Values["CRM_KEYS_DIR"]!, "*.xml"); Assert.NotEmpty(files);
        Assert.All(files, file => Assert.Contains(XDocument.Load(file).Descendants(), e => e.Name.LocalName == "encryptedSecret"));
        await factory!.DisposeAsync(); factory = null;
        // Minimal-hosting Main can still be completing its using/finally after
        // StopAsync returns. Wait for the old instance's exclusive lock to close
        // before starting the next one; production's single-instance guard stays intact.
        await WaitForDatabaseRelease(Path.Combine(fixture.Values["CRM_DATA_DIR"]!, "crm.db.lock"));
        using var restarted = Client(); restarted.DefaultRequestHeaders.Add("Cookie", cookie);
        var after = await restarted.GetFromJsonAsync<JsonElement>("/api/session"); Assert.Equal("ana", after.GetProperty("agentId").GetString());
        Assert.Equal(HttpStatusCode.OK, (await restarted.GetAsync("/api/conversations")).StatusCode);
        Assert.False(factory!.Services.GetRequiredService<Store>().TeamConnections().Single(p => p.Id == "ana").Connected);
        restarted.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); restarted.DefaultRequestHeaders.Add("X-CSRF-TOKEN", after.GetProperty("csrf").GetString());
        (await restarted.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
        Assert.True(factory.Services.GetRequiredService<Store>().TeamConnections().Single(p => p.Id == "ana").Connected);
    }
    static async Task WaitForDatabaseRelease(string path) {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (true) {
            try {
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline) { await Task.Delay(25); }
        }
    }
    [Theory][InlineData("127.0.0.1", true, 200)][InlineData("192.0.2.20", true, 400)][InlineData("127.0.0.1", false, 400)]
    public async Task HttpsForwardingRequiresKnownProxyAndPairedHeaders(string ip, bool forwarded, int status) {
        using var client = Client();
        var context = await Factory().Server.SendAsync(ctx => {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip); ctx.Request.Scheme = "http";
            ctx.Request.Host = new("crm.example"); ctx.Request.Method = "GET"; ctx.Request.Path = "/api/session";
            if (forwarded) { ctx.Request.Headers["X-Forwarded-For"] = "192.0.2.1"; ctx.Request.Headers["X-Forwarded-Proto"] = "https"; }
        });
        Assert.Equal(status, context.Response.StatusCode);
        if (status == 200) Assert.True(context.Request.IsHttps);
    }
    [Fact] public async Task SpoofedHostIsRefusedBeforeReturningSession() {
        using var client = Client();
        using var response = await client.GetAsync("https://attacker.example/api/session");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.DoesNotContain("csrf", await response.Content.ReadAsStringAsync());
    }
    [Theory][InlineData(true)][InlineData(false)] public async Task ReceptionWorksWithAiSuspendedAndHistoricalObservationOptIn(bool suspended) {
        fixture.Values["CRM_AI_SUSPENDED"] = suspended ? "true" : "false";
        fixture.Values["CRM_SEND_ENABLED"] = "true";
        using var client = Client(); await Login(client);
        var store = Factory().Services.GetRequiredService<Store>(); var workspace = Factory().Services.GetRequiredService<WorkspaceStore>();
        Assert.Equal("observer", store.AiConfiguration().Mode); Assert.Empty(store.Knowledge()); Assert.Empty(store.TrainingCases());
        foreach (var contact in new[] { "5511999990001", "5511999990002" }) {
            store.Receive([new("synthetic-" + contact, "5511000000001", contact, "Pessoa fictÃ­cia", "Como consultar horÃ¡rios?", "TEXT", DateTimeOffset.UtcNow)]);
            var c = store.List().Single(c => c.Contact == contact);
            using var claim = await client.PostAsJsonAsync($"/api/conversations/{c.Id}/claim", new Change(c.Version, null, null)); claim.EnsureSuccessStatusCode();
            c = store.Get(c.Id); var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "A recepÃ§Ã£o consulta os horÃ¡rios e confirma com vocÃª.");
            using var sent = await client.PostAsJsonAsync($"/api/conversations/{c.Id}/reply", reply); sent.EnsureSuccessStatusCode();
            using var duplicate = await client.PostAsJsonAsync($"/api/conversations/{c.Id}/reply", reply); duplicate.EnsureSuccessStatusCode();
        }
        Assert.Equal(2, sender.Contacts.Count); Assert.Equal(2, sender.Contacts.Distinct().Count()); Assert.Empty(store.AiJobs()); Assert.Empty(store.AiRuns());
        var state = JsonSerializer.SerializeToElement(store.LearningState("ana", workspace));
        if (suspended) { Assert.Empty(state.GetProperty("candidates").EnumerateArray()); Assert.False(store.AiConfiguration().Enabled); }
        else { var candidate = Assert.Single(state.GetProperty("candidates").EnumerateArray()); Assert.Equal(2, candidate.GetProperty("Occurrences").GetInt32()); Assert.Equal("pending", candidate.GetProperty("Status").GetString()); }
        Assert.Empty(store.Knowledge());
        var config = store.AiConfiguration(); config.Mode = "copilot";
        using var switchMode = await client.PostAsJsonAsync("/api/ai/config", config); Assert.Equal(HttpStatusCode.Conflict, switchMode.StatusCode);
        Assert.Equal("observer", store.AiConfiguration().Mode);
    }
    [Fact] public async Task PausedProductionCannotSendEvenWithAValidPatient() {
        using var client = Client(); await Login(client);
        var store = Factory().Services.GetRequiredService<Store>();
        store.Receive([new("synthetic-paused", "5511000000001", "5511999990002", "Pessoa fictÃ­cia", "Como consultar horÃ¡rios?", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); c = store.TakeHuman(c.Id, "ana", c.Version);
        using var reply = await client.PostAsJsonAsync($"/api/conversations/{c.Id}/reply", new Reply(c.Version, Guid.NewGuid().ToString(), "A recepÃ§Ã£o confirma a disponibilidade."));
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode); Assert.Empty(sender.Contacts);
        Assert.DoesNotContain(store.Get(c.Id).Messages, m => m.Direction == "out");
    }
    sealed class Sender : IMessageSender {
        public List<string> Contacts { get; } = [];
        public Task<SendResult> Send(Conversation c, Message m) { Contacts.Add(c.Contact); return Task.FromResult(new SendResult("delivered")); }
    }
    public void Dispose() { factory?.Dispose(); fixture.Dispose(); }
}
