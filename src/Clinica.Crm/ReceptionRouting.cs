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
        // Os quatro setores pedidos pela direção (out/2026), cada um com a sua equipe: a mesma mensagem
        // do CRM antigo, com a acupuntura separada da clínica da dor.
        config.Greeting = "Olá, seja bem-vindo(a)!\n\nPara direcionarmos seu atendimento corretamente, informe qual opção deseja:";
        config.Options = [
            Option("1", "Clínica SemDor", "ClinicaDaDor", "Clínica da dor, bloqueio simpático venoso e infiltrações", "Clínica SemDor"),
            Option("2", "SemDor Acupuntura", "Acupuntura", "Acupuntura na Clínica SemDor", "Clínica SemDor"),
            Option("3", "Clínica Mater Yang", "", "Infertilidade e suplementação para gestação", "Clínica Mater Yang"),
            Option("4", "Outras especialidades", "", "Geriatria, ginecologia, psiquiatria e endocrinologia", "Outras especialidades")
        ];
        config.Submenus = [];
        return SaveFlow(config, actor, workspace);
        // Quem já respondia pelo setor continua respondendo: pelo mesmo texto ou pela mesma especialidade.
        MenuOption Option(string key, string label, string code, string description, string group) {
            var specialty = Specialties().Any(s => s.Active && s.Code == code) ? code : "";
            var old = previous.FirstOrDefault(option => NormalizeReceptionText(option.Label) == NormalizeReceptionText(label))
                ?? (specialty.Length > 0 ? previous.FirstOrDefault(option => option.SpecialtyCode == specialty && (option.AgentId is not null || option.CoverAgentIds is { Length: > 0 })) : null);
            return new(key, label, old?.Queue ?? "Recepção", old?.AgentId, specialty, Description: description, CoverAgentIds: old?.CoverAgentIds, Group: group);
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
    ClinicFlowJob ShowReceptionMenu(SqliteConnection db, Conversation c, ClinicFlowConfig config, string pageId, string? hint = null) {
        CancelReceptionAutomation(db, c);
        var page = config.Submenus.FirstOrDefault(p => p.Id == pageId);
        var options = page?.Options ?? config.Options;
        if (page is not null) options = options.Concat([new MenuOption("0", "Voltar ao início", "Recepção", null, "")]).ToArray();
        var greeting = (page?.Greeting ?? config.Greeting).Trim();
        var job = new ClinicFlowJob { ConversationId = c.Id, Kind = "menu" };
        if (pageId == "root") greeting = ReceptionGreeting(db,job,greeting);
        // A lista vai no próprio texto, como no CRM antigo: quem não toca no botão responde com o número.
        var list = string.Join("\n\n", options.Select(o => o.Key + ". " + o.Label
            + (string.IsNullOrWhiteSpace(o.Description) ? "" : "\n_" + o.Description.Trim().TrimEnd('.') + "._")));
        var body = (hint is null ? "" : hint + "\n\n") + greeting + "\n\n" + list;
        if (body.Length > 1024) body = body[..1024]; // limite do texto da mensagem interativa da Meta
        var text = body;
        job.Text = text; job.ConfigVersion = config.Version;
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
            var option = pending.Options.FirstOrDefault(o => o.Key == choice || NormalizeReceptionText(o.Label) == NormalizeReceptionText(choice))
                ?? (choice.StartsWith("MENU:", StringComparison.Ordinal) ? null : SectorMatcher.Find(choice, pending.Options));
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
            // A clínica escolhida numa etapa anterior continua sendo a do atendimento.
            var group = pending.PageId == "root" ? "" : c.ServiceGroup;
            if (config.RouteBySpecialty) RouteToSector(db, c, option, SectorChosen);
            else {
                c.Queue = option.Queue; c.AgentId = null; c.SpecialtyCode = option.SpecialtyCode; c.ReceptionTopic = option.Label; c.Menu = null;
                c.ServiceGroup = string.IsNullOrWhiteSpace(option.Group) ? "Clínica SemDor" : option.Group;
                c.AttendanceMode = "waiting-human"; c.HandoffReason = SectorChosen;
                StartHumanWait(db,c,DateTimeOffset.UtcNow,true);
                if (option.AgentId is {} id && EligibleTeam(db,c).Any(p => p.Id == id)) { c.AgentId = id; MarkHumanTaken(db, c); }
            }
            if (group.Length > 0) c.ServiceGroup = group;
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Menu de atendimento", config.RouteBySpecialty
                ? $"Escolheu {option.Label}; " + (c.AgentId is null ? "aguardando responsável disponível" : "encaminhado ao responsável")
                : $"Escolheu {c.ServiceGroup} / {option.Label}; aguardando a equipe em {c.Queue}"));
            var ack = EnqueueText(db, c, "route", "Certo! Seu atendimento foi encaminhado para *" + option.Label + "*. Em instantes nossa equipe continua por aqui.");
            ack.ConfigVersion = config.Version; ack.RoutingTopic = c.ReceptionTopic; ack.RoutingGroup = c.ServiceGroup; FlowPut(db, "flowjob", ack.Id, ack);
            return true;
        }
        c.Menu = null;
        if (!newSession) return false;
        c.ServiceGroup = ""; c.ReceptionTopic = ""; c.SpecialtyCode = ""; ShowReceptionMenu(db, c, config, "root"); return true;
    }
    static bool ReceptionJobCurrent(ClinicFlowJob job, Conversation c, ClinicFlowConfig config) {
        if (!config.MenuEnabled || c.Closed) return false;
        if (job.ConfigVersion > 0 && config.Version != job.ConfigVersion) return false;
        // O "encaminhado" sai mesmo quando a responsável já recebeu a conversa (o paciente sabe que foi
        // ouvido), mas não depois que alguém da equipe escreveu.
        if (job.RoutingTopic.Length > 0) return c.Menu is null && c.HandoffReason == SectorChosen
            && c.ReceptionTopic == job.RoutingTopic && c.ServiceGroup == job.RoutingGroup
            && !c.Messages.Any(m => m.Direction == "out" && m.AgentId is not null && m.At > job.At);
        if (c.AgentId is not null) return false;
        if (job.Kind == "menu") return c.AttendanceMode is not ("waiting-human" or "human") && c.Menu?.JobId == job.Id;
        return c.AttendanceMode is not ("waiting-human" or "human");
    }
}
