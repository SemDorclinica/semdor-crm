using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed partial class Store {
    public ClinicFlowConfig ReceptionPreset(int version, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor); var config = FlowConfig();
        if (config.Version != version) throw new CrmException(409, "O fluxo mudou. Atualize a tela.");
        config.MenuEnabled = true; config.InteractiveMenuEnabled = true; config.AlwaysUseList = true;
        config.RouteBySpecialty = true;
        var previous = config.Options.Concat(config.Submenus.SelectMany(page => page.Options))
            .Where(option => option.SubmenuId is null).ToArray();
        // As quatro opções pedidas pela direção (out/2026): a mesma mensagem do CRM antigo, com a acupuntura
        // separada da clínica da dor. Desde dez/2026 cada opção é só um filtro da lista: sem responsável.
        config.Greeting = "Olá, seja bem-vindo(a)!\n\nPara direcionarmos seu atendimento corretamente, informe qual opção deseja:";
        config.Options = [
            Option("1", "Clínica SemDor", "ClinicaDaDor", "Clínica da dor, bloqueio simpático venoso e infiltrações", "Clínica SemDor"),
            Option("2", "SemDor Acupuntura", "Acupuntura", "Acupuntura na Clínica SemDor", "Clínica SemDor"),
            Option("3", "Clínica Mater Yang", "", "Infertilidade e suplementação para gestação", "Clínica Mater Yang"),
            Option("4", "Outras especialidades", "", "Geriatria, ginecologia, psiquiatria e endocrinologia", "Outras especialidades")
        ];
        config.Submenus = [];
        return SaveFlow(config, actor, workspace);
        // A fila de antes continua: pelo mesmo texto ou pela mesma especialidade.
        MenuOption Option(string key, string label, string code, string description, string group) {
            var specialty = Specialties().Any(s => s.Active && s.Code == code) ? code : "";
            var old = previous.FirstOrDefault(option => NormalizeReceptionText(option.Label) == NormalizeReceptionText(label))
                ?? (specialty.Length > 0 ? previous.FirstOrDefault(option => option.SpecialtyCode == specialty) : null);
            return new(key, label, old?.Queue ?? "Recepção", null, specialty, Description: description, Group: group);
        }
    }
    void ValidateReceptionMenu(ClinicFlowConfig config) {
        if (config.Submenus is null || config.Submenus.Length > 8 || config.Submenus.Any(p => p is null ||
            !Regex.IsMatch(p.Id ?? "", "^[a-z][a-z0-9-]{0,29}$") || p.Id == "root" ||
            string.IsNullOrWhiteSpace(p.Title) || p.Title.Length > 24 || string.IsNullOrWhiteSpace(p.Greeting) || p.Greeting.Length > 700 ||
            p.Options is null || p.Options.Length is < 1 or > 9 || p.Options.Any(o => o is null)) ||
            config.Submenus.Select(p => p.Id).Distinct().Count() != config.Submenus.Length || config.Options is null || config.Options.Any(o => o is null))
            throw new CrmException(400, "Confira os submenus: identificadores únicos, título de até 24 caracteres e até 9 opções por etapa.");
        var pages = config.Submenus.ToDictionary(p => p.Id, p => p.Options);
        pages["root"] = config.Options;
        foreach (var options in pages.Values) {
            if (options.Length is < 1 or > 9 || options.Select(o => o.Key).Distinct().Count() != options.Length || options.Any(o =>
                !Regex.IsMatch(o.Key ?? "", "^[1-9]$") || string.IsNullOrWhiteSpace(o.Label) || o.Label.Length > 80 ||
                o.Description is null || o.Description.Length > 72 || (o.Group ?? "").Length > 40 || !Settings.Queues.Contains(o.Queue) ||
                o.AgentId is not null && !settings.Agents.Any(a => a.Id == o.AgentId) ||
                o.CoverAgentIds is { } covers && (covers.Length > settings.Agents.Length || covers.Distinct().Count() != covers.Length
                    || covers.Any(id => !settings.Agents.Any(a => a.Id == id)) || o.SubmenuId is not null && covers.Length > 0) ||
                !string.IsNullOrEmpty(o.SpecialtyCode) && !Specialties().Any(s => s.Active && s.Code == o.SpecialtyCode) ||
                o.SubmenuId is not null && (!pages.ContainsKey(o.SubmenuId) || o.Human || o.AgentId is not null || o.SpecialtyCode.Length > 0)))
                throw new CrmException(400, "Confira opções, filas, especialidades e destinos dos submenus.");
        }
        // Validate every page, including unreachable pages, so later edits cannot introduce cycles.
        foreach (var page in pages.Keys) Visit(page, new HashSet<string>());
        void Visit(string id, HashSet<string> ancestors) {
            if (ancestors.Count >= 4 || !ancestors.Add(id)) throw new CrmException(400, "O menu deve ter até quatro etapas, sem ciclos.");
            foreach (var option in pages[id].Where(o => o.SubmenuId is not null)) Visit(option.SubmenuId!, new(ancestors));
        }
    }
    /// <summary>A linha que fecha o corpo do menu com botões (as opções estão nos botões, não no texto).</summary>
    public const string MenuCurto = "Escolha uma opção abaixo.";

    ClinicFlowJob ShowReceptionMenu(SqliteConnection db, Conversation c, ClinicFlowConfig config, string pageId, string? hint = null) {
        CancelReceptionAutomation(db, c);
        var page = config.Submenus.FirstOrDefault(p => p.Id == pageId);
        var options = page?.Options ?? config.Options;
        if (page is not null) options = options.Concat([new MenuOption("0", "Voltar ao início", "Recepção", null, "")]).ToArray();
        else if (RetentionOption(c) is { } retention) options = options.Prepend(retention).ToArray();
        var greeting = (page?.Greeting ?? config.Greeting).Trim();
        var job = new ClinicFlowJob { ConversationId = c.Id, Kind = "menu" };
        // Com botões ou lista (WhatsApp), o corpo é curto: as opções JÁ estão nos botões, e repeti-las no texto era a "mensagem
        // poluída" (nov/2026, pedido do dono). A lista numerada só vai no texto puro (SMS ou menu sem interativo), onde quem não
        // tem botão responde com o número.
        var interativo = config.InteractiveMenuEnabled && !SmsChannel.Is(c);
        var list = string.Join("\n\n", options.Select(o => o.Key + ". " + o.Label
            + (string.IsNullOrWhiteSpace(o.Description) ? "" : "\n_" + o.Description.Trim().TrimEnd('.') + "._")));
        var body = (hint is null ? "" : hint + "\n\n") + greeting + "\n\n" + (interativo ? MenuCurto : list);
        if (body.Length > 1024) body = body[..1024]; // limite do texto da mensagem interativa da Meta
        job.Text = body; job.ConfigVersion = config.Version;
        if (interativo) job.Interactive = InteractiveMenu.Create(body, options, job.Id) with {
            ForceList = config.AlwaysUseList, SectionTitle = page?.Title ?? "Escolha o atendimento"
        };
        FlowPut(db, "flowjob", job.Id, job);
        c.Menu = new(DateTimeOffset.UtcNow, options.ToArray(), job.Id, page?.Id ?? "root", config.Version);
        return job;
    }
    bool ApplyReceptionMenu(SqliteConnection db, Conversation c, Incoming input, bool newSession) {
        var config = FlowConfig(db);
        if (!config.MenuEnabled || c.AgentId is not null || c.AttendanceMode is "waiting-human" or "human") { c.Menu = null; return ApplyLateOptionChoice(db, c, input, config); }
        if (input.At < c.LastIncoming) return true; // An older webhook cannot change the current menu.
        var text = input.Text.Trim();
        if (text.Equals("MENU", StringComparison.OrdinalIgnoreCase) || text.Equals("VOLTAR", StringComparison.OrdinalIgnoreCase)) {
            LimparOpcao(c); ShowReceptionMenu(db, c, config, "root"); return true;
        }
        if (c.Menu is {} pending && DateTimeOffset.UtcNow - pending.At < TimeSpan.FromHours(24)) {
            if (pending.ConfigVersion != config.Version) { ShowReceptionMenu(db, c, config, "root", "As opções foram atualizadas. Escolha o atendimento abaixo."); return true; }
            var sent = FlowRead<ClinicFlowJob>(db, "flowjob", pending.JobId);
            if (sent?.State is not ("accepted" or "delivered" or "seen" or "simulated")) {
                if (sent?.State is "failed" or "blocked" or "uncertain") HandoffAi(db, c, "Não foi possível apresentar o menu; recepção precisa continuar", false);
                return true;
            }
            var prefix = "MENU:" + pending.JobId + ":";
            if (text.StartsWith("MENU:", StringComparison.Ordinal) && !text.StartsWith(prefix, StringComparison.Ordinal)) return true;
            var choice = text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;
            // Vale como escolha: o toque no botão, o número ou o nome da opção, ou uma resposta CURTA parecida com um setor
            // ("acupuntura"). Texto livre longo NÃO é escolha: o casador por palavra parecida mandava "fisioterapia da mão…
            // Amil" para um setor qualquer e o paciente recebia "encaminhado para…" (nov/2026).
            var option = pending.Options.FirstOrDefault(o => o.Key == choice || NormalizeReceptionText(o.Label) == NormalizeReceptionText(choice))
                ?? (choice.StartsWith("MENU:", StringComparison.Ordinal) || !PrimeiraMensagem.RespostaCurta(choice) ? null : SectorMatcher.Find(choice, pending.Options));
            if (option is null) {
                // O paciente escreveu em vez de escolher: a recepção lê, EM SILÊNCIO (nem o menu de novo, nem "Vou encaminhar…").
                // As linhas seguintes da mesma rajada não geram nada: a conversa já espera a equipe ("Sem resposta").
                HandoffAi(db, c, PrimeiraMensagem.EscreveuEmVezDeEscolher, notify: false); return true;
            }
            if (IsRetentionOption(option)) { ChooseRetention(db, c, option); return true; }
            if (choice == "0" || option.Key == "0") {
                LimparOpcao(c); ShowReceptionMenu(db, c, config, "root"); return true;
            }
            if (option.SubmenuId is {} nextPage) {
                if (pending.PageId == "root") c.ServiceGroup = option.Label;
                ShowReceptionMenu(db, c, config, nextPage); return true;
            }
            // A clínica escolhida numa etapa anterior continua sendo a do atendimento.
            var group = pending.PageId == "root" ? "" : c.ServiceGroup;
            // Caixa única (dez/2026): a escolha põe a conversa no filtro da opção, sem responsável.
            RouteToSector(db, c, option, SectorChosen);
            if (group.Length > 0) c.ServiceGroup = group;
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Menu de atendimento", $"Escolheu {option.Label}"));
            EnqueueSectorMessage(db, c, config, RoutedMessage, option);
            return true;
        }
        c.Menu = null;
        if (!newSession) return false;
        if (ReturnToSector(db, c, config)) return true;
        LimparOpcao(c);
        // A primeira mensagem já é um pedido ("Gostaria de marcar fisioterapia da mão, meu plano é Amil…"): o menu só atrasaria.
        // Vai direto à recepção, sem opção escolhida, com UMA mensagem automática. Saudação ("Oiii", "boa noite") recebe o menu.
        // Quem tem a opção "Falar com <responsável>" (retenção) recebe o menu mesmo assim: o atalho não pode esconder essa porta.
        if (PrimeiraMensagem.PedidoConcreto(text) && RetentionOption(c) is null) {
            HandoffAi(db, c, PrimeiraMensagem.PedidoNaPrimeira, notify: false);
            EnqueueHumanAcknowledgement(db, c, PrimeiraMensagem.Recebido);
            return true;
        }
        ShowReceptionMenu(db, c, config, "root"); return true;
    }
    /// <summary>
    /// A ESCOLHA TARDIA (dez/2026, conversa de 16/12): o paciente disse "Bom dia", perguntou "Aceita plano…" e SÓ ENTÃO respondeu
    /// à saudação ("Outras especialidades"). A primeira mensagem livre já tinha mandado a conversa à recepção e apagado o menu
    /// pendente — e a resposta ficava "Sem opção escolhida", sem etiqueta. Enquanto a conversa AINDA NÃO TEM opção, e a saudação
    /// foi mesmo apresentada a ela, a escolha explícita vale: o toque no botão ou na lista do menu (<c>MENU:id:chave</c>), o texto
    /// igual ao nome da opção, ou — respondendo (citando) a saudação — o número ou uma resposta curta parecida com a opção.
    /// Texto livre solto NUNCA vale (a recepção lê, como antes). Só põe a opção (etiqueta, fila, tema): não devolve a conversa
    /// ao menu, não reinicia o relógio de espera e, se a equipe já respondeu, não manda mensagem automática.
    /// </summary>
    bool ApplyLateOptionChoice(SqliteConnection db, Conversation c, Incoming input, ClinicFlowConfig config) {
        if (!config.MenuEnabled || c.Closed || c.AgentId is not null || c.ReceptionTopic.Length > 0 || c.Messages.Count == 0
            || c.AttendanceMode is not ("waiting-human" or "human") || SmsChannel.Is(c) || input.Type != "TEXT") return false;
        var jobs = FlowJobs(db).Where(j => j.ConversationId == c.Id && j.Kind == "menu").ToList();
        if (jobs.Count == 0) return false;
        var text = input.Text.Trim();
        MenuOption? option = null;
        if (text.StartsWith("MENU:", StringComparison.Ordinal)) {
            var partes = text.Split(':', 3);
            if (partes.Length == 3 && jobs.Any(j => j.Id == partes[1])) option = config.Options.FirstOrDefault(o => o.Key == partes[2]);
        } else {
            option = config.Options.FirstOrDefault(o => NormalizeReceptionText(o.Label) == NormalizeReceptionText(text));
            // Citando a saudação, a resposta curta basta ("2", "acupuntura"): o paciente está respondendo àquela pergunta.
            if (option is null && CitaASaudacao(c, input, jobs) && PrimeiraMensagem.RespostaCurta(text))
                option = config.Options.FirstOrDefault(o => o.Key == text) ?? SectorMatcher.Find(text, config.Options);
        }
        if (option is null || option.Key == "0" || option.SubmenuId is not null || IsRetentionOption(option)) return false;
        var aguardando = c.AttendanceMode == "waiting-human";
        c.Queue = option.Queue; c.SpecialtyCode = option.SpecialtyCode; c.ReceptionTopic = option.Label; c.ServiceGroup = SectorGroup(option);
        EtiquetarSetor(db, c, option.Label);
        if (aguardando) c.HandoffReason = SectorChosen;
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Menu de atendimento", $"Escolheu {option.Label} (depois de outras mensagens)"));
        if (aguardando) EnqueueSectorMessage(db, c, config, RoutedMessage, option);
        return true;
    }
    /// <summary>A mensagem do paciente cita a saudação (o menu) que a clínica mandou.</summary>
    static bool CitaASaudacao(Conversation c, Incoming input, List<ClinicFlowJob> menus) {
        var citada = OrdemDaConversa.Citacao(c, input.ReplyTo);
        return citada is not null && menus.Any(j => j.MessageId == citada);
    }
    static bool ReceptionJobCurrent(ClinicFlowJob job, Conversation c, ClinicFlowConfig config) {
        if (!config.MenuEnabled || c.Closed) return false;
        if (job.ConfigVersion > 0 && config.Version != job.ConfigVersion) return false;
        // O "encaminhado" sai enquanto ninguém da equipe escreveu.
        if (job.RoutingTopic.Length > 0) return c.Menu is null && c.HandoffReason is SectorChosen
            && c.ReceptionTopic == job.RoutingTopic && c.ServiceGroup == job.RoutingGroup
            && !c.Messages.Any(m => ServiceMetrics.HumanSent(m) && m.At > job.At);
        if (c.AgentId is not null) return false;
        if (job.Kind == "menu") return c.AttendanceMode is not ("waiting-human" or "human") && c.Menu?.JobId == job.Id;
        return c.AttendanceMode is not ("waiting-human" or "human");
    }
}

/// <summary>
/// As regras de "o que é a primeira mensagem" (nov/2026, docs/menos-mensagens-automaticas.md): no máximo UMA mensagem automática por
/// início de atendimento além do menu, e nenhuma quando a equipe já pode ver a conversa.
/// </summary>
public static class PrimeiraMensagem
{
    public const string EscreveuEmVezDeEscolher = "Paciente escreveu em vez de escolher no menu";
    public const string PedidoNaPrimeira = "Pedido já na primeira mensagem";
    /// <summary>A única confirmação quando o pedido vem na primeira mensagem (sem menu).</summary>
    public const string Recebido = "Recebemos sua mensagem! Em instantes nossa equipe continua por aqui.";

    // Saudação, cortesia e chamado: não dizem o que a pessoa quer.
    static readonly HashSet<string> Saudacao = [
        "oi", "oii", "oiii", "oiiii", "ola", "olaa", "ei", "eii", "hey", "alo", "bom", "boa", "dia", "tarde", "noite", "tudo", "td", "bem",
        "beleza", "blz", "e", "ai", "como", "vai", "vc", "voce", "esta", "ta", "por", "favor", "pf", "pfv", "alguem", "ai", "ola",
        "boas", "obrigado", "obrigada", "ok", "sim", "clinica", "semdor", "doutor", "doutora", "dr", "dra", "atendimento", "menu",
    ];

    static string[] Palavras(string texto) =>
        System.Text.RegularExpressions.Regex.Split(Store.NormalizeReceptionText(texto ?? ""), "[^a-z0-9]+").Where(p => p.Length > 0).ToArray();

    /// <summary>O pedido concreto: pelo menos 4 palavras que não são de saudação ("Quero marcar acupuntura amanhã").</summary>
    /// <summary>Pedido = 4 ou mais palavras de conteúdo (3+ letras, fora de saudação). "Gostaria de saber os horários" ainda é vago e recebe o menu.</summary>
    public static bool PedidoConcreto(string texto) => Palavras(texto).Count(p => p.Length >= 3 && !Saudacao.Contains(p)) >= 4;

    /// <summary>Resposta curta ao menu ("acupuntura", "a 2", "Clínica SemDor"): até 40 caracteres, uma linha e até 5 palavras.</summary>
    public static bool RespostaCurta(string texto) =>
        texto.Trim().Length <= 40 && !texto.Contains('\n') && Palavras(texto).Length <= 5;
}
