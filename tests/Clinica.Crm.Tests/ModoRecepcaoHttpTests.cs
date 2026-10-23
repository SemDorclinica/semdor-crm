using Clinica.Crm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;

// Modo Recepção (docs/modo-recepcao.md): só a origem do app da Recepção pode pôr o CRM numa
// moldura, e só com ela os cookies deixam de ser Strict. Sem a variável, tudo como antes.
public sealed class ModoRecepcaoHttpTests : IDisposable
{
    readonly ProductionFixture fixture = new();
    readonly WebApplicationFactory<Program> factory;

    public ModoRecepcaoHttpTests()
    {
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["INFOBIP_TEST_RECIPIENT"] = "5511999990001";
        fixture.Values["AllowedHosts"] = "localhost"; fixture.Values["CRM_WEBHOOK_PORT"] = "5188";
        fixture.Values["CRM_EMBED_ORIGINS"] = "https://0.0.0.0";
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s => s.RemoveAll<IHostedService>());
        });
    }

    [Fact] public async Task So_a_origem_da_Recepcao_pode_emoldurar_e_os_cookies_atravessam_a_moldura()
    {
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        using var r = await client.GetAsync("/api/session");
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors https://0.0.0.0;", csp);
        Assert.DoesNotContain("frame-ancestors 'none'", csp);
        var antiforgery = r.Headers.GetValues("Set-Cookie").Single(c => c.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("samesite=none", antiforgery, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://0.0.0.0")]
    [InlineData("https://0.0.0.0/")]
    [InlineData("https://app.exemplo/caminho")]
    [InlineData("*")]
    public void Origem_que_nao_e_https_pura_e_recusada_na_partida(string origem)
        => Assert.Throws<InvalidOperationException>(() => Settings.ReadEmbedOrigins(origem));

    [Fact] public void Varias_origens_e_nenhuma()
    {
        Assert.Equal(["https://0.0.0.0", "https://recepcao.exemplo:8443"], Settings.ReadEmbedOrigins("https://0.0.0.0, https://recepcao.exemplo:8443"));
        Assert.Empty(Settings.ReadEmbedOrigins(null));
        Assert.Empty(Settings.ReadEmbedOrigins("  "));
    }

    public void Dispose() { factory.Dispose(); fixture.Dispose(); }
}
