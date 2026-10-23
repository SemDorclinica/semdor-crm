using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

/// <summary>
/// As ajudas do @SemDor para as secretárias (ISemDorSecretaria) sobre o MESMO cliente, modelo e
/// esquema JSON da leitura do paciente. Desenho: docs/semdor-secretarias.md.
/// </summary>
public sealed partial class SemDorIA
{
    public const string InstrucaoDaSugestao = """
        Você é o @SemDor, o assistente das secretárias da Clínica SemDor (acupuntura, tratamento da dor
        e BSV, o bloqueio simpático venoso). Escreva a PRÓXIMA mensagem que a secretária vai mandar ao
        paciente pelo WhatsApp, respondendo à última mensagem dele.
        Tom: cordial, acolhedor e profissional, em português do Brasil, como uma recepção atenciosa
        escreve no WhatsApp. Curta: no máximo 3 frases. No máximo um emoji, e só se combinar.
        Use o primeiro nome do paciente quando ele for informado.
        Regras que você nunca quebra:
        - Não invente horário, data, valor, convênio, endereço, nome de profissional, preparo,
          diagnóstico ou orientação de saúde que não esteja escrito na conversa. Quando a resposta
          depender da agenda, de valores ou de informação clínica, diga que vai verificar e já
          retorna, ou peça o dado que falta.
        - Não diga que marcou, remarcou, confirmou ou cancelou: quem faz isso é a secretária, no sistema.
        - Não peça CPF, cartão, senha nem foto de documento.
        - Se o paciente relatar algo grave (dor muito forte, falta de ar, desmaio, sangramento,
          reação depois da infusão), oriente procurar o pronto-socorro agora e diga que a equipe de
          saúde da clínica será avisada.
        """;

    public const string InstrucaoDaRevisao = """
        Você é o @SemDor, o assistente das secretárias da Clínica SemDor. A secretária escreveu a
        mensagem abaixo para mandar a um paciente pelo WhatsApp. Devolva a MESMA mensagem com a
        ortografia, a pontuação e o tom corrigidos — cordial e profissional, em português do Brasil.
        Mantenha o sentido e TODAS as informações exatamente como estão (datas, horas, valores, nomes).
        Não acrescente fatos, promessas nem perguntas novas. Se já estiver boa, devolva igual.
        """;

    public const string InstrucaoDoResumo = """
        Você resume, para a secretária que vai assumir o atendimento, uma conversa de WhatsApp entre
        um paciente e a recepção da Clínica SemDor. Três campos curtos (uma frase cada, sem nomes
        próprios além do primeiro nome):
        - "quer": o que o paciente quer ou perguntou;
        - "feito": o que a clínica já respondeu ou fez na conversa (ou "Nada ainda.");
        - "falta": o próximo passo da recepção.
        Não invente nada que não esteja na conversa.
        """;

    public const string InstrucaoDaTriagem = """
        Você lê a mensagem mais recente que um paciente mandou pelo WhatsApp à recepção de uma clínica
        de acupuntura e tratamento da dor, e etiqueta o assunto para a fila da recepção:
        "agendar" (quer marcar), "remarcar", "cancelar", "confirmar", "duvida" (pergunta geral),
        "valores" (preço, pagamento, convênio), "documento" (atestado, declaração, receita, laudo),
        "resultado" (exame), "reclamacao", "urgencia" (relato de sintoma grave ou reação), "outro".
        "urgente" é verdadeiro só para relato de sintoma grave, reação ao tratamento ou insatisfação forte.
        Na dúvida, "outro" e urgente falso.
        """;

    static readonly string[] Temas = [.. TemasDoSemDor.Rotulos.Keys];

    public async Task<SugestaoDoSemDor?> SugerirAsync(ConversaParaIA conversa, string? rascunho, CancellationToken ct)
    {
        if (!Ligada) return null;
        var revisao = !string.IsNullOrWhiteSpace(rascunho);
        if (!revisao && !conversa.TemFalaDoPaciente) return null;
        var mensagem = revisao
            ? $"Conversa até aqui:\n{conversa.Transcrever()}\nMensagem da secretária para revisar:\n{ConversaParaIA.Mascarar(Cortar(rascunho!))}"
            : $"Hoje é {Hoje()}.\n{conversa.Transcrever()}";
        var json = await PerguntarAsync(revisao ? InstrucaoDaRevisao : InstrucaoDaSugestao, mensagem, new
        {
            type = "object", additionalProperties = false, required = new[] { "texto" },
            properties = new { texto = new { type = "string" } },
        }, ct);
        var texto = json is { } j && j.TryGetProperty("texto", out var t) ? (t.GetString() ?? "").Trim() : "";
        return texto.Length is > 0 and <= 2000 ? new(texto, revisao ? "revisao" : "sugestao") : null;
    }

    public async Task<ResumoDoSemDor?> ResumirAsync(ConversaParaIA conversa, CancellationToken ct)
    {
        if (!Ligada || conversa.Falas.Count == 0) return null;
        var json = await PerguntarAsync(InstrucaoDoResumo, conversa.Transcrever(), new
        {
            type = "object", additionalProperties = false, required = new[] { "quer", "feito", "falta" },
            properties = new { quer = new { type = "string" }, feito = new { type = "string" }, falta = new { type = "string" } },
        }, ct);
        if (json is not { } j) return null;
        string Campo(string n) => j.TryGetProperty(n, out var v) ? Limite((v.GetString() ?? "").Trim(), 300) : "";
        var r = new ResumoDoSemDor(Campo("quer"), Campo("feito"), Campo("falta"));
        return r.Quer.Length > 0 ? r : null;
    }

    public async Task<TriagemDoSemDor?> TriarAsync(string mensagem, CancellationToken ct)
    {
        if (!Ligada || string.IsNullOrWhiteSpace(mensagem)) return null;
        var json = await PerguntarAsync(InstrucaoDaTriagem, $"Mensagem do paciente: {ConversaParaIA.Mascarar(Cortar(mensagem))}", new
        {
            type = "object", additionalProperties = false, required = new[] { "tema", "urgente" },
            properties = new { tema = new { type = "string", @enum = Temas }, urgente = new { type = "boolean" } },
        }, ct);
        if (json is not { } j) return null;
        var tema = j.TryGetProperty("tema", out var t) ? t.GetString() ?? "outro" : "outro";
        var urgente = j.TryGetProperty("urgente", out var u) && u.ValueKind == JsonValueKind.True;
        return new(TemasDoSemDor.Rotulos.ContainsKey(tema) ? tema : "outro", urgente);
    }

    static string Limite(string t, int n) => t.Length > n ? t[..n] : t;

    static readonly Regex Chave = new(@"sk-ant-[A-Za-z0-9_\-]+", RegexOptions.Compiled);

    /// <summary>O motivo da falha em uma frase que a direção entende — nunca com a chave.</summary>
    public static string Motivo(Exception ex)
    {
        var m = Chave.Replace(ex.Message ?? "", "[chave]");
        var minusculo = m.ToLowerInvariant();
        if (minusculo.Contains("workspace")) return "A chave da Anthropic é da organização: falta o identificador do workspace (CRM_ANTHROPIC_WORKSPACE_ID).";
        if (minusculo.Contains("credit") || minusculo.Contains("billing")) return "A conta da Anthropic está sem crédito.";
        if (minusculo.Contains("authentication") || minusculo.Contains("invalid x-api-key") || minusculo.Contains("401")) return "A Anthropic recusou a chave (inválida ou revogada).";
        if (minusculo.Contains("rate limit") || minusculo.Contains("429")) return "Limite de uso da Anthropic atingido; tenta de novo sozinho.";
        if (ex is OperationCanceledException or TimeoutException) return "A Anthropic demorou mais de 30 segundos para responder.";
        if (ex is HttpRequestException) return "Sem conexão com a Anthropic a partir do servidor.";
        var linha = m.ReplaceLineEndings(" ").Trim();
        return linha.Length > 160 ? linha[..160] + "…" : linha.Length > 0 ? linha : ex.GetType().Name;
    }
}
