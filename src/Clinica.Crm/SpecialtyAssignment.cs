using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed partial class Store {
    bool AssignSpecialtyOwner(SqliteConnection db, Conversation c, MenuOption option, List<Conversation>? workload = null, string? except = null) {
        var now = presenceClock.GetUtcNow();
        if (!ReceptionSchedule.Status(Hours(db), now).Open) return false;
        var members = (option.CoverAgentIds ?? []).Append(option.AgentId ?? "").ToHashSet(StringComparer.Ordinal);
        var connected = ReceptionSessions.ConnectedActors(db, now);
        workload ??= All(db);
        var eligible = TeamProfiles(db).Where(p => members.Contains(p.Id) && p.Id != except && p.Available
            && !p.DaysOff.Contains(ReceptionSchedule.LocalDate(now)) && connected.Contains(p.Id)
            && !Capacity(p, workload, c.Id).Reached).ToArray();
        var owner = eligible.FirstOrDefault(p => p.Id == option.AgentId)
            ?? eligible.OrderBy(p => workload.Count(x => !x.Closed && x.Id != c.Id && x.AgentId == p.Id))
                .ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
        if (owner is null) return false;
        c.AgentId = owner.Id; MarkHumanTaken(db, c);
        c.Audit.Add(new(now, "Distribuição por especialidade", "Encaminhou " + option.Label + " para "
            + settings.Agents.Single(a => a.Id == owner.Id).Name
            + (option.AgentId is not null && owner.Id != option.AgentId ? " (cobertura da responsável indisponível)" : "")));
        return true;
    }

    // Retry only unowned menu handoffs. Never move an ongoing human conversation.
    // The immediate SQLite write transaction serializes this with claims and capacity checks.
    public int AssignPendingSpecialtyConversations() {
        using (var db = Open()) {
            var config = FlowConfig(db);
            if (!config.MenuEnabled || !config.RouteBySpecialty) return 0;
            if (!ReceptionSchedule.Status(Hours(db), presenceClock.GetUtcNow()).Open
                || !All(db).Any(WaitingForSector)) return 0;
        }
        return Write(db => {
            var config = FlowConfig(db);
            if (!config.MenuEnabled || !config.RouteBySpecialty) return 0;
            var changed = 0;
            var conversations = All(db);
            foreach (var c in conversations.Where(WaitingForSector)
                .OrderBy(c => WaitingSince(c) ?? c.UpdatedAt).ThenBy(c => c.Id, StringComparer.Ordinal).Take(100)) {
                // Quem passou a conversa para o setor não a recebe de volta sozinha.
                var except = c.HandoffReason == SectorTransferred ? c.Transfers.LastOrDefault(t => t.Status == "released")?.From : null;
                if (SectorOf(config, c) is { } option && AssignSpecialtyOwner(db, c, option, conversations, except)) { Save(db, c); changed++; }
            }
            return changed;
        });
    }
}
