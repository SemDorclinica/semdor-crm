using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Clinica.Crm;

public sealed record HumanQueueStart(DateTimeOffset At, string Queue);
public sealed record ServiceClosureSnapshot(DateTimeOffset At, string Queue, string? AgentId);
public sealed class ServiceClock {
    public List<HumanQueueStart> Starts { get; set; } = [];
    public List<ServiceClosureSnapshot> Closures { get; set; } = [];
}
public sealed record ServiceMetric(int Cycle, DateTimeOffset StartedAt, bool Closed, DateTimeOffset? ClosedAt,
    string? Queue, string? AgentId, DateTimeOffset? FirstIncomingAt, DateTimeOffset? HumanReadyAt,
    DateTimeOffset? FirstReplyAt, string? FirstReplyAgentId, string? FirstReplyStatus,
    double? ReceptionResponseSeconds, double? PatientResponseSeconds, ServiceResolution? Resolution,
    double? BusinessResponseSeconds = null);

public static class ServiceMetrics {
    public static bool HumanSent(Message m) => m.Direction == "out" && !string.IsNullOrWhiteSpace(m.AgentId)
        && m.AgentId != "automation" && m.Status is "accepted" or "delivered" or "seen" or "simulated";
    public static DateTimeOffset[] ClosureTimes(Conversation c) {
        var times = c.Resolutions.Select(r => r.At)
        .Concat(c.ServiceClock.Closures.Select(s => s.At))
        .Concat(c.Audit.Where(a => a.Action == "Encerrou o atendimento").Select(a => a.At))
        .Distinct().Order().ToList();
        // Older legacy close paths wrote the audit a little after ClosedAt; those are one closure.
        if (c.ClosedAt is {} at && !times.Any(t => t >= at)) times.Add(at);
        return times.Distinct().Order().ToArray();
    }
    public static DateTimeOffset? LastClosure(Conversation c) => ClosureTimes(c).Select(at => (DateTimeOffset?)at).LastOrDefault();
    /// <summary>
    /// A mensagem veio do histórico do celular (coexistência, <see cref="HistoryImport"/>): fica FORA das métricas de
    /// atendimento e do resumo do dia — não é atendimento do CRM, e a data dela é a de meses atrás.
    /// </summary>
    public static bool Importada(Message m) => m.Status == HistoryImport.StatusImportada;
    public static ServiceMetric[] Calculate(Conversation c, IEnumerable<Agent> agents, IEnumerable<ReceptionCalendarRevision>? calendar = null) {
        // Conversa que só tem o histórico do celular (criada pela importação, já encerrada): nenhum ciclo de atendimento.
        if (c.Messages.Count > 0 && c.Messages.All(Importada) && c.Resolutions.Count == 0) return [];
        var result = new List<ServiceMetric>(); DateTimeOffset? previous = null;
        var boundaries = ClosureTimes(c).Select(at => (DateTimeOffset?)at).ToList();
        if (!c.Closed || boundaries.Count == 0) boundaries.Add(null);
        foreach (var end in boundaries) {
            var messages = c.Messages.Where(m => !Importada(m) && (previous is null || m.At > previous) && (end is null || m.At <= end)).OrderBy(m => m.At).ToArray();
            var audits = c.Audit.Where(a => (previous is null || a.At > previous) && (end is null || a.At <= end)).OrderBy(a => a.At).ToArray();
            var incoming = messages.FirstOrDefault(m => m.Direction == "in");
            var reply = incoming is null ? null : messages.FirstOrDefault(m => HumanSent(m) && m.At >= incoming.At);
            var ready = incoming is null ? null : c.ServiceClock.Starts.Where(s => (previous is null || s.At > previous)
                && (end is null || s.At <= end) && (reply is null || s.At <= reply.At)).OrderBy(s => s.At).LastOrDefault();
            DateTimeOffset? readyAt = ready is null ? null : ready.At < incoming!.At ? incoming.At : ready.At;
            var resolution = end is null ? null : c.Resolutions.LastOrDefault(r => r.At == end);
            var snapshot = end is null ? null : c.ServiceClock.Closures.LastOrDefault(s => s.At == end);
            var legacyActor = end is null ? null : c.Audit.FirstOrDefault(a => a.At == end && a.Action == "Encerrou o atendimento")?.Actor;
            var closed = end is not null || c.Closed;
            var owner = closed ? snapshot?.AgentId ?? resolution?.ActorId ?? agents.FirstOrDefault(a => a.Name == legacyActor)?.Id : c.AgentId;
            // Old closures have no reliable historical queue; do not borrow today's queue after a transfer.
            var queue = closed ? snapshot?.Queue : c.Queue;
            if (messages.Length > 0 || audits.Length > 0 || end is not null || result.Count == 0)
                result.Add(new(result.Count + 1, incoming?.At ?? messages.FirstOrDefault()?.At ?? audits.FirstOrDefault()?.At ?? c.UpdatedAt,
                    closed, end, queue, owner, incoming?.At, readyAt, reply?.At, reply?.AgentId, reply?.Status,
                    readyAt is null || reply is null ? null : (reply.At - readyAt.Value).TotalSeconds,
                    incoming is null || reply is null ? null : (reply.At - incoming.At).TotalSeconds, resolution,
                    readyAt is null || reply is null || calendar is null ? null : ReceptionCalendar.Seconds(calendar,readyAt.Value,reply.At)));
            previous = end;
        }
        return result.ToArray();
    }
}

public sealed partial class Store {
    // Separate workspace rows survive an older application serializing Conversation during code rollback.
    static void LoadServiceClocks(SqliteConnection db, IEnumerable<Conversation> conversations) {
        using var command = db.CreateCommand(); command.CommandText = "SELECT id,data FROM workspace WHERE kind='service-clock'";
        using var reader = command.ExecuteReader(); var clocks = new Dictionary<string, ServiceClock>();
        while (reader.Read()) clocks[reader.GetString(0)] = JsonSerializer.Deserialize<ServiceClock>(reader.GetString(1))!;
        foreach (var c in conversations) c.ServiceClock = clocks.GetValueOrDefault(c.Id) ?? new();
    }
    static void StartHumanWait(SqliteConnection db, Conversation c, DateTimeOffset at, bool force = false) {
        if (!c.Messages.Any(m => m.Direction == "in" && (ServiceMetrics.LastClosure(c) is not {} closure || m.At > closure))) return;
        var boundary = ServiceMetrics.LastClosure(c);
        if (boundary is not null && at <= boundary) return;
        if (!force && c.ServiceClock.Starts.Any(s => boundary is null || s.At > boundary)) return;
        c.ServiceClock.Starts.Add(new(at, c.Queue)); FlowPut(db, "service-clock", c.Id, c.ServiceClock);
    }
    static void RecordServiceClosure(SqliteConnection db, Conversation c, DateTimeOffset at) {
        c.ServiceClock.Closures.Add(new(at, c.Queue, c.AgentId)); FlowPut(db, "service-clock", c.Id, c.ServiceClock);
    }
    public ServiceMetric[] Metrics(Conversation c, ReceptionCalendarRevision[]? calendar = null) => ServiceMetrics.Calculate(c, settings.Agents, calendar ?? CalendarHistory());
}
