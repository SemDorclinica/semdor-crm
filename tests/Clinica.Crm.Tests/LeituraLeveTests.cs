using Microsoft.Data.Sqlite;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// As leituras leves da lista e da área de trabalho (dez/2026): o SQLite separa antes o que o C# vai abrir, e a resposta
/// tem de ser a MESMA da leitura inteira. Datas com fuso, fração de 7 casas e data fora do formato entram no teste,
/// porque o filtro do SQL só pode trazer a mais, nunca a menos. Dados fictícios.
/// </summary>
public sealed class LeituraLeveTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-leve-" + Guid.NewGuid().ToString("N"));
    readonly Settings settings;
    readonly Store store;

    public LeituraLeveTests()
    {
        Directory.CreateDirectory(dir);
        settings = new Settings { Demo = true, Database = Path.Combine(dir, "crm.db"),
            Inboxes = [new("5511000000001", "Clínica")], Agents = [new("ana", "Ana"), new("bia", "Bia")] };
        store = new(settings);
        for (var i = 1; i <= 4; i++)
            store.Receive([new("in" + i, settings.Inboxes[0].Sender, "551199999000" + i, "Exemplo " + i, "Olá", "TEXT", DateTimeOffset.UtcNow)]);
    }

    /// <summary>Grava o UpdatedAt de uma conversa direto no JSON, no formato pedido (como o banco de produção pode ter).</summary>
    void Carimbar(string id, string? updatedAt)
    {
        using var db = new SqliteConnection("Data Source=" + settings.Database); db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = updatedAt is null ? "UPDATE conversations SET data=json_remove(data,'$.UpdatedAt') WHERE id=$id"
                                            : "UPDATE conversations SET data=json_set(data,'$.UpdatedAt',$u) WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id); if (updatedAt is not null) cmd.Parameters.AddWithValue("$u", updatedAt);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void O_desde_leve_traz_tudo_o_que_a_leitura_inteira_traria_e_deixa_de_fora_o_antigo()
    {
        var ids = store.List().OrderBy(c => c.Contact).Select(c => c.Id).ToArray();
        var desde = new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);
        Carimbar(ids[0], "2026-12-01T12:00:05.1234567-03:00");   // 15:00:05Z, depois do "desde", com fuso e 7 casas
        Carimbar(ids[1], "2026-11-20T10:00:00+00:00");           // antigo: fica de fora
        Carimbar(ids[2], "2026-11-20T10:00:00+00:00");           // antigo, mas pedido à parte (etiqueta/marca)
        Carimbar(ids[3], null);                                   // sem data no JSON: entra, o C# decide

        var leve = store.MetricSnapshotSince(desde, [ids[2]]).Conversations.Select(c => c.Id).ToHashSet();
        var inteira = store.MetricSnapshot().Conversations;

        Assert.Contains(ids[0], leve); Assert.Contains(ids[2], leve); Assert.Contains(ids[3], leve);
        Assert.DoesNotContain(ids[1], leve);
        // O que a regra do ListaDesde aceitaria na leitura inteira está todo na leve.
        Assert.All(inteira.Where(c => ListaDesde.Mudou(c, desde)), c => Assert.Contains(c.Id, leve));
    }

    [Fact]
    public void Os_cabecalhos_tem_os_mesmos_campos_que_a_area_de_trabalho_le()
    {
        var c = store.List().First(); store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        var inteira = store.List().OrderBy(x => x.Id).ToList();
        var leve = store.Cabecalhos().OrderBy(x => x.Id).ToList();
        Assert.Equal(inteira.Select(x => (x.Id, x.Sender, x.Contact, x.Name, x.Queue, x.AgentId, x.Closed, x.UpdatedAt)),
                     leve.Select(x => (x.Id, x.Sender, x.Contact, x.Name, x.Queue, x.AgentId, x.Closed, x.UpdatedAt)));
        Assert.Equal(store.Capacities("ana").Select(t => (t.Id, t.Active)), store.Capacities("ana", leve).Select(t => (t.Id, t.Active)));
    }

    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
