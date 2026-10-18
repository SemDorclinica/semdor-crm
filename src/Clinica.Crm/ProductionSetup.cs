using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

namespace Clinica.Crm;

public static class ProductionSetup {
    public static void Validate(IConfiguration config, IWebHostEnvironment env) {
        if (!env.IsProduction()) throw new InvalidOperationException("CRM_PROFILE=production exige ASPNETCORE_ENVIRONMENT=Production.");
        var data = PrivateDirectory(config, "CRM_DATA_DIR", env.ContentRootPath);
        var keys = PrivateDirectory(config, "CRM_KEYS_DIR", env.ContentRootPath);
        if (Contains(data, keys) || Contains(keys, data)) throw new InvalidOperationException("Separe os diretórios persistentes de dados e chaves.");
        var agents = config["CRM_AGENTS_FILE"];
        // Com o login do sistema não há arquivo de contas; se houver um, ele continua tendo de
        // morar fora da aplicação.
        if (config["CRM_CLINIC_LOGIN"] == "true" && string.IsNullOrWhiteSpace(agents)) { }
        else if (string.IsNullOrWhiteSpace(agents) || !Path.IsPathFullyQualified(agents) || Contains(env.ContentRootPath, Path.GetFullPath(agents)))
            throw new InvalidOperationException("CRM_AGENTS_FILE deve ficar em configuração privada externa à aplicação.");
        var ui = HttpsOrigin(config["CRM_UI_URL"]); var media = HttpsOrigin(config["CRM_PUBLIC_URL"]);
        var hosts = (config["AllowedHosts"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hosts.Length == 0 || hosts.Any(h => Uri.CheckHostName(h) == UriHostNameType.Unknown || h.Contains('*'))
            || !hosts.Contains(ui.Host, StringComparer.OrdinalIgnoreCase) || !hosts.Contains(media.Host, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("AllowedHosts exige nomes explícitos correspondentes à interface e à entrega de mídia.");
        _ = ProxyOptions(config);
        if (config["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] == "true")
            throw new InvalidOperationException("Use CRM_TRUSTED_PROXIES explícitos em vez de habilitar encaminhamento global.");
        var certificate = config["CRM_KEY_CERTIFICATE_FILE"];
        if (!OperatingSystem.IsWindows() && string.IsNullOrEmpty(certificate))
            throw new InvalidOperationException("Configure certificado privado para proteger as chaves persistentes nesta plataforma.");
        if (!string.IsNullOrEmpty(certificate)) {
            if (!Path.IsPathFullyQualified(certificate) || Contains(env.ContentRootPath, Path.GetFullPath(certificate)))
                throw new InvalidOperationException("O certificado das chaves deve ficar fora da aplicação.");
            using var cert = Certificate(config);
        }
    }
    static string PrivateDirectory(IConfiguration config, string key, string contentRoot) {
        var path = config[key];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || Contains(contentRoot, Path.GetFullPath(path)) || Contains(path, contentRoot))
            throw new InvalidOperationException(key + " exige diretório persistente absoluto fora da aplicação.");
        return Path.GetFullPath(path);
    }
    static bool Contains(string parent, string child) {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)); child = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        return child.Equals(parent, comparison) || child.StartsWith(parent + Path.DirectorySeparatorChar, comparison);
    }
    public static Uri HttpsOrigin(string? value) {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort
            || uri.UserInfo != "" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "" || uri.Host.Length == 0)
            throw new InvalidOperationException("Produção exige URLs HTTPS sem credenciais, caminhos, parâmetros ou porta alternativa.");
        return uri;
    }
    public static ForwardedHeadersOptions ProxyOptions(IConfiguration config) {
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1, RequireHeaderSymmetry = true };
        options.KnownNetworks.Clear(); options.KnownProxies.Clear();
        var values = (config["CRM_TRUSTED_PROXIES"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (values.Length == 0) options.ForwardedHeaders = ForwardedHeaders.None;
        if (values.Length > 8) throw new InvalidOperationException("Configure até oito proxies explícitos.");
        foreach (var raw in values) {
            if (!IPAddress.TryParse(raw, out var ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                throw new InvalidOperationException("CRM_TRUSTED_PROXIES aceita somente endereços IP explícitos.");
            options.KnownProxies.Add(ip);
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) options.KnownProxies.Add(ip.MapToIPv6());
        }
        return options;
    }
    public static void ConfigureKeys(IServiceCollection services, IConfiguration config) {
        var builder = services.AddDataProtection();
        if (config["CRM_PROFILE"] != "production") return;
        if (config["CRM_KEYS_DIR"] is not { Length: > 0 } directory)
            throw new InvalidOperationException("Configure o diretório persistente de chaves de produção.");
        builder.SetApplicationName("Clinica.Crm.production").PersistKeysToFileSystem(new DirectoryInfo(directory));
        if (config["CRM_KEY_CERTIFICATE_FILE"] is { Length: > 0 }) {
            var cert = Certificate(config);
            builder.ProtectKeysWithCertificate(cert).UnprotectKeysWithAnyCertificate(cert);
        } else if (OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi();
        else throw new InvalidOperationException("Proteção das chaves de produção não configurada.");
    }
    static X509Certificate2 Certificate(IConfiguration config) {
        try {
            var cert = new X509Certificate2(config["CRM_KEY_CERTIFICATE_FILE"]!, config["CRM_KEY_CERTIFICATE_PASSWORD"], X509KeyStorageFlags.EphemeralKeySet);
            if (!cert.HasPrivateKey || cert.NotAfter.ToUniversalTime() <= DateTime.UtcNow || cert.NotBefore.ToUniversalTime() > DateTime.UtcNow) {
                cert.Dispose(); throw new CryptographicException();
            }
            return cert;
        } catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) {
            throw new InvalidOperationException("Não foi possível validar o certificado privado das chaves de produção.");
        }
    }
}
