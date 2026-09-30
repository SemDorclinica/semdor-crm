namespace Clinica.Crm;

public sealed record ConversationViewInput(string TabId, string? ConversationId);
internal sealed record ConversationView(string SessionId, string Actor, string ConversationId, DateTimeOffset SeenAt);
public sealed record ConversationViewer(string Id, string Name);

public sealed partial class Store {
    public ConversationViewer[] TouchConversationView(string actor, string? sessionId, ConversationViewInput input) => Write(db => {
        var now = presenceClock.GetUtcNow();
        var session = sessionId is null ? null : FlowRead<ReceptionSession>(db, ReceptionSessions.Kind, sessionId);
        if (session is null || session.Actor != actor || session.ExpiresAt <= now) throw new CrmException(401, "Entre novamente para confirmar a conexão.");
        if (!Guid.TryParseExact(input.TabId, "D", out _)) throw new CrmException(400, "Identificador de aba inválido.");
        var id = sessionId + ":" + input.TabId;
        using (var cleanup = db.CreateCommand()) {
            cleanup.CommandText = "DELETE FROM workspace WHERE kind='conversation-view' AND (id=$id OR json_extract(data,'$.SeenAt') <= $cutoff)";
            cleanup.Parameters.AddWithValue("$id", id); cleanup.Parameters.AddWithValue("$cutoff", now.AddSeconds(-45).ToString("O")); cleanup.ExecuteNonQuery();
        }
        if (input.ConversationId is null) return [];
        var c = Read(db, input.ConversationId); WorkflowAccess(db, actor, c);
        FlowPut(db, "conversation-view", id, new ConversationView(sessionId!, actor, c.Id, now));
        var profiles = TeamProfiles(db);
        return AiItems<ConversationView>(db, "conversation-view")
            .Where(v => v.ConversationId == c.Id && v.Actor != actor && v.SeenAt <= now && v.SeenAt > now.AddSeconds(-45)
                && WorkflowReadable(profiles, v.Actor, c)
                && FlowRead<ReceptionSession>(db, ReceptionSessions.Kind, v.SessionId) is {} s && s.Actor == v.Actor && s.ExpiresAt > now)
            .Select(v => v.Actor).Distinct().Where(a => settings.Agents.Any(p => p.Id == a))
            .Select(a => new ConversationViewer(a, WorkflowActor(a))).ToArray();
    });
}
