using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed record ReceptionWindow(int Day, int Start, int End);
public sealed class ReceptionHours : WorkspaceItem {
    public bool Enabled { get; set; }
    public ReceptionWindow[] Windows { get; set; } = [];
    public DateOnly[] ClosedDates { get; set; } = [];
    public string ClosedMessage { get; set; } = "Recebemos sua mensagem. A recepção continuará seu atendimento no próximo expediente.";
}
public sealed record ReceptionHoursStatus(bool Enabled, bool Open, DateTimeOffset? NextOpening, string TimeZone);
public sealed record TeamCapacity(string Id, int Active, int Limit, int? Remaining, bool Reached);

public static class ReceptionSchedule {
    static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    public static DateTimeOffset Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Zone);
    public static DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);
    public static ReceptionHoursStatus Status(ReceptionHours hours, DateTimeOffset at) {
        if (!hours.Enabled) return new(false, true, null, Zone.Id);
        var local = TimeZoneInfo.ConvertTime(at, Zone); var day = DateOnly.FromDateTime(local.DateTime);
        var minute = local.Hour * 60 + local.Minute;
        if (!hours.ClosedDates.Contains(day) && hours.Windows.Any(w => w.Day == (int)local.DayOfWeek && w.Start <= minute && minute < w.End))
            return new(true, true, null, Zone.Id);
        for (var i = 0; i <= 90; i++) {
            var date = day.AddDays(i); if (hours.ClosedDates.Contains(date)) continue;
            var next = hours.Windows.Where(w => w.Day == (int)date.DayOfWeek && (i > 0 || w.Start > minute)).OrderBy(w => w.Start).FirstOrDefault();
            if (next is not null) {
                var start = date.ToDateTime(TimeOnly.MinValue).AddMinutes(next.Start);
                return new(true, false, new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(start, Zone), TimeSpan.Zero), Zone.Id);
            }
        }
        return new(true, false, null, Zone.Id);
    }
    public static void Validate(ReceptionHours h) {
        if (h.Windows is null || h.Windows.Length > 28 || h.Enabled && h.Windows.Length == 0
            || h.Windows.Any(w => w is null || w.Day is < 0 or > 6 || w.Start is < 0 or > 1439 || w.End is < 1 or > 1440 || w.End <= w.Start)
            || h.ClosedDates is null || h.ClosedDates.Length > 60 || h.ClosedDates.Distinct().Count() != h.ClosedDates.Length
            || h.ClosedDates.Any(d => d.Year is < 2020 or > 2100))
            throw new CrmException(400, "Confira os dias, intervalos de horário e datas sem expediente. Divida horários que cruzam a meia-noite em dois dias.");
        foreach (var group in h.Windows.GroupBy(w => w.Day)) {
            var ordered = group.OrderBy(w => w.Start).ToArray();
            if (ordered.Zip(ordered.Skip(1)).Any(pair => pair.First.End > pair.Second.Start))
                throw new CrmException(400, "Os intervalos do mesmo dia não podem se sobrepor.");
        }
        if (h.ClosedMessage is null || h.ClosedMessage.Trim().Length is < 5 or > 500)
            throw new CrmException(400, "Preencha a mensagem fora do expediente com 5 a 500 caracteres.");
        h.ClosedMessage = h.ClosedMessage.Trim();
    }
}

public sealed partial class Store {
    // O expediente da recepção saiu (out/2026, pedido da direção): a recepção atende sem horário no CRM.
    // Um documento antigo de expediente é ignorado; o calendário dos relatórios fica sempre "sem expediente".
    static ReceptionHours Hours(SqliteConnection db) => new() { Id = "main" };
    public ReceptionHours Hours() => new() { Id = "main" };
    // A MESMA regra de WorkspaceStore.Team: com o login do sistema, administrador é quem gerencia
    // usuários no Clinica (Agent.Admin), não o primeiro da lista da ponte (out/2026, PR 0 da API).
    List<TeamProfile> TeamProfiles(SqliteConnection db) => settings.Agents.Select((a, i) =>
        FlowRead<TeamProfile>(db, "team", a.Id) ?? new() { Id = a.Id, Role = (settings.ClinicLogin ? a.Admin : i == 0) ? "admin" : "attendant" }).ToList();
    static TeamCapacity Capacity(TeamProfile p, IEnumerable<Conversation> conversations, string? excluding = null) {
        var count = conversations.Count(c => !c.Closed && c.Id != excluding && c.AgentId == p.Id);
        return new(p.Id, count, p.MaxOpenConversations, p.MaxOpenConversations > 0 ? Math.Max(0, p.MaxOpenConversations - count) : null,
            p.MaxOpenConversations > 0 && count >= p.MaxOpenConversations);
    }
    public TeamCapacity[] Capacities(string actor) {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var profiles = TeamProfiles(db); var manager = profiles.Any(p => p.Id == actor && p.Role is "admin" or "supervisor");
        var conversations = All(db); return profiles.Where(p => manager || p.Id == actor).Select(p => Capacity(p, conversations)).ToArray();
    }
    void RequireCapacity(SqliteConnection db, string actor, string? excluding = null) {
        var p = TeamProfiles(db).SingleOrDefault(p => p.Id == actor) ?? throw new CrmException(403, "Atendente inválido.");
        if (Capacity(p, All(db), excluding).Reached)
            throw new CrmException(409, "Limite de atendimentos atingido. Conclua ou transfira um atendimento, ou encaminhe a nova conversa para a fila.");
    }
    TeamProfile[] EligibleTeam(SqliteConnection db, Conversation c) {
        var now = presenceClock.GetUtcNow();
        var connected = ReceptionSessions.ConnectedActors(db, now);
        var conversations = All(db);
        return TeamProfiles(db).Where(p => p.Available && !p.DaysOff.Contains(ReceptionSchedule.LocalDate(now)) && connected.Contains(p.Id) && p.Queues.Contains(c.Queue) && !Capacity(p, conversations, c.Id).Reached).ToArray();
    }
    string ReceptionGreeting(SqliteConnection db, ClinicFlowJob job, string normal) {
        var hours = Hours(db); var status = ReceptionSchedule.Status(hours, DateTimeOffset.UtcNow);
        job.ReceptionHoursVersion = hours.Version; job.ReceptionOpen = status.Open;
        return status.Open ? normal : hours.ClosedMessage;
    }
    bool ReceptionHoursCurrent(SqliteConnection db, ClinicFlowJob job) => job.ReceptionOpen is null
        || job.ReceptionHoursVersion == Hours(db).Version && job.ReceptionOpen == ReceptionSchedule.Status(Hours(db), DateTimeOffset.UtcNow).Open;
}
