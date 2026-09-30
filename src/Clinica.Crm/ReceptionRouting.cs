using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed partial class Store {
    public ClinicFlowConfig ReceptionPreset(int version, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor); var config = FlowConfig();
        if (config.Version != version) throw new CrmException(409, "O fluxo mudou. Atualize a tela.");
        config.MenuEnabled = true; config.InteractiveMenuEnabled = true; config.AlwaysUseList = true;
        config.Greeting = "Olá! Seja bem-vindo(a)! Para direcionar seu atendimento, escolha uma opção abaixo.";
        config.Options = [
            new("1", "Clínica Sem Dor", "Recepção", null, "", SubmenuId: "semdor", Description: "Tratamento para dor, acupuntura, bloqueios e infiltrações."),
            new("2", "Clínica Mater Yang", "Recepção", null, "", SubmenuId: "mater-yang", Description: "Infertilidade e suplementação para gestação."),
            new("3", "Outras Especialidades", "Recepção", null, "", SubmenuId: "especialidades", Description: "Endocrinologia, psiquiatria, geriatria e ginecologia.")
        ];
        config.Submenus = [
            new("semdor", "Clínica Sem Dor", "Clínica Sem Dor\nEscolha o atendimento:", [
                new("1", "Tratamento para Dor", "Recepção", null, Code("ClinicaDaDor")),
                new("2", "Acupuntura", "Recepção", null, Code("Acupuntura")),
                new("3", "Bloqueios", "Recepção", null, Code("ClinicaDaDor")),
                new("4", "Infiltrações", "Recepção", null, Code("ClinicaDaDor")),
                new("5", "Outros", "Recepção", null, "")]),
            new("mater-yang", "Clínica Mater Yang", "Clínica Mater Yang\nEscolha o atendimento:", [
                new("1", "Infertilidade", "Recepção", null, ""), new("2", "Suplementação", "Recepção", null, "", Description: "Para gestação"), new("3", "Outros", "Recepção", null, "")]),
            new("especialidades", "Outras Especialidades", "Escolha a especialidade:", [
                new("1", "Endocrinologia", "Recepção", null, Code("Endocrinologia")), new("2", "Psiquiatria", "Recepção", null, Code("Psiquiatria")),
                new("3", "Geriatria", "Recepção", null, Code("Geriatria")), new("4", "Ginecologia", "Recepção", null, Code("Ginecologia")), new("5", "Outros", "Recepção", null, "")])
        ];
        return SaveFlow(config, actor, workspace);
        string Code(string code) => Specialties().Any(s => s.Active && s.Code == code) ? code : "";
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
                o.Description is null || o.Description.Length > 72 || !Settings.Queues.Contains(o.Queue) ||
                o.AgentId is not null && !settings.Agents.Any(a => a.Id == o.AgentId) ||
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
    ClinicFlowJob ShowReceptionMenu(SqliteConnection db, Conversation c, ClinicFlowConfig config, string pageId, string? hint = null) {
        CancelReceptionAutomation(db, c);
        var page = config.Submenus.FirstOrDefault(p => p.Id == pageId);
        var options = page?.Options ?? config.Options;
        if (page is not null) options = options.Concat([new MenuOption("0", "Voltar ao início", "Recepção", null, "")]).ToArray();
        var greeting = (page?.Greeting ?? config.Greeting).Trim();
        var body = (hint is null ? "" : hint + "\n\n") + greeting + "\n\nPara falar com a recepção, escreva HUMANO.";
        var text = body + "\n\n" + string.Join("\n", options.Select(o => o.Key + " — " + o.Label));
        var job = EnqueueText(db, c, "menu", text); job.ConfigVersion = config.Version;
        if (config.InteractiveMenuEnabled) job.Interactive = InteractiveMenu.Create(body, options, job.Id) with {
            ForceList = config.AlwaysUseList, SectionTitle = page?.Title ?? "Escolha o atendimento"
        };
        FlowPut(db, "flowjob", job.Id, job);
        c.Menu = new(DateTimeOffset.UtcNow, options.ToArray(), job.Id, page?.Id ?? "root", config.Version);
        return job;
    }
    bool ApplyReceptionMenu(SqliteConnection db, Conversation c, Incoming input, bool newSession) {
        var config = FlowConfig(db);
        if (!config.MenuEnabled || c.AgentId is not null || c.AttendanceMode is "waiting-human" or "human") { c.Menu = null; return false; }
        if (input.At < c.LastIncoming) return true; // An older webhook cannot change the current menu.
        var text = input.Text.Trim();
        if (text.Equals("MENU", StringComparison.OrdinalIgnoreCase) || text.Equals("VOLTAR", StringComparison.OrdinalIgnoreCase)) {
            c.ServiceGroup = ""; c.ReceptionTopic = ""; c.SpecialtyCode = ""; ShowReceptionMenu(db, c, config, "root"); return true;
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
            var option = pending.Options.FirstOrDefault(o => o.Key == choice || NormalizeReceptionText(o.Label) == NormalizeReceptionText(choice));
            if (option is null) {
                if (pending.InvalidAttempts >= 1) { HandoffAi(db, c, "Paciente precisa de ajuda para escolher o atendimento"); return true; }
                ShowReceptionMenu(db, c, config, pending.PageId, "Escolha uma opção da lista abaixo.");
                c.Menu = c.Menu! with { InvalidAttempts = pending.InvalidAttempts + 1 }; return true;
            }
            if (choice == "0" || option.Key == "0") {
                c.ServiceGroup = ""; c.ReceptionTopic = ""; c.SpecialtyCode = ""; ShowReceptionMenu(db, c, config, "root"); return true;
            }
            if (option.SubmenuId is {} nextPage) {
                if (pending.PageId == "root") c.ServiceGroup = option.Label;
                ShowReceptionMenu(db, c, config, nextPage); return true;
            }
            c.Queue = option.Queue; c.AgentId = null; c.SpecialtyCode = option.SpecialtyCode; c.ReceptionTopic = option.Label; c.Menu = null;
            c.AttendanceMode = "waiting-human"; c.HandoffReason = "Especialidade escolhida pelo paciente";
            StartHumanWait(db,c,DateTimeOffset.UtcNow,true);
            var profile = option.AgentId is null ? null : FlowRead<TeamProfile>(db, "team", option.AgentId);
            if (option.AgentId is {} id && settings.Agents.Any(a => a.Id == id) && (profile is null || profile.Available && profile.Queues.Contains(option.Queue))) {
                c.AgentId = id; MarkHumanTaken(db, c);
            }
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Menu de atendimento", $"Escolheu {c.ServiceGroup} / {option.Label}; aguardando a equipe em {c.Queue}"));
            var ack = EnqueueText(db, c, "route", "Certo! A recepção vai continuar seu atendimento sobre " + option.Label + " por aqui.");
            ack.ConfigVersion = config.Version; ack.RoutingTopic = c.ReceptionTopic; ack.RoutingGroup = c.ServiceGroup; FlowPut(db, "flowjob", ack.Id, ack);
            return true;
        }
        c.Menu = null;
        if (!newSession) return false;
        c.ServiceGroup = ""; c.ReceptionTopic = ""; c.SpecialtyCode = ""; ShowReceptionMenu(db, c, config, "root"); return true;
    }
    static bool ReceptionJobCurrent(ClinicFlowJob job, Conversation c, ClinicFlowConfig config) {
        if (!config.MenuEnabled || c.Closed || c.AgentId is not null) return false;
        if (job.ConfigVersion > 0 && config.Version != job.ConfigVersion) return false;
        if (job.Kind == "menu") return c.AttendanceMode is not ("waiting-human" or "human") && c.Menu?.JobId == job.Id;
        if (job.RoutingTopic.Length > 0) return c.Menu is null && c.AttendanceMode == "waiting-human" && c.HandoffReason == "Especialidade escolhida pelo paciente"
            && c.ReceptionTopic == job.RoutingTopic && c.ServiceGroup == job.RoutingGroup;
        return c.AttendanceMode is not ("waiting-human" or "human");
    }
}
