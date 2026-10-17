using Clinica.Crm.Contracts;

namespace Clinica.Crm;

// ===== RELACIONAMENTO: as filas que a secretária confere todo dia =====
// Quem não vem há 15, 20, 30 dias; quem é novo no BSV; quem tem consulta a renovar. As três
// listas são LIDAS do Clinica (rota /crm/relationship da ponte), nunca recalculadas aqui:
// "sumido", "novo no BSV" e "consulta a renovar" têm regra no sistema da clínica, e uma cópia
// aqui seria a segunda verdade que diverge na primeira correção. O que o CRM acrescenta é o
// que só ele sabe: se já há um pedido de ligação aberto para aquele telefone e se há conversa.
public sealed record RelationshipRow(RelationshipEntry Entry, string? CallbackId, string? CallbackAgent, DateTimeOffset? CallbackDue,
    int CallbackAttempts, string? ConversationId, string? ConversationChannel);
public sealed record RelationshipBoardView(bool Configured, DateTimeOffset? SyncedAt, string? Error, RelationshipRow[] Rows);
public sealed record RelationshipCallInput(string List, int PatientId, string? Note);

public sealed class RelationshipBoard(Store store, Settings settings)
{
    // A tela recarrega a cada troca de aba; reler a clínica inteira a cada clique pesaria no
    // banco da clínica sem mudar nada. Um minuto é o mesmo intervalo da lista do dia do balcão.
    static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);
    RelationshipSnapshot? cached; DateTimeOffset cachedAt; readonly SemaphoreSlim gate = new(1, 1);
    public static readonly Dictionary<string, string> Lists = new() { ["absent"] = "Sem vir", ["new-bsv"] = "Novo no BSV", ["renew"] = "Consulta a renovar" };

    async Task<RelationshipSnapshot> Snapshot(IClinicConnector clinic, bool refresh, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try {
            if (refresh || cached is null || DateTimeOffset.UtcNow - cachedAt > Fresh) { cached = await clinic.Relationship(ct); cachedAt = DateTimeOffset.UtcNow; }
            return cached;
        } finally { gate.Release(); }
    }

    public async Task<RelationshipBoardView> View(IClinicConnector clinic, bool refresh, CancellationToken ct)
    {
        if (!clinic.Configured) return new(false, null, "A conexão com o sistema da clínica ainda não foi configurada.", []);
        RelationshipSnapshot snapshot;
        try { snapshot = await Snapshot(clinic, refresh, ct); }
        // Falha de leitura é o terceiro estado escrito, nunca lista vazia: "ninguém sumiu" e
        // "não deu para ler a clínica" são respostas diferentes.
        catch (Exception ex) when (ex is CrmException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        { return new(true, null, ex is CrmException c ? c.Message : "Não foi possível consultar o sistema da clínica agora. Tente de novo em instantes.", []); }
        return new(true, snapshot.SyncedAt, null, Join(snapshot.Entries, store.Callbacks(), store.List()));
    }

    public RelationshipRow[] Join(IEnumerable<RelationshipEntry> entries, IEnumerable<CallbackRequest> callbacks, IEnumerable<Conversation> conversations)
    {
        var open = callbacks.Where(c => c.State == "open").GroupBy(c => c.Phone).ToDictionary(g => g.Key, g => g.First());
        var talks = conversations.GroupBy(c => c.Contact).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.UpdatedAt).First());
        return entries.Select(e => {
            open.TryGetValue(e.Phone, out var cb); talks.TryGetValue(e.Phone, out var talk);
            var agent = cb?.AgentId is { } id ? settings.Agents.FirstOrDefault(a => a.Id == id)?.Name : null;
            return new RelationshipRow(e, cb?.Id, agent, cb?.DueAt, cb?.Attempts.Count ?? 0, e.Phone.Length > 0 ? talk?.Id : null, e.Phone.Length > 0 ? talk?.Channel : null);
        }).ToArray();
    }

    // "Pôr na fila de ligação" cria (ou soma a) um pedido de retorno — a MESMA fila de
    // "Retornos e recuperação", com prazo, tentativas e resultado. O paciente vem da lista lida
    // da clínica, nunca do navegador: quem decide se ele está na fila é o Clinica.
    public async Task<CallbackView> Call(string actor, IClinicConnector clinic, RelationshipCallInput input, CancellationToken ct)
    {
        if (!Lists.ContainsKey(input.List ?? "")) throw new CrmException(400, "Lista inválida.");
        var note = (input.Note ?? "").Trim();
        if (note.Length > 300) throw new CrmException(400, "A observação vai até 300 caracteres.");
        var snapshot = await Snapshot(clinic, false, ct);
        var e = snapshot.Entries.FirstOrDefault(x => x.List == input.List && x.PatientId == input.PatientId)
            ?? throw new CrmException(409, "Este paciente saiu da lista. Atualize a tela.");
        if (e.Phone.Length == 0) throw new CrmException(409, "O cadastro deste paciente não tem telefone válido. Corrija na ficha do Clinica.");
        var reason = Reason(e) + (note.Length > 0 ? " · " + note : "");
        var item = store.CreateCallback(actor, new CallbackInput(e.Name, e.Phone, reason.Length <= 500 ? reason : reason[..500], "relacionamento", Lists[e.List], "Recepção", null, null, null));
        return store.View(item, DateTimeOffset.UtcNow, store.ClinicData());
    }

    public static string Reason(RelationshipEntry e) => e.List switch {
        "absent" => $"Não vem há {e.Days} dias. {e.Detail}",
        "new-bsv" => $"Novo no BSV. {e.Detail}",
        _ => $"Consulta a renovar. {e.Detail}"
    };
}
