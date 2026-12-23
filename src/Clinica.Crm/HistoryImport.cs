using System.Security.Claims;
using System.Globalization;
using System.Text.Json;

namespace Clinica.Crm;

/// <summary>Uma mensagem antiga do celular (webhook <c>history</c>), já com o sentido: da clínica ou do paciente.</summary>
public sealed record MensagemDoHistorico(string Id, string Contato, bool DaClinica, string Texto, string Tipo, DateTimeOffset Em,
    string? MediaUrl = null, string? Arquivo = null, bool SemMidia = false, bool Figurinha = false, bool Animada = false, string? Citada = null);

/// <summary>A mídia de uma mensagem do histórico (só a dos últimos 14 dias), que a Meta manda num webhook à parte.</summary>
public sealed record MidiaDoHistorico(string Id, string Tipo, string MediaUrl, string Texto, string? Arquivo, DateTimeOffset Em,
    bool Figurinha = false, bool Animada = false);

/// <summary>Um contato da agenda do app do celular (webhook <c>smb_app_state_sync</c>).</summary>
public sealed record ContatoDoCelular(string Telefone, string Nome, bool Removido);

/// <summary>O que um webhook de histórico ou de contatos trouxe para o número oficial (pacientes).</summary>
public sealed record LoteDoHistorico(string Sender, IReadOnlyList<MensagemDoHistorico> Mensagens, IReadOnlyList<MidiaDoHistorico> Midias,
    IReadOnlyList<ContatoDoCelular> Contatos, bool Recusado = false, int SemTelefone = 0, int Blocos = 0, int? Fase = null, int? Progresso = null)
{
    public static readonly LoteDoHistorico Vazio = new("", [], [], []);
}

/// <summary>O que a tela da gestão mostra da importação (só contagens e datas).</summary>
public sealed record ProgressoDoHistorico(bool Ligado, string Situacao, DateTimeOffset? CadastroConcluidoEm, DateTimeOffset? PrazoAte, bool PrazoVencido,
    int HorasRestantes, DateTimeOffset? ContatosPedidosEm, DateTimeOffset? HistoricoPedidoEm, int? Fase, string NomeDaFase, int? Progresso,
    int Blocos, int BlocosNaFila, int Recebidas, int Importadas, int Puladas, int Repetidas, int DaEquipe, int SemTelefone, int Erros,
    bool CelularRecusou, string? UltimaFalha, int NomesAtualizados, int MidiasGuardadas, int ConversasNovas, DateTimeOffset? AtualizadoEm, bool Completo);

/// <summary>O resultado de uma importação: só contagens (nunca o conteúdo das mensagens).</summary>
public sealed record ResultadoDaImportacao(int Importadas, int Repetidas, int ConversasNovas, int DaEquipe, int MidiasGuardadas, int NomesAtualizados);

/// <summary>
/// A IMPORTAÇÃO DO HISTÓRICO DO CELULAR (coexistência, nov/2026 — decisão do dono: importar). Depois do
/// Cadastro incorporado, em até 24 h e UMA vez só, a Meta manda pelo webhook:
/// <list type="bullet">
/// <item><c>history</c>: até 180 dias de conversas do app, em blocos (<c>history[].threads[].messages[]</c>).
/// A mensagem da clínica é a que tem <c>from</c> igual ao número da clínica; a do paciente tem <c>from</c>
/// igual ao dele (ou nenhum) e <c>from_user_id</c>. Mídia vem como <c>media_placeholder</c>, sem id; a dos
/// últimos 14 dias chega num webhook à parte (<c>value.messages[]</c>, campo ainda <c>history</c>) com o id.
/// Recusa do compartilhamento: <c>history[].errors[]</c> com o código 2593109.</item>
/// <item><c>smb_app_state_sync</c>: a agenda do app (<c>state_sync[]</c>, <c>type: contact</c>,
/// <c>action: add|remove</c>).</item>
/// </list>
/// Fonte: https://developers.facebook.com/docs/whatsapp/cloud-api/webhooks/reference/history e
/// …/reference/smb_app_state_sync.
///
/// As regras desta casa: a importação NÃO dispara nada (aviso, sino, PARAR, confirmação, IA, lembrete,
/// roteamento); grava as mensagens com a data original, marcadas "importada" (<see cref="StatusImportada"/>);
/// conversa nova nasce ENCERRADA; contato só atualiza o NOME de conversa que já existe (o telefone não é
/// identidade); repetição da Meta não duplica. Tudo atrás de <see cref="Variavel"/>: sem ela, o webhook
/// segue descartando estes campos como hoje.
/// </summary>
public static class HistoryImport
{
    /// <summary>Liga a importação. Sem ela (ou diferente de "true"), nada muda.</summary>
    public const string Variavel = "CRM_IMPORTAR_HISTORICO_CELULAR";

    /// <summary>O selo da mensagem importada (<see cref="Message.Status"/>): "importada do celular".</summary>
    public const string StatusImportada = "importada";

    /// <summary>Quem "enviou" a mensagem da clínica que veio do histórico (<see cref="Message.AgentId"/>).</summary>
    public const string AgenteCelular = "celular";

    /// <summary>Teto do corpo de UM webhook de histórico (o webhook comum aceita 1 MB; um bloco de histórico passa disso).</summary>
    public const int TetoDoCorpo = 8 * 1024 * 1024;

    /// <summary>Teto da fila: quantos webhooks de histórico esperam a importação ao mesmo tempo.</summary>
    public const int TetoDaFila = 300;

    /// <summary>Teto de mensagens de UM webhook (acima disso o lote é recusado inteiro, sem importar pela metade).</summary>
    public const int TetoDeMensagens = 20_000;

    /// <summary>A Meta só manda a mídia dos últimos 14 dias; a referência mais antiga que isso não é guardada.</summary>
    public static readonly TimeSpan JanelaDaMidia = TimeSpan.FromDays(14);

    /// <summary>O código da Meta quando o celular recusou compartilhar o histórico.</summary>
    public const int CodigoRecusa = 2593109;

    public static bool Ligado(Microsoft.Extensions.Configuration.IConfiguration config) => config[Variavel] == "true";

    /// <summary>Os campos do webhook que vão para esta importação (e não para o <c>MetaWebhooks.Parse</c>).</summary>
    public static bool EhDoHistorico(string campo) => campo is "history" or "smb_app_state_sync";

    /// <summary>
    /// O corpo do webhook traz algum campo desta importação? Lido sem guardar nada — é a porta que o webhook
    /// usa para mandar o corpo para a fila (<see cref="Store.GuardarLoteDoHistorico"/>).
    /// </summary>
    public static bool TemHistorico(JsonElement raiz)
    {
        if (raiz.ValueKind != JsonValueKind.Object) return false;
        if (raiz.TryGetProperty("history", out _)) return true; // recusa: vem sem entry/changes
        if (!raiz.TryGetProperty("entry", out var entradas) || entradas.ValueKind != JsonValueKind.Array) return false;
        foreach (var e in entradas.EnumerateArray())
            if (e.TryGetProperty("changes", out var mudancas) && mudancas.ValueKind == JsonValueKind.Array)
                foreach (var m in mudancas.EnumerateArray())
                    if (EhDoHistorico(Str(m, "field"))) return true;
        return false;
    }

    /// <summary>
    /// Lê o webhook. Só vale o que é do número OFICIAL (pacientes, <see cref="MetaCloudOptions.PhoneNumberId"/>):
    /// o histórico de outro número é ignorado inteiro. Mensagem sem telefone (só o BSUID) é contada e
    /// deixada de fora — a chave da conversa ainda é o telefone.
    /// </summary>
    public static LoteDoHistorico Ler(JsonElement raiz, MetaCloudOptions o, DateTimeOffset agora)
    {
        if (!o.Enabled || raiz.ValueKind != JsonValueKind.Object) return LoteDoHistorico.Vazio;
        var mensagens = new List<MensagemDoHistorico>(); var midias = new List<MidiaDoHistorico>(); var contatos = new List<ContatoDoCelular>();
        var recusado = false; var semTelefone = 0; var blocosLidos = 0; int? fase = null, progresso = null;

        void LerValor(JsonElement valor, string campo)
        {
            if (!valor.TryGetProperty("metadata", out var meta) || Str(meta, "phone_number_id") != o.PhoneNumberId) return;
            var numeroDaClinica = Digitos(Str(meta, "display_phone_number"));
            if (campo == "smb_app_state_sync")
            {
                if (valor.TryGetProperty("state_sync", out var itens) && itens.ValueKind == JsonValueKind.Array)
                    foreach (var i in itens.EnumerateArray())
                    {
                        if (Str(i, "type") != "contact" || !i.TryGetProperty("contact", out var c)) continue;
                        var telefone = Str(c, "phone_number");
                        if (!TelefoneValido(telefone)) { semTelefone++; continue; }
                        var nome = Str(c, "full_name") is { Length: > 0 } f ? f : Str(c, "first_name");
                        contatos.Add(new(telefone, nome.Trim(), Str(i, "action") == "remove"));
                    }
                return;
            }
            // campo "history": os blocos do histórico…
            if (valor.TryGetProperty("history", out var blocos) && blocos.ValueKind == JsonValueKind.Array)
                foreach (var bloco in blocos.EnumerateArray())
                {
                    // phase 0 = dia 0–1, 1 = dias 1–90, 2 = dias 90–180; progress 0–100 (100 = sincronização completa).
                    if (bloco.TryGetProperty("metadata", out var mb))
                    {
                        blocosLidos++;
                        var f = mb.TryGetProperty("phase", out var pf) && pf.TryGetInt32(out var nf) ? nf : (int?)null;
                        var p = mb.TryGetProperty("progress", out var pp) && pp.TryGetInt32(out var np) ? Math.Clamp(np, 0, 100) : (int?)null;
                        if (f is not null && (fase is null || f > fase || f == fase && p > progresso)) { fase = f; progresso = p; }
                    }
                    if (bloco.TryGetProperty("errors", out var erros) && erros.ValueKind == JsonValueKind.Array
                        && erros.EnumerateArray().Any(e => e.TryGetProperty("code", out var cod) && cod.TryGetInt32(out var n) && n == CodigoRecusa))
                        recusado = true;
                    if (!bloco.TryGetProperty("threads", out var conversas) || conversas.ValueKind != JsonValueKind.Array) continue;
                    foreach (var conversa in conversas.EnumerateArray())
                    {
                        var contato = conversa.TryGetProperty("context", out var ctx) ? Str(ctx, "wa_id") : "";
                        if (!TelefoneValido(contato)) contato = Str(conversa, "id");
                        if (!conversa.TryGetProperty("messages", out var lista) || lista.ValueKind != JsonValueKind.Array) continue;
                        if (!TelefoneValido(contato)) { semTelefone += lista.GetArrayLength(); continue; }
                        foreach (var m in lista.EnumerateArray())
                            if (Mensagem(m, contato, numeroDaClinica, o.Sender) is { } lida) mensagens.Add(lida);
                    }
                }
            // …e a mídia dos últimos 14 dias, que vem à parte (value.messages[], campo ainda "history").
            if (valor.TryGetProperty("messages", out var comMidia) && comMidia.ValueKind == JsonValueKind.Array)
                foreach (var m in comMidia.EnumerateArray())
                    if (Midia(m, agora) is { } midia) midias.Add(midia);
        }

        if (raiz.TryGetProperty("entry", out var entradas) && entradas.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in entradas.EnumerateArray())
                if (e.TryGetProperty("changes", out var mudancas) && mudancas.ValueKind == JsonValueKind.Array)
                    foreach (var mudanca in mudancas.EnumerateArray())
                        if (EhDoHistorico(Str(mudanca, "field")) && mudanca.TryGetProperty("value", out var valor))
                            LerValor(valor, Str(mudanca, "field"));
        }
        else if (raiz.TryGetProperty("history", out _)) LerValor(raiz, "history"); // a recusa vem sem entry/changes

        if (mensagens.Count > TetoDeMensagens) throw new CrmException(413, "Bloco de histórico grande demais.");
        return new(o.Sender, mensagens, midias, contatos, recusado, semTelefone, blocosLidos, fase, progresso);
    }

    /// <summary>O nome da fase da Meta, como a gestão lê.</summary>
    public static string NomeDaFase(int? fase) => fase switch { 0 => "Fase 1 de 3: o último dia", 1 => "Fase 2 de 3: até 90 dias", 2 => "Fase 3 de 3: de 90 a 180 dias", _ => "Ainda sem bloco" };

    /// <summary>
    /// O progresso para a tela da gestão: a fase e o percentual da Meta, os blocos (importados e na fila), as mensagens
    /// importadas de um total recebido, as puladas (repetidas, da equipe, só-BSUID), os erros e o prazo das 24 h a contar
    /// do onboarding (<see cref="NumeroOficial.ConcluidoEm"/>). Puro: as contagens vêm do <see cref="Store.ResumoDaImportacao"/>.
    /// </summary>
    public static ProgressoDoHistorico Progresso(Store.ResumoDoHistorico r, int naFila, NumeroOficial? numero, DateTimeOffset agora, bool ligado)
    {
        DateTimeOffset? prazo = numero is { ConcluidoEm: var c } && c != default ? c + CadastroIncorporado.PrazoDaSincronizacao : null;
        var puladas = r.Repetidas + r.DaEquipe + r.SemTelefone;
        var completo = r.Fase == 2 && r.Progresso == 100 && naFila == 0;
        var situacao = !ligado ? "Importação desligada nesta instalação."
            : r.CelularRecusou ? "O celular recusou compartilhar o histórico (código 2593109)."
            : completo ? "Histórico importado por completo."
            : r.Blocos > 0 || naFila > 0 ? "Importando o histórico do celular."
            : numero?.HistoricoPedidoEm is not null ? "Histórico pedido à Meta; aguardando o primeiro bloco."
            : prazo is { } p && agora > p ? "O prazo de 24 h para pedir o histórico passou."
            : "Aguardando o pedido do histórico (até 24 h depois do cadastro).";
        return new(ligado, situacao, numero?.ConcluidoEm == default ? null : numero?.ConcluidoEm, prazo, prazo is { } v && agora > v,
            prazo is { } h && agora < h ? (int)Math.Ceiling((h - agora).TotalHours) : 0, numero?.ContatosPedidosEm, numero?.HistoricoPedidoEm,
            r.Fase, NomeDaFase(r.Fase), r.Progresso, r.Blocos, naFila, r.Importadas + puladas, r.Importadas, puladas, r.Repetidas, r.DaEquipe,
            r.SemTelefone, r.Falhas + r.Recusados, r.CelularRecusou, r.UltimaFalha, r.NomesAtualizados, r.MidiasGuardadas, r.ConversasNovas, r.AtualizadoEm, completo);
    }

    /// <summary>
    /// A ÚNICA linha no Program.cs: <c>HistoryImport.Mapear(api);</c>. Só a gestão (supervisor e administrador) lê;
    /// a resposta tem só contagens e datas — nenhum telefone, nome ou texto, e nunca o token.
    /// </summary>
    public static void Mapear(RouteGroupBuilder api) =>
        api.MapGet("/historico-celular", (HttpContext ctx, Store store, Settings settings, IConfiguration config, WorkspaceStore workspace, TimeProvider relogio) =>
        {
            workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Results.Ok(Progresso(store.ResumoDaImportacao(), store.LotesNaFilaDoHistorico(), LerNumeroOficial(settings), relogio.GetUtcNow(), Ligado(config)));
        });

    /// <summary>A data do cadastro e dos pedidos (o arquivo do <see cref="CadastroIncorporado"/>); só datas saem daqui.</summary>
    public static NumeroOficial? LerNumeroOficial(Settings settings)
    {
        var arquivo = CadastroIncorporado.ArquivoAoLadoDoBanco(settings);
        try { return File.Exists(arquivo) ? JsonSerializer.Deserialize<NumeroOficial>(File.ReadAllText(arquivo), new JsonSerializerOptions(JsonSerializerDefaults.Web)) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    static MensagemDoHistorico? Mensagem(JsonElement m, string contato, string numeroDaClinica, string sender)
    {
        var id = Str(m, "id");
        if (id.Length is 0 or > 300 || !long.TryParse(Str(m, "timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch)) return null;
        var em = DateTimeOffset.FromUnixTimeSeconds(epoch);
        var de = Digitos(Str(m, "from"));
        var daClinica = de.Length > 0 && (de == numeroDaClinica || de == sender) && !m.TryGetProperty("from_user_id", out _);
        var tipo = Str(m, "type");
        if (MetaWebhooks.NaoEConteudo.Contains(tipo)) return null; // aviso de sistema da Meta: não é conversa
        string texto, tipoCrm = "TEXT"; string? midia = null, arquivo = null; var semMidia = false; var figurinha = false; var animada = false;
        // A citação, se a Meta a mandar no histórico (a doc da coexistência não a mostra; lida onde vier).
        var citada = m.TryGetProperty("context", out var contexto) && contexto.ValueKind == JsonValueKind.Object
            && Str(contexto, "id") is { Length: > 0 and <= 300 } idCitado ? idCitado : null;
        switch (tipo)
        {
            case "text": texto = m.TryGetProperty("text", out var t) ? Str(t, "body") : ""; break;
            case "image" or "document" or "video" or "audio" or "sticker" when m.TryGetProperty(tipo, out var md):
                var mediaId = Str(md, "id");
                if (mediaId.Length is > 0 and <= 100 && mediaId.All(char.IsAsciiDigit)) midia = "meta-media:" + mediaId;
                texto = Str(md, "caption"); arquivo = Str(md, "filename") is { Length: > 0 } f ? f : null;
                figurinha = tipo == "sticker";
                animada = tipo is "sticker" or "video" && md.TryGetProperty("animated", out var an) && an.ValueKind == JsonValueKind.True;
                tipoCrm = tipo == "sticker" ? "IMAGE" : tipo.ToUpperInvariant(); break;
            case "media_placeholder":
                texto = "📎 Mídia enviada pelo celular (só as dos últimos 14 dias vêm para o CRM)."; semMidia = true; break;
            default:
                texto = ""; break;
        }
        if (texto.Length == 0 && midia is null) texto = $"Mensagem de um tipo que o CRM ainda não mostra ({MetaWebhooks.NomeDoTipo(tipo)}) — veja no celular da clínica.";
        if (texto.Length > 16000) texto = texto[..16000];
        return new(id, contato, daClinica, texto, tipoCrm, em, midia, arquivo, semMidia, figurinha, animada, citada);
    }

    static MidiaDoHistorico? Midia(JsonElement m, DateTimeOffset agora)
    {
        var id = Str(m, "id"); var tipo = Str(m, "type");
        if (id.Length is 0 or > 300 || tipo is not ("image" or "document" or "video" or "audio" or "sticker") || !m.TryGetProperty(tipo, out var md)
            || !long.TryParse(Str(m, "timestamp"), NumberStyles.None, CultureInfo.InvariantCulture, out var epoch)) return null;
        var em = DateTimeOffset.FromUnixTimeSeconds(epoch);
        if (em < agora - JanelaDaMidia) return null; // mais antiga que 14 dias: a Meta não guarda; o CRM também não
        var mediaId = Str(md, "id");
        if (mediaId.Length is 0 or > 100 || !mediaId.All(char.IsAsciiDigit)) return null;
        return new(id, tipo == "sticker" ? "IMAGE" : tipo.ToUpperInvariant(), "meta-media:" + mediaId, Str(md, "caption"),
            Str(md, "filename") is { Length: > 0 } f ? f : null, em, tipo == "sticker",
            tipo is "sticker" or "video" && md.TryGetProperty("animated", out var an) && an.ValueKind == JsonValueKind.True);
    }

    static bool TelefoneValido(string s) => s.Length is >= 10 and <= 15 && s.All(char.IsAsciiDigit);
    static string Digitos(string s) => new(s.Where(char.IsAsciiDigit).ToArray());
    static string Str(JsonElement e, string nome) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

/// <summary>
/// A FILA DO HISTÓRICO: o webhook guarda o corpo (<see cref="Store.GuardarLoteDoHistorico"/>) e responde
/// à Meta na hora; este serviço importa em segundo plano, um lote por vez. A fila mora no banco — a Meta
/// manda o histórico UMA vez só, e um reinício no meio não pode perdê-lo.
///
/// A EQUIPE (nov/2026, correção do dono: médicos e pacientes no MESMO número oficial): antes de cada lote,
/// os números da equipe são lidos da ponte do Clinica. A conversa do celular com um médico não vira conversa
/// de paciente nem entra na caixa de entrada. Com a ponte configurada e sem resposta, o lote ESPERA na fila
/// (importar sem o filtro jogaria a conversa de um médico na caixa da recepção).
/// </summary>
public sealed class HistoryImportWorker(Store store, Settings settings, IClinicConnector clinic, ILogger<HistoryImportWorker> log) : BackgroundService
{
    public static readonly TimeSpan Intervalo = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { while (await ProcessarUmAsync(ct)) { } }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { log.LogWarning("Importação do histórico do celular falhou: {Tipo}", e.GetType().Name); }
            await Task.Delay(Intervalo, ct);
        }
    }

    /// <summary>Importa o próximo lote da fila. Falso quando a fila está vazia ou a lista da equipe não pôde ser lida.</summary>
    public async Task<bool> ProcessarUmAsync(CancellationToken ct = default)
    {
        if (store.ProximoLoteDoHistorico() is not { } proximo) return false;
        HashSet<string> equipe = [];
        if (clinic.Configured)
        {
            try { equipe = (await clinic.StaffNumbers(ct)).Phones.Select(StaffPhone.Key).OfType<string>().ToHashSet(); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning("Histórico do celular aguardando: a lista da equipe não veio da ponte ({Tipo}).", e.GetType().Name);
                return false;
            }
        }
        try
        {
            using var doc = JsonDocument.Parse(proximo.Corpo);
            var lote = HistoryImport.Ler(doc.RootElement, settings.Meta, DateTimeOffset.UtcNow);
            var r = store.ImportarHistorico(lote, contato => StaffPhone.Key(contato) is { } k && equipe.Contains(k));
            // Só contagens no log: nenhum telefone, nome ou texto.
            log.LogInformation("Histórico do celular: {Importadas} importadas, {Repetidas} repetidas, {Novas} conversas novas, {Equipe} da equipe, {Nomes} nomes atualizados.",
                r.Importadas, r.Repetidas, r.ConversasNovas, r.DaEquipe, r.NomesAtualizados);
        }
        catch (Exception e) when (e is JsonException or CrmException)
        {
            store.RegistrarFalhaDoHistorico(e is CrmException c ? c.Message : "Corpo do histórico ilegível.");
        }
        store.ApagarLoteDoHistorico(proximo.Id);
        return true;
    }
}
