namespace Clinica.Crm;

public enum WorkerRoutine { Reception, Clinic }
public sealed record RoutineHealth(string Code, string State, DateTimeOffset? LastStarted, DateTimeOffset? LastCompleted, int Failures);
public sealed record RequestIncident(string Reference, string Area, DateTimeOffset At);

// Process-local metadata only. Never accepts exception text, request bodies or patient data.
public sealed class OperationPulse(TimeProvider clock) {
    readonly object sync = new();
    readonly Dictionary<WorkerRoutine, (DateTimeOffset Started, DateTimeOffset? Completed, bool Running, bool Stopped, int Failures)> routines = new();
    readonly Queue<RequestIncident> incidents = new();
    public async Task Observe(WorkerRoutine routine, Func<Task> cycle, CancellationToken ct) {
        lock (sync) {
            routines.TryGetValue(routine, out var prior);
            routines[routine] = (clock.GetUtcNow(), prior.Completed, true, false, prior.Failures);
        }
        try {
            await cycle();
            lock (sync) { var p = routines[routine]; routines[routine] = (p.Started, clock.GetUtcNow(), false, false, 0); }
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { Stop(routine); throw; }
        catch {
            lock (sync) { var p = routines[routine]; routines[routine] = (p.Started, clock.GetUtcNow(), false, false, Math.Min(p.Failures + 1, 1000)); }
            throw;
        }
    }
    public void Stop(WorkerRoutine routine) {
        lock (sync) { if (routines.TryGetValue(routine, out var p)) routines[routine] = (p.Started, p.Completed, false, true, p.Failures); }
    }
    public RoutineHealth Read(WorkerRoutine routine) {
        lock (sync) {
            var code = routine == WorkerRoutine.Reception ? "reception" : "clinic";
            if (!routines.TryGetValue(routine, out var p)) return new(code, "not-started", null, null, 0);
            var limit = TimeSpan.FromSeconds(routine == WorkerRoutine.Reception ? 20 : 180);
            var state = p.Stopped ? "stopped" : clock.GetUtcNow() - (p.Running ? p.Started : p.Completed!.Value) > limit ? "stale"
                : p.Failures > 0 ? "degraded" : p.Running ? "working" : "ok";
            return new(code, state, p.Started, p.Completed, p.Failures);
        }
    }
    public string RecordFailure(PathString path) {
        var area = path.StartsWithSegments("/api") ? "central" : path.StartsWithSegments("/webhooks") ? "whatsapp"
            : path.StartsWithSegments("/media-delivery") ? "media" : "application";
        var item = new RequestIncident(Guid.NewGuid().ToString("N"), area, clock.GetUtcNow());
        lock (sync) { incidents.Enqueue(item); while (incidents.Count > 50) incidents.Dequeue(); }
        return item.Reference;
    }
    public RequestIncident[] RecentFailures() {
        lock (sync) return incidents.Where(i => i.At >= clock.GetUtcNow().AddMinutes(-30)).Reverse().ToArray();
    }
}
