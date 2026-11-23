using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;

// O CRM SOBE em produção sem WhatsApp (out/2026): não basta a configuração ser aceita, a
// aplicação inteira tem de abrir, logar e dizer à tela que o canal está desligado.
public sealed class SmsOnlyHttpTests : IDisposable
{
    readonly ProductionFixture fixture = new();
    WebApplicationFactory<Program>? factory;

    public SmsOnlyHttpTests()
    {
        foreach (var k in new[] { "META_WA_TOKEN", "META_WA_PHONE_NUMBER_ID", "META_WA_SENDER", "META_WA_VERIFY_TOKEN", "META_WA_APP_SECRET" }) fixture.Values.Remove(k);
        fixture.Values["CRM_SMS_PROVIDER"] = "zenvia"; fixture.Values["CRM_SMS_TOKEN"] = "synthetic-zenvia-token"; fixture.Values["CRM_SMS_FROM"] = "SemDor";
        _ = new Store(Settings.Read(fixture.Config(), fixture.Environment()));
    }

    HttpClient Client() => (factory ??= new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
        b.UseEnvironment("Production");
        foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
        b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
        b.ConfigureServices(s => s.RemoveAll<IHostedService>());
    })).CreateClient(new() { BaseAddress = new("https://crm.example"), AllowAutoRedirect = false });

    [Fact] public async Task Abre_loga_e_avisa_que_o_WhatsApp_esta_desligado()
    {
        using var client = Client();
        async Task Token() {
            var s = await client.GetFromJsonAsync<JsonElement>("/api/session");
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", s.GetProperty("csrf").GetString());
        }
        await Token();
        (await client.PostAsJsonAsync("/api/login", new Login("ana", "test-password"))).EnsureSuccessStatusCode();
        await Token();
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.Equal("production", session.GetProperty("profile").GetString());
        Assert.True(session.GetProperty("whatsappOff").GetBoolean());
        Assert.Equal(0, session.GetProperty("inboxes").GetArrayLength());
        Assert.True(session.GetProperty("sms").GetProperty("enabled").GetBoolean());
        var channels = await client.GetFromJsonAsync<JsonElement>("/api/channels");
        Assert.Equal(0, channels.GetProperty("whatsapp").GetArrayLength());
    }

    public void Dispose() { factory?.Dispose(); fixture.Dispose(); }
}
