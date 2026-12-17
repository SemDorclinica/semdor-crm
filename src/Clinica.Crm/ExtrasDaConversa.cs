using System.Security.Claims;
using Clinica.Crm.Contracts;

namespace Clinica.Crm;

// "CRM com cara de WhatsApp" (nov/2026, F2c — docs/api-para-os-apps.md §17): as sugestões do @SemDor em 2 ou 3 opções curtas,
// a transcrição de áudio (DESLIGADA: a IA do @SemDor não ouve áudio — ver ITranscricaoDeAudio), o "Tentar de novo" de uma
// mensagem que falhou e a saudação do menu no contrato. Nada aqui manda mensagem sozinho: quem envia é a secretária.

/// <summary>
/// Transcreve um áudio do paciente. ⚠️ A API da Anthropic (a IA do @SemDor) NÃO aceita áudio (24/11/2026: só texto, imagem e
/// documento — platform.claude.com/docs/en/api/messages). Transcrever pede OUTRO provedor, com custo por minuto e voz de paciente
/// indo a terceiro (LGPD): é decisão do dono antes de ligar. Até lá a instalação usa <see cref="TranscricaoDesligada"/>; a
/// demonstração usa <see cref="TranscricaoDeDemonstracao"/> (texto fictício, para a tela ser vista).
/// </summary>
public interface ITranscricaoDeAudio
{
    bool Ligada { get; }

    /// <summary>O texto do áudio, ou nulo quando o provedor não respondeu. <paramref name="arquivo"/> só é lido se o provedor precisar.</summary>
    Task<string?> TranscreverAsync(Func<Task<(byte[] Bytes, string Mime)>> arquivo, CancellationToken ct);
}

public sealed class TranscricaoDesligada : ITranscricaoDeAudio
{
    public bool Ligada => false;
    public Task<string?> TranscreverAsync(Func<Task<(byte[] Bytes, string Mime)>> arquivo, CancellationToken ct) => Task.FromResult<string?>(null);
}

public sealed class TranscricaoDeDemonstracao : ITranscricaoDeAudio
{
    public bool Ligada => true;
    public Task<string?> TranscreverAsync(Func<Task<(byte[] Bytes, string Mime)>> arquivo, CancellationToken ct) =>
        Task.FromResult<string?>("(Transcrição fictícia da demonstração) Oi, queria saber se tem horário amanhã de manhã.");
}

public sealed partial class Store
{
    /// <summary>Guarda a transcrição na mensagem de áudio (uma por mensagem; transcrever de novo troca).</summary>
    public Conversation SalvarTranscricao(string id, string messageId, string texto) => Write(db =>
    {
        var c = Read(db, id);
        var m = c.Messages.FirstOrDefault(x => x.Id == messageId) ?? throw new CrmException(404, "Mensagem não encontrada nesta conversa.");
        m.Transcript = texto.Length > 4000 ? texto[..4000] : texto;
        Save(db, c, bump: false); return c;
    });

    /// <summary>
    /// Pode "Tentar de novo"? A mensagem é da clínica, de gente (não automática), e falhou (a incerta se resolve sozinha: ConfirmacaoDoEnvio). Devolve a original.
    /// </summary>
    public Message PodeReenviar(string id, string messageId)
    {
        var c = Get(id);
        var m = c.Messages.FirstOrDefault(x => x.Id == messageId && x.Direction == "out") ?? throw new CrmException(404, "Mensagem não encontrada nesta conversa.");
        if (m.AgentId is null || m.Interactive is not null) throw new CrmException(400, "Esta mensagem foi da automação; ela não se reenvia por aqui.");
        // Sem confirmação ainda (dez/2026): o CRM confere sozinho — webhook, um reenvio automático e, só então, a falha.
        if (m.Status is "uncertain" or "sending")
            throw new CrmException(409, "O envio desta mensagem ainda está sendo confirmado. Se não for confirmado em alguns minutos, ela aparece como não enviada.");
        if (m.Status != "failed") throw new CrmException(409, "Esta mensagem não falhou.");
        if (c.Messages.Any(x => x.RetryOf == m.Id && x.Status is not "failed")) throw new CrmException(409, "Esta mensagem já foi enviada de novo.");
        return m;
    }

    /// <summary>Marca a mensagem nova como o reenvio da original (a tela tira o "!" da original).</summary>
    public void MarcarReenvio(string id, string novaId, string originalId) => Write(db =>
    {
        var c = Read(db, id);
        if (c.Messages.FirstOrDefault(x => x.Id == novaId) is { } nova && nova.RetryOf is null) { nova.RetryOf = originalId; Save(db, c, bump: false); }
        return true;
    });

    /// <summary>A saudação do menu (a primeira mensagem ao paciente que escreve) e se o menu está ligado. Só a gestão muda.</summary>
    public ClinicFlowConfig SalvarSaudacao(bool ligada, string texto, int versao, string actor, WorkspaceStore workspace)
    {
        var config = FlowConfig();
        if (config.Version != versao) throw new CrmException(409, "A saudação mudou. Atualize antes de salvar.");
        config.MenuEnabled = ligada; config.Greeting = (texto ?? "").Trim();
        return SaveFlow(config, actor, workspace);
    }
}

public sealed partial class SemDorIA
{
    public const string InstrucaoDasOpcoes = """
        Você é o @SemDor, o assistente das secretárias da Clínica SemDor. Proponha de 2 a 3 respostas CURTAS e DIFERENTES entre si
        (cada uma com até 120 caracteres) que a secretária pode mandar ao paciente pelo WhatsApp, respondendo à última mensagem dele.
        Cada opção segue um caminho diferente (por exemplo: responder direto, pedir o dado que falta, dizer que vai verificar).
        Tom cordial e profissional, em português do Brasil, sem emoji. Use o primeiro nome do paciente quando informado.
        Nunca invente horário, data, valor, convênio, endereço, nome de profissional, preparo, diagnóstico ou orientação de saúde
        que não esteja escrito na conversa. Nunca diga que marcou, remarcou, confirmou ou cancelou.
        """;

    public async Task<string[]?> OpcoesAsync(ConversaParaIA conversa, CancellationToken ct)
    {
        if (!Ligada || !conversa.TemFalaDoPaciente) return null;
        var json = await PerguntarAsync(InstrucaoDasOpcoes, conversa.Transcrever(), new
        {
            type = "object", additionalProperties = false, required = new[] { "opcoes" },
            properties = new { opcoes = new { type = "array", items = new { type = "string" } } },
        }, ct);
        return OpcoesDoSemDor.Limpar(json is { } j && j.TryGetProperty("opcoes", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.Array
            ? o.EnumerateArray().Select(x => x.GetString() ?? "") : []);
    }
}

/// <summary>A regra das opções num lugar só: de 2 a 3, sem repetidas, cada uma com até 160 caracteres; menos de 2 é "não respondeu".</summary>
public static class OpcoesDoSemDor
{
    public static string[]? Limpar(IEnumerable<string> opcoes)
    {
        var limpas = opcoes.Select(o => (o ?? "").Trim()).Where(o => o.Length is > 0 and <= 160)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
        return limpas.Length >= 2 ? limpas : null;
    }
}

/// <summary>As rotas da F2c (docs/api-para-os-apps.md §17).</summary>
public static class RotasDosExtrasDaConversa
{
    static string Quem(HttpContext ctx) => ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public static void MapExtrasDaConversa(this RouteGroupBuilder api)
    {
        // Sugestões em pílulas: 2 ou 3 opções curtas; a escolhida vai para o CAMPO (nunca é enviada sozinha).
        api.MapPost("/conversations/{id}/semdor/opcoes", async (string id, Store store, ISemDorSecretaria ia, HttpContext ctx) =>
        {
            if (!ia.Ligada) throw new CrmException(409, "O @SemDor está desligado neste CRM.");
            var conversa = ConversaParaIA.De(store.Get(id));
            if (!conversa.TemFalaDoPaciente) throw new CrmException(409, "O paciente ainda não escreveu nada para o @SemDor responder.");
            var opcoes = await ia.OpcoesAsync(conversa, ctx.RequestAborted)
                ?? throw new CrmException(502, "O @SemDor não respondeu agora. Escreva normalmente ou tente de novo em instantes.");
            return new AppSemDorOptions(opcoes);
        });

        // Transcrição: desligada até o dono decidir o provedor (a IA do @SemDor não ouve áudio).
        api.MapPost("/conversations/{id}/messages/{messageId}/transcribe", async (string id, string messageId, Store store, ITranscricaoDeAudio transcricao, MediaStore media, HttpContext ctx) =>
        {
            if (!transcricao.Ligada) throw new CrmException(409, "A transcrição de áudio está desligada neste CRM.");
            var c = store.Get(id);
            var m = c.Messages.FirstOrDefault(x => x.Id == messageId) ?? throw new CrmException(404, "Mensagem não encontrada nesta conversa.");
            if (m.Type != "AUDIO") throw new CrmException(400, "Só áudio se transcreve.");
            var texto = await transcricao.TranscreverAsync(async () =>
            {
                var a = m.Direction == "in" ? await media.Incoming(c, m, ctx.RequestAborted) : media.Get(m.AttachmentId ?? "");
                return (await File.ReadAllBytesAsync(media.FilePath(a.Id), ctx.RequestAborted), a.Mime);
            }, ctx.RequestAborted) ?? throw new CrmException(502, "A transcrição não respondeu agora. Ouça o áudio ou tente de novo em instantes.");
            return store.SalvarTranscricao(id, messageId, texto);
        });

        // "Tentar de novo": um envio NOVO (Id novo) com o mesmo conteúdo, pelo mesmo caminho do Enviar.
        api.MapPost("/conversations/{id}/messages/{messageId}/retry", async (string id, string messageId, AppRetry input, HttpContext ctx, Store store,
            IMessageSender sender, RichMessaging rich, MediaStore media, Settings settings) =>
        {
            var actor = Quem(ctx);
            var c = store.Get(id);
            if (settings.SendRestriction(c.Contact, c.Sender) is { } restricao) throw new CrmException(409, restricao);
            if (c.Messages.FirstOrDefault(x => x.Direction == "out" && x.Id == input.Id) is { } jaFeito && jaFeito.RetryOf == messageId) return c;
            var original = store.PodeReenviar(id, messageId);
            var template = original.Template is { } t ? new TemplateSelection(t.Name, t.Language, t.Parameters) : null;
            var reply = new Reply(input.Version, input.Id ?? "", template is null ? original.Text : "", original.AttachmentId, template, original.ReplyToId);
            var prepared = original.Type is "LOCATION" or "CONTACTS"
                ? new Message { Type = original.Type, Text = original.Text, Location = original.Location, SharedContact = original.SharedContact }
                : await rich.Prepare(c, actor, reply, media);
            var reserva = store.Reserve(id, actor, reply, prepared);
            if (reserva.Created) store.Complete(id, reply.Id, await sender.Send(reserva.Conversation, reserva.Message, ctx.RequestAborted));
            store.MarcarReenvio(id, reply.Id, messageId);
            return store.Get(id);
        });

        // A saudação do menu (a primeira mensagem ao paciente que escreve) e o liga/desliga do menu. Só a gestão salva.
        // As opções vão junto (dez/2026, caixa única): são os filtros da lista de conversas nos apps. O POST não as muda
        // (quem edita as opções é Configurações → Saudação, no CRM).
        api.MapGet("/greeting", (Store store) => { var f = store.FlowConfig(); return new AppGreeting(f.MenuEnabled, f.Greeting, f.Version, Store.OpcoesDaSaudacao(f)); });
        api.MapPost("/greeting", (AppGreeting input, HttpContext ctx, Store store, WorkspaceStore workspace) =>
        {
            var f = store.SalvarSaudacao(input.Enabled, input.Text ?? "", input.Version, Quem(ctx), workspace);
            return new AppGreeting(f.MenuEnabled, f.Greeting, f.Version, Store.OpcoesDaSaudacao(f));
        });
    }
}
