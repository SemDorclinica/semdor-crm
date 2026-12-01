using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;
using System.Security.Claims;

namespace Clinica.Crm;

/// <param name="Sector">Setor do menu (o texto da opção) para onde a conversa vai. Sem atendente, a
/// conversa sai na hora e é entregue à equipe do setor; com atendente, o setor vale quando ela aceitar.</param>
public sealed record TransferRequest(int Version, string Id, string? AgentId, string Queue, string? Note = null, string? Sector = null);
public sealed record TransferDecision(string? Reason = null);
public sealed record FollowupChange(int Version, string State, DateTimeOffset? ResumeAt = null);
public sealed record PinNoteChange(int Version, string NoteId, bool Pinned);
public sealed class ConversationTransfer {
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    public string To { get; set; } = "";
    public string SourceQueue { get; set; } = "";
    public string Queue { get; set; } = "";
    public string Context { get; set; } = "";
    public string Status { get; set; } = "pending";
    public DateTimeOffset At { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string Reason { get; set; } = "";
    public string Sector { get; set; } = "";
}
public sealed record TransferPreview(string Id, string ConversationId, string Name, string From, string To, string Queue, string Context, DateTimeOffset At);
public sealed record ConversationAttention(string ConversationId, string Name, string Kind, DateTimeOffset? At);
public sealed record ConversationAttentionSnapshot(TransferPreview[] Transfers, ConversationAttention[] Items);

public sealed partial class Store {
    public static readonly Dictionary<string, string> FollowupStates = new() {
        ["needs-reply"] = "Precisa de resposta", ["waiting-patient"] = "Aguardando paciente",
        ["waiting-team"] = "Aguardando equipe", ["later"] = "Retomar depois"
    };
    static bool WorkflowReadable(IEnumerable<TeamProfile> profiles, string actor, Conversation c) =>
        profiles.Any(p => p.Id == actor && (p.Role is "admin" or "supervisor" || p.Queues.Contains(c.Queue)));
    void WorkflowAccess(SqliteConnection db, string actor, Conversation c) {
        if (!WorkflowReadable(TeamProfiles(db), actor, c)) throw new CrmException(403, "Atendimento fora das suas filas.");
    }
    string WorkflowActor(string actor) => settings.Agents.Single(a => a.Id == actor).Name;
    // Every save invalidates obsolete requests, including closures and management overrides.
    static void NormalizeConversationWorkflow(Conversation c) {
        foreach (var t in c.Transfers.Where(t => t.Status == "pending" && (c.Closed || c.AgentId != t.From || c.Queue != t.SourceQueue))) {
            t.Status = "invalidated"; t.DecidedAt = DateTimeOffset.UtcNow;
            t.Reason = "O atendimento foi encerrado ou teve o responsável/fila alterado.";
            c.Audit.Add(new(t.DecidedAt.Value, "Sistema", "Solicitação de transferência invalidada: " + t.Reason));
        }
        if (c.Closed) { c.ResumeAt = null; c.FollowupState = "needs-reply"; }
    }
    public Conversation RequestTransfer(string id, string actor, TransferRequest input) => Write(db => {
        var c = Read(db, id); WorkflowAccess(db, actor, c);
        if (!Guid.TryParseExact(input.Id, "D", out _)) throw new CrmException(400, "Identificador de transferência inválido.");
        var context = (input.Note ?? "").Trim();
        var previous = c.Transfers.SingleOrDefault(t => t.Id == input.Id);
        if (previous is not null) {
            if (previous.RequestedBy != actor || previous.To != (input.AgentId ?? "") || previous.Queue != input.Queue || previous.Context != context
                || previous.Sector != (input.Sector ?? ""))
                throw new CrmException(409, "Identificador de transferência já utilizado.");
            return c;
        }
        if (All(db).Any(other => other.Id != id && other.Transfers.Any(t => t.Id == input.Id)))
            throw new CrmException(409, "Identificador de transferência já utilizado em outra conversa.");
        CheckTeam(c, input.Version);
        if (c.Closed || c.AgentId is null) throw new CrmException(409, "A conversa precisa estar aberta e ter responsável.");
        if (c.AgentId != actor && !TeamProfiles(db).Any(p => p.Id == actor && p.Role is "admin" or "supervisor"))
            throw new CrmException(403, "Somente o responsável ou a gestão pode solicitar a transferência.");
        if (c.Transfers.Any(t => t.Status == "pending")) throw new CrmException(409, "Já existe uma transferência aguardando aceite. Cancele antes de solicitar outra.");
        if (!Settings.Queues.Contains(input.Queue) || context.Length > 2000) throw new CrmException(400, "Confira a fila e o contexto opcional de até 2.000 caracteres.");
        if (c.Messages.Any(m => m.Status == "sending") || FlowMessageInFlight(db, c.Id, "")) throw new CrmException(409, "Aguarde o envio em andamento.");
        MenuOption? sector = null;
        if (!string.IsNullOrEmpty(input.Sector)) {
            sector = Sectors(FlowConfig(db)).FirstOrDefault(o => o.Label == input.Sector) ?? throw new CrmException(400, "Escolha um setor do menu de atendimento.");
            if (sector.Queue != input.Queue) throw new CrmException(400, "Confira o setor de destino.");
        }
        if (input.AgentId is null && sector is not null) {
            // Regra de transferência: para o setor, sem aceite. A equipe dele recebe pela mesma regra do menu
            // (responsável, depois cobertura); quem passou não recebe de volta sozinha.
            var from = c.AgentId;
            c.Transfers.Add(new() { Id = input.Id, From = from, RequestedBy = actor, SourceQueue = c.Queue, Queue = input.Queue, Sector = sector.Label,
                Context = context, Status = "released", At = presenceClock.GetUtcNow(), DecidedAt = presenceClock.GetUtcNow() });
            if (context.Length > 0) c.Notes.Add(new(Guid.NewGuid().ToString(), "Encaminhamento para " + sector.Label + ": " + context, actor, presenceClock.GetUtcNow()));
            CancelReceptionAutomation(db, c); CancelAi(db, c);
            RouteToSector(db, c, sector, SectorTransferred, except: from);
            c.Audit.Add(new(presenceClock.GetUtcNow(), WorkflowActor(actor), "Encaminhou para o setor " + sector.Label
                + (c.AgentId is null ? ", aguardando a equipe do setor" : ", entregue a " + WorkflowActor(c.AgentId))));
        } else if (input.AgentId is null) {
            c.Transfers.Add(new() { Id = input.Id, From = c.AgentId, RequestedBy = actor, SourceQueue = c.Queue, Queue = input.Queue,
                Context = context, Status = "released", At = presenceClock.GetUtcNow(), DecidedAt = presenceClock.GetUtcNow() });
            if (context.Length > 0) c.Notes.Add(new(Guid.NewGuid().ToString(), "Encaminhamento à fila: " + context, actor, presenceClock.GetUtcNow()));
            c.AgentId = null; c.Queue = input.Queue; c.Menu = null; c.AttendanceMode = "waiting-human";
            CancelReceptionAutomation(db, c); CancelAi(db, c);
            c.Audit.Add(new(presenceClock.GetUtcNow(), WorkflowActor(actor), "Encaminhou para a fila " + c.Queue + ", sem responsável"));
        } else {
            if (input.AgentId == c.AgentId || !TeamProfiles(db).Any(p => p.Id == input.AgentId && p.Queues.Contains(input.Queue)))
                throw new CrmException(400, "Escolha outro atendente habilitado na fila de destino.");
            RequireCapacity(db, input.AgentId, c.Id);
            c.Transfers.Add(new() { Id = input.Id, From = c.AgentId, RequestedBy = actor, To = input.AgentId, SourceQueue = c.Queue, Queue = input.Queue, Sector = sector?.Label ?? "", Context = context, At = presenceClock.GetUtcNow() });
            c.Audit.Add(new(presenceClock.GetUtcNow(), WorkflowActor(actor), "Solicitou transferência para " + WorkflowActor(input.AgentId) + " / " + input.Queue + "; aguardando aceite"));
        }
        Save(db, c); return c;
    });
    /// <summary>
    /// O pedido para uma PESSOA que ainda espera o aceite, na forma do contrato dos apps (AppPendingTransfer; nulo sem
    /// pedido). A mesma validade de ConversationAttention: a conversa aberta, com o mesmo responsável e a mesma fila de
    /// quando o pedido nasceu. O setor e a fila passam na hora e nunca ficam pendentes.
    /// </summary>
    public static AppPendingTransfer? PendingTransferOf(Conversation c)
        => !c.Closed && c.Transfers.LastOrDefault(t => t.Status == "pending" && t.To.Length > 0 && t.From == c.AgentId && t.SourceQueue == c.Queue) is { } t
            ? new(t.Id, t.RequestedBy, t.To, t.Context, t.At) : null;
    public string DecideTransfer(string requestId, string actor, string action, TransferDecision input) => Write(db => {
        var c = All(db).FirstOrDefault(c => c.Transfers.Any(t => t.Id == requestId)) ?? throw new CrmException(404, "Transferência não encontrada.");
        var t = c.Transfers.Single(t => t.Id == requestId); var profiles = TeamProfiles(db);
        if (action is not ("accept" or "reject" or "cancel")) throw new CrmException(400, "Ação inválida.");
        if (action == "cancel" ? actor != t.From && actor != t.RequestedBy : actor != t.To)
            throw new CrmException(403, "Esta solicitação não pode ser alterada por você.");
        if (action == "cancel") WorkflowAccess(db, actor, c);
        else if (!profiles.Any(p => p.Id == actor && p.Queues.Contains(t.Queue))) throw new CrmException(403, "Você não está habilitado na fila de destino.");
        var status = action == "accept" ? "accepted" : action == "reject" ? "rejected" : "cancelled";
        if (t.Status == status) return c.Id; // Retry after a lost response is harmless.
        if (t.Status != "pending" || c.Closed || c.AgentId != t.From || c.Queue != t.SourceQueue)
            throw new CrmException(409, "Esta transferência não está mais pendente.");
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length > 500 || action == "reject" && reason.Length < 3) throw new CrmException(400, "Ao recusar, informe um motivo de 3 a 500 caracteres.");
        if (action == "accept") {
            if (c.Messages.Any(m => m.Status == "sending") || FlowMessageInFlight(db, c.Id, "")) throw new CrmException(409, "Aguarde o envio em andamento antes de aceitar.");
            RequireCapacity(db, actor, c.Id);
            c.AgentId = actor; c.Queue = t.Queue; c.Menu = null; c.AttendanceMode = "human";
            if (t.Sector.Length > 0 && Sectors(FlowConfig(db)).FirstOrDefault(o => o.Label == t.Sector) is { } sector) {
                c.ReceptionTopic = sector.Label; c.SpecialtyCode = sector.SpecialtyCode;
                c.ServiceGroup = string.IsNullOrWhiteSpace(sector.Group) ? "Clínica SemDor" : sector.Group;
            }
            CancelReceptionAutomation(db, c); CancelAi(db, c);
            if (t.Context.Length > 0) c.Notes.Add(new(Guid.NewGuid().ToString(), "Transferência: " + t.Context, t.RequestedBy, presenceClock.GetUtcNow()));
        }
        t.Status = status; t.Reason = reason; t.DecidedAt = presenceClock.GetUtcNow();
        var verb = action == "accept" ? "Aceitou" : action == "reject" ? "Recusou" : "Cancelou";
        c.Audit.Add(new(t.DecidedAt.Value, WorkflowActor(actor), verb + " a transferência" + (reason.Length > 0 ? ": " + reason : "")));
        Save(db, c); return c.Id;
    });
    public Conversation Followup(string id, string actor, FollowupChange input) => Write(db => {
        var c = Read(db, id); WorkflowAccess(db, actor, c); CheckTeam(c, input.Version); Owner(c, actor);
        var now = presenceClock.GetUtcNow();
        if (!FollowupStates.ContainsKey(input.State) || input.State == "later" && (input.ResumeAt is null || input.ResumeAt <= now || input.ResumeAt > now.AddYears(1))
            || input.State != "later" && input.ResumeAt is not null) throw new CrmException(400, "Escolha o acompanhamento e um horário futuro de até um ano para retomar.");
        c.FollowupState = input.State; c.ResumeAt = input.ResumeAt; c.FollowupChangedAt = now;
        c.Audit.Add(new(now, WorkflowActor(actor), "Acompanhamento: " + FollowupStates[input.State] + (input.ResumeAt is {} due ? " · " + due.ToString("O") : "")));
        Save(db, c); return c;
    });
    public Conversation PinNote(string id, string actor, PinNoteChange input) => Write(db => {
        var c = Read(db, id); WorkflowAccess(db, actor, c); CheckTeam(c, input.Version); Owner(c, actor);
        if (!c.Notes.Any(n => n.Id == input.NoteId)) throw new CrmException(404, "Nota não encontrada.");
        if (input.Pinned && !c.PinnedNoteIds.Contains(input.NoteId)) {
            if (c.PinnedNoteIds.Count >= 5) throw new CrmException(409, "Mantenha até cinco notas fixadas por conversa.");
            c.PinnedNoteIds.Add(input.NoteId);
        } else if (!input.Pinned) c.PinnedNoteIds.Remove(input.NoteId);
        c.Audit.Add(new(presenceClock.GetUtcNow(), WorkflowActor(actor), input.Pinned ? "Fixou uma nota interna" : "Desafixou uma nota interna"));
        Save(db, c); return c;
    });
    public ConversationAttentionSnapshot ConversationAttention(string actor) {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var all = All(db); var profiles = TeamProfiles(db); var now = presenceClock.GetUtcNow();
        var requests = all.Where(c => !c.Closed).SelectMany(c => c.Transfers.Where(t => t.Status == "pending" && t.To == actor && t.From == c.AgentId && t.SourceQueue == c.Queue
                && profiles.Any(p => p.Id == actor && p.Queues.Contains(t.Queue)))
            .Select(t => new TransferPreview(t.Id, c.Id, c.Name, t.From, t.To, t.Queue, t.Context, t.At))).OrderBy(t => t.At).ToArray();
        var items = new List<ConversationAttention>();
        foreach (var c in all.Where(c => !c.Closed && c.AgentId == actor && WorkflowReadable(profiles, actor, c))) {
            if (c.ResumeAt is {} due && due <= now) items.Add(new(c.Id, c.Name, "reminder", due));
            else if (c.FollowupState == "needs-reply" && WaitingSince(c) is {} waiting) items.Add(new(c.Id, c.Name, "reply", waiting));
            if (FalhaDeEnvioPendente(c)) items.Add(new(c.Id, c.Name, "delivery", c.UpdatedAt));
        }
        return new(requests, items.OrderBy(i => i.At).ToArray());
    }

    /// <summary>
    /// A conversa ainda tem uma falha de envio a resolver (out/2026). Vale a falha (ou o envio
    /// não confirmado) MAIS RECENTE, e só enquanto nada depois dela provar que o canal voltou:
    /// uma mensagem nossa entregue ou lida, ou o paciente escrevendo. Antes, qualquer falha
    /// antiga mantinha a conversa vermelha para sempre — e aviso que nunca apaga ensina a
    /// ignorá-lo. A mensagem que falhou continua marcada dentro da conversa.
    /// </summary>
    public static bool FalhaDeEnvioPendente(Conversation c)
    {
        // Só a falha de verdade (dez/2026): "uncertain" agora se resolve sozinho em minutos (ConfirmacaoDoEnvio).
        var falha = c.Messages.Where(m => m.Direction == "out" && m.Status == "failed")
            .Select(m => (DateTimeOffset?)m.At).Max();
        return falha is { } quando && !c.Messages.Any(m => m.At > quando
            && (m.Direction == "in" || m.Direction == "out" && m.Status is "delivered" or "seen" or "simulated"));
    }
}

public static class ConversationWorkflowEndpoints {
    public static void MapConversationWorkflow(this RouteGroupBuilder api) {
        static string Actor(HttpContext c) => c.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        api.MapPost("/conversations/{id}/transfer-requests", (string id, TransferRequest input, HttpContext ctx, Store store) => store.RequestTransfer(id, Actor(ctx), input));
        // A destination in another queue sees only the invitation until acceptance.
        api.MapPost("/transfers/{requestId}/{action}", (string requestId, string action, TransferDecision input, HttpContext ctx, Store store) => new { conversationId = store.DecideTransfer(requestId, Actor(ctx), action, input) });
        api.MapGet("/conversation-attention", (HttpContext ctx, Store store) => store.ConversationAttention(Actor(ctx)));
        api.MapPost("/conversations/{id}/followup", (string id, FollowupChange input, HttpContext ctx, Store store) => store.Followup(id, Actor(ctx), input));
        api.MapPost("/conversations/{id}/pin-note", (string id, PinNoteChange input, HttpContext ctx, Store store) => store.PinNote(id, Actor(ctx), input));
        api.MapPost("/conversation-view", (ConversationViewInput input, HttpContext ctx, Store store) => store.TouchConversationView(Actor(ctx), ctx.User.FindFirstValue(ReceptionSessions.ClaimType), input));
    }
}
