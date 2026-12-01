using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Clinica.Crm;

/// <summary>
/// A API OFICIAL do WhatsApp direto da Meta (Cloud API), o único provedor de WhatsApp do CRM
/// (nov/2026: a Infobip saiu). As variáveis META_WA_* ligam o canal.
///
/// O que decide o desenho: a Meta gera o id dela (wamid), não aceita o nosso. Para o relatório de entrega casar com a mensagem certa, o nosso id viaja em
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
    /// exigidas: um erro de digitação não pode desligar o canal em silêncio.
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
                        if (ct.TryGetProperty("profile", out var p))
                        {
                            if (Str(ct, "wa_id") is { Length: > 0 } wa) nomes[wa] = Str(p, "name");
                            if (Str(ct, "user_id") is { Length: > 0 } uid) nomes[uid] = Str(p, "name");
                        }
                if (value.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
                    foreach (var m in msgs.EnumerateArray())
                        // Edição e apagar (coexistência, nov/2026) não são mensagem nova: ParseCoexistencia os lê.
                        // Aviso de sistema da Meta não é conversa (NaoEConteudo): sai do lote, só o TIPO vai ao log.
                        if (Str(m, "type") is not ("edit" or "revoke") && !Descartar(m)) mensagens.Add(Mensagem(m, o, nomes));
                if (value.TryGetProperty("statuses", out var sts) && sts.ValueKind == JsonValueKind.Array)
                    foreach (var s in sts.EnumerateArray())
                    {
                        var nosso = Str(s, "biz_opaque_callback_data");
                        // "sent" = a Meta aceitou e mandou (✓): é o que confirma o envio cuja resposta HTTP se perdeu (dez/2026).
                        var estado = Str(s, "status") switch { "sent" => "accepted", "delivered" => "delivered", "read" => "seen", "failed" => "failed", _ => "" };
                        var wamid = Str(s, "id") is { Length: > 0 and <= 300 } w ? w : null;
                        // Sem o nosso id, o recibo segue só com o wamid: o Store acha a mensagem pelo wamid guardado.
                        if (estado != "" && (nosso.Length is > 0 and <= 300 || wamid is not null))
                            relatorios.Add(new(nosso.Length is > 0 and <= 300 ? nosso : "", estado, estado == "failed" ? MotivoDaFalha(s) : null, wamid));
                    }
            }
        }
        if (mensagens.Count + relatorios.Count > 200) throw new CrmException(400, "Lote grande demais.");
        return (mensagens, relatorios);
    }

    /// <summary>
    /// COEXISTÊNCIA (nov/2026: o número oficial no app do celular E na Cloud API). Duas leituras que o
    /// <see cref="Parse"/> não faz:
    /// <list type="bullet">
    /// <item><b>Ecos</b> (<c>smb_message_echoes</c>, <c>value.message_echoes[]</c>): o que a recepção mandou
    /// PELO APP DO CELULAR. <c>from</c> é a clínica e <c>to</c> é o paciente (ou <c>to_user_id</c>, BSUID).
    /// Viram mensagem de SAÍDA "pelo celular" — nunca entrada.</item>
    /// <item><b>Edição e apagar</b> (tipos <c>edit</c>/<c>revoke</c>, no eco ou em <c>messages</c>): o id
    /// original em <c>edit.original_message_id</c>/<c>revoke.original_message_id</c> (ou <c>context.id</c>) e
    /// o texto novo em <c>edit.message.text.body</c> (ou <c>edit.text.body</c>). Leitura defensiva: o formato
    /// campo a campo não estava no material da pesquisa de 23/11 — o que não casar é ignorado, nunca vira
    /// mensagem de paciente.</item>
    /// </list>
    /// Só o número configurado (o mesmo filtro de <c>phone_number_id</c> do <see cref="Parse"/>).
    /// </summary>
    public static (List<Incoming> Ecos, List<AlteracaoNoWhatsApp> Alteracoes) ParseCoexistencia(JsonElement root, MetaCloudOptions o)
    {
        var ecos = new List<Incoming>(); var alteracoes = new List<AlteracaoNoWhatsApp>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array) return (ecos, alteracoes);
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) continue;
            foreach (var change in changes.EnumerateArray())
            {
                var campo = Str(change, "field");
                if (campo is not ("messages" or "smb_message_echoes") || !change.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object) continue;
                var metadata = value.TryGetProperty("metadata", out var md) ? md : default;
                if (metadata.ValueKind != JsonValueKind.Object || Str(metadata, "phone_number_id") != o.PhoneNumberId) continue;
                var eco = campo == "smb_message_echoes";
                if (!value.TryGetProperty(eco ? "message_echoes" : "messages", out var lista) || lista.ValueKind != JsonValueKind.Array) continue;
                foreach (var m in lista.EnumerateArray())
                {
                    var tipo = Str(m, "type");
                    if (tipo is "edit" or "revoke")
                    {
                        if (Alteracao(m, o, eco) is { } a) alteracoes.Add(a);
                    }
                    else if (eco && !Descartar(m)) ecos.Add(Mensagem(m, o, [], Str(m, "to")));
                }
            }
        }
        if (ecos.Count + alteracoes.Count > 200) throw new CrmException(400, "Lote grande demais.");
        return (ecos, alteracoes);
    }

    static AlteracaoNoWhatsApp? Alteracao(JsonElement m, MetaCloudOptions o, bool eco)
    {
        var tipo = Str(m, "type");
        var corpo = m.TryGetProperty(tipo, out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
        var original = corpo.ValueKind == JsonValueKind.Object ? Str(corpo, "original_message_id") : "";
        if (original.Length == 0 && m.TryGetProperty("context", out var ctx) && ctx.ValueKind == JsonValueKind.Object) original = Str(ctx, "id");
        var contato = Str(m, eco ? "to" : "from");
        if (contato.Length == 0 && Str(m, eco ? "to_user_id" : "from_user_id") is { } u && Bsuid.Valido(u)) contato = u;
        if (original.Length is 0 or > 300 || contato.Length is 0 or > 80 || !(contato.All(char.IsAsciiDigit) || Bsuid.Valido(contato))) return null;
        var em = long.TryParse(Str(m, "timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch) ? DateTimeOffset.FromUnixTimeSeconds(epoch) : DateTimeOffset.UtcNow;
        string? texto = null;
        if (tipo == "edit" && corpo.ValueKind == JsonValueKind.Object)
        {
            var nova = corpo.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object ? msg : corpo;
            texto = nova.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "body") : null;
            if (texto is { Length: > 16000 }) return null;
        }
        return new(o.Sender, contato, original, texto, tipo == "revoke", em, eco);
    }

    /// <summary>
    /// Os avisos da Meta que NÃO são conteúdo de conversa: o paciente abriu a conversa pela primeira vez
    /// (<c>request_welcome</c>), aviso de sistema (<c>system</c>: trocou de número etc.) e o liga/desliga das mensagens
    /// temporárias (<c>ephemeral</c>). Não viram mensagem (nem acendem "precisa responder"); só o tipo vai ao log.
    /// </summary>
    public static readonly IReadOnlySet<string> NaoEConteudo = new HashSet<string> { "request_welcome", "system", "ephemeral" };

    /// <summary>Quem quer saber dos tipos que o CRM não mostra (o Program liga ao log). Recebe SÓ o nome do tipo.</summary>
    public static Action<string>? AoTipoNaoMostrado { get; set; }

    static void TipoNaoMostrado(string tipo) { try { AoTipoNaoMostrado?.Invoke(tipo); } catch { /* o log não derruba o webhook */ } }

    static bool Descartar(JsonElement m)
    {
        var tipo = Str(m, "type");
        if (!NaoEConteudo.Contains(tipo)) return false;
        TipoNaoMostrado(tipo + " (descartado)");
        return true;
    }

    /// <summary>O nome do tipo como a Meta mandou, só letras, números e _ (até 30): nunca conteúdo.</summary>
    public static string NomeDoTipo(string tipo)
    {
        var limpo = new string((tipo ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(30).ToArray());
        return limpo.Length > 0 ? limpo : "sem tipo";
    }

    static string CodigoDoErro(JsonElement m) =>
        m.TryGetProperty("errors", out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0
        && e[0].TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? $" (código {n})" : "";

    static Incoming Mensagem(JsonElement m, MetaCloudOptions o, Dictionary<string, string> nomes, string? contatoDoEco = null)
    {
        var id = Str(m, "id"); var tipo = Str(m, "type");
        // BSUID (nov/2026): a Meta pode mandar a mensagem SEM o telefone, só com o id do usuário
        // (from_user_id; no eco, to_user_id). Aí o BSUID é a chave da conversa até o telefone aparecer.
        var bsuid = Str(m, contatoDoEco is null ? "from_user_id" : "to_user_id");
        var contato = contatoDoEco ?? Str(m, "from");
        if (contato.Length == 0 && Bsuid.Valido(bsuid)) contato = bsuid;
        if (id.Length is 0 or > 300 || contato.Length is 0 or > 80 || !(contato.All(char.IsAsciiDigit) && contato.Length <= 30 || Bsuid.Valido(contato))
            || !long.TryParse(Str(m, "timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch))
            throw new CrmException(400, "Mensagem recebida com campos inválidos.");
        var em = DateTimeOffset.FromUnixTimeSeconds(epoch);
        if (em > DateTimeOffset.UtcNow.AddMinutes(5)) throw new CrmException(400, "Mensagem com data futura.");
        string texto = "", tipoCrm = tipo.ToUpperInvariant(), exibicao = "";
        string? midia = null, arquivo = null, reagida = null; var emojiDaReacao = ""; var animada = false;
        // A resposta citando uma mensagem: context.id é o wamid da citada (encaminhada não tem id e não é citação).
        var citada = m.TryGetProperty("context", out var contexto) && contexto.ValueKind == JsonValueKind.Object
            && Str(contexto, "id") is { Length: > 0 and <= 300 } idCitado ? idCitado : null;
        switch (tipo)
        {
            case "text": texto = m.TryGetProperty("text", out var t) ? Str(t, "body") : ""; tipoCrm = "TEXT"; break;
            case "button": // resposta a botão de MODELO: o payload é o que o fluxo reconhece
                var b = m.GetProperty("button"); texto = Str(b, "payload"); exibicao = Str(b, "text"); tipoCrm = "TEXT"; break;
            case "interactive":
                var i = m.GetProperty("interactive");
                var r = i.TryGetProperty("button_reply", out var br) ? br : i.TryGetProperty("list_reply", out var lr) ? lr : default;
                if (r.ValueKind == JsonValueKind.Object) { texto = Str(r, "id"); exibicao = Str(r, "title"); }
                // Resposta a um formulário (WhatsApp Flows, nfm_reply): o CRM não guarda o conteúdo do formulário.
                else if (i.TryGetProperty("nfm_reply", out _)) texto = "📝 Formulário do WhatsApp respondido — veja as respostas no celular da clínica.";
                tipoCrm = "TEXT"; break;
            case "unsupported":
                // A Meta não entrega este conteúdo pela API (enquete, visualização única, mensagem só do app…): o
                // paciente mandou ALGO, então fica na conversa — com o NOME do caso quando a Meta diz qual é
                // (MensagemNaoSuportada) e os metadados da Meta no log (nunca o conteúdo nem o telefone).
                var naoSuportada = MensagemNaoSuportada.Ler(m);
                texto = naoSuportada.Frase;
                TipoNaoMostrado("unsupported" + naoSuportada.ParaOLog);
                tipoCrm = "TEXT"; break;
            case "image" or "document" or "video" or "audio" or "sticker":
                var md = m.GetProperty(tipo);
                var mediaId = Str(md, "id");
                if (mediaId.Length is > 0 and <= 100 && mediaId.All(char.IsAsciiDigit)) midia = "meta-media:" + mediaId;
                texto = Str(md, "caption"); arquivo = Str(md, "filename") is { Length: > 0 } f ? f : null;
                // A figurinha animada e o GIF: a Meta marca com "animated" (figurinha) — lido onde vier, sem inventar.
                animada = tipo is "sticker" or "video" && md.TryGetProperty("animated", out var an) && an.ValueKind == JsonValueKind.True;
                tipoCrm = tipo == "sticker" ? "IMAGE" : tipoCrm; break;
            case "reaction": // o paciente reagiu a uma mensagem com um emoji; SEM o campo emoji = tirou a reação (doc da Meta)
                var emoji = m.TryGetProperty("reaction", out var re) ? Str(re, "emoji") : "";
                if (emoji.Length > 20) emoji = "";
                reagida = re.ValueKind == JsonValueKind.Object && Str(re, "message_id") is { Length: > 0 and <= 300 } alvo ? alvo : null; emojiDaReacao = emoji;
                texto = emoji.Length > 0 ? "Reagiu com " + emoji : "Removeu a reação"; tipoCrm = "TEXT"; break;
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
        if (texto.Length == 0 && tipoCrm is not ("IMAGE" or "DOCUMENT" or "VIDEO" or "AUDIO"))
        {
            // O TIPO (nunca o conteúdo) vai ao log e à frase, para dar nome ao caso na próxima vez.
            var nomeDoTipo = NomeDoTipo(tipo);
            TipoNaoMostrado(nomeDoTipo);
            texto = $"Mensagem de um tipo que o CRM ainda não mostra ({nomeDoTipo}) — veja no celular da clínica."; tipoCrm = "TEXT";
        }
        if (texto.Length > 16000) throw new CrmException(400, "Conteúdo recebido inválido.");
        if (exibicao.Length > 100) exibicao = "";
        var nome = nomes.GetValueOrDefault(contato, "");
        return new(id, o.Sender, contato, nome.Length is > 0 and <= 200 ? nome : contato, texto, tipoCrm, em, midia, arquivo, exibicao.Length > 0 ? exibicao : null,
            Sticker: tipo == "sticker" && midia is not null) { UserId = Bsuid.Valido(bsuid) ? bsuid : null, ReactionTo = reagida, ReactionEmoji = emojiDaReacao,
            ReplyTo = tipo == "reaction" ? null : citada, Animated = animada && midia is not null,
            // O anúncio só vem na mensagem do PACIENTE (o eco é da clínica).
            Anuncio = contatoDoEco is null ? OrigemDoAnuncio.Ler(m, em, id) : null };
    }

    /// <summary>
    /// O corpo do envio na Cloud API. O nosso id vai em biz_opaque_callback_data — é por ele que
    /// o status volta para a mensagem certa. Mídia vai por LINK (o endereço assinado do CRM).
    /// </summary>
    /// <summary>O Type de uma reação enviada pela clínica (não vira mensagem na conversa: vira <see cref="Message.Reactions"/>).</summary>
    public const string TipoReacao = "REACTION";

    /// <summary>O id da mensagem no WhatsApp: o wamid guardado (enviada) ou o próprio id (recebida, que já é o wamid).</summary>
    public static string IdNaMeta(Conversation c, string id) =>
        c.Messages.FirstOrDefault(x => x.Id == id) is { } alvo ? alvo.ProviderId ?? alvo.Id : id;

    /// <summary>
    /// O "digitando…" para o paciente (doc "Typing indicators"): marca como LIDA a mensagem dele e mostra o indicador por até
    /// 25 s ou até a resposta sair. Só vale com o id de uma mensagem RECEBIDA.
    /// </summary>
    public static Dictionary<string, object?> CorpoDoDigitando(string wamidRecebida) => new()
    {
        ["messaging_product"] = "whatsapp", ["status"] = "read", ["message_id"] = wamidRecebida,
        ["typing_indicator"] = new { type = "text" },
    };

    public static Dictionary<string, object?> Corpo(Conversation c, Message m)
    {
        var corpo = new Dictionary<string, object?> { ["messaging_product"] = "whatsapp", ["recipient_type"] = "individual", ["biz_opaque_callback_data"] = m.Id };
        // Conversa sem telefone (BSUID): a Meta recebe o destino em "recipient", não em "to".
        if (Bsuid.Valido(c.Contact)) corpo["recipient"] = c.Contact; else corpo["to"] = c.Contact;
        // A citação aponta o id da META: na recebida é o próprio Id; na enviada, o wamid guardado (sem ele, a Meta não acha).
        if (m.ReplyToId is not null && m.Type != TipoReacao) corpo["context"] = new { message_id = IdNaMeta(c, m.ReplyToId) };
        if (m.Type == TipoReacao)
        {
            // Reação (doc "Reaction messages"): reaction.message_id é o wamid da mensagem reagida; emoji vazio tira a reação.
            corpo["type"] = "reaction";
            corpo["reaction"] = new { message_id = IdNaMeta(c, m.ReplyToId ?? ""), emoji = m.Text };
            return corpo;
        }
        if (m.Type == "LOCATION" && m.Location is { } local)
        {
            // Localização (doc "Location messages"): latitude e longitude obrigatórias, nome e endereço opcionais.
            corpo["type"] = "location";
            corpo["location"] = new { latitude = local.Latitude.ToString(CultureInfo.InvariantCulture), longitude = local.Longitude.ToString(CultureInfo.InvariantCulture), name = local.Name, address = local.Address };
            return corpo;
        }
        if (m.Type == "CONTACTS" && m.SharedContact is { } k)
        {
            // Contatos (doc "Contacts messages"): name.formatted_name é o único obrigatório; com wa_id o cartão mostra "Conversar".
            corpo["type"] = "contacts";
            var partes = k.Name.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            corpo["contacts"] = new[] { new {
                name = new { formatted_name = k.Name, first_name = partes.ElementAtOrDefault(0) ?? k.Name, last_name = partes.ElementAtOrDefault(1) ?? "" },
                phones = new[] { new { phone = "+" + k.Phone, type = "WORK", wa_id = k.Phone } },
                org = new { company = "", title = k.Role } } };
            return corpo;
        }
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

    /// <summary>
    /// Mostra "digitando…" ao paciente (e marca a mensagem dele como lida). Uma tentativa, sem repetir: se falhar, o paciente só
    /// não vê o indicador. Devolve se a Meta aceitou. Em demonstração não chama ninguém.
    /// </summary>
    public async Task<bool> Digitando(string wamidRecebida, CancellationToken ct = default)
    {
        if (settings.Demo || !settings.Meta.Enabled || string.IsNullOrEmpty(wamidRecebida)) return false;
        var o = settings.Meta;
        using var request = new HttpRequestMessage(HttpMethod.Post, o.GraphBase + o.PhoneNumberId + "/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.Token);
        request.Content = JsonContent.Create(MetaWebhooks.CorpoDoDigitando(wamidRecebida));
        try { using var r = await client.SendAsync(request, ct); return r.IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return false; }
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
            return (body.RootElement.TryGetProperty("messages", out var ms) && ms.ValueKind == JsonValueKind.Array && ms.GetArrayLength() > 0
                ? new SendResult("accepted", null, ms[0].TryGetProperty("id", out var wid) && wid.GetString() is { Length: > 0 and <= 300 } w ? w : null)
                : new SendResult("uncertain", "A Meta não devolveu o identificador da mensagem. " + SemConfirmacao), false);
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

/// <summary>
/// O BSUID (business-scoped user ID, Meta, abr/2026): o id do usuário no escopo do portfólio, que pode
/// chegar SEM o telefone (quem adotou nome de usuário e não falou com a clínica nos últimos 30 dias).
/// Formato "US.1349…" (duas letras maiúsculas do país, ponto, alfanumérico).
/// </summary>
public static class Bsuid
{
    public static bool Valido(string? valor)
        => valor is { Length: >= 4 and <= 80 } v && char.IsAsciiLetterUpper(v[0]) && char.IsAsciiLetterUpper(v[1]) && v[2] == '.'
           && v[3..].All(char.IsAsciiLetterOrDigit);
}
