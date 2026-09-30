using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed record TeamConnection(string Id, bool Connected);
public sealed record PresenceLease(bool Connected, int LeaseSeconds);
internal sealed record ReceptionSession(string Id, string Actor, DateTimeOffset ExpiresAt, DateTimeOffset? SeenAt);

// Authentication survives a restart with persistent cookie keys; presence must be
// observed again. Neither the cookie nor a manual availability flag proves a live UI.
public sealed class ReceptionSessions(Settings settings, TimeProvider? time = null) {
    public const string ClaimType = "crm-session";
    internal const string Kind = "reception-session";
    public const int LeaseSeconds = 120;
    readonly TimeProvider clock = time ?? TimeProvider.System;

    SqliteConnection Open() {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = settings.Database, DefaultTimeout = 10 }.ToString());
        db.Open(); return db;
    }
    T Write<T>(Func<SqliteConnection, T> action) {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: false);
        var result = action(db); tx.Commit(); return result;
    }
    static ReceptionSession? Read(SqliteConnection db, string? id) {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind=$kind AND id=$id";
        cmd.Parameters.AddWithValue("$kind", Kind); cmd.Parameters.AddWithValue("$id", id!);
        return cmd.ExecuteScalar() is string data ? JsonSerializer.Deserialize<ReceptionSession>(data) : null;
    }
    static List<ReceptionSession> ReadAll(SqliteConnection db) {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind=$kind";
        cmd.Parameters.AddWithValue("$kind", Kind);
        using var rows = cmd.ExecuteReader(); var result = new List<ReceptionSession>();
        while (rows.Read()) result.Add(JsonSerializer.Deserialize<ReceptionSession>(rows.GetString(0))!);
        return result;
    }
    static void Put(SqliteConnection db, ReceptionSession session) {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO workspace(kind,id,data) VALUES($kind,$id,$data) ON CONFLICT(kind,id) DO UPDATE SET data=$data";
        cmd.Parameters.AddWithValue("$kind", Kind); cmd.Parameters.AddWithValue("$id", session.Id);
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(session)); cmd.ExecuteNonQuery();
    }
    static void Delete(SqliteConnection db, string id) {
        using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM workspace WHERE kind=$kind AND id=$id";
        cmd.Parameters.AddWithValue("$kind", Kind); cmd.Parameters.AddWithValue("$id", id); cmd.ExecuteNonQuery();
    }
    static bool Active(ReceptionSession? session, string actor, DateTimeOffset now) => session is not null && session.Actor == actor && session.ExpiresAt > now;
    public bool Valid(string? id, string actor) {
        using var db = Open(); return settings.Agents.Any(a => a.Id == actor) && Active(Read(db, id), actor, clock.GetUtcNow());
    }
    public string Start(string actor) {
        if (!settings.Agents.Any(a => a.Id == actor)) throw new CrmException(403, "Atendente inválido.");
        return Write(db => {
            var now = clock.GetUtcNow();
            foreach (var expired in ReadAll(db).Where(s => s.ExpiresAt <= now)) Delete(db, expired.Id);
            var session = new ReceptionSession(Guid.NewGuid().ToString("N"), actor, now.AddHours(2), null);
            Put(db, session); return session.Id;
        });
    }
    public PresenceLease Touch(string? id, string actor) => Write<PresenceLease>(db => {
        var now = clock.GetUtcNow(); var session = Read(db, id);
        if (!settings.Agents.Any(a => a.Id == actor) || !Active(session, actor, now))
            throw new CrmException(401, "Entre novamente para confirmar a conexão.");
        // Read inside this write transaction: a late heartbeat cannot recreate a
        // session deleted by logout. No time or actor supplied by the browser is used.
        Put(db, session! with { SeenAt = now, ExpiresAt = now.AddHours(2) });
        return new(true, LeaseSeconds);
    });
    public void End(string? id, string actor) => Write(db => {
        if (Read(db, id) is { } session && session.Actor == actor) Delete(db, session.Id);
        return true;
    });
    public void ResetPresence() => Write(db => {
        var now = clock.GetUtcNow();
        using (var views = db.CreateCommand()) {
            views.CommandText = "DELETE FROM workspace WHERE kind='conversation-view'"; views.ExecuteNonQuery();
        }
        foreach (var session in ReadAll(db)) {
            if (session.ExpiresAt <= now) Delete(db, session.Id);
            else if (session.SeenAt is not null) Put(db, session with { SeenAt = null });
        }
        return true;
    });
    internal static HashSet<string> ConnectedActors(SqliteConnection db, DateTimeOffset now) => ReadAll(db)
        .Where(s => s.ExpiresAt > now && s.SeenAt is { } seen && seen <= now && seen > now.AddSeconds(-LeaseSeconds))
        .Select(s => s.Actor).ToHashSet(StringComparer.Ordinal);
}

public sealed partial class Store {
    public TeamConnection[] TeamConnections() {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var connected = ReceptionSessions.ConnectedActors(db, presenceClock.GetUtcNow());
        return TeamProfiles(db).Select(p => new TeamConnection(p.Id, connected.Contains(p.Id))).ToArray();
    }
}
