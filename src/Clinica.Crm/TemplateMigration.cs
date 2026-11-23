using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Clinica.Crm;

/// <summary>
/// Leva os MODELOS aprovados da conta do WhatsApp (WABA) atual do CRM para a conta do número oficial.
/// Por que existe: na coexistência a Meta converte a conta do próprio app ("keeps the existing account ID") e o número
/// NÃO entra na WABA atual; e "Templates belong to the Messaging account in which they were created".
///
/// Regras da Meta (templates/template-migration), todas conferidas aqui antes de pedir:
/// - POST /{destino}/migrate_message_templates com source_waba_id e template_ids (até 500 por pedido);
/// - só entre contas do MESMO portfólio empresarial (quem recusa é a Meta; a frase dela volta no relatório);
/// - só status APPROVED com qualidade GREEN ou UNKNOWN (modelo sem nota de qualidade conta como UNKNOWN);
/// - a Meta RECRIA o modelo no destino: a qualidade e o nível de envio recomeçam.
/// Simular (o padrão) só monta o relatório, sem pedir nada à Meta além das listas.
/// </summary>
public sealed class TemplateMigration(MetaCloudOptions meta, HttpClient http)
{
    public const int Lote = 500;

    public sealed record Modelo(string Id, string Nome, string Idioma, string Status, string Qualidade);
    public sealed record Linha(string Id, string Nome, string Idioma, string Situacao, string? Motivo);
    public sealed record Relatorio(string Origem, string Destino, bool Simulado, int Migrados, int Falharam, int Ignorados, IReadOnlyList<Linha> Modelos);

    /// <summary>Pode migrar? Nulo quando pode; senão, o motivo em português.</summary>
    public static string? MotivoParaNaoMigrar(Modelo m) =>
        m.Status != "APPROVED" ? $"status {m.Status}: só modelo aprovado migra"
        : m.Qualidade is not ("GREEN" or "UNKNOWN") ? $"qualidade {m.Qualidade}: só GREEN ou UNKNOWN migram"
        : null;

    public async Task<Relatorio> MigrarAsync(string origem, string destino, bool simular, CancellationToken ct = default)
    {
        if (!Digitos(origem)) throw new CrmException(400, "Informe a conta de origem (META_WA_WABA_ID atual).");
        if (!Digitos(destino)) throw new CrmException(400, "Informe a conta de destino (a do número oficial, gravada pelo cadastro).");
        if (origem == destino) throw new CrmException(400, "Origem e destino são a mesma conta: não há o que migrar.");

        var daOrigem = await ListarAsync(origem, ct);
        var noDestino = (await ListarAsync(destino, ct)).Select(m => (m.Nome, m.Idioma)).ToHashSet();
        var linhas = new List<Linha>();
        var aptos = new List<Modelo>();
        foreach (var m in daOrigem)
        {
            if (MotivoParaNaoMigrar(m) is { } motivo) linhas.Add(new(m.Id, m.Nome, m.Idioma, "não migra", motivo));
            else if (noDestino.Contains((m.Nome, m.Idioma))) linhas.Add(new(m.Id, m.Nome, m.Idioma, "já existe no destino", null));
            else aptos.Add(m);
        }

        if (simular)
        {
            linhas.AddRange(aptos.Select(m => new Linha(m.Id, m.Nome, m.Idioma, "vai migrar", null)));
            return Montar(origem, destino, true, linhas);
        }

        foreach (var lote in aptos.Chunk(Lote))
        {
            var (migrados, falhas) = await PedirAsync(origem, destino, lote.Select(m => m.Id).ToArray(), ct);
            foreach (var m in lote)
            {
                if (falhas.TryGetValue(m.Id, out var motivo)) linhas.Add(new(m.Id, m.Nome, m.Idioma, "falhou", motivo));
                else if (migrados.Contains(m.Id)) linhas.Add(new(m.Id, m.Nome, m.Idioma, "migrado", null));
                else linhas.Add(new(m.Id, m.Nome, m.Idioma, "sem resposta", "A Meta não disse se este migrou: confira no Gerenciador do WhatsApp antes de repetir."));
            }
        }
        return Montar(origem, destino, false, linhas);
    }

    static Relatorio Montar(string origem, string destino, bool simulado, List<Linha> linhas) => new(origem, destino, simulado,
        linhas.Count(l => l.Situacao is "migrado" or "vai migrar"), linhas.Count(l => l.Situacao is "falhou" or "sem resposta"),
        linhas.Count(l => l.Situacao is "não migra" or "já existe no destino"), linhas.OrderBy(l => l.Nome, StringComparer.Ordinal).ThenBy(l => l.Idioma).ToList());

    async Task<List<Modelo>> ListarAsync(string waba, CancellationToken ct)
    {
        var lista = new List<Modelo>();
        string? url = meta.GraphBase + waba + "/message_templates?fields=id,name,language,status,quality_score&limit=100";
        for (var pagina = 0; url is not null && pagina < 50; pagina++)
        {
            using var json = await PedirJsonAsync(new HttpRequestMessage(HttpMethod.Get, url), "listar os modelos da conta " + waba, ct);
            foreach (var t in json.RootElement.GetProperty("data").EnumerateArray())
            {
                var qualidade = t.TryGetProperty("quality_score", out var q) && q.ValueKind == JsonValueKind.Object && q.TryGetProperty("score", out var s) ? s.GetString() ?? "UNKNOWN" : "UNKNOWN";
                lista.Add(new(Str(t, "id"), Str(t, "name"), Str(t, "language"), Str(t, "status"), qualidade));
            }
            url = json.RootElement.TryGetProperty("paging", out var p) && p.TryGetProperty("next", out var n) ? n.GetString() : null;
        }
        return lista;
    }

    async Task<(HashSet<string> Migrados, Dictionary<string, string> Falhas)> PedirAsync(string origem, string destino, string[] ids, CancellationToken ct)
    {
        var corpo = JsonSerializer.Serialize(new { source_waba_id = origem, template_ids = ids });
        var pedido = new HttpRequestMessage(HttpMethod.Post, meta.GraphBase + destino + "/migrate_message_templates")
        { Content = new StringContent(corpo, Encoding.UTF8, "application/json") };
        using var json = await PedirJsonAsync(pedido, "migrar os modelos", ct);
        var migrados = new HashSet<string>();
        var falhas = new Dictionary<string, string>();
        var r = json.RootElement;
        // A documentação mostra as duas listas sem fixar a forma de cada item: aceita texto, objeto com id, ou mapa id → motivo.
        if (r.TryGetProperty("migrated_templates", out var ok))
            foreach (var item in Itens(ok)) migrados.Add(item.Id);
        if (r.TryGetProperty("failed_templates", out var ruins))
            foreach (var item in Itens(ruins)) falhas[item.Id] = item.Motivo ?? "a Meta não disse o motivo";
        return (migrados, falhas);
    }

    static IEnumerable<(string Id, string? Motivo)> Itens(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject()) yield return (p.Name, p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString());
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var i in e.EnumerateArray())
                if (i.ValueKind == JsonValueKind.String) yield return (i.GetString()!, null);
                else if (i.ValueKind == JsonValueKind.Object)
                    yield return (Str(i, "id") is { Length: > 0 } id ? id : Str(i, "template_id"),
                        Str(i, "reason") is { Length: > 0 } r ? r : Str(i, "error") is { Length: > 0 } er ? er : null);
    }

    async Task<JsonDocument> PedirJsonAsync(HttpRequestMessage pedido, string oque, CancellationToken ct)
    {
        using (pedido)
        {
            pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", meta.Token);
            HttpResponseMessage resposta;
            try { resposta = await http.SendAsync(pedido, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            { throw new FalhaNaMeta($"A Meta não respondeu ao {oque}. Não se sabe se valeu: confira no Gerenciador do WhatsApp antes de repetir."); }
            using (resposta)
            {
                var texto = await resposta.Content.ReadAsStringAsync(ct);
                JsonDocument? json = null;
                try { json = JsonDocument.Parse(texto.Length == 0 ? "{}" : texto); } catch (JsonException) { }
                if (resposta.IsSuccessStatusCode && json is not null) return json;
                var motivo = json is not null && json.RootElement.TryGetProperty("error", out var er) && er.TryGetProperty("message", out var m) ? m.GetString() : null;
                json?.Dispose();
                throw new FalhaNaMeta($"A Meta recusou {oque} (HTTP {(int)resposta.StatusCode})" + (motivo is { Length: > 0 } ? ": " + motivo : "."));
            }
        }
    }

    static string Str(JsonElement e, string nome) => e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    static bool Digitos(string? s) => s is { Length: > 0 and <= 32 } && s.All(char.IsAsciiDigit);
}
