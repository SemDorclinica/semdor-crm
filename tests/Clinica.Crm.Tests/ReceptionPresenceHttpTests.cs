using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Claims;
using Clinica.Crm;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ReceptionPresenceHttpTests : IDisposable {
    readonly ProductionFixture fixture = new(); readonly WebApplicationFactory<Program> factory; readonly PresenceClock clock = new();
    public ReceptionPresenceHttpTests() {
        fixture.Values["CRM_DEMO"] = "true"; fixture.Values["CRM_PROFILE"] = "demo"; fixture.Values["CRM_SEND_ENABLED"] = "false"; fixture.Values["AllowedHosts"] = "localhost";
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development"); foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s => { s.RemoveAll<IHostedService>(); s.RemoveAll<TimeProvider>(); s.AddSingleton<TimeProvider>(clock); s.AddSingleton<IStartupFilter, Loopback>(); });
        });
    }
    async Task<(HttpClient Client, string Cookie)> Login(string actor = "ana") {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        using var result = await client.PostAsJsonAsync("/api/login", new Login(actor, "")); result.EnsureSuccessStatusCode();
        var cookie = result.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("clinica.crm.demo=")).Split(';')[0];
        session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        return (client, cookie);
    }
    async Task<bool> Connected(HttpClient client, string actor = "ana") {
        var data = await client.GetFromJsonAsync<JsonElement>("/api/workspace");
        return data.GetProperty("teamConnections").EnumerateArray().Single(p => p.GetProperty("id").GetString() == actor).GetProperty("connected").GetBoolean();
    }
    [Fact] public async Task PresenceRequiresAuthenticationAndAntiforgery() {
        using var anonymous = factory.CreateClient(new() { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/presence", new { })).StatusCode);
        var login = await Login(); using var client = login.Client;
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/presence", new { })).StatusCode);
        Assert.False(await Connected(client));
    }
    [Fact] public async Task WorkspaceAndSessionGetRequestsCannotRenewPresence() {
        var login = await Login(); using var client = login.Client; Assert.False(await Connected(client));
        var result = await client.PostAsJsonAsync("/api/presence", new { }); result.EnsureSuccessStatusCode();
        var lease = await result.Content.ReadFromJsonAsync<JsonElement>(); Assert.True(lease.GetProperty("connected").GetBoolean()); Assert.Equal(120, lease.GetProperty("leaseSeconds").GetInt32());
        clock.Advance(TimeSpan.FromSeconds(119)); Assert.True(await Connected(client));
        await client.GetAsync("/api/session"); clock.Advance(TimeSpan.FromSeconds(1)); Assert.False(await Connected(client));
        (await client.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode(); Assert.True(await Connected(client));
    }
    [Fact] public async Task SavedCookieAndDelayedRequestsCannotReenterAfterLogout() {
        var login = await Login(); using var client = login.Client;
        (await client.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/logout", new { })).EnsureSuccessStatusCode();
        using var replay = factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false }); replay.DefaultRequestHeaders.Add("Cookie", login.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replay.GetAsync("/api/workspace")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replay.PostAsJsonAsync("/api/presence", new { })).StatusCode);
        Assert.Null((await replay.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("agentId").GetString());
    }
    [Fact] public async Task AnotherLegitimateLoginStaysConnectedAfterTheFirstLogsOut() {
        var first = await Login(); var second = await Login(); using var a = first.Client; using var b = second.Client;
        (await a.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode(); (await b.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
        (await a.PostAsJsonAsync("/api/logout", new { })).EnsureSuccessStatusCode(); Assert.True(await Connected(b));
        (await b.PostAsJsonAsync("/api/logout", new { })).EnsureSuccessStatusCode();
        Assert.False(factory.Services.GetRequiredService<Store>().TeamConnections().Single(p => p.Id == "ana").Connected);
    }
    [Fact] public async Task HeartbeatUsesCookieIdentityAndServerTimeAndExposesNoSessionIdentifiers() {
        var login = await Login("bia"); using var client = login.Client;
        (await client.PostAsJsonAsync("/api/presence", new { actor = "ana", sessionId = "pretended", seenAt = "2099-01-01T00:00:00Z" })).EnsureSuccessStatusCode();
        Assert.True(await Connected(client, "bia")); Assert.False(await Connected(client, "ana"));
        var workspace = await client.GetFromJsonAsync<JsonElement>("/api/workspace");
        Assert.All(workspace.GetProperty("teamConnections").EnumerateArray(), p => Assert.Equal(new[] { "connected", "id" }, p.EnumerateObject().Select(k => k.Name).Order().ToArray()));
        clock.Advance(TimeSpan.FromSeconds(120)); Assert.False(await Connected(client, "bia"));
    }
    [Fact] public async Task AuthenticatedExpiredSessionCannotResumeWithoutSigningInAgain() {
        var login = await Login(); using var client = login.Client; (await client.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromHours(2)); Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/presence", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/conversations")).StatusCode);
    }
    [Fact] public async Task ProtectedCookieWithoutAServerSessionIsRejected() {
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ana")], CookieAuthenticationDefaults.AuthenticationScheme));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(2) }, CookieAuthenticationDefaults.AuthenticationScheme);
        client.DefaultRequestHeaders.Add("Cookie", options.Cookie.Name + "=" + options.TicketDataFormat.Protect(ticket));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/workspace")).StatusCode);
    }
    [Fact] public async Task ADisconnectedAssigneeIsExcludedByTheRealIncomingHttpWorkflow() {
        var login = await Login(); using var client = login.Client; var services = factory.Services;
        var store = services.GetRequiredService<Store>(); var settings = services.GetRequiredService<Settings>();
        services.GetRequiredService<WorkspaceStore>().SaveRule(new() { Id = Guid.NewGuid().ToString(), Name = "Regra fictícia", Assignment = "agent", AgentId = "ana", Enabled = true }, "ana");
        (await client.PostAsJsonAsync("/api/presence", new { })).EnsureSuccessStatusCode();
        store.Receive([new("online", settings.Inboxes[0].Sender, "5511999990001", "Pessoa fictícia", "Dúvida administrativa", "TEXT", clock.GetUtcNow())]);
        Assert.Equal("ana", store.List().Single().AgentId); (await client.PostAsJsonAsync("/api/logout", new { })).EnsureSuccessStatusCode();
        store.Receive([new("offline", settings.Inboxes[0].Sender, "5511999990002", "Pessoa fictícia", "Dúvida administrativa", "TEXT", clock.GetUtcNow())]);
        Assert.Null(store.List().Single(c => c.Contact == "5511999990002").AgentId); Assert.Equal("ana", store.List().Single(c => c.Contact == "5511999990001").AgentId);
    }
    public void Dispose() { factory.Dispose(); fixture.Dispose(); }
    sealed class Loopback : IStartupFilter { public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => { app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress = IPAddress.Loopback; return n(); }); next(app); }; }
}
