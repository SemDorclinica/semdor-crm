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

public sealed class ReceptionHandoffHttpTests : IDisposable {
    readonly ProductionFixture fixture = new(); readonly WebApplicationFactory<Program> factory; readonly Store store; readonly Settings settings;
    public ReceptionHandoffHttpTests() {
        fixture.Values["CRM_DEMO"] = "true"; fixture.Values["CRM_PROFILE"] = "demo"; fixture.Values["CRM_SEND_ENABLED"] = "false"; fixture.Values["AllowedHosts"] = "localhost";
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development"); foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s => { s.RemoveAll<IHostedService>(); s.AddSingleton<IStartupFilter, Loopback>(); });
        });
        using var client = factory.CreateClient(); store = factory.Services.GetRequiredService<Store>(); settings = factory.Services.GetRequiredService<Settings>();
    }
    async Task<HttpClient> Login(string actor) {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false }); var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        (await client.PostAsJsonAsync("/api/login", new Login(actor, ""))).EnsureSuccessStatusCode();
        session = await client.GetFromJsonAsync<JsonElement>("/api/session"); client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString()); return client;
    }
    Conversation Owned(int n = 1) {
        store.Receive([new("incoming-" + n, settings.Inboxes[0].Sender, "551199999" + n.ToString("0000"), "Pessoa fictícia", "Pergunta administrativa fictícia", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(c => c.Contact.EndsWith(n.ToString("0000"))); return store.Change(c.Id, "bia", "claim", new(c.Version, null, null));
    }
    static Change Move(Conversation c, string? target = null) => new(c.Version, target, "Recepção", "Fim do plantão; conferir os canais solicitados.");
    [Fact] public async Task ReassignmentRequiresLoginAndAntiforgeryEvenForManager() {
        var c = Owned(); using var anonymous = factory.CreateClient(new() { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync($"/api/conversations/{c.Id}/reassign", Move(c))).StatusCode);
        using var ana = await Login("ana"); ana.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await ana.PostAsJsonAsync($"/api/conversations/{c.Id}/reassign", Move(c))).StatusCode);
        Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.Get(c.Id).Notes);
    }
    [Fact] public async Task OnlyManagementSeesDisconnectedAssignmentsAndCanRecoverThem() {
        var c = Owned(); using var bia = await Login("bia");
        Assert.Equal(HttpStatusCode.Forbidden, (await bia.GetAsync("/api/operations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bia.PostAsJsonAsync($"/api/conversations/{c.Id}/reassign", Move(c))).StatusCode);
        using var ana = await Login("ana"); var operations = await ana.GetFromJsonAsync<JsonElement>("/api/operations");
        var item = Assert.Single(operations.GetProperty("handoffs").GetProperty("conversations").EnumerateArray());
        Assert.Equal(new[] { "agentId", "id", "name", "queue", "version" }, item.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal("bia", item.GetProperty("agentId").GetString());
        (await bia.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
        operations = await ana.GetFromJsonAsync<JsonElement>("/api/operations"); Assert.Equal(0, operations.GetProperty("handoffs").GetProperty("total").GetInt32());
        (await bia.PostAsJsonAsync("/api/logout", new { })).EnsureSuccessStatusCode();
        operations = await ana.GetFromJsonAsync<JsonElement>("/api/operations"); Assert.Equal(1, operations.GetProperty("handoffs").GetProperty("total").GetInt32());
    }
    [Fact] public async Task ManagerReleasePreservesMessagesAndFormerOwnerMustClaimBeforeReplying() {
        var c = Owned(); using var ana = await Login("ana"); using var bia = await Login("bia");
        var path = $"/api/conversations/{c.Id}"; var response = await ana.PostAsJsonAsync(path + "/reassign", Move(c)); response.EnsureSuccessStatusCode();
        var updated = await response.Content.ReadFromJsonAsync<JsonElement>(); var version = updated.GetProperty("version").GetInt32();
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("agentId").ValueKind); Assert.Equal("waiting-human", updated.GetProperty("attendanceMode").GetString());
        var saved = store.Get(c.Id); Assert.Equal(JsonSerializer.Serialize(c.Messages), JsonSerializer.Serialize(saved.Messages)); Assert.Equal("ana", Assert.Single(saved.Notes).AgentId);
        Assert.Equal(HttpStatusCode.Conflict, (await bia.PostAsJsonAsync(path + "/reply", new Reply(version, Guid.NewGuid().ToString(), "Orientação administrativa fictícia."))).StatusCode);
        (await bia.PostAsJsonAsync(path + "/claim", new Change(version, null, null))).EnsureSuccessStatusCode();
        Assert.Equal("bia", store.Get(c.Id).AgentId); Assert.Empty(store.Get(c.Id).Messages.Where(m => m.Direction == "out"));
    }
    [Fact] public async Task NewPatientMessageAndFullDestinationAreRejectedWithoutPartialNotes() {
        var c = Owned(); using var ana = await Login("ana"); var path = $"/api/conversations/{c.Id}/reassign";
        store.Receive([new("followup", c.Sender, c.Contact, c.Name, "Outra pergunta fictícia", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal(HttpStatusCode.Conflict, (await ana.PostAsJsonAsync(path, Move(c))).StatusCode);
        c = store.Get(c.Id); var ws = factory.Services.GetRequiredService<WorkspaceStore>(); var p = ws.Team().Single(p => p.Id == "ana"); p.MaxOpenConversations = 1; ws.SaveTeam(p, "ana");
        var other = Owned(2); store.Change(other.Id, "bia", "transfer", new(other.Version, "ana", "Recepção"));
        Assert.Equal(HttpStatusCode.Conflict, (await ana.PostAsJsonAsync(path, Move(c, "ana"))).StatusCode);
        Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.Get(c.Id).Notes); Assert.Equal("bia", store.Get(c.Id).AgentId);
    }
    public void Dispose() { factory.Dispose(); fixture.Dispose(); }
    sealed class Loopback : IStartupFilter {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => { app.Use((c, n) => { c.Connection.RemoteIpAddress = IPAddress.Loopback; return n(); }); next(app); };
    }
}
