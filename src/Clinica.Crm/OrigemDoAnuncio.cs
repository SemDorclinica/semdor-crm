using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// DE ONDE A CONVERSA VEIO: o anúncio da Meta (Click-to-WhatsApp), 25/11/2026, pedido do dono. Quem toca no botão
/// "Enviar mensagem" de um anúncio chega com a primeira mensagem trazendo o objeto <c>referral</c> da Cloud API
/// (<c>messages[].referral</c>: source_url, source_id, source_type "ad"/"post", headline, body, media_type, ctwa_clid…).
/// O CRM o descartava; agora ele vira a ORIGEM da conversa, gravada UMA vez (a primeira) e nunca sobrescrita.
/// Não é ferramenta de campanha (CLAUDE.md): é saber de onde o paciente veio e se alguém o atendeu.
/// </summary>
public sealed class OrigemDoAnuncio
{
    /// <summary>"ad" (anúncio) ou "post" (publicação impulsionada), como a Meta manda.</summary>
    public string Tipo { get; set; } = "ad";
    /// <summary>O id do anúncio (ou da publicação) na Meta — a chave do contador.</summary>
    public string AnuncioId { get; set; } = "";
    public string Titulo { get; set; } = "";
    public string Texto { get; set; } = "";
    public string Endereco { get; set; } = "";
    public string Midia { get; set; } = "";
    /// <summary>O id do clique (ctwa_clid): é ele que a Meta usa para casar a conversa com o anúncio.</summary>
    public string Clique { get; set; } = "";
    /// <summary>A hora da primeira mensagem vinda do anúncio (a da Meta).</summary>
    public DateTimeOffset Em { get; set; }
    /// <summary>A mensagem que trouxe o referral (o wamid) — ou nulo na marcação retroativa.</summary>
    public string? MensagemId { get; set; }
    /// <summary>Marcada depois, pelo texto pronto do anúncio (sem o referral da Meta): o id do anúncio pode faltar.</summary>
    public bool Retroativa { get; set; }

    /// <summary>Lê o <c>referral</c> de uma mensagem recebida; nulo quando não há (ou quando não traz nem id nem endereço).</summary>
    public static OrigemDoAnuncio? Ler(JsonElement mensagem, DateTimeOffset em, string mensagemId)
    {
        if (!mensagem.TryGetProperty("referral", out var r) || r.ValueKind != JsonValueKind.Object) return null;
        string S(string nome, int max) => r.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "") is var t && t.Length > max ? t[..max] : v.GetString() ?? "" : "";
        var o = new OrigemDoAnuncio
        {
            Tipo = S("source_type", 20) is { Length: > 0 } tipo ? tipo : "ad",
            AnuncioId = S("source_id", 100), Titulo = S("headline", 200), Texto = S("body", 500), Endereco = S("source_url", 500),
            Midia = S("media_type", 20), Clique = S("ctwa_clid", 300), Em = em, MensagemId = mensagemId
        };
        return o.AnuncioId.Length == 0 && o.Endereco.Length == 0 && o.Clique.Length == 0 ? null : o;
    }
}

/// <summary>Uma linha do contador: por anúncio e por dia (America/Sao_Paulo).</summary>
public sealed record ResumoDoAnuncio(string Dia, string AnuncioId, string Titulo, int Conversas, int RespondidasPorGente, int Agendadas);

public sealed partial class Store
{
    public const string EtiquetaDoAnuncio = "anuncio";
    public const string NomeDaEtiquetaDoAnuncio = "Anúncio";
    /// <summary>O texto pronto dos anúncios de nov/2026 ("Quero agendar uma avaliação"): a marca da conversa que veio antes deste código.</summary>
    public const string TextoProntoDoAnuncio = "Quero agendar uma avaliação";
    static readonly TimeZoneInfo FusoDoAnuncio = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>
    /// Grava a origem do anúncio na conversa (só a PRIMEIRA: não sobrescreve) e põe a etiqueta "Anúncio", criando-a se
    /// faltar. A etiqueta é como as de setor: a equipe pode tirar à mão; a origem fica.
    /// </summary>
    void MarcarAnuncio(SqliteConnection db, Conversation c, OrigemDoAnuncio origem, string quem)
    {
        if (c.Anuncio is not null) return;
        c.Anuncio = origem;
        GarantirEtiqueta(db, EtiquetaDoAnuncio, NomeDaEtiquetaDoAnuncio, "Anúncio da Meta", "Criou a etiqueta das conversas vindas de anúncio");
        if (!c.Labels.Contains(EtiquetaDoAnuncio) && c.Labels.Count < 10) c.Labels = [.. c.Labels, EtiquetaDoAnuncio];
        var titulo = origem.Titulo.Length > 0 ? $" «{origem.Titulo}»" : "";
        c.Audit.Add(new(DateTimeOffset.UtcNow, quem, origem.Retroativa
            ? "Origem: anúncio da Meta (marcada pelo texto pronto do anúncio)"
            : $"Origem: anúncio da Meta{titulo}{(origem.AnuncioId.Length > 0 ? " (id " + origem.AnuncioId + ")" : "")}"));
    }

    /// <summary>
    /// As conversas que começaram com o texto pronto do anúncio desde <paramref name="desde"/> e ainda não têm origem:
    /// marca como anúncio (retroativa), com auditoria. Idempotente — a segunda vez não acha nada. Grava só o documento da
    /// conversa: não mexe na Version (a caixa de entrada não embaralha).
    /// </summary>
    public int MarcarAnunciosRetroativos(DateTimeOffset desde) => Write(db =>
    {
        var marcadas = 0;
        foreach (var c in All(db))
        {
            if (c.Anuncio is not null) continue;
            var primeira = c.Messages.Where(m => m.Direction == "in").OrderBy(m => m.At).FirstOrDefault();
            if (primeira is null || primeira.At < desde) continue;
            if (!string.Equals(primeira.Text.Trim().TrimEnd('.', '!'), TextoProntoDoAnuncio, StringComparison.OrdinalIgnoreCase)) continue;
            MarcarAnuncio(db, c, new OrigemDoAnuncio { Em = primeira.At, MensagemId = primeira.Id, Retroativa = true }, "Sistema");
            using var cmd = db.CreateCommand(); cmd.CommandText = "UPDATE conversations SET data=$d WHERE id=$id";
            cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(c, ArmazenamentoJson)); cmd.Parameters.AddWithValue("$id", c.Id);
            cmd.ExecuteNonQuery();
            marcadas++;
        }
        return marcadas;
    });

    /// <summary>
    /// O contador por anúncio e por dia: quantas conversas vieram, quantas tiveram resposta de GENTE (equipe ou celular da
    /// clínica — não a automação) e quantas foram concluídas como "Agendamento realizado". Sem anúncio identificado (a
    /// marcação retroativa), a linha diz "anúncio não identificado".
    /// </summary>
    public IReadOnlyList<ResumoDoAnuncio> ResumoDosAnuncios(DateOnly? de = null, DateOnly? ate = null) => Write<IReadOnlyList<ResumoDoAnuncio>>(db =>
    {
        var maquinas = new HashSet<string>(StringComparer.Ordinal) { "automation", "clinic", "ai" };
        return All(db).Where(c => c.Anuncio is not null).Select(c =>
            {
                var a = c.Anuncio!;
                var dia = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(a.Em, FusoDoAnuncio).DateTime);
                var gente = c.Messages.Any(m => m.Direction == "out" && m.At >= a.Em && m.AgentId is { Length: > 0 } ag && !maquinas.Contains(ag));
                var agendou = c.Resolutions.Any(r => r.Outcome == "scheduled" && r.At >= a.Em);
                return (Dia: dia, a.AnuncioId, a.Titulo, Gente: gente, Agendou: agendou);
            })
            .Where(x => (de is null || x.Dia >= de) && (ate is null || x.Dia <= ate))
            .GroupBy(x => (x.Dia, x.AnuncioId))
            .Select(g => new ResumoDoAnuncio(g.Key.Dia.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), g.Key.AnuncioId,
                g.Select(x => x.Titulo).FirstOrDefault(t => t.Length > 0) ?? "", g.Count(), g.Count(x => x.Gente), g.Count(x => x.Agendou)))
            .OrderByDescending(r => r.Dia).ThenBy(r => r.AnuncioId, StringComparer.Ordinal).ToList();
    });
}
