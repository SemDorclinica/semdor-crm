using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Clinica.Crm;

// No patient information or message text is stored in these revisions.
public sealed class ReceptionCalendarRevision {
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset From { get; set; }
    public int HoursVersion { get; set; }
    public bool Known { get; set; } = true;
    public bool Enabled { get; set; }
    public ReceptionWindow[] Windows { get; set; } = [];
    public DateOnly[] ClosedDates { get; set; } = [];
    public string Signature { get; set; } = "";
}

public static class ReceptionCalendar {
    static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    public static double? Seconds(IEnumerable<ReceptionCalendarRevision> history, DateTimeOffset start, DateTimeOffset end) {
        if (end < start) return null;
        var revisions = history.OrderBy(r => r.From).ThenBy(r => r.HoursVersion).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
        var index = Array.FindLastIndex(revisions, r => r.From <= start);
        if (index < 0) return null;
        var cursor = start; double total = 0;
        do {
            var revision = revisions[index];
            if (!revision.Known || !revision.Enabled) return null;
            var until = index + 1 < revisions.Length && revisions[index + 1].From < end ? revisions[index + 1].From : end;
            total += PeriodSeconds(revision, cursor, until);
            cursor = until; index++;
        } while (cursor < end);
        return total;
    }
    static double PeriodSeconds(ReceptionCalendarRevision r, DateTimeOffset start, DateTimeOffset end) {
        if (end <= start) return 0;
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, Zone).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, Zone).DateTime);
        double Day(DateOnly day) {
            if (r.ClosedDates.Contains(day)) return 0;
            double value = 0;
            foreach (var w in r.Windows.Where(w => w.Day == (int)day.DayOfWeek)) {
                var a = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue).AddMinutes(w.Start), Zone), TimeSpan.Zero);
                var b = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue).AddMinutes(w.End), Zone), TimeSpan.Zero);
                var lo = a > start ? a : start; var hi = b < end ? b : end;
                if (hi > lo) value += (hi - lo).TotalSeconds;
            }
            return value;
        }
        if (first == last) return Day(first);
        var total = Day(first) + Day(last);
        var middle = first.AddDays(1); var count = last.DayNumber - middle.DayNumber;
        // With a stable offset, full weeks have the same duration. A calendar containing
        // a daylight-saving transition uses exact UTC interval intersections instead.
        var transitions = Zone.GetAdjustmentRules().Any(a => a.DaylightDelta != TimeSpan.Zero && a.DateStart.Date <= last.ToDateTime(TimeOnly.MinValue) && a.DateEnd.Date >= first.ToDateTime(TimeOnly.MinValue));
        if (transitions) {
            for (var day = middle; day < last; day = day.AddDays(1)) total += Day(day);
        } else {
            total += count / 7 * r.Windows.Sum(w => (w.End - w.Start) * 60d);
            for (var i = 0; i < count % 7; i++) total += r.Windows.Where(w => w.Day == ((int)middle.DayOfWeek + i) % 7).Sum(w => (w.End - w.Start) * 60d);
            foreach (var day in r.ClosedDates.Where(d => d >= middle && d < last))
                total -= r.Windows.Where(w => w.Day == (int)day.DayOfWeek).Sum(w => (w.End - w.Start) * 60d);
        }
        return total;
    }
}

public sealed partial class Store {
    static string CalendarSignature(ReceptionHours hours) => JsonSerializer.Serialize(new { hours.Version, hours.Enabled, hours.Windows, hours.ClosedDates });
    static List<ReceptionCalendarRevision> CalendarRows(SqliteConnection db) {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind='reception-calendar'";
        using var reader = cmd.ExecuteReader(); var result = new List<ReceptionCalendarRevision>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize<ReceptionCalendarRevision>(reader.GetString(0))!);
        return result.OrderBy(r => r.From).ThenBy(r => r.HoursVersion).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
    }
    void AppendCalendar(SqliteConnection db, ReceptionHours hours, DateTimeOffset from) {
        var revision = new ReceptionCalendarRevision { From = from, HoursVersion = hours.Version, Enabled = hours.Enabled,
            Windows = hours.Windows.ToArray(), ClosedDates = hours.ClosedDates.ToArray(), Signature = CalendarSignature(hours) };
        FlowPut(db, "reception-calendar", revision.Id, revision);
    }
    void EnsureCalendar(SqliteConnection db) {
        var current = Hours(db); var last = CalendarRows(db).LastOrDefault();
        if (last?.Signature == CalendarSignature(current)) return;
        // An older application can edit hours without recording revisions. The last
        // unbounded period then has no provable continuity; do not invent its duration.
        if (last is not null) { last.Known = false; FlowPut(db, "reception-calendar", last.Id, last); }
        AppendCalendar(db, current, DateTimeOffset.UtcNow);
    }
    ReceptionCalendarRevision[] CalendarHistory(SqliteConnection db) {
        var history = CalendarRows(db); var last = history.LastOrDefault();
        if (last is not null && last.Signature != CalendarSignature(Hours(db))) last.Known = false;
        return history.ToArray();
    }
    public ReceptionCalendarRevision[] CalendarHistory() {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        return CalendarHistory(db);
    }
    public (List<Conversation> Conversations, ReceptionCalendarRevision[] Calendar, DateTimeOffset At) MetricSnapshot() {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var at = DateTimeOffset.UtcNow; var calendar = CalendarHistory(db);
        return (All(db).OrderByDescending(c => c.UpdatedAt).ToList(), calendar, at);
    }
    public double? BusinessWait(Conversation c, ReceptionCalendarRevision[] history, DateTimeOffset at) {
        if (WaitingSince(c) is not {} start) return null;
        var closure = ServiceMetrics.LastClosure(c);
        if (!c.ServiceClock.Starts.Any(s => s.At <= start && (closure is null || s.At > closure))) return null;
        return ReceptionCalendar.Seconds(history, start, at);
    }
}
