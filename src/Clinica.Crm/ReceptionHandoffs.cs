using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed record HandoffConversation(string Id, int Version, string Name, string Queue, string AgentId);
public sealed record HandoffOverview(int Total, int Limit, HandoffConversation[] Conversations);

public sealed partial class Store {
    HandoffOverview Handoffs(SqliteConnection db, List<Conversation> conversations) {
        var connected = ReceptionSessions.ConnectedActors(db, presenceClock.GetUtcNow());
        var disconnected = conversations.Where(c => !c.Closed && c.AgentId is not null && !connected.Contains(c.AgentId))
            .OrderBy(c => WaitingSince(c) ?? c.UpdatedAt).ThenBy(c => c.Id, StringComparer.Ordinal).ToArray();
        return new(disconnected.Length, 100, disconnected.Take(100)
            .Select(c => new HandoffConversation(c.Id, c.Version, c.Name, c.Queue, c.AgentId!)).ToArray());
    }

    // The manager may recover an assigned conversation without impersonating its
    // owner. Roles, destination, capacity and version are checked under the same
    // SQLite write lock as the move; no patient message is sent by this command.
    public Conversation Reassign(string id, string actor, Change input) => Write(db => {
        var profiles = TeamProfiles(db);
        if (!profiles.Any(p => p.Id == actor && p.Role is "admin" or "supervisor"))
            throw new CrmException(403, "Somente a gestão pode reorganizar o atendimento de outra pessoa.");
        var c = Read(db, id); CheckTeam(c, input.Version);
        if (c.Closed || c.AgentId is null) throw new CrmException(409, "O atendimento já está encerrado ou sem responsável. Atualize a conversa.");
        if (c.Messages.Any(m => m.Status == "sending") || FlowMessageInFlight(db, c.Id, ""))
            throw new CrmException(409, "Aguarde o envio em andamento antes de reorganizar.");
        if (!Settings.Queues.Contains(input.Queue)) throw new CrmException(400, "Escolha uma fila válida.");
        if (input.AgentId is not null && !profiles.Any(p => p.Id == input.AgentId && p.Queues.Contains(input.Queue!)))
            throw new CrmException(400, "O atendente não está habilitado na fila de destino.");
        if (input.AgentId == c.AgentId && input.Queue == c.Queue)
            throw new CrmException(409, "Escolha outro responsável ou outra fila.");
        var context = (input.Note ?? "").Trim();
        if (context.Length is < 5 or > 2000)
            throw new CrmException(400, "Registre o motivo e o próximo passo em 5 a 2.000 caracteres.");
        if (input.AgentId is not null && input.AgentId != c.AgentId) RequireCapacity(db, input.AgentId, c.Id);
        var previous = c.AgentId; var previousQueue = c.Queue; var now = DateTimeOffset.UtcNow;
        c.Notes.Add(new(Guid.NewGuid().ToString(), "Reorganização pela gestão: " + context, actor, now));
        c.AgentId = input.AgentId; c.Queue = input.Queue!;
        c.AttendanceMode = input.AgentId is null ? "waiting-human" : "human";
        c.HandoffReason = input.AgentId is null ? "Atendimento devolvido à fila pela gestão" : "Responsável atualizado pela gestão";
        c.Menu = null; CancelReceptionAutomation(db, c); CancelAi(db, c);
        string Person(string? person) => person is null ? "fila sem responsável"
            : settings.Agents.FirstOrDefault(a => a.Id == person)?.Name ?? "responsável anterior";
        c.Audit.Add(new(now, Person(actor), $"Reorganizou atendimento de {previousQueue} / {Person(previous)} para {c.Queue} / {Person(c.AgentId)}"));
        Save(db, c); return c;
    });
}
