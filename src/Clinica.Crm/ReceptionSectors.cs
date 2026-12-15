using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

/// <summary>
/// Reconhece o setor na resposta do paciente ao menu (out/2026). O toque na lista e o número da
/// opção continuam sendo o caminho principal; quando o paciente escreve ("é pra acupuntura",
/// "quero engravidar", "opção 2"), as palavras do texto e da descrição da opção decidem, desde que
/// apontem para UM setor só. Empate ou nada reconhecido: o menu é mostrado de novo.
/// </summary>
public static class SectorMatcher {
    static readonly HashSet<string> Ignore = [
        "clinica", "semdor", "sem", "para", "com", "que", "uma", "uns", "das", "dos", "nas", "nos", "por", "pra", "pro",
        "quero", "queria", "gostaria", "preciso", "saber", "sobre", "marcar", "agendar", "agendamento", "consulta", "consultas",
        "horario", "horarios", "valor", "valores", "preco", "bom", "boa", "dia", "tarde", "noite", "ola", "tudo", "bem",
        "favor", "sessao", "sessoes", "atendimento", "opcao", "outras", "outros", "outra", "outro", "especialidade",
        "especialidades", "tratamento", "tratamentos", "medico", "medica", "doutor", "doutora", "fazer", "falar", "voces"
    ];
    // Palavras do paciente que querem dizer o mesmo que uma palavra das opções.
    static readonly Dictionary<string, string> Same = new() {
        ["engravidar"] = "infertilidade", ["gravidez"] = "infertilidade", ["fertilidade"] = "infertilidade", ["fertil"] = "infertilidade",
        ["tentante"] = "infertilidade", ["fiv"] = "infertilidade", ["inseminacao"] = "infertilidade", ["aborto"] = "infertilidade",
        ["abortamento"] = "infertilidade", ["trombofilia"] = "infertilidade", ["gravida"] = "gestacao", ["gestante"] = "gestacao",
        ["gestacional"] = "gestacao", ["suplemento"] = "suplementacao", ["suplementos"] = "suplementacao",
        ["psiquiatra"] = "psiquiatria", ["depressao"] = "psiquiatria", ["ansiedade"] = "psiquiatria",
        ["endocrino"] = "endocrinologia", ["endocrinologista"] = "endocrinologia", ["tireoide"] = "endocrinologia",
        ["diabetes"] = "endocrinologia", ["hormonio"] = "endocrinologia", ["hormonal"] = "endocrinologia",
        ["geriatra"] = "geriatria", ["idoso"] = "geriatria", ["idosa"] = "geriatria",
        ["ginecologista"] = "ginecologia", ["gineco"] = "ginecologia", ["preventivo"] = "ginecologia",
        ["acupunturista"] = "acupuntura", ["agulha"] = "acupuntura", ["agulhas"] = "acupuntura",
        ["bsv"] = "bloqueio", ["dores"] = "dor", ["coluna"] = "dor", ["lombar"] = "dor", ["hernia"] = "dor",
        ["enxaqueca"] = "dor", ["fibromialgia"] = "dor", ["ciatico"] = "dor"
    };

    public static MenuOption? Find(string text, IEnumerable<MenuOption> options) {
        var list = options.ToArray();
        if (Regex.Match(text.Trim(), @"^\D{0,10}?([1-9])\D{0,3}$") is { Success: true } number && text.Trim().Length <= 14)
            return list.FirstOrDefault(o => o.Key == number.Groups[1].Value);
        var words = Words(text).Select(w => Same.GetValueOrDefault(w, w)).ToHashSet();
        if (words.Count == 0) return null;
        var scored = list.Select(o => (Option: o, Score: words.Count(w => Words(o.Label + " " + o.Description).Any(t => Alike(w, t)))))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ToArray();
        return scored.Length == 1 || scored.Length > 1 && scored[0].Score > scored[1].Score ? scored[0].Option : null;
    }
    static IEnumerable<string> Words(string text) => Regex.Split(Store.NormalizeReceptionText(text), "[^a-z0-9]+")
        .Where(w => (w.Length >= 3 || w == "dor") && !Ignore.Contains(w));
    // Plural e variações ("infiltrações"/"infiltração", "bloqueios"/"bloqueio"): as cinco primeiras letras bastam.
    static bool Alike(string a, string b) => a == b || a.Length >= 5 && b.Length >= 5 && a[..5] == b[..5];
}

/// <summary>Uma opção da saudação, como as Configurações e a transferência a mostram. Desde dez/2026 a
/// opção não tem responsável: ela é o FILTRO em que a conversa aparece (docs/crm-caixa-unica.md).</summary>
public sealed record SectorView(string Label, string Group, string Description, string Queue);
public sealed record MenuSave(int Version, bool MenuEnabled, string Greeting, MenuOption[] Options);

/// <summary>
/// Caixa única (dez/2026, pedido da direção): uma secretária responde o WhatsApp inteiro. A escolha do
/// paciente na saudação põe a conversa no filtro daquela opção — e só. Ninguém recebe a conversa
/// sozinho, não há vez do setor nem setor padrão, e quem volta em até 24 h depois de resolvida segue
/// na mesma opção sem a saudação. Saíram: a distribuição por especialidade, as regras de atendimento
/// (<c>reception-rules/main</c>, que ficam gravadas mas ninguém mais lê) e a mensagem de retorno.
/// </summary>
public sealed partial class Store {
    public const string SectorChosen = "Especialidade escolhida pelo paciente";
    public const string SectorTransferred = "Encaminhado ao setor pela equipe";
    public const string SectorReturned = "Paciente voltou ao mesmo setor";
    public const string RoutedMessage = "Certo! Seu atendimento foi encaminhado para *{setor}*. Em instantes nossa equipe continua por aqui.";
    /// <summary>Quem volta neste prazo depois de resolvida segue na mesma opção, sem a saudação.</summary>
    public static readonly TimeSpan PrazoDoRetorno = TimeSpan.FromHours(24);

    static MenuOption[] Sectors(ClinicFlowConfig config) =>
        config.Options.Concat(config.Submenus.SelectMany(p => p.Options)).Where(o => o.SubmenuId is null).ToArray();
    static MenuOption? SectorOf(ClinicFlowConfig config, Conversation c) =>
        Sectors(config).FirstOrDefault(o => o.Label == c.ReceptionTopic && o.SpecialtyCode == c.SpecialtyCode)
        ?? Sectors(config).FirstOrDefault(o => o.Label == c.ReceptionTopic);
    static string SectorGroup(MenuOption o) => string.IsNullOrWhiteSpace(o.Group) ? "Clínica SemDor" : o.Group;

    public SectorView[] SectorList() {
        using var db = Open(); var config = FlowConfig(db);
        return Sectors(config).Select(o => new SectorView(o.Label, o.Group ?? "", o.Description ?? "", o.Queue)).ToArray();
    }

    /// <summary>As opções da saudação, na ordem do menu, com a etiqueta que cada uma põe na conversa.
    /// É o que os apps desenham como filtros (<see cref="AppGreetingOption"/>).</summary>
    public static AppGreetingOption[] OpcoesDaSaudacao(ClinicFlowConfig config) =>
        Sectors(config).Where(o => !string.IsNullOrWhiteSpace(o.Label))
            .Select(o => new AppGreetingOption(o.Label, IdDaEtiquetaDoSetor(o.Label))).ToArray();

    /// <summary>Configurações → Saudação: só a mensagem e as opções. Os lembretes ficam como estão.</summary>
    public ClinicFlowConfig SaveMenu(MenuSave input, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        var config = FlowConfig();
        if (config.Version != input.Version) throw new CrmException(409, "A saudação mudou. Atualize antes de salvar.");
        if (input.Options is null || input.Options.Any(o => o is null)) throw new CrmException(400, "Confira as opções da saudação.");
        var old = Sectors(config);
        config.MenuEnabled = input.MenuEnabled; config.Greeting = input.Greeting ?? "";
        config.InteractiveMenuEnabled = true; config.AlwaysUseList = true; config.RouteBySpecialty = true; config.Submenus = [];
        config.Options = input.Options.Select((o, i) => new MenuOption((i + 1).ToString(), (o.Label ?? "").Trim(),
            old.FirstOrDefault(x => x.Label == o.Label)?.Queue ?? "Recepção", null,
            o.SpecialtyCode ?? "", Description: (o.Description ?? "").Trim(), Group: (o.Group ?? "").Trim())).ToArray();
        if (config.Options.Select(o => NormalizeReceptionText(o.Label)).Distinct().Count() != config.Options.Length)
            throw new CrmException(400, "Cada opção precisa de um nome diferente.");
        return SaveFlow(config, actor, workspace);
    }

    /// <summary>Põe a conversa na opção: fila, tema, grupo e a etiqueta do filtro. Ninguém a recebe;
    /// ela espera a recepção na lista, como qualquer conversa sem resposta.</summary>
    void RouteToSector(SqliteConnection db, Conversation c, MenuOption option, string reason) {
        c.Queue = option.Queue; c.AgentId = null; c.SpecialtyCode = option.SpecialtyCode; c.ReceptionTopic = option.Label;
        c.ServiceGroup = SectorGroup(option); EtiquetarSetor(db, c, option.Label);
        c.Menu = null; c.AttendanceMode = "waiting-human"; c.HandoffReason = reason;
        StartHumanWait(db, c, presenceClock.GetUtcNow(), true);
    }

    /// <summary>Regra de retorno: quem volta em até 24 h depois de resolvida não recebe a saudação de novo
    /// e segue na mesma opção, em silêncio. Depois disso, a saudação volta e o paciente escolhe outra vez.</summary>
    bool ReturnToSector(SqliteConnection db, Conversation c, ClinicFlowConfig config) {
        if (c.ReceptionTopic.Length == 0 || SectorOf(config, c) is not { } sector) return false;
        if (ServiceMetrics.LastClosure(c) is not { } closed || presenceClock.GetUtcNow() - closed > PrazoDoRetorno) return false;
        RouteToSector(db, c, sector, SectorReturned);
        c.Audit.Add(new(presenceClock.GetUtcNow(), "Menu de atendimento", $"Paciente voltou em até 24 h: seguiu em {sector.Label} sem a saudação"));
        return true;
    }

    /// <summary>A conversa sai da opção: o tema, o grupo, a especialidade e a etiqueta do filtro.</summary>
    void LimparOpcao(Conversation c) {
        c.ServiceGroup = ""; c.ReceptionTopic = ""; c.SpecialtyCode = ""; LimparSetor(c);
    }

    void EnqueueSectorMessage(SqliteConnection db, Conversation c, ClinicFlowConfig config, string template, MenuOption sector) {
        var job = EnqueueText(db, c, "route", template.Replace("{setor}", sector.Label));
        job.ConfigVersion = config.Version; job.RoutingTopic = c.ReceptionTopic; job.RoutingGroup = c.ServiceGroup; FlowPut(db, "flowjob", job.Id, job);
    }
}
