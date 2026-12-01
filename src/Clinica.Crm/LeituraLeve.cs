using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// AS LEITURAS LEVES DA LISTA E DA ÁREA DE TRABALHO (dez/2026, pedido do dono: "a recepção sente demora ao abrir o
/// Relacionamento e as conversas"). Medido no Caddy da VPS 2: a releitura de 7 s do app (<c>?desde=</c>) devolvia ~1 KB e
/// levava ~370 ms, e o <c>/api/workspace</c> levava ~1,2 s — os dois desserializavam TODAS as conversas (1.712, ~24 MB de
/// JSON) a cada pedido. Aqui o SQLite separa o que interessa antes de o C# abrir o JSON:
/// <list type="bullet">
/// <item><see cref="MetricSnapshotSince"/>: só as conversas cujo <c>UpdatedAt</c> passou do "desde" (com folga), mais os
/// ids pedidos à parte (a etiqueta do @SemDor e a marca de leitura, que ficam fora da conversa). A regra de quem ENTRA na
/// resposta continua sendo a do <see cref="ListaDesde"/>, conferida de novo no C#: o filtro do SQL só pode trazer A MAIS.</item>
/// <item><see cref="Cabecalhos"/>: só os campos que a área de trabalho usa (contatos, tarefas, capacidade), sem mensagens.</item>
/// </list>
/// </summary>
public sealed partial class Store
{
    /// <summary>A folga do filtro do SQL sobre a margem do <see cref="ListaDesde"/>: relógio e arredondamento nunca tiram uma linha.</summary>
    internal static readonly TimeSpan FolgaDoFiltro = TimeSpan.FromMinutes(1);

    /// <summary>
    /// O mesmo <see cref="MetricSnapshot"/>, só com as conversas que podem ter mudado depois de <paramref name="desde"/>. Data
    /// que o SQLite não entende (nula ou fora do formato) entra — o C# decide.
    /// </summary>
    public (List<Conversation> Conversations, ReceptionCalendarRevision[] Calendar, DateTimeOffset At) MetricSnapshotSince(
        DateTimeOffset desde, IReadOnlyCollection<string> extras)
    {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var at = DateTimeOffset.UtcNow; var calendar = CalendarHistory(db);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM conversations WHERE julianday(json_extract(data,'$.UpdatedAt')) IS NULL"
            + " OR julianday(json_extract(data,'$.UpdatedAt')) >= julianday($d) OR id IN (SELECT value FROM json_each($ids))";
        cmd.Parameters.AddWithValue("$d", (desde - ListaDesde.Margem - FolgaDoFiltro).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(extras));
        var result = new List<Conversation>();
        using (var rows = cmd.ExecuteReader()) while (rows.Read()) result.Add(JsonSerializer.Deserialize<Conversation>(rows.GetString(0))!);
        LoadServiceClocks(db, result);
        return (result.OrderByDescending(c => c.UpdatedAt).ToList(), calendar, at);
    }

    /// <summary>
    /// As conversas SEM mensagens, auditoria nem notas: Id, Sender, Contact, Name, Queue, AgentId, Closed e UpdatedAt — o que
    /// a área de trabalho lê (carteira de contatos, tarefas visíveis e capacidade de cada atendente). Não serve para gravar.
    /// </summary>
    public List<Conversation> Cabecalhos()
    {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, sender, contact, json_extract(data,'$.Name'), json_extract(data,'$.Queue'), json_extract(data,'$.AgentId'),"
            + " json_extract(data,'$.Closed'), json_extract(data,'$.UpdatedAt') FROM conversations";
        var result = new List<Conversation>();
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
            result.Add(new Conversation
            {
                Id = rows.GetString(0), Sender = rows.GetString(1), Contact = rows.GetString(2),
                Name = rows.IsDBNull(3) ? "" : rows.GetString(3), Queue = rows.IsDBNull(4) ? "Recepção" : rows.GetString(4),
                AgentId = rows.IsDBNull(5) ? null : rows.GetString(5), Closed = !rows.IsDBNull(6) && rows.GetInt64(6) != 0,
                UpdatedAt = !rows.IsDBNull(7) && DateTimeOffset.TryParse(rows.GetString(7), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var u) ? u : default,
            });
        return result.OrderByDescending(c => c.UpdatedAt).ToList();
    }

    /// <summary>A capacidade da equipe sobre conversas já lidas (os <see cref="Cabecalhos"/> bastam: Closed, Id e AgentId).</summary>
    public TeamCapacity[] Capacities(string actor, IEnumerable<Conversation> conversations)
    {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        var profiles = TeamProfiles(db); var manager = profiles.Any(p => p.Id == actor && p.Role is "admin" or "supervisor");
        var lista = conversations as IReadOnlyCollection<Conversation> ?? conversations.ToList();
        return profiles.Where(p => manager || p.Id == actor).Select(p => Capacity(p, lista)).ToArray();
    }
}
