using System.Collections.Concurrent;
using Clinica.Crm.Contracts;

namespace Clinica.Crm;

// O CHAT DA EQUIPE NO CRM (out/2026).
//
// A secretária passa o dia no CRM; o médico, nos apps da clínica. O recado do médico ("remarca a
// Maria das 10h", "a agenda de amanhã está cheia?") chegava num app que ela não estava olhando.
// Agora o MESMO chat dos apps aparece aqui — os canais, as diretas, a conversa com o Sistema SemDor
// e os pedidos à recepção —, lido e escrito pela ponte, em nome de quem está logado. Nada do chat
// mora no CRM: as conversas e os pedidos são do banco da clínica, com as regras de lá (quem vê o
// quê, o que o sistema responde). O CRM só desenha e repassa — "uma verdade só".
//
// Liga com CRM_TEAM_CHAT_ENABLED=true (regra 6: sem a variável, tudo como antes). Na demonstração
// (CRM_DEMO) a conversa é FICTÍCIA, em memória, para ver a tela sem ponte.

public sealed record TeamOpenInput(string Conversation, int? Before = null);
public sealed record TeamUpdateInput(string Conversation, int After, DateTimeOffset? EditedSince = null);
public sealed record TeamSendInput(string Conversation, string Text);
public sealed record TeamPulseInput(int After);
public sealed record TeamSearchInput(string Text);
public sealed record TeamActInput(string Action, string? Outcome = null);

public interface ITeamChat
{
    Task<TeamChatPanel> Panel(string login, CancellationToken ct);
    Task<TeamChatConversation> Open(string login, string conversation, int? before, CancellationToken ct);
    Task<TeamChatConversation> Update(string login, string conversation, int after, DateTimeOffset? editedSince, CancellationToken ct);
    Task<int> Send(string login, string conversation, string text, CancellationToken ct);
    Task<string> FullText(string login, int messageId, CancellationToken ct);
    Task<TeamChatPulse> Pulse(string login, int after, CancellationToken ct);
    Task Signal(string login, string? conversation, CancellationToken ct);
    Task<TeamChatHit[]> Search(string login, string text, CancellationToken ct);
    /// <summary>Os pedidos à recepção que esta pessoa vê (a recepção: os abertos).</summary>
    Task<TeamRequest[]> Requests(string login, CancellationToken ct);
    Task<TeamRequest> Act(string login, int requestId, string action, string? outcome, CancellationToken ct);
}

/// <summary>
/// O chat pela ponte. Os pedidos ficam guardados por 10 s por pessoa: o sino relê a cada 7 s em
/// cada aba aberta, e o pedido não precisa de mais frescor que isso — quem age nele (Assumir,
/// Concluir) apaga o guardado e vê na hora.
/// </summary>
public sealed class BridgeTeamChat(IClinicConnector clinic) : ITeamChat
{
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(10);
    readonly ConcurrentDictionary<string, (DateTimeOffset At, TeamRequest[] List)> requests = new();

    public Task<TeamChatPanel> Panel(string login, CancellationToken ct) => clinic.TeamCall<TeamChatPanel>("panel", new TeamChatAsk(login), ct);
    public Task<TeamChatConversation> Open(string login, string conversation, int? before, CancellationToken ct)
        => clinic.TeamCall<TeamChatConversation>("open", new TeamChatAsk(login, Valid(conversation), Before: before), ct);
    public Task<TeamChatConversation> Update(string login, string conversation, int after, DateTimeOffset? editedSince, CancellationToken ct)
        => clinic.TeamCall<TeamChatConversation>("update", new TeamChatAsk(login, Valid(conversation), after, EditedSince: editedSince), ct);
    public async Task<int> Send(string login, string conversation, string text, CancellationToken ct)
    {
        var r = await clinic.TeamCall<SentMessage>("send", new TeamChatAsk(login, Valid(conversation), Text: Text(text)), ct);
        requests.TryRemove(login, out _);
        return r.Id;
    }
    public async Task<string> FullText(string login, int messageId, CancellationToken ct)
        => (await clinic.TeamCall<FullMessage>("text", new TeamChatAsk(login, MessageId: messageId), ct)).Text;
    public Task<TeamChatPulse> Pulse(string login, int after, CancellationToken ct) => clinic.TeamCall<TeamChatPulse>("pulse", new TeamChatAsk(login, After: after), ct);
    public Task Signal(string login, string? conversation, CancellationToken ct)
        => clinic.TeamCall<object>("signal", new TeamChatAsk(login, conversation is null ? null : Valid(conversation)), ct);
    public Task<TeamChatHit[]> Search(string login, string text, CancellationToken ct)
        => clinic.TeamCall<TeamChatHit[]>("search", new TeamChatAsk(login, Text: (text ?? "").Trim()[..Math.Min((text ?? "").Trim().Length, 120)]), ct);
    public async Task<TeamRequest[]> Requests(string login, CancellationToken ct)
    {
        if (requests.TryGetValue(login, out var c) && DateTimeOffset.UtcNow - c.At < Fresh) return c.List;
        var list = await clinic.TeamCall<TeamRequest[]>("requests", new TeamChatAsk(login), ct);
        requests[login] = (DateTimeOffset.UtcNow, list);
        return list;
    }
    public async Task<TeamRequest> Act(string login, int requestId, string action, string? outcome, CancellationToken ct)
    {
        if (action is not ("take" or "done" or "not-done")) throw new CrmException(400, "Ação desconhecida.");
        var r = await clinic.TeamCall<TeamRequest>("requests/act", new TeamRequestAct(login, requestId, action, outcome?.Trim()), ct);
        requests.Clear(); // o pedido mudou para a recepção inteira
        return r;
    }

    sealed record SentMessage(int Id);
    sealed record FullMessage(string Text);

    /// <summary>A chave da conversa como o chat a escreve: "canal:…", "direta:a:b" ou "sistema:id".</summary>
    public static string Valid(string? conversation)
        => conversation is { Length: > 0 and <= 40 } c && System.Text.RegularExpressions.Regex.IsMatch(c, "^(canal:[a-z]+|direta:\\d+:\\d+|sistema:\\d+)$")
            ? c : throw new CrmException(400, "Conversa inválida.");

    public static string Text(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) throw new CrmException(400, "Escreva a mensagem antes de enviar.");
        if (t.Length > 8000) throw new CrmException(400, "A mensagem é longa demais para o CRM. Recado longo e laudo vão pelo app.");
        return t;
    }
}

/// <summary>Os pedidos à recepção viram aviso no sino (regra 4): quem pediu, o quê e de quem é o paciente.</summary>
public static class TeamRequestNotices
{
    public static ReceptionNotice[] From(IEnumerable<TeamRequest> requests, IReadOnlyCollection<Conversation> conversations)
        => requests.Where(r => r.CanHandle && r.State is "Aberto" or "EmAndamento").Select(r =>
        {
            // A conversa do paciente, se a recepção já identificou a ficha numa conversa: é por ela
            // que se escreve e se remarca. Sem ela, o aviso leva ao pedido no chat da equipe.
            var conversation = r.PatientId is { } pid ? conversations.Where(c => c.PatientId == pid)
                .OrderBy(c => c.Closed).ThenByDescending(c => c.UpdatedAt).FirstOrDefault() : null;
            return new ReceptionNotice("team-request:" + r.Id, "team-request", r.AppointmentId ?? 0,
                r.PatientName.Length > 0 ? r.PatientName : r.KindLabel, conversation?.Contact ?? "", r.AppointmentAt ?? r.RequestedAt,
                r.RequestedBy, r.KindLabel, r.RequestedAt, conversation?.Id, r.Detail, r.Id, r.State, r.Owner);
        }).ToArray();
}
