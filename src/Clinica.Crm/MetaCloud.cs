using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Clinica.Crm;

/// <summary>
/// A API OFICIAL do WhatsApp direto da Meta (Cloud API), ao lado da Infobip. Um provedor por
/// instalação: as variáveis META_WA_* ligam este, as INFOBIP_* ligam o outro, e as duas juntas
/// são recusadas na partida (dois provedores para o mesmo número dariam duas verdades sobre o
/// mesmo envio).
///
/// Diferença que decide o desenho: a Infobip aceita o NOSSO id de mensagem; a Meta gera o dela
/// (wamid). Para o relatório de entrega casar com a mensagem certa, o nosso id viaja em
/// <c>biz_opaque_callback_data</c>, que a Meta devolve em cada status.
/// </summary>
public sealed record MetaCloudOptions(bool Enabled, string Token, string PhoneNumberId, string Sender,
    string VerifyToken, string AppSecret, string ApiVersion)
{
    public static readonly MetaCloudOptions Off = new(false, "", "", "", "", "", "v21.0");
    public string GraphBase => "https://graph.facebook.com/" + ApiVersion + "/";

    /// <summary>
    /// A conta do WhatsApp Business (WABA) dona dos MODELOS. Opcional para conversar; sem ela o CRM
    /// não lista modelos, e o lembrete, o recall e o envio fora da janela dizem isso em vez de falhar calados.
    /// </summary>
    public string WabaId { get; init; } = "";

    /// <summary>
    /// Desligado = NENHUMA variável META_WA_*. Basta uma preenchida para todas passarem a ser
    /// exigidas: um erro de digitação não pode desligar o canal em silêncio (a regra da Infobip).
    /// </summary>
    public static MetaCloudOptions Read(Func<string, string> get)
    {
        string[] chaves = ["META_WA_TOKEN", "META_WA_PHONE_NUMBER_ID", "META_WA_SENDER", "META_WA_VERIFY_TOKEN", "META_WA_APP_SECRET"];
        if (chaves.All(k => get(k).Length == 0)) return Off;
        var faltam = chaves.Where(k => get(k).Length == 0).ToArray();
        if (faltam.Length > 0) throw new InvalidOperationException("WhatsApp da Meta pela metade: configure também " + string.Join(", ", faltam) + ".");
        var versao = get("META_WA_API_VERSION") is { Length: > 0 } v ? v : "v21.0";
        if (!System.Text.RegularExpressions.Regex.IsMatch(versao, @"^v\d{1,2}\.\d$")) throw new InvalidOperationException("META_WA_API_VERSION inválida (ex.: v21.0).");
        var phoneId = get("META_WA_PHONE_NUMBER_ID"); var sender = get("META_WA_SENDER");
        if (!phoneId.All(char.IsAsciiDigit) || !sender.All(char.IsAsciiDigit) || sender.Length is < 10 or > 15)
            throw new InvalidOperationException("META_WA_PHONE_NUMBER_ID e META_WA_SENDER são só dígitos (o remetente com DDI, 10 a 15 dígitos).");
        if (get("META_WA_VERIFY_TOKEN").Length < 24 || get("META_WA_APP_SECRET").Length < 16 || get("META_WA_TOKEN").Length < 20)
            throw new InvalidOperationException("Token de verificação (24+), segredo do app e token de acesso da Meta são obrigatórios.");
        var waba = get("META_WA_WABA_ID");
        if (!waba.All(char.IsAsciiDigit)) throw new InvalidOperationException("META_WA_WABA_ID é só dígitos (a identificação da conta do WhatsApp Business).");
        return new(true, get("META_WA_TOKEN"), phoneId, sender, get("META_WA_VERIFY_TOKEN"), get("META_WA_APP_SECRET"), versao) { WabaId = waba };
    }
}

/// <summary>O webhook da Cloud API: a verificação do GET, a assinatura e o envelope do POST. Puro, com teste.</summary>
public static class MetaWebhooks
{
    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    static bool Iguais(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    /// <summary>O GET da Meta ao "Verificar e salvar": devolve o challenge só com o token certo.</summary>
    public static string? Verificar(string? mode, string? token, string? challenge, MetaCloudOptions o)
        => o.Enabled && mode == "subscribe" && token is not null && challenge is { Length: > 0 and <= 200 } && Iguais(token, o.VerifyToken) ? challenge : null;

    /// <summary>X-Hub-Signature-256 = "sha256=" + HMAC-SHA256(corpo cru, segredo do app). Sem ela, qualquer um forjaria pacientes.</summary>
    public static bool AssinaturaValida(byte[] corpo, string? cabecalho, string segredo)
    {
        if (cabecalho is null || !cabecalho.StartsWith("sha256=", StringComparison.Ordinal) || segredo.Length == 0) return false;
        var esperado = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(segredo), corpo)).ToLowerInvariant();
        return Iguais(cabecalho.ToLowerInvariant(), esperado);
    }

    /// <summary>
    /// O motivo da falha que a Meta manda no status "failed" (errors[0]), traduzido para a recepção
    /// saber o que fazer. Os códigos mais comuns têm frase própria; o resto vai com o título da Meta.
    /// O código fica entre parênteses para quem for conferir no painel.
    /// </summary>
    public static string MotivoDaFalha(JsonElement status)
    {
        if (!status.TryGetProperty("errors", out var errs) || errs.ValueKind != JsonValueKind.Array || errs.GetArrayLength() == 0) return "O WhatsApp informou falha na entrega.";
        var e = errs[0]; var code = e.TryGetProperty("code", out var k) && k.TryGetInt32(out var n) ? n : 0;
        var titulo = Str(e, "title"); var detalhe = e.TryGetProperty("error_data", out var d) ? Str(d, "details") : "";
        var frase = code switch
        {
            131026 => NumeroWhatsApp.SemWhatsApp,
            131049 => "A Meta segurou a mensagem para não cansar o paciente com modelos seguidos. Tente mais tarde ou fale por SMS.",
            131047 => "A janela de 24 h fechou; só modelo aprovado pode iniciar a conversa.",
            131050 => "O paciente pediu para não receber mensagens desta empresa no WhatsApp.",
            131051 => "Tipo de mensagem não suportado.",
            131053 => "O arquivo não pôde ser enviado (formato ou tamanho).",
            130472 => "A Meta não entregou por um teste dela com este número. Fale por SMS.",
            131042 => "Problema de pagamento na conta da Meta.",
            131031 => "A conta do WhatsApp foi bloqueada ou restrita pela Meta.",
            132000 or 132001 or 132005 or 132007 or 132012 or 132015 or 132016 => "O modelo da Meta não pôde ser usado (" + (titulo.Length > 0 ? titulo : "modelo inválido") + ").",
            _ => "O WhatsApp informou falha na entrega" + (titulo.Length > 0 ? ": " + titulo : "") + "."
        };
        var extra = code is 131026 or 131049 or 131047 or 131050 or 130472 ? "" : (detalhe.Length > 0 && detalhe.Length <= 200 ? " " + detalhe : "");
        return (frase + extra + (code > 0 ? $" (código {code})" : "")).Trim();
    }

    /// <summary>
    /// O envelope {"object":"whatsapp_business_account","entry":[{"changes":[{"value":{...}}]}]} →
    /// mensagens recebidas e relatórios. Mensagem de OUTRO número da conta é ignorada (o CRM só
    /// atende o remetente configurado), e o status sem o nosso id não é casado (não é nosso).
    /// </summary>
    public static (List<Incoming> Mensagens, List<Receipt> Relatorios) Parse(JsonElement root, MetaCloudOptions o)
    {
        if (root.ValueKind != JsonValueKind.Object || Str(root, "object") != "whatsapp_business_account" || !root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new CrmException(400, "Esperado o envelope whatsapp_business_account da Meta.");
        var mensagens = new List<Incoming>(); var relatorios = new List<Receipt>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) continue;
            foreach (var change in changes.EnumerateArray())
            {
                if (Str(change, "field") != "messages" || !change.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object) continue;
                var metadata = value.TryGetProperty("metadata", out var md) ? md : default;
                if (metadata.ValueKind != JsonValueKind.Object || Str(metadata, "phone_number_id") != o.PhoneNumberId) continue;
                var nomes = new Dictionary<string, string>();
                if (value.TryGetProperty("contacts", out var contacts) && contacts.ValueKind == JsonValueKind.Array)
                    foreach (var ct in contacts.EnumerateArray())
                        if (ct.TryGetProperty("profile", out var p)) nomes[Str(ct, "wa_id")] = Str(p, "name");
                if (value.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
                    foreach (var m in msgs.EnumerateArray()) mensagens.Add(Mensagem(m, o, nomes));
                if (value.TryGetProperty("statuses", out var sts) && sts.ValueKind == JsonValueKind.Array)
                    foreach (var s in sts.EnumerateArray())
                    {
                        var nosso = Str(s, "biz_opaque_callback_data");
                        var estado = Str(s, "status") switch { "delivered" => "delivered", "read" => "seen", "failed" => "failed", _ => "" };
                        if (nosso.Length is > 0 and <= 300 && estado != "") relatorios.Add(new(nosso, estado, estado == "failed" ? MotivoDaFalha(s) : null));
                    }
            }
        }
        if (mensagens.Count + relatorios.Count > 200) throw new CrmException(400, "Lote grande demais.");
        return (mensagens, relatorios);
    }

    static Incoming Mensagem(JsonElement m, MetaCloudOptions o, Dictionary<string, string> nomes)
    {
        var id = Str(m, "id"); var contato = Str(m, "from"); var tipo = Str(m, "type");
        if (id.Length is 0 or > 300 || contato.Length is 0 or > 30 || !contato.All(char.IsAsciiDigit)
            || !long.TryParse(Str(m, "timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch))
            throw new CrmException(400, "Mensagem recebida com campos inválidos.");
        var em = DateTimeOffset.FromUnixTimeSeconds(epoch);
        if (em > DateTimeOffset.UtcNow.AddMinutes(5)) throw new CrmException(400, "Mensagem com data futura.");
        string texto = "", tipoCrm = tipo.ToUpperInvariant(), exibicao = "";
        string? midia = null, arquivo = null;
        switch (tipo)
        {
            case "text": texto = m.TryGetProperty("text", out var t) ? Str(t, "body") : ""; tipoCrm = "TEXT"; break;
            case "button": // resposta a botão de MODELO: o payload é o que o fluxo reconhece
                var b = m.GetProperty("button"); texto = Str(b, "payload"); exibicao = Str(b, "text"); tipoCrm = "TEXT"; break;
            case "interactive":
                var i = m.GetProperty("interactive");
                var r = i.TryGetProperty("button_reply", out var br) ? br : i.TryGetProperty("list_reply", out var lr) ? lr : default;
                if (r.ValueKind == JsonValueKind.Object) { texto = Str(r, "id"); exibicao = Str(r, "title"); }
                tipoCrm = "TEXT"; break;
            case "image" or "document" or "video" or "audio" or "sticker":
                var md = m.GetProperty(tipo);
                var mediaId = Str(md, "id");
                if (mediaId.Length is > 0 and <= 100 && mediaId.All(char.IsAsciiDigit)) midia = "meta-media:" + mediaId;
                texto = Str(md, "caption"); arquivo = Str(md, "filename") is { Length: > 0 } f ? f : null;
                tipoCrm = tipo == "sticker" ? "IMAGE" : tipoCrm; break;
            case "reaction": // o paciente reagiu a uma mensagem com um emoji; emoji vazio = tirou a reação
                var emoji = m.TryGetProperty("reaction", out var re) ? Str(re, "emoji") : "";
                texto = emoji.Length is > 0 and <= 20 ? "Reagiu com " + emoji : "Removeu a reação"; tipoCrm = "TEXT"; break;
            case "location":
                var loc = m.GetProperty("location");
                var lugar = string.Join(" · ", new[] { Str(loc, "name"), Str(loc, "address") }.Where(x => x.Length > 0));
                texto = "📍 Localização" + (lugar.Length > 0 ? ": " + lugar : "") + (loc.TryGetProperty("latitude", out var la) && loc.TryGetProperty("longitude", out var lo)
                    ? $" (https://maps.google.com/?q={la.GetDouble().ToString(CultureInfo.InvariantCulture)},{lo.GetDouble().ToString(CultureInfo.InvariantCulture)})" : "");
                tipoCrm = "TEXT"; break;
            case "contacts":
                var nomesCompartilhados = m.TryGetProperty("contacts", out var cs) && cs.ValueKind == JsonValueKind.Array
                    ? cs.EnumerateArray().Select(x => x.TryGetProperty("name", out var n) ? Str(n, "formatted_name") : "").Where(x => x.Length > 0) : [];
                texto = "👤 Contato compartilhado" + (nomesCompartilhados.Any() ? ": " + string.Join(", ", nomesCompartilhados) : ""); tipoCrm = "TEXT"; break;
        }
        // O que o CRM ainda não mostra (enquete, mensagem apagada, tipo novo da Meta) não vira um
        // "[TIPO: …]" cru: a frase diz onde ver.
        if (texto.Length == 0 && tipoCrm is not ("IMAGE" or "DOCUMENT" or "VIDEO" or "AUDIO")) { texto = "Mensagem de um tipo que o CRM ainda não mostra — veja no celular da clínica."; tipoCrm = "TEXT"; }
        if (texto.Length > 16000) throw new CrmException(400, "Conteúdo recebido inválido.");
        if (exibicao.Length > 100) exibicao = "";
        var nome = nomes.GetValueOrDefault(contato, "");
        return new(id, o.Sender, contato, nome.Length is > 0 and <= 200 ? nome : contato, texto, tipoCrm, em, midia, arquivo, exibicao.Length > 0 ? exibicao : null,
            Sticker: tipo == "sticker" && midia is not null);
    }

    /// <summary>
    /// O corpo do envio na Cloud API. O nosso id vai em biz_opaque_callback_data — é por ele que
    /// o status volta para a mensagem certa. Mídia vai por LINK (o endereço assinado do CRM).
    /// </summary>
    public static Dictionary<string, object?> Corpo(Conversation c, Message m)
    {
        var corpo = new Dictionary<string, object?> { ["messaging_product"] = "whatsapp", ["recipient_type"] = "individual", ["to"] = c.Contact, ["biz_opaque_callback_data"] = m.Id };
        if (m.ReplyToId is not null) corpo["context"] = new { message_id = m.ReplyToId };
        if (m.Template is { } tpl)
        {
            var componentes = new List<object>();
            if (m.TemplateDocument) componentes.Add(new { type = "header", parameters = new[] { new { type = "document", document = new { link = m.MediaUrl, filename = m.FileName } } } });
            if (tpl.Parameters.Length > 0) componentes.Add(new { type = "body", parameters = tpl.Parameters.Select(p => new { type = "text", text = p }).ToArray() });
            if (tpl.ButtonPayloads is { Length: > 0 } botoes)
                componentes.AddRange(botoes.Select((p, i) => new { type = "button", sub_type = "quick_reply", index = i.ToString(CultureInfo.InvariantCulture), parameters = new[] { new { type = "payload", payload = p } } }));
            corpo["type"] = "template";
            corpo["template"] = new { name = tpl.Name, language = new { code = tpl.Language }, components = componentes };
        }
        else if (m.Interactive is { } menu)
        {
            corpo["type"] = "interactive";
            corpo["interactive"] = menu.UsesList
                ? new { type = "list", body = new { text = menu.Body }, action = (object)new { button = "Ver opções", sections = new[] {
                    new { title = menu.SectionTitle, rows = menu.Choices.Select(x => new { id = x.Id, title = x.Title, description = x.Description }).ToArray() } } } }
                : new { type = "button", body = new { text = menu.Body }, action = (object)new { buttons = menu.Choices.Select(x => new { type = "reply", reply = new { id = x.Id, title = x.Title } }).ToArray() } };
        }
        else if (m.AttachmentId is not null)
        {
            var tipo = m.Type.ToLowerInvariant();
            var midia = new Dictionary<string, object?> { ["link"] = m.MediaUrl };
            if (tipo != "audio" && !string.IsNullOrEmpty(m.Text)) midia["caption"] = m.Text;
            if (tipo == "document") midia["filename"] = m.FileName;
            corpo["type"] = tipo; corpo[tipo] = midia;
        }
        else { corpo["type"] = "text"; corpo["text"] = new { preview_url = false, body = m.Text }; }
        return corpo;
    }
}

public sealed class MetaCloudSender(Settings settings, HttpClient client) : IMessageSender
{
    public Task<SendResult> Send(Conversation c, Message m) => Send(c, m, default);
    public async Task<SendResult> Send(Conversation c, Message m, CancellationToken ct)
    {
        if (settings.Demo) return new("simulated");
        if (settings.SendRestriction(c.Contact, c.Sender) is { } restriction) return new("failed", restriction);
        // Quando a falha é ANTES de a requisição sair (DNS, conexão recusada), a Meta nunca a
        // recebeu: repetir não duplica nada. Em 21/10/2026 o DNS da Locaweb falhou por 4 min e
        // três respostas ao paciente se perderam assim.
        for (var tentativa = 0; ; tentativa++)
        {
            var (resultado, naoSaiu) = await Tentar(c, m, ct);
            if (!naoSaiu || tentativa >= EsperasEntreTentativas.Length) return resultado;
            try { await Task.Delay(EsperasEntreTentativas[tentativa], ct); }
            catch (OperationCanceledException) { return resultado; }
        }
    }

    /// <summary>Pausas entre as tentativas que não saíram. Os testes as zeram.</summary>
    public static TimeSpan[] EsperasEntreTentativas { get; set; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    /// <summary>
    /// A requisição comprovadamente não saiu desta máquina: o nome não resolveu ou a conexão
    /// não abriu. Falha DEPOIS de conectar fica de fora — a Meta pode ter recebido.
    /// </summary>
    public static bool NaoSaiu(HttpRequestException ex) =>
        ex.HttpRequestError == HttpRequestError.NameResolutionError
        || ex.HttpRequestError == HttpRequestError.ConnectionError && ex.InnerException is System.Net.Sockets.SocketException;

    async Task<(SendResult Resultado, bool NaoSaiu)> Tentar(Conversation c, Message m, CancellationToken ct)
    {
        var o = settings.Meta;
        using var request = new HttpRequestMessage(HttpMethod.Post, o.GraphBase + o.PhoneNumberId + "/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.Token);
        request.Content = JsonContent.Create(MetaWebhooks.Corpo(c, m));
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return ((int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.RequestTimeout
                    ? new SendResult("uncertain", "Resposta inconclusiva da Meta. " + SemConfirmacao)
                    : new SendResult("failed", $"A Meta recusou o envio (HTTP {(int)response.StatusCode}){await Motivo(response, ct)}."), false);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            // Aceito pela Meta não é entregue: a entrega chega pelo webhook de status.
            return (body.RootElement.TryGetProperty("messages", out var ms) && ms.GetArrayLength() > 0
                ? new SendResult("accepted") : new SendResult("uncertain", "A Meta não devolveu o identificador da mensagem. " + SemConfirmacao), false);
        }
        catch (HttpRequestException ex) when (NaoSaiu(ex))
        { return (new("failed", "A mensagem não saiu: a internet do servidor não alcançou a Meta (rede ou DNS). Pode reenviar."), true); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        { return (new("uncertain", "A Meta não confirmou o envio a tempo. " + SemConfirmacao), false); }
    }

    /// <summary>
    /// O que fazer quando não se sabe se a Meta recebeu. Se ela recebeu, o webhook de status
    /// troca para "Entregue" sozinho; reenviar antes disso pode mandar a mensagem duas vezes.
    /// </summary>
    public const string SemConfirmacao = "Se em alguns minutos não aparecer como entregue, reenvie.";

    /// <summary>A frase da Meta (ex.: "Re-engagement message" fora da janela de 24 h) ajuda quem atende a saber o que fazer.</summary>
    static async Task<string> Motivo(HttpResponseMessage r, CancellationToken ct)
    {
        try
        {
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            return d.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var msg) && msg.GetString() is { Length: > 0 and < 300 } s ? ": " + s : "";
        }
        catch (JsonException) { return ""; }
    }
}
