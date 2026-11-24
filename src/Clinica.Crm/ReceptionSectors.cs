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

public sealed record SectorView(string Label, string Group, string Description, string Queue, string? AgentId, string[] Members);

/// <summary>As três regras de atendimento (Configurações → Atendimento). A direção pediu configuração
/// simples: só escolhas, sem texto para editar. Um documento só (<c>reception-rules/main</c>); sem ele
/// valem os padrões abaixo.</summary>
public sealed class ReceptionRules : WorkspaceItem {
    public static readonly int[] PriorityChoices = [0, 5, 10, 15, 30, 60];
    public const string RoutedMessage = "Certo! Seu atendimento foi encaminhado para *{setor}*. Em instantes nossa equipe continua por aqui.";
    public const string ReturnMessage = "Que bom falar com você de novo! Seu atendimento continua com a equipe de *{setor}*.";
    /// <summary>Minutos em que só a equipe do setor (e a gestão) assume. 0 = qualquer atendente, na hora.</summary>
    public int SectorPriorityMinutes { get; set; } = 10;
    /// <summary>Paciente que volta em até N dias depois de concluído vai direto ao setor e a quem o atendeu, sem menu. 0 = desligado.</summary>
    public int ReturnDays { get; set; } = 7;
    /// <summary>Setor de quem pede atendente ou não consegue escolher. Vazio = qualquer atendente.</summary>
    public string DefaultSector { get; set; } = "";
}
public sealed record MenuSave(int Version, bool MenuEnabled, string Greeting, MenuOption[] Options);

public sealed partial class Store {
    public const string SectorChosen = "Especialidade escolhida pelo paciente";
    public const string SectorTransferred = "Encaminhado ao setor pela equipe";
    public const string SectorReturned = "Paciente voltou ao mesmo setor";

    // Esperando o setor: sem responsável, com setor definido e aguardando a equipe. Vale para o menu, a
    // transferência, o retorno do paciente e o setor padrão.
    static bool WaitingForSector(Conversation c) => !c.Closed && c.AgentId is null && c.Menu is null
        && c.AttendanceMode == "waiting-human" && c.ReceptionTopic.Length > 0;
    static MenuOption[] Sectors(ClinicFlowConfig config) =>
        config.Options.Concat(config.Submenus.SelectMany(p => p.Options)).Where(o => o.SubmenuId is null).ToArray();
    static MenuOption? SectorOf(ClinicFlowConfig config, Conversation c) =>
        Sectors(config).FirstOrDefault(o => o.Label == c.ReceptionTopic && o.SpecialtyCode == c.SpecialtyCode)
        ?? Sectors(config).FirstOrDefault(o => o.Label == c.ReceptionTopic);
    static string[] SectorMembers(MenuOption o) =>
        (o.CoverAgentIds ?? []).Prepend(o.AgentId ?? "").Where(id => id.Length > 0).Distinct().ToArray();
    static string SectorGroup(MenuOption o) => string.IsNullOrWhiteSpace(o.Group) ? "Clínica SemDor" : o.Group;

    public SectorView[] SectorList() {
        using var db = Open(); var config = FlowConfig(db);
        return Sectors(config).Select(o => new SectorView(o.Label, o.Group ?? "", o.Description ?? "", o.Queue, o.AgentId, SectorMembers(o))).ToArray();
    }

    ReceptionRules Rules(SqliteConnection db) => FlowRead<ReceptionRules>(db, "reception-rules", "main") ?? new() { Id = "main" };
    public ReceptionRules Rules() { using var db = Open(); return Rules(db); }
    public ReceptionRules SaveRules(ReceptionRules input, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        input.DefaultSector ??= "";
        if (!ReceptionRules.PriorityChoices.Contains(input.SectorPriorityMinutes) || input.ReturnDays is < 0 or > 30)
            throw new CrmException(400, "Escolha a prioridade do setor e os dias de retorno entre as opções da tela.");
        return Write(db => {
            if (input.DefaultSector.Length > 0 && !Sectors(FlowConfig(db)).Any(o => o.Label == input.DefaultSector))
                throw new CrmException(400, "Escolha um setor do menu para quem pede atendente.");
            var old = Rules(db); if (old.Version != input.Version) throw new CrmException(409, "As regras mudaram. Atualize antes de salvar.");
            input.Id = "main"; input.Version++; input.UpdatedAt = presenceClock.GetUtcNow(); input.Audit = old.Audit;
            input.Audit.Add(new(input.UpdatedAt, settings.Agents.Single(a => a.Id == actor).Name, "Atualizou as regras de atendimento"));
            FlowPut(db, "reception-rules", "main", input); return input;
        });
    }

    /// <summary>Configurações → Menu e setores: só o menu e os setores. Os lembretes ficam como estão.</summary>
    public ClinicFlowConfig SaveMenu(MenuSave input, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        var config = FlowConfig();
        if (config.Version != input.Version) throw new CrmException(409, "O menu mudou. Atualize antes de salvar.");
        if (input.Options is null || input.Options.Any(o => o is null)) throw new CrmException(400, "Confira os setores do menu.");
        var old = Sectors(config);
        config.MenuEnabled = input.MenuEnabled; config.Greeting = input.Greeting ?? "";
        config.InteractiveMenuEnabled = true; config.AlwaysUseList = true; config.RouteBySpecialty = true; config.Submenus = [];
        config.Options = input.Options.Select((o, i) => new MenuOption((i + 1).ToString(), (o.Label ?? "").Trim(),
            old.FirstOrDefault(x => x.Label == o.Label)?.Queue ?? "Recepção", string.IsNullOrEmpty(o.AgentId) ? null : o.AgentId,
            o.SpecialtyCode ?? "", Description: (o.Description ?? "").Trim(),
            CoverAgentIds: (o.CoverAgentIds ?? []).Where(id => id != o.AgentId).Distinct().ToArray(), Group: (o.Group ?? "").Trim())).ToArray();
        if (config.Options.Select(o => NormalizeReceptionText(o.Label)).Distinct().Count() != config.Options.Length)
            throw new CrmException(400, "Cada setor precisa de um nome diferente.");
        return SaveFlow(config, actor, workspace);
    }

    /// <summary>Põe a conversa na espera do setor e entrega a quem responde por ele, se houver alguém
    /// disponível agora. Sem ninguém, a conversa espera e o <see cref="ReceptionFlowWorker"/> tenta de novo.</summary>
    void RouteToSector(SqliteConnection db, Conversation c, MenuOption option, string reason, string? except = null, string? prefer = null) {
        c.Queue = option.Queue; c.AgentId = null; c.SpecialtyCode = option.SpecialtyCode; c.ReceptionTopic = option.Label;
        c.ServiceGroup = SectorGroup(option); EtiquetarSetor(db, c, option.Label);
        c.Menu = null; c.AttendanceMode = "waiting-human"; c.HandoffReason = reason;
        StartHumanWait(db, c, presenceClock.GetUtcNow(), true);
        if (prefer is not null && Available(db, prefer, c)) {
            c.AgentId = prefer; MarkHumanTaken(db, c);
            c.Audit.Add(new(presenceClock.GetUtcNow(), "Distribuição por especialidade", "Paciente voltou: entregue a " + settings.Agents.Single(a => a.Id == prefer).Name + ", que o atendeu"));
            return;
        }
        AssignSpecialtyOwner(db, c, option, except: except);
    }
    bool Available(SqliteConnection db, string id, Conversation c) {
        var now = presenceClock.GetUtcNow();
        return settings.Agents.Any(a => a.Id == id) && TeamProfiles(db).FirstOrDefault(p => p.Id == id) is { Available: true } p
            && !p.DaysOff.Contains(ReceptionSchedule.LocalDate(now)) && ReceptionSessions.ConnectedActors(db, now).Contains(id)
            && !Capacity(p, All(db), c.Id).Reached;
    }

    /// <summary>Regra de retorno: o paciente que volta em até N dias depois de concluído não recebe o menu
    /// de novo. A conversa volta ao mesmo setor e a quem o atendeu, se ela estiver disponível.</summary>
    bool ReturnToSector(SqliteConnection db, Conversation c, ClinicFlowConfig config) {
        var rules = Rules(db);
        if (rules.ReturnDays <= 0 || c.ReceptionTopic.Length == 0 || SectorOf(config, c) is not { } sector) return false;
        if (ServiceMetrics.LastClosure(c) is not { } closed || presenceClock.GetUtcNow() - closed > TimeSpan.FromDays(rules.ReturnDays)) return false;
        RouteToSector(db, c, sector, SectorReturned, prefer: c.ReturnAgentId);
        c.Audit.Add(new(presenceClock.GetUtcNow(), "Menu de atendimento", $"Paciente voltou em até {rules.ReturnDays} dias: seguiu para {sector.Label} sem o menu"));
        EnqueueSectorMessage(db, c, config, ReceptionRules.ReturnMessage, sector);
        return true;
    }

    /// <summary>Quem pede atendente (ou não consegue escolher) vai para o setor padrão das regras.</summary>
    void RouteDefaultSector(SqliteConnection db, Conversation c) {
        if (c.Closed || c.AgentId is not null || c.ReceptionTopic.Length > 0) return;
        var name = Rules(db).DefaultSector;
        if (name.Length == 0 || Sectors(FlowConfig(db)).FirstOrDefault(o => o.Label == name) is not { } sector) return;
        c.Queue = sector.Queue; c.SpecialtyCode = sector.SpecialtyCode; c.ReceptionTopic = sector.Label; c.ServiceGroup = SectorGroup(sector);
        EtiquetarSetor(db, c, sector.Label);
        c.Audit.Add(new(presenceClock.GetUtcNow(), "Menu de atendimento", "Sem setor escolhido: encaminhado ao setor padrão " + sector.Label));
        AssignSpecialtyOwner(db, c, sector);
    }

    void EnqueueSectorMessage(SqliteConnection db, Conversation c, ClinicFlowConfig config, string template, MenuOption sector) {
        var job = EnqueueText(db, c, "route", template.Replace("{setor}", sector.Label));
        job.ConfigVersion = config.Version; job.RoutingTopic = c.ReceptionTopic; job.RoutingGroup = c.ServiceGroup; FlowPut(db, "flowjob", job.Id, job);
    }

    /// <summary>Regra de assumir: no prazo de prioridade das regras, só a equipe do setor e a gestão assumem.
    /// Depois, qualquer atendente pode — o paciente não fica sem resposta porque a responsável saiu.
    /// Setor sem responsável cadastrado é de todos.</summary>
    void RequireSectorTurn(SqliteConnection db, Conversation c, string actor) {
        if (!WaitingForSector(c)) return;
        var config = FlowConfig(db);
        if (SectorOf(config, c) is not { } option) return;
        var priority = TimeSpan.FromMinutes(Rules(db).SectorPriorityMinutes);
        var members = SectorMembers(option);
        if (priority <= TimeSpan.Zero || members.Length == 0 || members.Contains(actor)
            || TeamProfiles(db).Any(p => p.Id == actor && p.Role is "admin" or "supervisor")) return;
        var now = presenceClock.GetUtcNow();
        var since = WaitingSince(c) ?? c.UpdatedAt;
        if (now - since >= priority) return;
        var names = string.Join(", ", members.Select(id => settings.Agents.FirstOrDefault(a => a.Id == id)?.Name).OfType<string>());
        throw new CrmException(409, $"Este paciente é de {option.Label} e aguarda {(names.Length > 0 ? names : "a equipe do setor")}. "
            + $"Se ninguém do setor assumir, a conversa fica livre para você às {ReceptionSchedule.Local(since + priority):HH:mm}.");
    }
}
