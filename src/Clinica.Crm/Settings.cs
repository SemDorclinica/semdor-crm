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
    /// <summary>O nome de quem escreveu sai na mensagem ao paciente (CRM_AGENT_SIGNATURE_ENABLED=true, <see cref="AssinaturaDaEquipe"/>).</summary>
    public bool AgentSignature { get; init; }
    /// <summary>"digitando…" ao paciente pela Cloud API (CRM_WA_TYPING_INDICATOR=true e a Meta ligada; §15). Marca como lida a última dele.</summary>
    public bool PatientTyping { get; init; }
    /// <summary>Encerramento por inatividade (CRM_INACTIVITY_CLOSE_ENABLED=true, <see cref="EncerramentoPorInatividade"/>).</summary>
    public bool InactivityClose { get; init; }
    public string Database { get; init; } = "";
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
    // WhatsApp senders plus the SMS channel when it is configured.
    // Sem nenhuma variável META_WA_* o WhatsApp fica DESLIGADO (a clínica pode subir o CRM só com
    // SMS e ligar o WhatsApp depois). Configuração pela metade continua sendo erro.
    // O sinal vem da LEITURA da configuração, nunca de uma lista de números vazia: quem monta
    // Settings à mão (testes, ferramentas) continua com o WhatsApp ligado, que é o de sempre.
    public bool WhatsAppOff { get; init; }
    /// <summary>A API oficial direta da Meta (Cloud API), o único provedor de WhatsApp. Desligada = WhatsApp desligado.</summary>
    public MetaCloudOptions Meta { get; init; } = MetaCloudOptions.Off;
    public bool WhatsAppEnabled => !WhatsAppOff;
    public bool KnownSender(string sender) => Inboxes.Any(i => i.Sender == sender) || SmsChannel.Is(sender) && Sms.Enabled;
    /// <summary>A fila das conversas da retenção (nov/2026): fica com quem cuida dela, fora das filas da recepção.</summary>
    public const string RetentionQueue = "Retenção";
    public static readonly string[] Queues = ["Recepção", "Agendamento", "Financeiro", RetentionQueue];
    public string Profile => Demo ? "demo" : Production ? "production" : "pilot";
    public bool AllowsRecipient(string? contact) => Demo || contact is not null && (Production
        ? contact.Length is >= 10 and <= 15 && contact.All(char.IsAsciiDigit)
        : contact == TestRecipient);
    public string? SendRestriction(string contact, string sender) {
        if (Demo) return null;
        if (!SendEnabled) return "Envio real desabilitado nesta instalação.";
        // Rede de segurança: nenhum provedor (Meta, SMS) recebe destino com 0 na frente.
        if (Store.ComZeroNaFrente(contact)) return Store.ZeroNaFrente;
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
        string Get(string key) => config[key] ?? "";
        // nov/2026: a Infobip saiu do CRM. Variável dela que sobrou na configuração é recusada na
        // partida, com o nome — ignorá-la calada esconderia, por exemplo, um arquivo de segredos
        // (CRM_INFOBIP_ENV) que ainda guardasse as variáveis da Meta e desligaria o WhatsApp sem aviso.
        if (config.AsEnumerable().FirstOrDefault(kv => kv.Value is { Length: > 0 } && (kv.Key.StartsWith("INFOBIP_", StringComparison.OrdinalIgnoreCase)
            || kv.Key.Equals("CRM_INFOBIP_ENV", StringComparison.OrdinalIgnoreCase))).Key is { } sobra)
            throw new InvalidOperationException($"A Infobip saiu do CRM: tire {sobra} da configuração (o WhatsApp é só pelas variáveis META_WA_*).");
        var meta = demo ? MetaCloudOptions.Off : MetaCloudOptions.Read(Get);
        var whatsAppOff = !demo && !meta.Enabled;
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
            : whatsAppOff ? [] : [new Inbox(meta.Sender, "WhatsApp 1")];
        if (!whatsAppOff && inboxes.Length == 0 || inboxes.Any(i => i.Sender.Any(c => !char.IsAsciiDigit(c))))
            throw new InvalidOperationException("Configure os remetentes WhatsApp com DDI, apenas dígitos.");
        if (production && !whatsAppOff && (inboxes.Length != 1 || inboxes[0].Sender.Length is < 10 or > 15))
            throw new InvalidOperationException("Produção exige um único remetente WhatsApp, com DDI e 10 a 15 dígitos.");
        // O destinatário de teste do piloto (o único número que recebe mensagem fora da produção).
        var testRecipient = Get("META_WA_TEST_RECIPIENT");
        if (!demo && (Get("CRM_WEBHOOK_PASSWORD").Length < 24
            || !production && string.IsNullOrWhiteSpace(testRecipient)))
            throw new InvalidOperationException("Configure a senha de webhook; o piloto também exige destinatário de teste (META_WA_TEST_RECIPIENT).");
        var sms = SmsOptions.Read(Get, demo);
        if (whatsAppOff && !sms.Enabled)
            throw new InvalidOperationException("Sem WhatsApp, configure o canal de SMS (CRM_SMS_PROVIDER): a central precisa de pelo menos um canal.");
        return new Settings { SemDorAi = !demo && config["CRM_SEMDOR_AI_ENABLED"] == "true" && !string.IsNullOrWhiteSpace(config["ANTHROPIC_API_KEY"]), ClinicLogin = clinicLogin,
            AgentSignature = config["CRM_AGENT_SIGNATURE_ENABLED"] == "true", PatientTyping = config["CRM_WA_TYPING_INDICATOR"] == "true" && meta.Enabled, InactivityClose = config["CRM_INACTIVITY_CLOSE_ENABLED"] == "true", WhatsAppOff = whatsAppOff, AiSuspended = config["CRM_AI_SUSPENDED"] != "false", Demo = demo, Production = production, SendEnabled = !demo && config["CRM_SEND_ENABLED"] == "true",
            Database = Path.Combine(directory, "crm.db"),
            TestRecipient = testRecipient, Meta = meta, WebhookPassword = Get("CRM_WEBHOOK_PASSWORD"),
            Agents = agents, Inboxes = inboxes, Sms = sms,
            LeadToken = demo ? "demo-lead-token-local-0000000000" : Get("CRM_LEAD_TOKEN") is { Length: >= 24 } lead ? lead : "" };
    }
}
