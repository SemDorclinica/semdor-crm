using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class OperationalHealthHttpTests : IDisposable {
    readonly ProductionFixture fixture = new(); readonly CapturedLog log = new();
    readonly WebApplicationFactory<Program> factory;
    readonly OperationPulse pulse;
    public OperationalHealthHttpTests() {
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["META_WA_TEST_RECIPIENT"] = "5511999990001";
        fixture.Values["AllowedHosts"] = "localhost"; fixture.Values["CRM_WEBHOOK_PORT"] = "5188";
        var agents = new[] { new Agent("ana", "Gestão fictícia"), new Agent("bia", "Recepção fictícia") };
        File.WriteAllText(fixture.Values["CRM_AGENTS_FILE"]!, JsonSerializer.Serialize(agents.Select(a => a with { PasswordHash = new PasswordHasher<Agent>().HashPassword(a, "test-password") })));
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureLogging(l => l.AddProvider(log));
            b.ConfigureServices(s => {
                s.RemoveAll<IHostedService>(); s.RemoveAll<IClinicConnector>(); s.AddSingleton<IClinicConnector>(new FaultyClinic());
            });
        });
        using var client = factory.CreateClient(); pulse = factory.Services.GetRequiredService<OperationPulse>();
    }
    async Task<HttpClient> Client(string actor) {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        (await client.PostAsJsonAsync("/api/login", new Login(actor, "test-password"))).EnsureSuccessStatusCode(); return client;
    }
    [Fact] public async Task PublicHealthOnlyReturnsReadinessWhileManagementDiagnosticsRequireTheRightRole() {
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        using var unavailable = await anonymous.GetAsync("/health/ready"); Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        var body = await unavailable.Content.ReadFromJsonAsync<JsonElement>(); Assert.Single(body.EnumerateObject()); Assert.Equal("unavailable", body.GetProperty("status").GetString());
        await pulse.Observe(WorkerRoutine.Reception, () => Task.CompletedTask, default);
        using var ready = await anonymous.GetAsync("/health/ready"); Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("{\"status\":\"ready\"}", await ready.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/operations/health")).StatusCode);
        using var attendant = await Client("bia"); Assert.Equal(HttpStatusCode.Forbidden, (await attendant.GetAsync("/api/operations/health")).StatusCode);
        using var manager = await Client("ana"); var report = await manager.GetFromJsonAsync<JsonElement>("/api/operations/health");
        Assert.True(report.GetProperty("ready").GetBoolean()); Assert.Equal("pilot", report.GetProperty("profile").GetString());
        Assert.DoesNotContain(fixture.Root, report.GetRawText()); Assert.DoesNotContain("synthetic-api-key", report.GetRawText());
    }
    [Fact] public async Task UnexpectedFaultHasASafeReferenceAndAnIncidentWithoutLoggingTheException() {
        using var client = await Client("ana"); client.DefaultRequestHeaders.Add("X-CRM-Error-Id", "CANARY-ATTACKER-REFERENCE");
        using var response = await client.GetAsync("/api/clinic"); Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(); var reference = body.GetProperty("reference").GetString()!;
        Assert.True(Guid.TryParseExact(reference, "N", out _)); Assert.Equal(reference, response.Headers.GetValues("X-CRM-Error-Id").Single());
        Assert.DoesNotContain("CANARY", body.GetRawText()); Assert.DoesNotContain(fixture.Root, body.GetRawText());
        Assert.Contains(reference, body.GetProperty("error").GetString()); Assert.Contains("antes de repetir", body.GetProperty("error").GetString());
        Assert.True(response.Headers.CacheControl!.NoStore); Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        var ownLogs = log.Entries.Where(e => e.Event == 2001).ToArray(); Assert.Single(ownLogs); Assert.Contains(reference, ownLogs[0].Text);
        Assert.Null(ownLogs[0].Exception); Assert.DoesNotContain("CANARY", ownLogs[0].Text);
        var report = await client.GetFromJsonAsync<JsonElement>("/api/operations/health");
        var incident = Assert.Single(report.GetProperty("incidents").EnumerateArray()); Assert.Equal(reference, incident.GetProperty("reference").GetString());
        Assert.Equal("central", incident.GetProperty("area").GetString()); Assert.DoesNotContain("CANARY", report.GetRawText());
        using var another = await client.GetAsync("/api/clinic"); Assert.NotEqual(reference, another.Headers.GetValues("X-CRM-Error-Id").Single());
    }
    [Fact] public async Task WebhookListenerStillRefusesReadinessAndPrivateDiagnostics() {
        foreach (var path in new[] { "/health", "/health/ready", "/api/operations/health" }) {
            var response = await factory.Server.SendAsync(ctx => {
                ctx.Connection.LocalPort = 5188; ctx.Request.Method = "GET"; ctx.Request.Path = path;
            });
            Assert.Equal(404, response.Response.StatusCode);
        }
    }
    sealed class FaultyClinic : IClinicConnector {
        public bool Configured => throw new InvalidOperationException("CANARY-PRIVATE-EXCEPTION key=CANARY-SECRET patient=CANARY-NAME");
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => throw new InvalidOperationException();
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new InvalidOperationException();
    }
    sealed class CapturedLog : ILoggerProvider {
        public List<(int Event, string Text, Exception? Exception)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }
        sealed class Logger(CapturedLog owner) : ILogger {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) {
                lock (owner.Entries) owner.Entries.Add((eventId.Id, formatter(state, exception), exception));
            }
        }
    }
    public void Dispose() { factory.Dispose(); fixture.Dispose(); }
}
