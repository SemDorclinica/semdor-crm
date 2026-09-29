using System.Text.Json;

namespace Clinica.Crm;

public sealed class Settings
{
    public bool Demo { get; init; }
    public bool SendEnabled { get; init; }
    public string Database { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public string TestRecipient { get; init; } = "";
    public string WebhookUser { get; init; } = "crm";
    public string WebhookPassword { get; init; } = "";
    public Agent[] Agents { get; init; } = [];
    public Inbox[] Inboxes { get; init; } = [];
    public static readonly string[] Queues = ["Recepção", "Agendamento", "Financeiro"];

    public static Settings Read(IConfiguration config, IWebHostEnvironment env)
    {
        var demo = config["CRM_DEMO"] == "true";
        if (demo && !env.IsDevelopment()) throw new InvalidOperationException("Demonstração exige Development e acesso local.");
        var directory = config["CRM_DATA_DIR"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clinica", "Crm", demo ? "demo" : "piloto");
        Directory.CreateDirectory(directory);
        var secrets = new Dictionary<string, string>();
        if (!demo && config["CRM_INFOBIP_ENV"] is { Length: > 0 } path)
            foreach (var line in File.ReadLines(path))
            {
                var parts = line.Split('=', 2);
                if (parts.Length == 2 && !parts[0].StartsWith('#')) secrets[parts[0].Trim()] = parts[1].Trim();
            }
        string Get(string key) => config[key] ?? secrets.GetValueOrDefault(key, "");
        var baseUrl = Get("INFOBIP_BASE_URL");
        if (!demo && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !uri.Host.EndsWith(".api.infobip.com", StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort || uri.UserInfo != "" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != ""))
            throw new InvalidOperationException("URL da Infobip inválida.");
        var agents = demo ? new[] { new Agent("ana", "Ana • Recepção"), new Agent("bia", "Bia • Agendamento") }
            : JsonSerializer.Deserialize<Agent[]>(File.ReadAllText(config["CRM_AGENTS_FILE"]
                ?? throw new InvalidOperationException("Configure CRM_AGENTS_FILE com contas individuais.")))!;
        if (agents.Length == 0 || agents.Select(a => a.Id).Distinct().Count() != agents.Length
            || agents.Any(a => string.IsNullOrWhiteSpace(a.Id) || string.IsNullOrWhiteSpace(a.Name) || (!demo && a.PasswordHash.Length < 40)))
            throw new InvalidOperationException("Contas de atendimento inválidas.");
        var inboxes = demo ? new[] { new Inbox("5511000000001", "Recepção • demonstração"), new Inbox("5511000000002", "Agendamento • demonstração") }
            : Get("INFOBIP_WHATSAPP_SENDER").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select((n, i) => new Inbox(n, $"WhatsApp {i + 1}")).ToArray();
        if (inboxes.Length == 0 || inboxes.Any(i => i.Sender.Any(c => !char.IsAsciiDigit(c))))
            throw new InvalidOperationException("Configure os remetentes WhatsApp com DDI, apenas dígitos.");
        if (!demo && (Get("INFOBIP_API_KEY").Length < 10 || Get("CRM_WEBHOOK_PASSWORD").Length < 24
            || string.IsNullOrWhiteSpace(Get("INFOBIP_TEST_RECIPIENT"))))
            throw new InvalidOperationException("Configure a chave, o destinatário de teste e uma senha de webhook com pelo menos 24 caracteres.");
        return new Settings { Demo = demo, SendEnabled = !demo && config["CRM_SEND_ENABLED"] == "true",
            Database = Path.Combine(directory, "crm.db"), BaseUrl = baseUrl, ApiKey = Get("INFOBIP_API_KEY"),
            TestRecipient = Get("INFOBIP_TEST_RECIPIENT"), WebhookPassword = Get("CRM_WEBHOOK_PASSWORD"),
            Agents = agents, Inboxes = inboxes };
    }
}
