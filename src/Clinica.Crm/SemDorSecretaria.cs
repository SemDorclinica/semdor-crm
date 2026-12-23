using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// ============================================================================================
// O @SemDOR DAS SECRETÁRIAS (out/2026) — a IA da Anthropic na mesa de trabalho da recepção.
// Três ajudas, todas de LEITURA e REDAÇÃO (a decisão e o envio são sempre da secretária):
//   1. Sugerir a resposta (campo vazio) ou melhorar o texto escrito (campo com texto);
//   2. Resumir a conversa em três linhas (o que o paciente quer, o que foi feito, o que falta);
//   3. Ler a mensagem nova e etiquetar o assunto e a urgência na fila (SemDorTriagemWorker).
// Vai ao modelo o MÍNIMO: o primeiro nome e os textos da conversa, com documento, telefone e
// e-mail mascarados (ConversaParaIA). Nunca ficha, prontuário, convênio nem as notas internas.
// Desenho e decisões: docs/semdor-secretarias.md.
// ============================================================================================

/// <summary>Uma linha da conversa como vai ao modelo: quem falou e o texto já mascarado.</summary>
public sealed record FalaParaIA(bool DoPaciente, string Texto, DateTimeOffset Em);

/// <summary>A conversa reduzida ao que a IA pode ver.</summary>
public sealed record ConversaParaIA(string PrimeiroNome, IReadOnlyList<FalaParaIA> Falas)
{
    public const int MaximoDeFalas = 16;
    public const int MaximoPorFala = 600;

    static readonly Regex Email = new(@"[\w.+-]+@[\w-]+\.[\w.]+", RegexOptions.Compiled);
    // Oito dígitos ou mais, com ou sem pontos/traços/barras/espaços: CPF, RG, cartão, telefone.
    // Hora (14:30), data (23/10) e número curto ("2 dias", "sala 3") continuam legíveis.
    // O DDD entre parênteses entra junto: "(11) 99999-0001" sai inteiro. Data completa
    // (23/10/2026) tem oito dígitos e NÃO é documento: fica como está.
    static readonly Regex NumeroLongo = new(@"\+?\(?\d(?:[\s().\/-]{0,2}\d){7,}", RegexOptions.Compiled);
    static readonly Regex Data = new(@"^\d{1,2}/\d{1,2}/\d{2,4}$", RegexOptions.Compiled);

    public static string Mascarar(string texto)
        => NumeroLongo.Replace(Email.Replace(texto, "[e-mail]"), m => Data.IsMatch(m.Value) ? m.Value : "[número]");

    /// <summary>
    /// Monta a partir da conversa: as últimas falas, sem as notas internas da equipe e sem os
    /// menus automáticos; o que não é texto vira um marcador ("[áudio]"), nunca o conteúdo.
    /// </summary>
    public static ConversaParaIA De(Conversation c)
    {
        var falas = c.Messages
            .Where(m => m.Direction is "in" or "out")
            .TakeLast(MaximoDeFalas)
            .Select(m => new FalaParaIA(m.Direction == "in", Cortar(Mascarar(Descrever(m))), m.At))
            .Where(f => f.Texto.Length > 0)
            .ToList();
        return new(PrimeiroNomeDe(c.PatientName is { Length: > 0 } p ? p : c.Name), falas);
    }

    static string Descrever(Message m) => m.Type switch
    {
        "TEXT" => m.Text.Trim(),
        "TEMPLATE" => m.Text.Length > 0 ? m.Text.Trim() : "[mensagem modelo da clínica]",
        "AUDIO" or "VOICE" => "[áudio]",
        "IMAGE" when m.Sticker => "[figurinha]",
        "IMAGE" => m.Text.Length > 0 ? $"[imagem] {m.Text.Trim()}" : "[imagem]",
        "DOCUMENT" or "FILE" => "[arquivo]",
        "VIDEO" => "[vídeo]",
        "STICKER" => "[figurinha]",
        "INTERACTIVE" => m.Text.Length > 0 ? m.Text.Trim() : "[menu de opções]",
        _ => m.Text.Trim(),
    };

    static string Cortar(string t) => t.Length > MaximoPorFala ? t[..MaximoPorFala] + "…" : t;

    /// <summary>Só o primeiro nome, e só quando parece nome (não telefone nem "Paciente · teste").</summary>
    public static string PrimeiroNomeDe(string? nome)
    {
        var primeiro = (nome ?? "").Trim().Split(' ', '·', ',')[0].Trim();
        return primeiro.Length is >= 2 and <= 30 && primeiro.All(ch => char.IsLetter(ch) || ch is '-' or '\'')
            ? char.ToUpper(primeiro[0]) + primeiro[1..].ToLowerInvariant() : "";
    }

    /// <summary>O texto que o modelo lê: uma fala por linha, com quem falou.</summary>
    public string Transcrever()
    {
        var sb = new StringBuilder();
        if (PrimeiroNome.Length > 0) sb.AppendLine($"Primeiro nome do paciente: {PrimeiroNome}.");
        foreach (var f in Falas) sb.AppendLine($"{(f.DoPaciente ? "Paciente" : "Clínica")}: {f.Texto}");
        return sb.ToString();
    }

    public bool TemFalaDoPaciente => Falas.Any(f => f.DoPaciente);
}

/// <summary>O que o @SemDor devolve para o campo de resposta: o texto e se foi sugestão ou revisão.</summary>
public sealed record SugestaoDoSemDor(string Texto, string Modo);

/// <summary>O resumo em três linhas, para quem assume a conversa.</summary>
public sealed record ResumoDoSemDor(string Quer, string Feito, string Falta);

/// <summary>A leitura da mensagem nova para a fila: o assunto e se pede atenção já.</summary>
public sealed record TriagemDoSemDor(string Tema, bool Urgente);

/// <summary>Se a IA está ligada e, quando falhou, por quê (sem segredo nenhum).</summary>
public sealed record EstadoDoSemDor(bool Ligada, bool Funcionando, DateTimeOffset? UltimoSucessoEm, DateTimeOffset? UltimaFalhaEm, string UltimaFalha);

/// <summary>As ajudas do @SemDor para as secretárias. Nulo = a IA não respondeu (segue sem ela).</summary>
public interface ISemDorSecretaria
{
    bool Ligada { get; }
    EstadoDoSemDor Estado { get; }
    Task<SugestaoDoSemDor?> SugerirAsync(ConversaParaIA conversa, string? rascunho, CancellationToken ct);
    Task<ResumoDoSemDor?> ResumirAsync(ConversaParaIA conversa, CancellationToken ct);
    Task<TriagemDoSemDor?> TriarAsync(string mensagem, CancellationToken ct);
    /// <summary>De 2 a 3 respostas curtas e diferentes (pílulas, §17). Nulo = não respondeu. Quem não sabe, não responde.</summary>
    Task<string[]?> OpcoesAsync(ConversaParaIA conversa, CancellationToken ct) => Task.FromResult<string[]?>(null);
}

/// <summary>Os assuntos da fila e como a tela os chama. A regra mora aqui, num lugar só.</summary>
public static class TemasDoSemDor
{
    public static readonly IReadOnlyDictionary<string, string> Rotulos = new Dictionary<string, string>
    {
        ["agendar"] = "Quer marcar",
        ["remarcar"] = "Remarcar",
        ["cancelar"] = "Cancelar",
        ["confirmar"] = "Confirmou",
        ["duvida"] = "Dúvida",
        ["valores"] = "Valores",
        ["documento"] = "Documento",
        ["resultado"] = "Exame",
        ["reclamacao"] = "Reclamação",
        ["urgencia"] = "Urgência clínica",
        ["outro"] = "Outro assunto",
    };

    public static string Rotulo(string tema) => Rotulos.GetValueOrDefault(tema, "Outro assunto");

    /// <summary>Reclamação e urgência clínica sempre pedem atenção, mesmo que o modelo diga que não.</summary>
    public static bool PedeAtencao(TriagemDoSemDor t) => t.Urgente || t.Tema is "urgencia" or "reclamacao";
}

/// <summary>
/// O @SemDor da DEMONSTRAÇÃO (CRM_DEMO): respostas fixas e previsíveis, para ver e testar as
/// telas sem chave e sem rede. Nunca roda em produção (o demo só sobe em Development e loopback).
/// </summary>
public sealed class SemDorSecretariaDemo : ISemDorSecretaria
{
    public bool Ligada => true;
    public EstadoDoSemDor Estado => new(true, true, DateTimeOffset.UtcNow, null, "");

    public Task<SugestaoDoSemDor?> SugerirAsync(ConversaParaIA conversa, string? rascunho, CancellationToken ct)
    {
        var nome = conversa.PrimeiroNome.Length > 0 ? $", {conversa.PrimeiroNome}" : "";
        return Task.FromResult<SugestaoDoSemDor?>(string.IsNullOrWhiteSpace(rascunho)
            ? new($"Olá{nome}! Obrigada pela mensagem. Vou verificar na agenda e já te retorno com as opções, tudo bem?", "sugestao")
            : new(char.ToUpper(rascunho.Trim()[0]) + rascunho.Trim()[1..].TrimEnd('.', ' ') + ".", "revisao"));
    }

    public Task<string[]?> OpcoesAsync(ConversaParaIA conversa, CancellationToken ct)
    {
        var nome = conversa.PrimeiroNome.Length > 0 ? $", {conversa.PrimeiroNome}" : "";
        return Task.FromResult(OpcoesDoSemDor.Limpar([
            $"Olá{nome}! Vou verificar na agenda e já te retorno.",
            "Pode me dizer qual dia e período ficam melhores para você?",
            "Obrigada pela mensagem! Um momento, por favor.",
        ]));
    }

    public Task<ResumoDoSemDor?> ResumirAsync(ConversaParaIA conversa, CancellationToken ct)
        => Task.FromResult<ResumoDoSemDor?>(new(
            conversa.Falas.LastOrDefault(f => f.DoPaciente)?.Texto ?? "Ainda não escreveu.",
            conversa.Falas.Any(f => !f.DoPaciente) ? "A clínica já respondeu." : "Ninguém respondeu ainda.",
            "Responder ao paciente."));

    public Task<TriagemDoSemDor?> TriarAsync(string mensagem, CancellationToken ct)
    {
        var t = mensagem.ToLowerInvariant();
        var tema = t.Contains("remarc") || t.Contains("outro dia") ? "remarcar"
            : t.Contains("cancel") ? "cancelar"
            : t.Contains("valor") || t.Contains("preço") || t.Contains("quanto custa") ? "valores"
            : t.Contains("atestado") || t.Contains("declara") || t.Contains("receita") ? "documento"
            : t.Contains("marcar") || t.Contains("agendar") ? "agendar"
            : t.Contains("dor forte") || t.Contains("falta de ar") ? "urgencia"
            : t.Contains('?') ? "duvida" : "outro";
        return Task.FromResult<TriagemDoSemDor?>(new(tema, tema == "urgencia"));
    }
}

/// <summary>A leitura guardada de uma conversa: qual mensagem foi lida e o que ela diz.</summary>
public sealed record SemDorTriagem(string MensagemId, string Tema, bool Urgente, DateTimeOffset Em);

public sealed partial class Store
{
    const string KindTriagem = "semdor-triagem";

    // Fora da conversa (como o relógio de atendimento): guardar não muda a versão dela — a
    // secretária no meio de uma resposta não recebe "a conversa mudou" — nem a ordem da fila.
    public Dictionary<string, SemDorTriagem> Triagens()
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,data FROM workspace WHERE kind=$k"; cmd.Parameters.AddWithValue("$k", KindTriagem);
        using var r = cmd.ExecuteReader(); var result = new Dictionary<string, SemDorTriagem>();
        while (r.Read()) if (JsonSerializer.Deserialize<SemDorTriagem>(r.GetString(1)) is { } t) result[r.GetString(0)] = t;
        return result;
    }

    public void GuardarTriagem(string conversationId, SemDorTriagem triagem)
    {
        using var db = Open(); FlowPut(db, KindTriagem, conversationId, triagem);
    }
}

/// <summary>
/// A ETIQUETA DA FILA: a cada <see cref="Intervalo"/>, lê a mensagem nova de quem está esperando a
/// clínica e guarda o assunto e a urgência (fora da conversa, ver <see cref="Store.Triagens"/>).
/// Só o texto do paciente vai ao modelo, e cada mensagem é lida uma vez. Sem a IA ligada, não faz
/// nada; falhando, a fila fica como sempre foi.
/// </summary>
public sealed class SemDorTriagemWorker(Store store, ISemDorSecretaria ia, ILogger<SemDorTriagemWorker> log) : BackgroundService
{
    public static readonly TimeSpan Intervalo = TimeSpan.FromSeconds(20);
    public const int PorRodada = 10;
    public static readonly TimeSpan Recentes = TimeSpan.FromHours(48);

    /// <summary>
    /// Quem precisa de leitura: aberta, esperando a clínica (a última fala é do paciente), com a
    /// última mensagem do paciente em texto, recente, e ainda não lida. Devolve o texto das falas
    /// do paciente desde a última resposta da clínica (no máximo três).
    /// </summary>
    public static IEnumerable<(Conversation Conversa, Message Ultima, string Texto)> Pendentes(
        IEnumerable<Conversation> conversas, IReadOnlyDictionary<string, SemDorTriagem> lidas, DateTimeOffset agora)
    {
        foreach (var c in conversas)
        {
            if (c.Closed || c.Messages.LastOrDefault() is not { Direction: "in" } ultima) continue;
            if (agora - ultima.At > Recentes) continue;
            if (lidas.TryGetValue(c.Id, out var lida) && lida.MensagemId == ultima.Id) continue;
            var doPaciente = c.Messages.AsEnumerable().Reverse().TakeWhile(m => m.Direction == "in")
                .Where(m => m.Type == "TEXT" && m.Text.Trim().Length > 0).Take(3).Reverse().Select(m => m.Text.Trim()).ToList();
            if (doPaciente.Count == 0) continue;
            yield return (c, ultima, string.Join("\n", doPaciente));
        }
    }

    public async Task<int> RodarAsync(CancellationToken ct)
    {
        if (!ia.Ligada) return 0;
        var agora = DateTimeOffset.UtcNow;
        var lidas = 0;
        foreach (var (c, ultima, texto) in Pendentes(store.List(), store.Triagens(), agora).Take(PorRodada).ToList())
        {
            if (await ia.TriarAsync(texto, ct) is not { } t) continue;
            // A hora é a de GUARDAR, não a do começo da rodada: a resposta de cada leitura leva segundos, e o
            // "desde" dos apps compara com esta hora (ListaDesde.Mudou) — carimbada antes, cairia fora da margem.
            store.GuardarTriagem(c.Id, new(ultima.Id, t.Tema, TemasDoSemDor.PedeAtencao(t), DateTimeOffset.UtcNow));
            lidas++;
        }
        return lidas;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!ia.Ligada) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RodarAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            { log.LogWarning("@SemDor: a leitura da fila falhou ({Erro}); tenta de novo.", ex.GetType().Name); }
            try { await Task.Delay(Intervalo, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}

/// <summary>O pedido do botão "✨ @SemDor": vazio sugere a resposta; com texto, revisa o texto.</summary>
public sealed record PedidoAoSemDor(string? Rascunho);
