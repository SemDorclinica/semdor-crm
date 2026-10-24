using System.Text.Json;

namespace Clinica.Crm;

public sealed class Settings
{
    public bool Demo { get; init; }
    public bool AiSuspended { get; init; }
    /// <summary>A IA do @SemDor (SemDorIA): CRM_SEMDOR_AI_ENABLED=true e ANTHROPIC_API_KEY presentes.</summary>
    public bool SemDorAi { get; init; }
    public bool Production { get; init; }
    public bool SendEnabled { get; init; }
    public string Database { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public string TestRecipient { get; init; } = "";
    public string WebhookUser { get; init; } = "crm";
    public string WebhookPassword { get; init; } = "";
    // Com o login do sistema (CRM_CLINIC_LOGIN=true) a equipe vem da ponte e é relida em
    // segundo plano (ClinicTeamWorker); por isso a lista pode TROCAR depois da partida. Quem
    // lê recebe sempre um array inteiro — nunca um que está sendo montado.
    Agent[] agents = [];
    public Agent[] Agents { get => Volatile.Read(ref agents); init => agents = value; }
    public bool ClinicLogin { get; init; }
    public void ReplaceAgents(Agent[] next)
    {
        if (!ClinicLogin) throw new InvalidOperationException("A equipe só troca em segundo plano com o login do sistema.");
        Volatile.Write(ref agents, next);
    }
    /// <summary>Acrescenta quem acabou de entrar e ainda não estava na última leitura da equipe.</summary>
    public void EnsureAgent(Agent agent)
    {
        if (!ClinicLogin) return;
        while (true) {
            var atual = Volatile.Read(ref agents);
            if (atual.Any(a => a.Id == agent.Id)) return;
            if (Interlocked.CompareExchange(ref agents, [.. atual, agent], atual) == atual) return;
        }
    }
    public Inbox[] Inboxes { get; init; } = [];
    public SmsOptions Sms { get; init; } = SmsOptions.Off;
    public string LeadToken { get; init; } = "";
    // Modo Recepção (out/2026, docs/modo-recepcao.md): as origens que podem abrir o CRM DENTRO de
    // outra página — o app da Recepção é https://0.0.0.0 (o BlazorWebView da suíte). Vazio = o CRM
    // não abre em moldura nenhuma e os cookies continuam SameSite=Strict, como sempre.
    public string[] EmbedOrigins { get; init; } = [];
    public static string[] ReadEmbedOrigins(string? value)
    {
        var origins = (value ?? "").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var o in origins)
            if (!Uri.TryCreate(o, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.PathAndQuery != "/" || o.EndsWith('/') || u.UserInfo.Length > 0)
                throw new InvalidOperationException("CRM_EMBED_ORIGINS aceita só origens https, sem caminho (ex.: https://0.0.0.0).");
        return origins;
    }
    // WhatsApp senders plus the SMS channel when it is configured.
    // Sem nenhuma variável INFOBIP_* o WhatsApp fica DESLIGADO (out/2026: a clínica sobe o CRM
    // só com SMS e liga o WhatsApp depois). Configuração pela metade continua sendo erro.
    // O sinal vem da LEITURA da configuração, nunca de uma lista de números vazia: quem monta
    // Settings à mão (testes, ferramentas) continua com o WhatsApp ligado, que é o de sempre.
    public bool WhatsAppOff { get; init; }
    /// <summary>A API oficial direta da Meta (Cloud API). Desligada = Infobip (ou WhatsApp desligado).</summary>
    public MetaCloudOptions Meta { get; init; } = MetaCloudOptions.Off;
    public bool WhatsAppEnabled => !WhatsAppOff;
    public bool KnownSender(string sender) => Inboxes.Any(i => i.Sender == sender) || SmsChannel.Is(sender) && Sms.Enabled;
    public static readonly string[] Queues = ["Recepção", "Agendamento", "Financeiro"];
    public string Profile => Demo ? "demo" : Production ? "production" : "pilot";
    public bool AllowsRecipient(string? contact) => Demo || contact is not null && (Production
        ? contact.Length is >= 10 and <= 15 && contact.All(char.IsAsciiDigit)
        : contact == TestRecipient);
    public string? SendRestriction(string contact, string sender) {
        if (Demo) return null;
        if (!SendEnabled) return "Envio real desabilitado nesta instalação.";
        if (!AllowsRecipient(contact)) return Production ? "Telefone de destino inválido. Use DDI e apenas dígitos." : "O piloto permite responder somente ao destinatário de teste configurado.";
        if (SmsChannel.Is(sender)) return Sms.Enabled ? null : "Canal de SMS não configurado nesta instalação.";
        if (!WhatsAppEnabled) return "O WhatsApp não está ligado nesta instalação. Fale por SMS ou por telefone.";
        if (Production && !Inboxes.Any(i => i.Sender == sender)) return "O número de origem não está configurado nesta instalação.";
        return null;
    }

    public static Settings Read(IConfiguration config, IWebHostEnvironment env)
    {
        var demo = config["CRM_DEMO"] == "true";
        var profile = config["CRM_PROFILE"] ?? (demo ? "demo" : "pilot");
        if (profile is not ("demo" or "pilot" or "production") || (profile == "demo") != demo)
            throw new InvalidOperationException("CRM_PROFILE incompatível com o modo de demonstração.");
        var production = profile == "production";
        if (production) ProductionSetup.Validate(config, env);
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
        // WhatsApp desligado = NENHUMA das três variáveis da Infobip. Basta uma preenchida para a
        // instalação ser tratada como WhatsApp ligado e as três passarem a ser exigidas: um erro
        // de digitação não pode desligar o canal em silêncio.
        var infobipOff = baseUrl.Length == 0 && Get("INFOBIP_API_KEY").Length == 0 && Get("INFOBIP_WHATSAPP_SENDER").Length == 0;
        var meta = demo ? MetaCloudOptions.Off : MetaCloudOptions.Read(Get);
        // Um provedor por instalação: os dois juntos dariam duas verdades sobre o mesmo envio.
        if (meta.Enabled && !infobipOff)
            throw new InvalidOperationException("Configure SÓ um provedor de WhatsApp: as variáveis META_WA_* (API oficial da Meta) ou as INFOBIP_*, nunca as duas.");
        var whatsAppOff = !demo && infobipOff && !meta.Enabled;
        if (!demo && !whatsAppOff && !meta.Enabled && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !uri.Host.EndsWith(".api.infobip.com", StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort || uri.UserInfo != "" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != ""))
            throw new InvalidOperationException("URL da Infobip inválida.");
        // Login do sistema: nenhuma conta no CRM — a equipe e a senha vêm da ponte da clínica.
        var clinicLogin = !demo && config["CRM_CLINIC_LOGIN"] == "true";
        if (clinicLogin && !ClinicConnector.HasConfiguration(config))
            throw new InvalidOperationException("CRM_CLINIC_LOGIN=true exige a ponte da clínica configurada (CRM_CLINIC_URL e CRM_CLINIC_KEY).");
        var agents = demo ? new[] { new Agent("ana", "Ana • Recepção"), new Agent("bia", "Bia • Agendamento") }
            : clinicLogin ? []
            : JsonSerializer.Deserialize<Agent[]>(File.ReadAllText(config["CRM_AGENTS_FILE"]
                ?? throw new InvalidOperationException("Configure CRM_AGENTS_FILE com contas individuais.")))!;
        if (!clinicLogin && (agents.Length == 0 || agents.Select(a => a.Id).Distinct().Count() != agents.Length
            || agents.Any(a => string.IsNullOrWhiteSpace(a.Id) || string.IsNullOrWhiteSpace(a.Name) || (!demo && a.PasswordHash.Length < 40))))
            throw new InvalidOperationException("Contas de atendimento inválidas.");
        var inboxes = demo ? new[] { new Inbox("5511000000001", "Recepção • demonstração") }
            : whatsAppOff ? [] : meta.Enabled ? [new Inbox(meta.Sender, "WhatsApp 1")] : Get("INFOBIP_WHATSAPP_SENDER").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select((n, i) => new Inbox(n, $"WhatsApp {i + 1}")).ToArray();
        if (!whatsAppOff && inboxes.Length == 0 || inboxes.Any(i => i.Sender.Any(c => !char.IsAsciiDigit(c))))
            throw new InvalidOperationException("Configure os remetentes WhatsApp com DDI, apenas dígitos.");
        if (production && !whatsAppOff && (inboxes.Length != 1 || inboxes[0].Sender.Length is < 10 or > 15))
            throw new InvalidOperationException("Produção exige um único remetente WhatsApp, com DDI e 10 a 15 dígitos.");
        // O destinatário de teste do piloto vale para os dois provedores (o nome é o de sempre).
        var testRecipient = Get("INFOBIP_TEST_RECIPIENT") is { Length: > 0 } tr ? tr : Get("META_WA_TEST_RECIPIENT");
        if (!demo && (!whatsAppOff && !meta.Enabled && Get("INFOBIP_API_KEY").Length < 10 || Get("CRM_WEBHOOK_PASSWORD").Length < 24
            || !production && string.IsNullOrWhiteSpace(testRecipient)))
            throw new InvalidOperationException("Configure a chave e a senha de webhook; o piloto também exige destinatário de teste.");
        var sms = SmsOptions.Read(Get, demo);
        if (whatsAppOff && !sms.Enabled)
            throw new InvalidOperationException("Sem WhatsApp, configure o canal de SMS (CRM_SMS_PROVIDER): a central precisa de pelo menos um canal.");
        return new Settings { SemDorAi = !demo && config["CRM_SEMDOR_AI_ENABLED"] == "true" && !string.IsNullOrWhiteSpace(config["ANTHROPIC_API_KEY"]), ClinicLogin = clinicLogin, WhatsAppOff = whatsAppOff, AiSuspended = config["CRM_AI_SUSPENDED"] != "false", Demo = demo, Production = production, SendEnabled = !demo && config["CRM_SEND_ENABLED"] == "true",
            Database = Path.Combine(directory, "crm.db"), BaseUrl = baseUrl, ApiKey = Get("INFOBIP_API_KEY"),
            TestRecipient = testRecipient, Meta = meta, WebhookPassword = Get("CRM_WEBHOOK_PASSWORD"),
            Agents = agents, Inboxes = inboxes, Sms = sms,
            LeadToken = demo ? "demo-lead-token-local-0000000000" : Get("CRM_LEAD_TOKEN") is { Length: >= 24 } lead ? lead : "",
            EmbedOrigins = ReadEmbedOrigins(Get("CRM_EMBED_ORIGINS")) };
    }
}
