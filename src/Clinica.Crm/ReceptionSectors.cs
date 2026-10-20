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

public sealed partial class Store {
    public const string SectorChosen = "Especialidade escolhida pelo paciente";
    public const string SectorTransferred = "Encaminhado ao setor pela equipe";
    /// <summary>Quanto tempo a equipe do setor tem para assumir antes de qualquer atendente poder.</summary>
    public static readonly TimeSpan SectorPriority = TimeSpan.FromMinutes(10);

    static bool WaitingForSector(Conversation c) => !c.Closed && c.AgentId is null && c.Menu is null
        && c.AttendanceMode == "waiting-human" && c.HandoffReason is SectorChosen or SectorTransferred;
    static MenuOption[] Sectors(ClinicFlowConfig config) =>
        config.Options.Concat(config.Submenus.SelectMany(p => p.Options)).Where(o => o.SubmenuId is null).ToArray();
    static MenuOption? SectorOf(ClinicFlowConfig config, Conversation c) =>
        Sectors(config).FirstOrDefault(o => o.Label == c.ReceptionTopic && o.SpecialtyCode == c.SpecialtyCode)
        ?? Sectors(config).FirstOrDefault(o => o.Label == c.ReceptionTopic);
    static string[] SectorMembers(MenuOption o) =>
        (o.CoverAgentIds ?? []).Prepend(o.AgentId ?? "").Where(id => id.Length > 0).Distinct().ToArray();

    public SectorView[] SectorList() {
        using var db = Open(); var config = FlowConfig(db);
        return Sectors(config).Select(o => new SectorView(o.Label, o.Group ?? "", o.Description ?? "", o.Queue, o.AgentId, SectorMembers(o))).ToArray();
    }

    /// <summary>Põe a conversa na espera do setor e entrega a quem responde por ele, se houver alguém
    /// disponível agora. Sem ninguém, a conversa espera e o <see cref="ReceptionFlowWorker"/> tenta de novo.</summary>
    void RouteToSector(SqliteConnection db, Conversation c, MenuOption option, string reason, string? except = null) {
        c.Queue = option.Queue; c.AgentId = null; c.SpecialtyCode = option.SpecialtyCode; c.ReceptionTopic = option.Label;
        c.ServiceGroup = string.IsNullOrWhiteSpace(option.Group) ? "Clínica SemDor" : option.Group;
        c.Menu = null; c.AttendanceMode = "waiting-human"; c.HandoffReason = reason;
        StartHumanWait(db, c, presenceClock.GetUtcNow(), true);
        AssignSpecialtyOwner(db, c, option, except: except);
    }

    /// <summary>Regra de assumir: nos primeiros 10 min de espera, só a equipe do setor e a gestão assumem.
    /// Depois, qualquer atendente pode — o paciente não fica sem resposta porque a responsável saiu. Fora do
    /// expediente a regra não segura ninguém, e setor sem responsável cadastrado é de todos.</summary>
    void RequireSectorTurn(SqliteConnection db, Conversation c, string actor) {
        if (!WaitingForSector(c)) return;
        var config = FlowConfig(db);
        if (SectorOf(config, c) is not { } option) return;
        var members = SectorMembers(option);
        if (members.Length == 0 || members.Contains(actor) || TeamProfiles(db).Any(p => p.Id == actor && p.Role is "admin" or "supervisor")) return;
        var now = presenceClock.GetUtcNow();
        if (!ReceptionSchedule.Status(Hours(db), now).Open) return;
        var since = WaitingSince(c) ?? c.UpdatedAt;
        if (now - since >= SectorPriority) return;
        var names = string.Join(", ", members.Select(id => settings.Agents.FirstOrDefault(a => a.Id == id)?.Name).OfType<string>());
        throw new CrmException(409, $"Este paciente escolheu {option.Label} e aguarda {(names.Length > 0 ? names : "a equipe do setor")}. "
            + $"Se ninguém do setor assumir, a conversa fica livre para você às {ReceptionSchedule.Local(since + SectorPriority):HH:mm}.");
    }
}
