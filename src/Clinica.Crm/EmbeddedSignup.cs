using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace Clinica.Crm;

/// <summary>
/// Cadastro incorporado PRÓPRIO, em COEXISTÊNCIA (número oficial no app WhatsApp Business do celular e na Cloud API).
/// Existe para o caso de o "Gerar link" hospedado pela Meta não oferecer "conectar o app": a página hospedada
/// "cannot be customized" e não cita coexistência (regras: Shared/Clinica/whatsapp/coexistencia-regras-meta.md).
///
/// Desligado = sem META_ES_APP_ID e META_ES_CONFIG_ID. Basta um preenchido para o outro ser exigido (a regra do
/// CRM: um erro de digitação não desliga em silêncio). Depende do WhatsApp da Meta ligado (META_WA_*), porque o
/// segredo do app (client_secret) e a versão da Graph vêm de lá.
///
/// O que a rota de retorno faz, nesta ordem, e o que ela NÃO faz:
/// 1. troca o <c>code</c> (vale 5 minutos) pelo token da empresa: GET /oauth/access_token;
/// 2. assina o app na conta (WABA) nova: POST /{waba}/subscribed_apps. Os CAMPOS do webhook (messages,
///    smb_message_echoes, history, smb_app_state_sync, account_update) são assinados no painel do app, não por
///    esta chamada; a página lista quais conferir;
/// 3. confere o número: GET /{phone}?fields=display_phone_number,is_on_biz_app,platform_type;
/// 4. NÃO chama /register: "skip the phone number registration step, as the number is already registered";
/// 5. grava WABA, número e o token CIFRADO (proteção de dados do CRM) em numero-oficial.json, ao lado do banco.
///    O token nunca vai para log, resposta nem tela.
/// </summary>
public sealed record CadastroIncorporadoOpcoes(bool Ligado, string AppId, string ConfigId, string? Pendencia)
{
    public static CadastroIncorporadoOpcoes Ler(IConfiguration config, MetaCloudOptions meta)
    {
        var app = config["META_ES_APP_ID"] ?? ""; var cfg = config["META_ES_CONFIG_ID"] ?? "";
        if (app.Length == 0 && cfg.Length == 0) return new(false, "", "", null);
        if (app.Length == 0 || cfg.Length == 0)
            return new(false, app, cfg, "Cadastro incorporado pela metade: configure META_ES_APP_ID e META_ES_CONFIG_ID.");
        if (!app.All(char.IsAsciiDigit) || !cfg.All(char.IsAsciiDigit))
            return new(false, app, cfg, "META_ES_APP_ID e META_ES_CONFIG_ID são só dígitos (painel do app › Cadastro incorporado › Configurações).");
        if (!meta.Enabled)
            return new(false, app, cfg, "Ligue antes o WhatsApp da Meta (META_WA_*): o segredo do app e a versão da Graph vêm de lá.");
        return new(true, app, cfg, null);
    }
}

/// <summary>O que o cadastro deixou gravado. Sem o token em claro: <see cref="TokenCifrado"/> só abre com a chave do CRM.</summary>
public sealed record NumeroOficial
{
    public string WabaId { get; init; } = "";
    public string PhoneNumberId { get; init; } = "";
    public string Numero { get; init; } = "";
    public bool EmCoexistencia { get; init; }
    public string PlataformaInformada { get; init; } = "";
    public DateTimeOffset ConcluidoEm { get; init; }
    public string Por { get; init; } = "";
    [JsonInclude] public string TokenCifrado { get; init; } = "";
    public DateTimeOffset? ContatosPedidosEm { get; init; }
    public DateTimeOffset? HistoricoPedidoEm { get; init; }
}

/// <summary>Uma resposta da Graph que o CRM não aceitou. A mensagem é para a tela: nunca leva o token.</summary>
public sealed class FalhaNaMeta(string mensagem) : Exception(mensagem);

public sealed class CadastroIncorporado(MetaCloudOptions meta, HttpClient http, IDataProtectionProvider protecao, TimeProvider relogio, string arquivo)
{
    const string Proposito = "Clinica.Crm.NumeroOficial.v1";
    public static readonly TimeSpan PrazoDaSincronizacao = TimeSpan.FromHours(24);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Os campos do webhook que a coexistência pede (assinados no painel do app). A página mostra esta lista.</summary>
    public static readonly string[] CamposDoWebhook = ["messages", "smb_message_echoes", "history", "smb_app_state_sync", "account_update"];

    public static string ArquivoAoLadoDoBanco(Settings settings) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings.Database))!, "numero-oficial.json");

    public NumeroOficial? Lido()
    {
        if (!File.Exists(arquivo)) return null;
        return JsonSerializer.Deserialize<NumeroOficial>(File.ReadAllText(arquivo), Json);
    }

    /// <summary>O token da empresa, para quem precisar chamar a Graph com ele. Não exposto em rota nenhuma.</summary>
    public string? TokenDoNumeroOficial() =>
        Lido() is { TokenCifrado.Length: > 0 } n ? protecao.CreateProtector(Proposito).Unprotect(n.TokenCifrado) : null;

    public async Task<NumeroOficial> ConcluirAsync(string code, string wabaId, string phoneNumberId, string actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 2048) throw new CrmException(400, "O cadastro não devolveu o código. Refaça pelo botão.");
        if (!SoDigitos(wabaId) || !SoDigitos(phoneNumberId)) throw new CrmException(400, "A Meta não devolveu a conta e o número do WhatsApp. Refaça pelo botão.");

        var token = await TrocarCodeAsync(code, ct);
        await AssinarAsync(wabaId, token, ct);
        var (numero, noApp, plataforma) = await ConferirNumeroAsync(phoneNumberId, token, ct);

        var gravado = new NumeroOficial
        {
            WabaId = wabaId, PhoneNumberId = phoneNumberId, Numero = numero,
            EmCoexistencia = noApp && plataforma == "CLOUD_API", PlataformaInformada = plataforma,
            ConcluidoEm = relogio.GetUtcNow(), Por = actor,
            TokenCifrado = protecao.CreateProtector(Proposito).Protect(token),
        };
        Gravar(gravado);
        return gravado;
    }

    /// <summary>
    /// Pede à Meta os contatos e depois o histórico do celular (POST /{phone}/smb_app_data). Cada um roda UMA vez,
    /// nas 24 h depois do cadastro; depois disso, só desligando a coexistência e refazendo o cadastro.
    /// O que chega volta pelos webhooks smb_app_state_sync e history (importação: HistoryImport.cs).
    /// </summary>
    public async Task<NumeroOficial> PedirSincronizacaoAsync(CancellationToken ct = default)
    {
        var n = Lido() ?? throw new CrmException(409, "Faça o cadastro do número oficial antes.");
        if (relogio.GetUtcNow() - n.ConcluidoEm > PrazoDaSincronizacao)
            throw new CrmException(409, "Passaram as 24 horas do cadastro: a Meta não sincroniza mais. Só desligando a coexistência no celular e refazendo o cadastro.");
        var token = TokenDoNumeroOficial() ?? throw new CrmException(409, "O token do cadastro não está gravado. Refaça o cadastro.");
        if (n.ContatosPedidosEm is null)
        {
            await PostarAsync(n.PhoneNumberId + "/smb_app_data", token, new { messaging_product = "whatsapp", sync_type = "smb_app_state_sync" }, "pedir os contatos", ct);
            n = n with { ContatosPedidosEm = relogio.GetUtcNow() };
            Gravar(n);
        }
        if (n.HistoricoPedidoEm is null)
        {
            await PostarAsync(n.PhoneNumberId + "/smb_app_data", token, new { messaging_product = "whatsapp", sync_type = "history" }, "pedir o histórico", ct);
            n = n with { HistoricoPedidoEm = relogio.GetUtcNow() };
            Gravar(n);
        }
        return n;
    }

    async Task<string> TrocarCodeAsync(string code, CancellationToken ct)
    {
        // A Meta aceita o code do SDK sem redirect_uri. O segredo vai na consulta, servidor a servidor, nunca ao navegador.
        var url = meta.GraphBase + "oauth/access_token?client_id=" + Uri.EscapeDataString(AppId) +
                  "&client_secret=" + Uri.EscapeDataString(meta.AppSecret) + "&code=" + Uri.EscapeDataString(code);
        using var resposta = await EnviarAsync(new HttpRequestMessage(HttpMethod.Get, url), "trocar o código pelo token", ct);
        using var json = await LerAsync(resposta, "trocar o código pelo token (o código vale 5 minutos: se demorou, refaça)", ct);
        return json.RootElement.TryGetProperty("access_token", out var t) && t.GetString() is { Length: > 0 } token
            ? token : throw new FalhaNaMeta("A Meta não devolveu o token. Refaça o cadastro.");
    }

    public string AppId { get; init; } = "";

    Task AssinarAsync(string wabaId, string token, CancellationToken ct) =>
        PostarAsync(wabaId + "/subscribed_apps", token, null, "assinar o CRM na conta do WhatsApp", ct);

    async Task<(string Numero, bool NoApp, string Plataforma)> ConferirNumeroAsync(string phoneNumberId, string token, CancellationToken ct)
    {
        var pedido = new HttpRequestMessage(HttpMethod.Get, meta.GraphBase + phoneNumberId + "?fields=display_phone_number,is_on_biz_app,platform_type");
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resposta = await EnviarAsync(pedido, "conferir o número", ct);
        using var json = await LerAsync(resposta, "conferir o número", ct);
        var r = json.RootElement;
        var numero = r.TryGetProperty("display_phone_number", out var d) ? new string((d.GetString() ?? "").Where(char.IsAsciiDigit).ToArray()) : "";
        var noApp = r.TryGetProperty("is_on_biz_app", out var b) && b.ValueKind == JsonValueKind.True;
        var plataforma = r.TryGetProperty("platform_type", out var p) ? p.GetString() ?? "" : "";
        return (numero, noApp, plataforma);
    }

    async Task PostarAsync(string caminho, string token, object? corpo, string oque, CancellationToken ct)
    {
        var pedido = new HttpRequestMessage(HttpMethod.Post, meta.GraphBase + caminho);
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (corpo is not null) pedido.Content = new StringContent(JsonSerializer.Serialize(corpo), Encoding.UTF8, "application/json");
        using var resposta = await EnviarAsync(pedido, oque, ct);
        using var _ = await LerAsync(resposta, oque, ct);
    }

    async Task<HttpResponseMessage> EnviarAsync(HttpRequestMessage pedido, string oque, CancellationToken ct)
    {
        using (pedido)
        {
            try { return await http.SendAsync(pedido, ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            { throw new FalhaNaMeta($"A Meta não respondeu ao {oque}. Não se sabe se a operação valeu: confira no Gerenciador do WhatsApp antes de repetir."); }
        }
    }

    static async Task<JsonDocument> LerAsync(HttpResponseMessage resposta, string oque, CancellationToken ct)
    {
        var texto = await resposta.Content.ReadAsStringAsync(ct);
        JsonDocument? json = null;
        try { json = JsonDocument.Parse(texto.Length == 0 ? "{}" : texto); } catch (JsonException) { }
        if (resposta.IsSuccessStatusCode && json is not null) return json;
        var motivo = json is not null && json.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() : null;
        json?.Dispose();
        // A mensagem da Meta não traz token; a URL (que leva o segredo) nunca entra aqui.
        throw new FalhaNaMeta($"A Meta recusou {oque} (HTTP {(int)resposta.StatusCode})" + (motivo is { Length: > 0 } ? ": " + motivo : "."));
    }

    void Gravar(NumeroOficial n)
    {
        var temporario = arquivo + ".tmp";
        File.WriteAllText(temporario, JsonSerializer.Serialize(n, Json));
        File.Move(temporario, arquivo, overwrite: true);
    }

    static bool SoDigitos(string s) => s is { Length: > 0 and <= 32 } && s.All(char.IsAsciiDigit);

    /// <summary>
    /// A ÚNICA linha no Program.cs: <c>CadastroIncorporado.Mapear(app, api);</c>, depois do filtro do grupo /api
    /// (que já confere sessão e antiforgery). Tudo aqui é só para supervisor e administrador.
    /// </summary>
    public static void Mapear(WebApplication app, RouteGroupBuilder api)
    {
        CadastroIncorporadoOpcoes Opcoes(IServiceProvider s) => CadastroIncorporadoOpcoes.Ler(s.GetRequiredService<IConfiguration>(), s.GetRequiredService<Settings>().Meta);
        CadastroIncorporado Servico(IServiceProvider s, CadastroIncorporadoOpcoes o)
        {
            var settings = s.GetRequiredService<Settings>();
            return new(settings.Meta, s.GetRequiredService<IHttpClientFactory>().CreateClient("meta-cadastro"), s.GetRequiredService<IDataProtectionProvider>(),
                s.GetRequiredService<TimeProvider>(), ArquivoAoLadoDoBanco(settings)) { AppId = o.AppId };
        }
        string Gestor(HttpContext ctx)
        {
            var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
            ctx.RequestServices.GetRequiredService<WorkspaceStore>().RequireManager(actor);
            return actor;
        }

        // A página: CSP PRÓPRIA, porque o SDK da Meta vem de connect.facebook.net e abre uma janela do facebook.com.
        // A CSP global do CRM ("script-src 'self'") continua valendo em todo o resto.
        app.MapGet("/coexistencia", async (HttpContext ctx, IWebHostEnvironment env) =>
        {
            var pagina = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "coexistencia.html");
            if (!File.Exists(pagina)) return Results.NotFound();
            ctx.Response.Headers["Content-Security-Policy"] =
                "default-src 'self'; script-src 'self' https://connect.facebook.net; connect-src 'self' https://*.facebook.com https://connect.facebook.net; " +
                "frame-src https://*.facebook.com; img-src 'self' data: https://*.facebook.com https://*.fbcdn.net; style-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            return Results.File(await File.ReadAllBytesAsync(pagina, ctx.RequestAborted), "text/html; charset=utf-8");
        });

        api.MapGet("/coexistencia/estado", (HttpContext ctx) =>
        {
            Gestor(ctx);
            var o = Opcoes(ctx.RequestServices);
            var n = o.Ligado ? Servico(ctx.RequestServices, o).Lido() : null;
            var meta = ctx.RequestServices.GetRequiredService<Settings>().Meta;
            return Results.Ok(new
            {
                ligado = o.Ligado, pendencia = o.Pendencia, appId = o.Ligado ? o.AppId : null, configId = o.Ligado ? o.ConfigId : null,
                versaoGraph = meta.ApiVersion, camposDoWebhook = CamposDoWebhook, wabaAtual = meta.WabaId,
                numeroOficial = n is null ? null : new
                {
                    n.WabaId, n.PhoneNumberId, n.Numero, n.EmCoexistencia, n.PlataformaInformada, n.ConcluidoEm, n.Por,
                    n.ContatosPedidosEm, n.HistoricoPedidoEm,
                    sincronizarAte = n.ConcluidoEm + PrazoDaSincronizacao,
                    // As variáveis que a troca pede (docs/roteiro-dia-da-troca.md). Sem token: o token do usuário do sistema continua o mesmo.
                    variaveis = new { META_WA_PHONE_NUMBER_ID = n.PhoneNumberId, META_WA_SENDER = n.Numero, META_WA_WABA_ID = n.WabaId },
                },
            });
        });

        api.MapPost("/coexistencia/concluir", async (ConclusaoDoCadastro input, HttpContext ctx) =>
        {
            var actor = Gestor(ctx);
            var o = Opcoes(ctx.RequestServices);
            if (!o.Ligado) throw new CrmException(412, o.Pendencia ?? "Cadastro incorporado desligado nesta instalação.");
            try
            {
                var n = await Servico(ctx.RequestServices, o).ConcluirAsync(input.Code ?? "", input.WabaId ?? "", input.PhoneNumberId ?? "", actor, ctx.RequestAborted);
                ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("CadastroIncorporado")
                    .LogInformation("Cadastro incorporado concluído: WABA {Waba}, número {Phone}, coexistência {Coex}.", n.WabaId, n.PhoneNumberId, n.EmCoexistencia);
                return Results.Ok(new { n.WabaId, n.PhoneNumberId, n.Numero, n.EmCoexistencia, n.PlataformaInformada });
            }
            catch (FalhaNaMeta e) { throw new CrmException(502, e.Message); }
        });

        api.MapPost("/coexistencia/sincronizar", async (HttpContext ctx) =>
        {
            Gestor(ctx);
            var o = Opcoes(ctx.RequestServices);
            if (!o.Ligado) throw new CrmException(412, o.Pendencia ?? "Cadastro incorporado desligado nesta instalação.");
            try
            {
                var n = await Servico(ctx.RequestServices, o).PedirSincronizacaoAsync(ctx.RequestAborted);
                return Results.Ok(new { n.ContatosPedidosEm, n.HistoricoPedidoEm });
            }
            catch (FalhaNaMeta e) { throw new CrmException(502, e.Message); }
        });

        api.MapPost("/coexistencia/modelos", async (PedidoDeMigracaoDeModelos input, HttpContext ctx) =>
        {
            Gestor(ctx);
            var settings = ctx.RequestServices.GetRequiredService<Settings>();
            if (!settings.Meta.Enabled) throw new CrmException(412, "O WhatsApp da Meta não está ligado nesta instalação.");
            var o = Opcoes(ctx.RequestServices);
            var destino = input.Destino is { Length: > 0 } d ? d : (o.Ligado ? Servico(ctx.RequestServices, o).Lido()?.WabaId : null) ?? "";
            var origem = input.Origem is { Length: > 0 } s ? s : settings.Meta.WabaId;
            var migracao = new TemplateMigration(settings.Meta, ctx.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("meta-modelos"));
            try { return Results.Ok(await migracao.MigrarAsync(origem, destino, input.Simular, ctx.RequestAborted)); }
            catch (FalhaNaMeta e) { throw new CrmException(502, e.Message); }
        });
    }
}

public sealed record ConclusaoDoCadastro(string? Code, string? WabaId, string? PhoneNumberId);
public sealed record PedidoDeMigracaoDeModelos(string? Origem, string? Destino, bool Simular = true);
