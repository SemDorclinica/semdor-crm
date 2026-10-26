using System.Text.Json;

namespace Clinica.Crm;

/// <summary>A nota que o @SemDor SUGERE para um critério: -1 não avaliável, 0, 1 ou 2; Mensagens = os números das falas citadas.</summary>
public sealed record NotaDoSemDor(string Criterio, int Nota, string Motivo, int[] Mensagens);

/// <summary>
/// O @SemDor na auditoria do atendimento (26/10/2026): lê a conversa e SUGERE as cinco notas, citando as
/// mensagens. Quem decide é a gerente (AuditoriaDoAtendimento: o rascunho fica com ReviewerId "semdor").
/// Nulo = a IA não respondeu; a conversa entra na fila sem sugestão.
/// </summary>
public interface ISemDorAuditoria
{
    bool Ligada { get; }
    Task<IReadOnlyList<NotaDoSemDor>?> AvaliarAsync(string transcricao, IReadOnlyList<QualityCriterion> criterios, CancellationToken ct);
}

public sealed partial class SemDorIA : ISemDorAuditoria
{
    public const string InstrucaoDaAuditoria = """
        Você ajuda a gerente da Clínica SemDor a auditar o atendimento de uma secretária no WhatsApp.
        Leia a conversa numerada e dê, para cada critério, uma nota SUGERIDA:
        2 = atendeu, 1 = atendeu em parte, 0 = não atendeu, -1 = não dá para avaliar nesta conversa.
        Regras:
        - Avalie só as mensagens da "Secretária avaliada". Mensagens automáticas e de outras pessoas da
          equipe servem de contexto, nunca de mérito ou culpa dela.
        - Julgue as PALAVRAS escritas; não presuma emoção, intenção nem tom de voz.
        - Não avalie se uma orientação de saúde está certa.
        - Cada nota de 0 a 2 cita pelo menos um número de mensagem que a prova; em "Cordialidade" e em
          "Clareza", uma mensagem da própria secretária. Sem prova, use -1.
        - Motivo: uma frase objetiva (até 200 caracteres), sem adjetivos sobre a pessoa.
        - Na dúvida entre duas notas, a mais alta: quem decide é a gerente.
        """;

    public async Task<IReadOnlyList<NotaDoSemDor>?> AvaliarAsync(string transcricao, IReadOnlyList<QualityCriterion> criterios, CancellationToken ct)
    {
        if (!Ligada || string.IsNullOrWhiteSpace(transcricao)) return null;
        var lista = string.Join("\n", criterios.Select(c => $"- {c.Id} ({c.Title}): {c.Guide}"));
        var json = await PerguntarAsync(InstrucaoDaAuditoria, $"Critérios:\n{lista}\n\nConversa:\n{transcricao}", new
        {
            type = "object", additionalProperties = false, required = new[] { "notas" },
            properties = new
            {
                notas = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object", additionalProperties = false, required = new[] { "criterio", "nota", "motivo", "mensagens" },
                        properties = new
                        {
                            criterio = new { type = "string", @enum = criterios.Select(c => c.Id).ToArray() },
                            nota = new { type = "integer", @enum = new[] { -1, 0, 1, 2 } },
                            motivo = new { type = "string" },
                            mensagens = new { type = "array", items = new { type = "integer" } },
                        },
                    },
                },
            },
        }, ct);
        if (json is not { } j || !j.TryGetProperty("notas", out var notas) || notas.ValueKind != JsonValueKind.Array) return null;
        var resultado = new List<NotaDoSemDor>();
        foreach (var n in notas.EnumerateArray())
        {
            var criterio = n.TryGetProperty("criterio", out var c) ? c.GetString() ?? "" : "";
            if (!criterios.Any(k => k.Id == criterio) || resultado.Any(r => r.Criterio == criterio)) continue;
            var nota = n.TryGetProperty("nota", out var v) && v.TryGetInt32(out var x) && x is >= -1 and <= 2 ? x : -1;
            var motivo = n.TryGetProperty("motivo", out var m) ? Limite((m.GetString() ?? "").Trim(), 300) : "";
            var citadas = n.TryGetProperty("mensagens", out var ms) && ms.ValueKind == JsonValueKind.Array
                ? ms.EnumerateArray().Where(e => e.TryGetInt32(out _)).Select(e => e.GetInt32()).Distinct().Take(10).ToArray() : [];
            resultado.Add(new(criterio, nota, motivo, citadas));
        }
        return resultado.Count > 0 ? resultado : null;
    }
}

/// <summary>A demonstração (sem chave): notas fixas e plausíveis, citando a primeira fala da secretária.</summary>
public sealed class SemDorAuditoriaDemo : ISemDorAuditoria
{
    public bool Ligada => true;
    public Task<IReadOnlyList<NotaDoSemDor>?> AvaliarAsync(string transcricao, IReadOnlyList<QualityCriterion> criterios, CancellationToken ct)
    {
        var dela = transcricao.Split('\n').Select(l => l.Trim())
            .Where(l => l.StartsWith('[') && l.Contains("Secretária avaliada"))
            .Select(l => int.TryParse(l[1..l.IndexOf(']')], out var n) ? n : 0).Where(n => n > 0).ToArray();
        IReadOnlyList<NotaDoSemDor> notas = criterios.Select(c => dela.Length == 0
            ? new NotaDoSemDor(c.Id, -1, "A secretária não escreveu nesta conversa.", [])
            : new NotaDoSemDor(c.Id, c.Id == "followup" ? 1 : 2, c.Id == "followup" ? "Não confirmou se restou alguma dúvida." : "Respondeu de forma adequada.", [dela[0]])).ToList();
        return Task.FromResult<IReadOnlyList<NotaDoSemDor>?>(notas);
    }
}
