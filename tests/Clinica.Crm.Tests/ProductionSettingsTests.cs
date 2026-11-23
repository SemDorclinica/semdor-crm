using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Xml.Linq;
using Clinica.Crm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ProductionFixture : IDisposable {
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "crm-production-" + Guid.NewGuid().ToString("N"));
    public Dictionary<string, string?> Values { get; }
    public ProductionFixture() {
        Directory.CreateDirectory(Root);
        var agent = new Agent("ana", "Ana fictícia");
        File.WriteAllText(Path.Combine(Root, "accounts.json"), JsonSerializer.Serialize(new[] { agent with { PasswordHash = new PasswordHasher<Agent>().HashPassword(agent, "test-password") } }));
        using var rsa = RSA.Create(2048); var request = new CertificateRequest("CN=synthetic-crm-key-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllBytes(Path.Combine(Root, "synthetic-key.pfx"), cert.Export(X509ContentType.Pfx, "synthetic-certificate-password"));
        Values = new() {
            ["CRM_DEMO"] = "false", ["CRM_PROFILE"] = "production", ["CRM_SEND_ENABLED"] = "false",
            ["CRM_DATA_DIR"] = Path.Combine(Root, "data"), ["CRM_KEYS_DIR"] = Path.Combine(Root, "keys"), ["CRM_AGENTS_FILE"] = Path.Combine(Root, "accounts.json"),
            ["CRM_KEY_CERTIFICATE_FILE"] = Path.Combine(Root, "synthetic-key.pfx"), ["CRM_KEY_CERTIFICATE_PASSWORD"] = "synthetic-certificate-password",
            ["CRM_UI_URL"] = "https://crm.example", ["CRM_PUBLIC_URL"] = "https://messages.example", ["AllowedHosts"] = "crm.example;messages.example",
            ["META_WA_TOKEN"] = "token-sintetico-da-meta-0000", ["META_WA_PHONE_NUMBER_ID"] = "1098765432101", ["META_WA_VERIFY_TOKEN"] = "verificacao-sintetica-24-caracteres", ["META_WA_APP_SECRET"] = "segredo-sintetico-do-app", ["META_WA_SENDER"] = "5511000000001",
            ["CRM_WEBHOOK_PASSWORD"] = "synthetic-webhook-password-at-least-24-chars", ["CRM_TRUSTED_PROXIES"] = "127.0.0.1"
        };
    }
    public IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(Values).Build();
    public IWebHostEnvironment Environment(string name = "Production", string version = "app-v1") => new EnvironmentStub(name, Path.Combine(Root, version));
    sealed class EnvironmentStub(string name, string root) : IWebHostEnvironment {
        public string EnvironmentName { get; set; } = name;
        public string ContentRootPath { get; set; } = root;
        public string WebRootPath { get; set; } = Path.Combine(root, "wwwroot");
        public string ApplicationName { get; set; } = "Clinica.Crm";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
    // WebApplicationFactory can finish disposal before Minimal Hosting Main
    // unwinds its installation-lock scope. Do not restart or remove test data
    // until that exclusive lease has actually ended.
    public async Task WaitForDatabaseRelease() {
        if (!Values.TryGetValue("CRM_DATA_DIR", out var data) || string.IsNullOrEmpty(data)) return;
        var path = Path.Combine(data, "crm.db.lock");
        if (!File.Exists(path)) return;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true) {
            try {
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(10)) {
                await Task.Delay(25).ConfigureAwait(false);
            }
        }
    }
    public void Dispose() {
        WaitForDatabaseRelease().GetAwaiter().GetResult();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(Root, true);
    }
}
public sealed class ProductionSettingsTests : IDisposable {
    readonly ProductionFixture fixture = new();
    [Fact] public async Task FixtureWaitsForExclusiveDatabaseLeaseBeforeContinuing() {
        Directory.CreateDirectory(fixture.Values["CRM_DATA_DIR"]!);
        var path = Path.Combine(fixture.Values["CRM_DATA_DIR"]!, "crm.db.lock");
        using var lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var release = fixture.WaitForDatabaseRelease();
        Assert.False(release.IsCompleted);
        lease.Dispose();
        await release;
        using var reopened = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(reopened.CanRead);
    }
    [Fact] public void ProductionIsExplicitAndSendsRemainDisabledUntilConfigured() {
        var settings = Settings.Read(fixture.Config(), fixture.Environment());
        Assert.True(settings.Production); Assert.False(settings.Demo); Assert.False(settings.SendEnabled); Assert.Equal("production", settings.Profile);
        Assert.Empty(settings.TestRecipient); Assert.True(settings.AllowsRecipient("5511999990002"));
        Assert.NotNull(settings.SendRestriction("5511999990002", settings.Inboxes[0].Sender));
        fixture.Values.Remove("CRM_PROFILE"); fixture.Values["META_WA_TEST_RECIPIENT"] = "5511999990001";
        var pilot = Settings.Read(fixture.Config(), fixture.Environment()); Assert.False(pilot.Production); Assert.Equal("pilot", pilot.Profile);
        Assert.False(pilot.AllowsRecipient("5511999990002"));
    }
    [Theory][InlineData("CRM_DATA_DIR")][InlineData("CRM_KEYS_DIR")][InlineData("CRM_AGENTS_FILE")]
    [InlineData("CRM_UI_URL")][InlineData("CRM_PUBLIC_URL")][InlineData("AllowedHosts")]
    public void MissingPersistentOrTlsConfigurationPreventsStartup(string key) {
        fixture.Values.Remove(key); Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
    }
    [Theory][InlineData("Development")][InlineData("Staging")]
    public void ProductionCannotUseDevelopmentOrStaging(string environment) => Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment(environment)));
    [Theory][InlineData("http://crm.example")][InlineData("https://secret@crm.example")][InlineData("https://crm.example/path")]
    [InlineData("https://crm.example?key=synthetic")][InlineData("https://crm.example:8443")]
    public void UnsafeOriginIsRefusedWithoutEchoingInput(string url) {
        fixture.Values["CRM_UI_URL"] = url;
        var error = Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment())); Assert.DoesNotContain(url, error.Message);
    }
    [Fact] public void PersistentDirectoriesCannotBeRelativeInsideTheReleaseOrOverlap() {
        foreach (var data in new[] { "relative-data", fixture.Environment().ContentRootPath, Path.Combine(fixture.Environment().ContentRootPath, "data"), fixture.Root }) {
            fixture.Values["CRM_DATA_DIR"] = data; Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
        }
    }
    [Theory][InlineData("*")][InlineData("crm.example")][InlineData("*.example;messages.example")]
    public void HostsMustExplicitlyAllowBothOrigins(string hosts) {
        fixture.Values["AllowedHosts"] = hosts; Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
    }
    [Theory][InlineData("5511000000001,5511000000002")][InlineData("123")]
    public void ExactlyOneValidSenderIsRequired(string numbers) {
        fixture.Values["META_WA_SENDER"] = numbers; Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
    }
    [Theory][InlineData("0.0.0.0")][InlineData("::")][InlineData("10.0.0.0/8")][InlineData("*")]
    public void TrustedProxiesMustBeExplicitIpAddresses(string proxy) {
        fixture.Values["CRM_TRUSTED_PROXIES"] = proxy; Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
    }
    [Fact] public void NoTrustedProxyMeansForwardedHeadersAreDisabledInsteadOfTrustingEveryone() {
        fixture.Values.Remove("CRM_TRUSTED_PROXIES"); Assert.Equal(ForwardedHeaders.None, ProductionSetup.ProxyOptions(fixture.Config()).ForwardedHeaders);
        fixture.Values["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true";
        Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
    }
    [Fact] public void BadCertificateProducesAConfigurationErrorWithoutPathsOrPasswords() {
        fixture.Values["CRM_KEY_CERTIFICATE_PASSWORD"] = "wrong-synthetic-password";
        var error = Assert.Throws<InvalidOperationException>(() => Settings.Read(fixture.Config(), fixture.Environment()));
        Assert.DoesNotContain(fixture.Root, error.Message); Assert.DoesNotContain("wrong-synthetic-password", error.Message);
    }
    [Fact] public void EncryptedKeysSurviveReleaseChangesAndDoNotDecryptInAnotherInstallation() {
        ServiceProvider Services(string key) {
            var config = fixture.Config(); var settings = Settings.Read(config, fixture.Environment(version: key));
            var services = new ServiceCollection(); services.AddLogging(); services.AddSingleton(settings); services.AddSingleton(config);
            ProductionSetup.ConfigureKeys(services, config); return services.BuildServiceProvider();
        }
        string token;
        using (var a = Services("app-v1")) token = a.GetRequiredService<IDataProtectionProvider>().CreateProtector("synthetic-session").Protect("synthetic payload");
        var files = Directory.GetFiles(fixture.Values["CRM_KEYS_DIR"]!, "*.xml"); Assert.NotEmpty(files);
        Assert.All(files, file => Assert.Contains(XDocument.Load(file).Descendants(), e => e.Name.LocalName == "encryptedSecret"));
        using (var b = Services("app-v2")) Assert.Equal("synthetic payload", b.GetRequiredService<IDataProtectionProvider>().CreateProtector("synthetic-session").Unprotect(token));
        fixture.Values["CRM_KEYS_DIR"] = Path.Combine(fixture.Root, "different-installation-keys");
        using var other = Services("app-v2");
        Assert.Throws<CryptographicException>(() => other.GetRequiredService<IDataProtectionProvider>().CreateProtector("synthetic-session").Unprotect(token));
    }
    public void Dispose() => fixture.Dispose();
}
