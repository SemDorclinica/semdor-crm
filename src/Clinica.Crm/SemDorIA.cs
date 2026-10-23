using System.Globalization;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace Clinica.Crm;

/// <summary>O que a IA leu na mensagem do paciente: a intenção e, na remarcação, a preferência dele.</summary>
public sealed record LeituraDoPaciente(string Intencao, string Preferencia);

/// <summary>
/// A IA do @SemDor (out/2026, fase 2 — Clinica/docs/semdor-assistente.md; decisão da direção de
/// 22/10/2026 que revogou "a IA saiu do CRM"). Ela só LÊ e REESCREVE — nunca decide nem responde
/// com dado da clínica:
/// <list type="bullet">
/// <item>paciente: "quinta não dá, tem sexta de tarde?" → remarcar + "sexta à tarde"; o resto segue o fluxo
///   de sempre (confirmar e cancelar continuam pedindo o toque explícito no botão);</item>
/// <item>equipe: a pergunta que as regras da clínica não entenderam vira uma das que elas entendem; quem
///   responde continua sendo a clínica, pela ponte.</item>
/// </list>
/// Vai ao modelo só o texto da mensagem (e a data da sessão, sem nome). Liga com
/// <c>CRM_SEMDOR_AI_ENABLED=true</c> e <c>ANTHROPIC_API_KEY</c>; sem os dois, tudo funciona como antes.
/// </summary>
public interface ISemDorIA
{
    bool Ligada { get; }
    Task<LeituraDoPaciente?> LerPacienteAsync(string texto, DateTimeOffset sessao, CancellationToken ct);
    Task<string?> ReescreverEquipeAsync(string texto, CancellationToken ct);
}

public sealed partial class SemDorIA(Settings settings, IConfiguration config, ILogger<SemDorIA> logger) : ISemDorIA, ISemDorSecretaria
{
    static readonly TimeZoneInfo Brasilia = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public bool Ligada => settings.SemDorAi;

    // O modelo padrão é o Opus 5.5; CRM_SEMDOR_AI_MODEL troca sem publicar de novo.
    string Modelo => config["CRM_SEMDOR_AI_MODEL"] is { Length: > 0 } m ? m : "claude-opus-5-5";

    AnthropicClient? cliente;
    // A chave da clínica é de ORGANIZAÇÃO (não presa a um workspace): a Anthropic recusa a
    // chamada sem o cabeçalho anthropic-workspace-id ("This API key is not scoped to a
    // workspace…", visto ao ligar em 22/10/2026). CRM_ANTHROPIC_WORKSPACE_ID o envia.
    AnthropicClient Cliente => cliente ??= new AnthropicClient { ApiKey = config["ANTHROPIC_API_KEY"], HttpClient = ClienteHttp(config) };

    /// <summary>O HTTP da IA, com o workspace em toda chamada quando configurado (o timeout é o da chamada, 30 s).</summary>
    public static HttpClient ClienteHttp(IConfiguration config)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        if (config["CRM_ANTHROPIC_WORKSPACE_ID"] is { Length: > 0 } workspace)
            http.DefaultRequestHeaders.TryAddWithoutValidation("anthropic-workspace-id", workspace.Trim());
        return http;
    }

    // O estado que a tela de Configurações mostra (sem segredo): a última chamada que deu certo
    // e a última que falhou, com o motivo em uma frase.
    DateTimeOffset? ultimoSucesso, ultimaFalha;
    string motivoDaFalha = "";
    public EstadoDoSemDor Estado => new(Ligada, Ligada && (ultimaFalha is null || ultimoSucesso > ultimaFalha),
        ultimoSucesso, ultimaFalha, motivoDaFalha);

    public const string InstrucaoDoPaciente = """
        Você lê UMA mensagem que um paciente mandou pelo WhatsApp a uma clínica de acupuntura e dor,
        em resposta ao lembrete da sessão dele. Classifique a intenção:
        - "remarcar": a pessoa diz que não pode ir no horário e quer outro, ou pede outro dia/horário;
        - "confirmar": confirma que vai;
        - "cancelar": quer cancelar e NÃO pede outro horário;
        - "outro": qualquer outra coisa (dúvida, preço, outro assunto) ou quando houver dúvida.
        Em "preferencia", só quando for "remarcar": os dias e horários que a pessoa sugeriu, curto e em
        português ("sexta à tarde", "semana que vem de manhã"). Se ela não sugeriu, deixe vazio.
        Nunca invente preferência.
        """;

    public const string InstrucaoDaEquipe = """
        Você reescreve a mensagem de uma pessoa da equipe de uma clínica para UMA das perguntas que o
        sistema da clínica entende. As formas são:
        "minha agenda de hoje", "agenda de amanhã", "agenda de <dia da semana ou dd/mm>",
        "agenda de <nome do profissional> <dia>", "quem confirmou <dia>", "quem não confirmou <dia>",
        "quem pediu para remarcar <dia>", "próximo paciente", "quem já chegou", "faltas de <dia>",
        "meus pedidos", "paciente <nome>", "remarcar <paciente> <dia> <hora>", "cancelar <paciente> <dia>",
        "encaixar <paciente> <dia>", "avisar <paciente> <recado>".
        Preencha a forma com o que a mensagem diz, sem inventar nome, dia ou hora. Se a mensagem não
        couber em nenhuma forma, devolva "pergunta" vazia.
        """;

    public async Task<LeituraDoPaciente?> LerPacienteAsync(string texto, DateTimeOffset sessao, CancellationToken ct)
    {
        if (!Ligada || string.IsNullOrWhiteSpace(texto)) return null;
        var local = TimeZoneInfo.ConvertTime(sessao, Brasilia);
        var contexto = $"Hoje é {Hoje()}. A sessão do lembrete é {local.ToString("dddd, dd/MM 'às' HH:mm", PtBr)}.\nMensagem do paciente: {Cortar(texto)}";
        var json = await PerguntarAsync(InstrucaoDoPaciente, contexto, new
        {
            type = "object", additionalProperties = false, required = new[] { "intencao", "preferencia" },
            properties = new { intencao = new { type = "string", @enum = new[] { "remarcar", "confirmar", "cancelar", "outro" } }, preferencia = new { type = "string" } },
        }, ct);
        if (json is not { } j) return null;
        var intencao = j.TryGetProperty("intencao", out var i) ? i.GetString() ?? "outro" : "outro";
        var preferencia = j.TryGetProperty("preferencia", out var p) ? (p.GetString() ?? "").Trim() : "";
        return new(intencao, preferencia.Length > 200 ? preferencia[..200] : preferencia);
    }

    public async Task<string?> ReescreverEquipeAsync(string texto, CancellationToken ct)
    {
        if (!Ligada || string.IsNullOrWhiteSpace(texto)) return null;
        var json = await PerguntarAsync(InstrucaoDaEquipe, $"Hoje é {Hoje()}.\nMensagem: {Cortar(texto)}", new
        {
            type = "object", additionalProperties = false, required = new[] { "pergunta" },
            properties = new { pergunta = new { type = "string" } },
        }, ct);
        var pergunta = json is { } j && j.TryGetProperty("pergunta", out var p) ? (p.GetString() ?? "").Trim() : "";
        return pergunta.Length is > 0 and <= 300 ? pergunta : null;
    }

    static string Hoje() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Brasilia).ToString("dddd, dd/MM/yyyy", PtBr);
    static string Cortar(string t) => t.Length > 1000 ? t[..1000] : t;

    /// <summary>
    /// Uma chamada, com a saída presa ao esquema (structured outputs). Recusa, falha de rede ou JSON
    /// ilegível viram nulo: quem chama segue o fluxo de sempre, como se a IA estivesse desligada.
    /// </summary>
    async Task<JsonElement?> PerguntarAsync(string instrucao, string mensagem, object esquema, CancellationToken ct)
    {
        try
        {
            var schema = JsonSerializer.SerializeToElement(esquema).EnumerateObject()
                .ToDictionary(x => x.Name, x => x.Value);
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limite.CancelAfter(TimeSpan.FromSeconds(30));
            var resposta = await Cliente.Beta.Messages.Create(new MessageCreateParams
            {
                Model = Modelo,
                MaxTokens = 2048,
                System = instrucao,
                Messages = [new BetaUserMessageParam { Content = mensagem }],
                OutputConfig = new BetaOutputConfig { Effort = Effort.Low, Format = new BetaJsonOutputFormat { Schema = schema } },
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
            }, limite.Token);
            ultimoSucesso = DateTimeOffset.UtcNow;
            if (resposta.StopReason == "refusal") { logger.LogInformation("@SemDor: o modelo recusou ler a mensagem."); return null; }
            var texto = string.Concat(resposta.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(b => b.Text));
            return JsonSerializer.Deserialize<JsonElement>(texto);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            ultimaFalha = DateTimeOffset.UtcNow;
            motivoDaFalha = Motivo(ex);
            logger.LogWarning("@SemDor: a leitura pela IA falhou ({Erro}: {Motivo}); segue o fluxo sem ela.", ex.GetType().Name, motivoDaFalha);
            return null;
        }
    }
}
