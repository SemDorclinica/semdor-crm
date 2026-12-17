using Clinica.Crm;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(DeploymentCheck.Requested(args) ? [] : args);
if (DeploymentCheck.Requested(args)) { Environment.ExitCode = DeploymentCheck.Execute(args[0], builder.Configuration, builder.Environment); return; }
ProductionSetup.ConfigureKeys(builder.Services, builder.Configuration);
Settings settings = null!;
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 1_048_576);
builder.Services.AddSingleton(sp => Settings.Read(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IWebHostEnvironment>()));
builder.Services.AddSingleton<Store>();
builder.Services.AddSingleton<WorkspaceStore>();
builder.Services.AddSingleton<AccessPolicy>();
builder.Services.AddSingleton<PatientContext>();
builder.Services.AddSingleton<PatientIdentity>();
builder.Services.AddSingleton<ClinicScheduling>();
builder.Services.AddSingleton<ClinicBooking>();
builder.Services.AddSingleton<ClinicReservations>();
builder.Services.AddSingleton<RelationshipBoard>();
builder.Services.AddSingleton<QualityAudit>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<ReceptionSessions>();
builder.Services.AddSingleton<OperationPulse>();
builder.Services.AddSingleton<OperationalHealth>();
builder.Services.AddSingleton<ReceptionAi>();
builder.Services.AddSingleton<AiReceptionWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AiReceptionWorker>());
builder.Services.AddHttpClient("ollama", c => { c.Timeout = TimeSpan.FromSeconds(45); c.MaxResponseContentBufferSize = 1_048_576; })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("openai", c => { c.Timeout = TimeSpan.FromSeconds(45); c.MaxResponseContentBufferSize = 1_048_576; })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<IClinicConnector, ClinicConnector>(c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<ClinicTeamWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ClinicTeamWorker>());
builder.Services.AddSingleton<DailySummaryWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DailySummaryWorker>());
builder.Services.AddSingleton<ClinicalDispatchWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ClinicalDispatchWorker>());
// A equipe pergunta ao sistema pelo WhatsApp da clínica (CRM_STAFF_WHATSAPP_ENABLED, StaffWhatsApp).
// A IA do @SemDor (CRM_SEMDOR_AI_ENABLED + ANTHROPIC_API_KEY): só lê o texto livre — ver SemDorIA.
builder.Services.AddSingleton<SemDorIA>();
builder.Services.AddSingleton<ISemDorIA>(sp => sp.GetRequiredService<SemDorIA>());
// O @SemDor das secretárias (sugerir, resumir, etiquetar a fila): a MESMA IA; na demonstração,
// respostas fixas para ver as telas sem chave (SemDorSecretaria.cs, docs/semdor-secretarias.md).
builder.Services.AddSingleton<ISemDorSecretaria>(sp => sp.GetRequiredService<Settings>().Demo
    ? new SemDorSecretariaDemo() : sp.GetRequiredService<SemDorIA>());
builder.Services.AddHostedService<SemDorTriagemWorker>();
// Transcrição de áudio (§17): DESLIGADA — a IA do @SemDor (Anthropic) não aceita áudio; outro provedor é decisão do dono.
builder.Services.AddSingleton<ITranscricaoDeAudio>(sp => sp.GetRequiredService<Settings>().Demo ? new TranscricaoDeDemonstracao() : new TranscricaoDesligada());
builder.Services.AddHostedService<EnviosAgendadosWorker>();
builder.Services.AddSingleton<ConfirmacaoDoEnvioWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ConfirmacaoDoEnvioWorker>()); // status real do envio (dez/2026) // "enviar mais tarde" (§16): sem agendamento, a volta não faz nada
// Coexistência (nov/2026): a importação do histórico do celular só existe com CRM_IMPORTAR_HISTORICO_CELULAR=true.
if (HistoryImport.Ligado(builder.Configuration)) builder.Services.AddHostedService<HistoryImportWorker>();
// A auditoria do atendimento (CRM_QUALITY_SEMDOR_ENABLED, AuditoriaDoAtendimento.cs): a amostra da semana e as notas
// SUGERIDAS pelo @SemDor; a gerente confirma no app do Gerente.
builder.Services.AddSingleton<ISemDorAuditoria>(sp => sp.GetRequiredService<Settings>().Demo
    ? new SemDorAuditoriaDemo() : sp.GetRequiredService<SemDorIA>());
builder.Services.AddSingleton<AuditoriaSemanalWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditoriaSemanalWorker>());
// O @SemDor com IA nos apps do Clinica (CRM_SEMDOR_APPS_ENABLED, SemDorNosAppsWorker): a fila do chat dos apps e os avisos do sino.
builder.Services.AddSingleton<SemDorNosAppsWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SemDorNosAppsWorker>());
builder.Services.AddSingleton<StaffWhatsApp>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StaffWhatsApp>());
builder.Services.AddSingleton<ClinicFlowWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ClinicFlowWorker>());
builder.Services.AddSingleton<ReceptionFlowWorker>();
builder.Services.AddSingleton(sp => ReceptionDispatchOptions.Read(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReceptionFlowWorker>());
builder.Services.AddSingleton<MediaStore>();
builder.Services.AddSingleton<IAudioConverter, FfmpegAudioConverter>();
builder.Services.AddHttpClient<RichMessaging>(c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("media", c => c.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
// Menor que o prazo do envio da recepção (20 s): assim quem responde é o próprio envio, com a
// frase certa, e não o prazo cortando a resposta no meio (21/10/2026).
builder.Services.AddHttpClient<MetaCloudSender>(c => c.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<SmsSender>(c => c.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddTransient<IMessageSender, ChannelSender>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "clinica.crm"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromHours(2);
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
    o.Events.OnValidatePrincipal = ctx => {
        var actor = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (actor is null || !ctx.HttpContext.RequestServices.GetRequiredService<ReceptionSessions>()
            .Valid(ctx.Principal?.FindFirstValue(ReceptionSessions.ClaimType), actor)) ctx.RejectPrincipal();
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .Configure<Settings, IDataProtectionProvider>((o, s, protection) =>
    {
        o.Cookie.Name = s.Demo ? "clinica.crm.demo" : s.Production ? "clinica.crm.production" : "clinica.crm.piloto";
        o.TicketDataFormat = new TicketDataFormat(protection.CreateProtector("Clinica.Crm", s.Demo ? "demo" : s.Production ? "production" : "piloto", "ReceptionSessions.v1"));
    });
builder.Services.AddAntiforgery(o => {
    o.HeaderName = "X-CSRF-TOKEN"; o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});
builder.Services.AddRateLimiter(o => { o.RejectionStatusCode = 429;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })); });
var app = builder.Build();
settings = app.Services.GetRequiredService<Settings>();
// O CRM não abre em moldura nenhuma (fase 3, 24/10: a Recepção usa a tela nativa, que fala com /api/*).
var csp = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
RecoveryGuard.ValidateStartup(settings, app.Configuration);
// This pilot has one app instance per SQLite database. Prevent a second instance
// from resetting an active submission while the first is still using the database.
using var installationLock = new FileStream(settings.Database + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
DeploymentCheck.RequireExisting(settings, app.Configuration);
app.Services.GetRequiredService<Store>();
// "Resolvido / Não resolvido" (dez/2026): a migração ÚNICA das notas de status da recepção (SituacaoDaConversa).
{ var m = app.Services.GetRequiredService<Store>().MigrarNotasDeStatus();
  app.Logger.LogInformation("Situação das conversas (migração das notas): {Resolvidas} resolvida(s), {Agendadas} agendada(s); {Depois} com mensagem do paciente depois da nota e {Outra} com nota mais recente que não é de status ficaram a atender.",
      m.Resolvidas, m.Agendadas, m.PacienteEscreveuDepois, m.NotaMaisRecenteNaoEStatus); }
// O tipo de mensagem do WhatsApp que o CRM não mostra (ou descarta por não ser conteúdo) vai ao log: só o NOME do tipo.
MetaWebhooks.AoTipoNaoMostrado = tipo => app.Logger.LogWarning("WhatsApp: tipo de mensagem não mostrado na conversa: {Tipo}", tipo);
// TROCA PARA O NÚMERO OFICIAL (nov/2026): com META_WA_REMETENTE_ANTERIOR (o número aposentado, só dígitos), as
// conversas dele passam para o META_WA_SENDER atual, juntando as que já existirem lá. Idempotente: depois da
// primeira partida não há mais nada no número anterior. Sem a variável, nada acontece.
if (settings.Meta.Enabled && app.Configuration["META_WA_REMETENTE_ANTERIOR"] is { Length: > 0 } remetenteAnterior)
{
    var migradas = app.Services.GetRequiredService<Store>().MigrarRemetente(remetenteAnterior.Trim(), settings.Meta.Sender);
    app.Logger.LogInformation("Troca de número: {Migradas} conversa(s) passaram para o número oficial", migradas);
}
// A ORDEM DAS CONVERSAS (24/11/2026, OrdemDaConversa): o relógio da VPS estava atrasado e as respostas da clínica ficaram
// com hora anterior à pergunta do paciente. Corrige o que já estava gravado, uma vez (idempotente).
{
    var (conversas, mensagens) = app.Services.GetRequiredService<Store>().CorrigirOrdemDasConversas();
    if (conversas > 0) app.Logger.LogInformation("Ordem das conversas: {Conversas} conversa(s), {Mensagens} mensagem(ns) com a hora ajustada", conversas, mensagens);
}
// A ORIGEM "ANÚNCIO" (25/11/2026): as conversas que começaram com o texto pronto do anúncio da Meta antes de o CRM ler o
// referral ficam marcadas (retroativa, com auditoria). Idempotente; depois do backup da publicação.
{
    var marcadas = app.Services.GetRequiredService<Store>().MarcarAnunciosRetroativos(new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.FromHours(-3)));
    if (marcadas > 0) app.Logger.LogWarning("Origem anúncio: {Marcadas} conversa(s) marcada(s) pelo texto pronto do anúncio", marcadas);
}
app.Services.GetRequiredService<ReceptionSessions>().ResetPresence();
if (settings.Production) app.UseForwardedHeaders(ProductionSetup.ProxyOptions(app.Configuration));
app.Use(async (ctx, next) =>
{
    // The tunnel serves only authenticated webhooks and expiring file capabilities.
    // UI, session and CRM data endpoints stay on the local listener.
    if (app.Configuration.GetValue<int?>("CRM_WEBHOOK_PORT") is int webhookPort && ctx.Connection.LocalPort == webhookPort
        && !(ctx.Request.Method == "POST" && ctx.Request.Path.Value is "/webhooks/sms/incoming" or "/webhooks/sms/reports" or "/webhooks/leads" or "/webhooks/meta")
        && !(ctx.Request.Method == "GET" && ctx.Request.Path.Value == "/webhooks/meta")
        && !(ctx.Request.Method is "GET" or "HEAD" && ctx.Request.Path.StartsWithSegments("/media-delivery")))
    { ctx.Response.StatusCode = 404; return; }
    if (settings.Demo && (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))) { ctx.Response.StatusCode = 403; return; }
    // Demo must also reject Host spoofing / DNS rebinding on the loopback listener.
    if (settings.Demo && ctx.Request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]")) { ctx.Response.StatusCode = 403; return; }
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["Content-Security-Policy"] = csp;
    if (settings.Production && !ctx.Request.IsHttps) { ctx.Response.StatusCode = 400; return; }
    try { await next(); }
    catch (CrmException ex) { ctx.Response.StatusCode = ex.Status; await ctx.Response.WriteAsJsonAsync(ex.Corpo ?? new { error = ex.Message }); }
    catch (AntiforgeryValidationException) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = "Sessão desatualizada. Recarregue a página." }); }
    catch (JsonException) { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { error = "JSON inválido." }); }
    catch (BadHttpRequestException ex) { ctx.Response.StatusCode = ex.StatusCode; await ctx.Response.WriteAsJsonAsync(new { error = "Solicitação inválida ou acima do limite permitido." }); }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
    catch (Exception) {
        var reference = ctx.RequestServices.GetRequiredService<OperationPulse>().RecordFailure(ctx.Request.Path);
        app.Logger.LogError(new EventId(2001, "CrmRequestFailure"), "Falha no CRM. Referência {Reference}. Dados da solicitação e exceção omitidos.", reference);
        if (ctx.Response.HasStarted) { ctx.Abort(); return; }
        ctx.Response.Clear(); ctx.Response.StatusCode = 500;
        ctx.Response.Headers.CacheControl = "no-store"; ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["Content-Security-Policy"] = csp;
        ctx.Response.Headers["X-CRM-Error-Id"] = reference;
        await ctx.Response.WriteAsJsonAsync(new { error = "O CRM não concluiu esta ação. Código: " + reference + ". Confira o estado antes de repetir.", reference });
    }
});
if (!app.Environment.IsDevelopment()) { app.UseHsts(); app.UseHttpsRedirection(); }
app.UseDefaultFiles(); app.UseStaticFiles(); app.UseRateLimiter(); app.UseAuthentication(); app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/ready", (OperationalHealth health) => health.Ready()
    ? Results.Ok(new { status = "ready" }) : Results.Json(new { status = "unavailable" }, statusCode: 503));
// Static-file updates appear locally without compiling or deploying the app.
if (app.Environment.IsDevelopment()) app.MapGet("/api/ui-version", () =>
    new { version = string.Join('-', new[] { "index.html", "style.css", "clinic-ui.css", "workspace-ui.css", "flow-editor.css", "reception-settings.js", "reception-settings.css", "app.js", "reception-presence.js", "conversation-workflow.js", "conversation-workflow.css" }.Select(n => File.GetLastWriteTimeUtc(Path.Combine(app.Environment.WebRootPath, n)).Ticks)) });
app.MapGet("/api/session", (HttpContext ctx, IAntiforgery csrf, MediaStore media, Store store) => Results.Ok(new
{
    demo = settings.Demo, profile = settings.Profile, semdor = app.Services.GetRequiredService<ISemDorSecretaria>().Ligada, sendEnabled = settings.SendEnabled, whatsappOff = settings.WhatsAppOff,
    agentId = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), csrf = csrf.GetAndStoreTokens(ctx).RequestToken,
    agents = ctx.User.Identity?.IsAuthenticated == true || settings.Demo ? settings.Agents.Select(a => new { a.Id, a.Name }) : [],
    inboxes = ctx.User.Identity?.IsAuthenticated == true ? settings.Inboxes : [], queues = Settings.Queues,
    clinicLogin = settings.ClinicLogin,
    stages = Store.Stages, priorities = Store.Priorities, development = app.Environment.IsDevelopment(),
    attachmentsEnabled = media.Available, recordingEnabled = media.RecordingAvailable,
    // O pedido de confirmação automático da agenda (Automação → Agenda e lembretes): sem ele, os apps não prometem lembrete ao paciente.
    remindersEnabled = ctx.User.Identity?.IsAuthenticated == true && store.FlowConfig().RemindersEnabled,
    sms = ctx.User.Identity?.IsAuthenticated == true ? new { enabled = settings.Sms.Enabled, provider = settings.Sms.Label } : null,
    leads = ctx.User.Identity?.IsAuthenticated == true && settings.LeadToken.Length > 0,
    patientTyping = ctx.User.Identity?.IsAuthenticated == true && settings.PatientTyping,
    transcriptionEnabled = ctx.User.Identity?.IsAuthenticated == true && app.Services.GetRequiredService<ITranscricaoDeAudio>().Ligada
}));
app.MapPost("/api/login", async (Login input, HttpContext ctx, IAntiforgery csrf, ReceptionSessions sessions, IClinicConnector clinic) =>
{
    await csrf.ValidateRequestAsync(ctx);
    if (settings.ClinicLogin)
    {
        // O MESMO login e senha do sistema: quem confere é a ponte, com o travamento dos apps.
        // A frase dela (senha errada, travado por 5 min, sem acesso ao CRM) vai inteira à tela.
        ClinicLoginResult r;
        try { r = await clinic.Login(input.AgentId ?? "", input.Password ?? "", ctx.RequestAborted); }
        catch (CrmException) { return Results.Json(new { error = "Não foi possível conferir o acesso com o sistema da clínica. Tente de novo em instantes." }, statusCode: 503); }
        catch (HttpRequestException) { return Results.Json(new { error = "Não foi possível conferir o acesso com o sistema da clínica. Tente de novo em instantes." }, statusCode: 503); }
        catch (TaskCanceledException) when (!ctx.RequestAborted.IsCancellationRequested) { return Results.Json(new { error = "Não foi possível conferir o acesso com o sistema da clínica. Tente de novo em instantes." }, statusCode: 503); }
        return await EntrarComoMembro(r, "Usuário ou senha inválidos.", ctx, sessions);
    }
    var agent = settings.Agents.FirstOrDefault(a => a.Id == input.AgentId);
    var valid = settings.Demo;
    if (!valid && agent is not null)
        try { valid = new PasswordHasher<Agent>().VerifyHashedPassword(agent, agent.PasswordHash, input.Password ?? "") != PasswordVerificationResult.Failed; }
        catch (FormatException) { valid = false; }
    if (agent is null || !valid) return Results.Json(new { error = "Usuário ou senha inválidos." }, statusCode: 401);
    var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, agent.Id), new Claim(ClaimTypes.Name, agent.Name),
        new Claim(ReceptionSessions.ClaimType, sessions.Start(agent.Id))], CookieAuthenticationDefaults.AuthenticationScheme);
    await ctx.SignInAsync(new ClaimsPrincipal(identity)); return Results.Ok();
}).RequireRateLimiting("login");
// O bilhete de uso único dos apps da clínica (out/2026): é por ele que a tela nativa do WhatsApp entra.
// Mesmo CSRF e mesmo limite do login; a ponte diz se o bilhete vale e QUEM é a pessoa — o CRM
// nunca vê senha. Bilhete recusado não é erro: a tela mostra a frase e o login de sempre.
app.MapPost("/api/login/ticket", async (Clinica.Crm.Contracts.ClinicTicketLogin input, HttpContext ctx, IAntiforgery csrf, ReceptionSessions sessions, IClinicConnector clinic) =>
{
    await csrf.ValidateRequestAsync(ctx);
    if (!settings.ClinicLogin) return Results.Json(new { error = "Este CRM não usa o login do sistema; entre com seu usuário e senha." }, statusCode: 409);
    if (string.IsNullOrWhiteSpace(input.Ticket) || input.Ticket.Length > 512) return Results.Json(new { error = "Bilhete inválido. Entre com seu usuário e senha." }, statusCode: 401);
    ClinicLoginResult r;
    try { r = await clinic.LoginTicket(input.Ticket, ctx.RequestAborted); }
    catch (Exception ex) when (ex is CrmException or HttpRequestException || ex is TaskCanceledException && !ctx.RequestAborted.IsCancellationRequested)
    { return Results.Json(new { error = "Não foi possível conferir o acesso com o sistema da clínica. Tente de novo em instantes." }, statusCode: 503); }
    return await EntrarComoMembro(r, "Não foi possível entrar pela Recepção. Entre com seu usuário e senha.", ctx, sessions);
}).RequireRateLimiting("login");
var api = app.MapGroup("/api").RequireAuthorization();
api.MapConversationWorkflow();
api.MapExtrasDaConversa(); // F2c: opções do @SemDor, transcrição (desligada), tentar de novo, saudação (ExtrasDaConversa.cs)
api.MapEnviosDaClinica(); // F2b: endereço, contato, serviços e enviar mais tarde (EnviosDaClinica.cs)
api.MapRecursosDaConversa(); // F2a "cara de WhatsApp": reações, etiquetas, ★, fixar, escrevendo (RecursosDaConversa.cs)
api.AddEndpointFilter(async (context, next) =>
{
    // Antiforgery can read multipart data, so raise this bound before validation.
    var request = context.HttpContext.Request;
    if (request.Method == "POST" && request.Path.StartsWithSegments("/api/conversations")
        && request.Path.Value!.EndsWith("/attachments", StringComparison.Ordinal)) {
        var size = context.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = MediaStore.Limit + 65536;
    }
    if (context.HttpContext.Request.Method != "GET")
        await context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context.HttpContext);
    var ctx = context.HttpContext;
    var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    if (ctx.Request.Path.StartsWithSegments("/api/conversations") && ctx.Request.RouteValues["id"] is string conversationId)
        ctx.RequestServices.GetRequiredService<AccessPolicy>().Require(actor, conversationId);
    var resultado = await next(context);
    // A trava da conversa (TravaDaConversa.cs) depende de QUEM pede: toda resposta que é uma conversa sai com a trava de
    // outra pessoa em Lock (AppConversation.Lock) — um lugar só, e nenhuma rota esquece.
    if ((resultado as Conversation ?? (resultado as IValueHttpResult)?.Value as Conversation) is { } conversa)
        conversa.Lock = ctx.RequestServices.GetRequiredService<Store>().TravaDeOutra(conversa.Id, actor);
    return resultado;
});
CadastroIncorporado.Mapear(app, api); // Cadastro incorporado em coexistência (EmbeddedSignup.cs); desligado sem META_ES_APP_ID/META_ES_CONFIG_ID.
HistoryImport.Mapear(api); // Progresso da importação do histórico do celular, só para a gestão (HistoryImport.cs).
api.MapPost("/logout", async (HttpContext ctx, ReceptionSessions sessions) => {
    sessions.End(ctx.User.FindFirstValue(ReceptionSessions.ClaimType), ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    await ctx.SignOutAsync(); return Results.Ok();
});
api.MapPost("/presence", (HttpContext ctx, ReceptionSessions sessions) =>
    sessions.Touch(ctx.User.FindFirstValue(ReceptionSessions.ClaimType), ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
// A lista da caixa de entrada. Sem "desde": a lista inteira, como o app.js sempre leu. Com "desde" (ISO-8601):
// AppConversationsSince (docs/api-para-os-apps.md) — só o que mudou, os ids encerrados entre elas e o "now"
// da próxima releitura. Toda escrita na conversa passa por Store.Save, que carimba UpdatedAt (ListaDesde.cs).
// preview/previewDirection/previewStatus: o texto, a direção e o Status da mensagem da VITRINE (VitrineDaLista: a automática
// que saiu depois da fala do paciente não conta como resposta), para a linha e o tick da lista nos apps.
api.MapGet("/conversations", (string? desde, Store store, HttpContext ctx, AccessPolicy access) => { var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    DateTimeOffset? since = desde is null ? null : ListaDesde.Ler(desde) ?? throw new CrmException(400, "Parâmetro \"desde\" inválido. Use data e hora ISO-8601, como 2026-10-24T12:00:00Z.");
    var now = DateTimeOffset.UtcNow; // ANTES de ler: o que mudar durante a leitura volta na próxima releitura.
    var fixadas = store.Fixadas(actor).ToHashSet();
    var reads = store.ReadMarkers(actor); var triagens = store.Triagens();
    // Com "desde", o SQLite separa antes só o que pode ter mudado (Store.MetricSnapshotSince, dez/2026): a releitura de 7 s
    // abria as 1.700 conversas a cada pedido. A etiqueta do @SemDor e a marca de leitura ficam fora da conversa: vão como ids.
    var marcas = since is { } ds ? store.ReadMarkerChanges(actor) : null;
    // A trava da conversa também fica fora dela (TravaDaConversa.cs): o selo "Fulana respondendo" e os ids cuja trava mudou.
    var travas = store.TravasDaLista(actor, since);
    var snapshot = since is { } dd ? store.MetricSnapshotSince(dd, triagens.Where(t => ListaDesde.Mudou(t.Value, dd)).Select(t => t.Key)
        .Concat(marcas!.Where(m => ListaDesde.MarcaMudou(m.Value, dd)).Select(m => m.Key)).Concat(travas.Mudaram).Distinct().ToArray()) : store.MetricSnapshot();
    var visiveis = access.Conversations(actor,snapshot.Conversations);
    object Linha(Conversation c) { var services = store.Metrics(c,snapshot.Calendar); var latest = services.LastOrDefault();
    // A linha mostra a fala do paciente mesmo depois da saudação automática (VitrineDaLista).
    var vitrine = VitrineDaLista.Mensagem(c); return new { c.Id, c.Name, c.Contact, c.Channel, c.Sender, c.Queue, c.AgentId, c.Closed, c.Version, c.UpdatedAt, c.LastIncoming, c.Stage, c.Priority, c.PatientId, c.PatientName, c.AttendanceMode, c.HumanRequestedAt, c.HumanTakenAt, c.HandoffReason, c.AiTurnCount,
    c.FollowupState, c.ResumeAt, c.ClosedAt, c.SpecialtyCode, c.ServiceGroup, c.ReceptionTopic, waitingSince = Store.WaitingSince(c), deliveryAttention = Store.FalhaDeEnvioPendente(c), inboxState = c.InboxState, c.ResolvedAt, c.ResolvedBy, c.ResolvedReason, resolution = c.Closed ? c.Resolutions.LastOrDefault() : null, awaitingMenu = c.Menu is not null && c.AgentId is null, createdAt = c.Audit.FirstOrDefault()?.At, firstAt = c.Messages.FirstOrDefault()?.At,
    firstIncomingAt = latest?.FirstIncomingAt, firstReplyAt = latest?.FirstReplyAt, services, waitingBusinessSeconds = store.BusinessWait(c,snapshot.Calendar,snapshot.At), waitingMeasuredAt = snapshot.At,
    // As mensagens importadas do celular (coexistência) não contam como não lidas: são passado.
    incomingCount = c.Messages.Count(m => m.Direction == "in" && m.Status != HistoryImport.StatusImportada),
    unread = Math.Max(0, c.Messages.Count(m => m.Direction == "in" && m.Status != HistoryImport.StatusImportada) - reads.GetValueOrDefault(c.Id)),
    messageCount = c.Messages.Count, preview = vitrine is { } last ? (last.Text.Length > 0 ? last.Text : last.Sticker ? "Figurinha" : last.Type == "VIDEO" && last.Animated ? "GIF" : last.FileName ?? last.Type) : "Nova conversa",
    // A etiqueta do @SemDor só vale enquanto o paciente espera a clínica (a última fala é dele).
    semdor = !c.Closed && vitrine?.Direction == "in" && triagens.GetValueOrDefault(c.Id) is { } t
        ? new { tema = t.Tema, rotulo = TemasDoSemDor.Rotulo(t.Tema), atencao = t.Urgente } : null,
    previewDirection = vitrine?.Direction ?? "in", previewStatus = vitrine?.Status ?? "",
    // O pedido para uma pessoa que espera o aceite (a tela dos apps mostra Aceitar/Recusar a quem recebe e Cancelar a quem pediu).
    pendingTransfer = Store.PendingTransferOf(c),
    // F2a (§15): as etiquetas da conversa e se QUEM pede a fixou no topo.
    labels = c.Labels, pinned = fixadas.Contains(c.Id),
    // A trava de OUTRA pessoa (TravaDaConversa.cs): o selo da linha. Nula para quem a tem.
    @lock = travas.DeOutra(c.Id) }; }
    if (since is not { } d) return Results.Ok(visiveis.Select(Linha));
    // A etiqueta do @SemDor chega DEPOIS da mensagem (a leitura roda a cada 20 s) e fica fora da conversa: sem
    // olhar a hora dela, o app só a veria na próxima lista inteira (minutos depois).
    // A marca de leitura de QUEM pede (ler, "marcar como não lida") também fica fora da conversa: volta pela hora dela.
    var travasQueMudaram = travas.Mudaram.ToHashSet(StringComparer.Ordinal);
    var mudaram = visiveis.Where(c => ListaDesde.Mudou(c, d) || travasQueMudaram.Contains(c.Id) || triagens.GetValueOrDefault(c.Id) is { } t && ListaDesde.Mudou(t, d)
        || marcas!.TryGetValue(c.Id, out var marcada) && ListaDesde.MarcaMudou(marcada, d)).ToArray();
    return Results.Ok(new { conversations = mudaram.Select(Linha).ToArray(), closed = mudaram.Where(c => c.Closed).Select(c => c.Id).ToArray(), now }); });
// O @SemDor das secretárias: só lê e redige; quem envia e decide é a secretária (regra 3 do CRM).
api.MapPost("/conversations/{id}/semdor/sugestao", async (string id, PedidoAoSemDor input, Store store, ISemDorSecretaria ia, HttpContext ctx) => {
    if (!ia.Ligada) throw new CrmException(409, "O @SemDor está desligado neste CRM.");
    var rascunho = input.Rascunho?.Trim();
    if (rascunho is { Length: > 4096 }) throw new CrmException(400, "O texto passou de 4.096 caracteres.");
    var conversa = ConversaParaIA.De(store.Get(id));
    if (string.IsNullOrEmpty(rascunho) && !conversa.TemFalaDoPaciente) throw new CrmException(409, "O paciente ainda não escreveu nada para o @SemDor responder.");
    return await ia.SugerirAsync(conversa, rascunho, ctx.RequestAborted)
        ?? throw new CrmException(502, "O @SemDor não respondeu agora. Escreva normalmente ou tente de novo em instantes.");
});
api.MapPost("/conversations/{id}/semdor/resumo", async (string id, Store store, ISemDorSecretaria ia, HttpContext ctx) => {
    if (!ia.Ligada) throw new CrmException(409, "O @SemDor está desligado neste CRM.");
    var conversa = ConversaParaIA.De(store.Get(id));
    if (conversa.Falas.Count == 0) throw new CrmException(409, "Ainda não há conversa para resumir.");
    return await ia.ResumirAsync(conversa, ctx.RequestAborted)
        ?? throw new CrmException(502, "O @SemDor não conseguiu resumir agora. Tente de novo em instantes.");
});
// O estado da IA: todos veem se está funcionando; o motivo da falha é só da gestão.
api.MapGet("/semdor/estado", (ISemDorSecretaria ia, HttpContext ctx, WorkspaceStore workspace) => {
    var e = ia.Estado; var gestao = workspace.Manager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return new { e.Ligada, e.Funcionando, e.UltimoSucessoEm, e.UltimaFalhaEm, ultimaFalha = gestao ? e.UltimaFalha : (e.UltimaFalha.Length > 0 ? "Fale com a gestão." : "") };
});
api.MapPost("/conversations", (NewConversation input, HttpContext ctx, Store store) => store.Start(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input));
api.MapPost("/conversations/{id}/read", (string id, ReadMarker input, HttpContext ctx, Store store) => { store.MarkRead(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input.IncomingCount); return Results.Ok(); });
// "Marcar como não lida" (docs/api-para-os-apps.md §13): sem corpo (um {} é ignorado), como /semdor/resumo. O acesso e o
// CSRF são os do filtro do grupo, iguais aos de /read; a marca é só de quem pede e não entra no histórico.
api.MapPost("/conversations/{id}/unread", (string id, HttpContext ctx, Store store) => { store.MarkUnread(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!); return Results.Ok(); });
api.MapGet("/templates/{sender}", (string sender, RichMessaging rich) => rich.Templates(sender));
api.MapPost("/conversations/{id}/attachments", async (string id, HttpContext ctx, Store store, MediaStore media) =>
{
    var c = store.Get(id); var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    // A mesma regra do texto (Store.TakeForSending): conversa sem responsável ou encerrada
    // pode receber o anexo, e quem ENVIA assume. Antes o clipe ficava aceso e o servidor
    // recusava até alguém clicar em "Assumir" — para a recepção, "o anexo não funciona".
    // Todos escrevem (nov/2026): o anexo também não pede ser o responsável.
    if (!media.Available) throw new CrmException(409, "Entrega de anexos ainda não configurada.");
    if (!ctx.Request.HasFormContentType) throw new CrmException(400, "Selecione um arquivo.");
    var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
    if (form.Files.Count != 1 || form.Files[0].Length is 0 or > MediaStore.Limit) throw new CrmException(400, "Selecione um arquivo de até 16 MB.");
    var file = form.Files[0]; await using var stream = file.OpenReadStream();
    var recording = form["recording"];
    if (recording.Count > 1 || recording.Count == 1 && recording[0] is not ("true" or "false")) throw new CrmException(400, "Tipo de gravação inválido.");
    var saved = await media.Save(id, actor, file.FileName, stream, ctx.RequestAborted, recording == "true");
    if (saved.Mime is "image/webp" or "image/gif") throw new CrmException(400, "O WhatsApp só envia imagens JPG ou PNG. Salve a imagem num desses formatos e anexe de novo.");
    ctx.RequestServices.GetRequiredService<AccessPolicy>().Require(actor, id);
    return saved;
});
api.MapGet("/attachments/{id}", (string id, bool? download, HttpContext ctx, Store store, MediaStore media) =>
{
    var a = media.Get(id); var c = ctx.RequestServices.GetRequiredService<AccessPolicy>().Require(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, a.ConversationId);
    if (a.Actor != ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) && !c.Messages.Any(m => m.AttachmentId == id)) throw new CrmException(403, "Arquivo não disponível.");
    return Results.File(media.FilePath(id), a.Mime, fileDownloadName: download == true ? a.Name : null, enableRangeProcessing: true);
});
api.MapGet("/conversations/{id}/media/{messageId}", async (string id, string messageId, bool? download, HttpContext ctx, Store store, MediaStore media) =>
{
    // A mídia da Meta: a recebida e a que a clínica mandou PELO CELULAR (eco e histórico) — a do CRM é anexo (/attachments).
    var c = store.Get(id); var m = c.Messages.FirstOrDefault(m => m.Id == messageId && (m.Direction == "in" || m.AgentId == Store.AgenteCelular))
        ?? throw new CrmException(404, "Mensagem não encontrada.");
    // 410 (24/11/2026): a mídia do histórico do celular de antes da integração não existe mais no WhatsApp (a Meta só manda
    // a dos 14 dias antes do cadastro, e o id de mídia vale 7 dias) — a tela diz "não disponível (anterior à integração)".
    // O 404/502 continua sendo "o WhatsApp não entregou" uma mídia recente.
    var importada = m.Status == HistoryImport.StatusImportada;
    if (importada && string.IsNullOrEmpty(m.MediaUrl)) throw new CrmException(410, "Mídia anterior à integração: não existe mais no WhatsApp.");
    try {
        var a = await media.Incoming(c, m, ctx.RequestAborted);
        ctx.RequestServices.GetRequiredService<AccessPolicy>().Require(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id);
        return Results.File(media.FilePath(a.Id), a.Mime, fileDownloadName: download == true ? a.Name : null, enableRangeProcessing: true);
    }
    catch (CrmException e) when (importada && e.Status is 409 or 502) { throw new CrmException(410, "Mídia anterior à integração: não existe mais no WhatsApp."); }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
    {
        if (importada) throw new CrmException(410, "Mídia anterior à integração: não existe mais no WhatsApp.");
        throw new CrmException(502, "Não foi possível carregar a mídia do WhatsApp.");
    }
});
app.MapMethods("/media-delivery/{id}/{token}", ["GET", "HEAD"], (string id, string token, MediaStore media) =>
{
    var a = media.VerifyDelivery(id, token); return Results.File(media.FilePath(id), a.Mime, enableRangeProcessing: true);
});
api.MapGet("/conversations/{id}", (string id, Store store) => store.Get(id));
api.MapGet("/ai", (HttpContext ctx, WorkspaceStore workspace, Store store, ReceptionAi ai) => {
    workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return new { suspended = settings.AiSuspended, suspensionNotice = settings.AiSuspended ? Store.AiSuspensionNotice : null, config = store.AiConfiguration(), knowledge = store.Knowledge(), training = store.TrainingCases(), learning = store.LearningState(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace), readiness = store.AiReadiness(), fingerprint = store.AiFingerprint(store.AiConfiguration()), runs = store.AiRuns(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!), openAiUsage = store.OpenAiUsage(), configured = ai.Configured, demo = settings.Demo };
});
api.MapPost("/ai/learning/config", (AiLearningConfig input, HttpContext ctx, WorkspaceStore workspace, Store store) => store.SaveLearningConfig(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/ai/observe", (AttendanceChange input, HttpContext ctx, WorkspaceStore workspace, Store store) => store.StartObservation(input.Version, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/ai/learning/{id}/review", (string id, AiLearningReview input, HttpContext ctx, WorkspaceStore workspace, Store store) => store.ReviewLearning(id, input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/ai/learning/{id}/dismiss", (string id, AttendanceChange input, HttpContext ctx, WorkspaceStore workspace, Store store) => store.DismissLearning(id, input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/ai/config", (AiConfig input, HttpContext ctx, WorkspaceStore workspace, Store store, ReceptionAi ai) => {
    workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    if (input.Enabled && input.Mode != "observer" && !settings.Demo && !ai.ConfiguredFor(input)) throw new CrmException(409, "Configure o servidor de IA antes de habilitar sugestões.");
    return store.SaveAiConfig(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace);
});
api.MapPost("/ai/knowledge", (AiKnowledge input, HttpContext ctx, WorkspaceStore workspace, Store store) => store.SaveKnowledge(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/ai/connection", async (HttpContext ctx, WorkspaceStore workspace, ReceptionAi ai) => {
    workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!); return await ai.Connection(ctx.RequestAborted);
});
api.MapGet("/ai/simulation", (HttpContext ctx, Store store) => store.Simulation(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
api.MapPost("/ai/simulation/reset", (AttendanceChange input, HttpContext ctx, Store store) => store.ResetSimulation(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input.Version));
api.MapPost("/ai/test", async (AiQuestion input, HttpContext ctx, ReceptionAi ai) => await ai.Simulate(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/ai/training", (AiTrainingCase input, HttpContext ctx, Store store, WorkspaceStore workspace) => store.SaveTraining(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/ai/training/{trainingId}/test", async (string trainingId, HttpContext ctx, ReceptionAi ai) => await ai.TestTraining(trainingId, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, ctx.RequestAborted));
api.MapPost("/ai/runs/{runId}/feedback", (string runId, AiFeedback input, HttpContext ctx, Store store, WorkspaceStore workspace) => store.ReviewAiRun(runId, input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/conversations/{id}/human", (string id, AttendanceChange input, HttpContext ctx, Store store) => store.TakeHuman(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input.Version));
api.MapPost("/conversations/{id}/return-to-ai", (string id, AttendanceChange input, HttpContext ctx, Store store, WorkspaceStore workspace) => store.ReturnToAi(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input.Version, workspace));
api.MapGet("/conversations/{id}/ai-history", (string id, Store store) => store.AiRuns().Where(r => r.ConversationId == id));
api.MapPost("/demo/ai-message", async (AiQuestion input, HttpContext ctx, Store store, WorkspaceStore workspace, ReceptionAi ai) => {
    if (!settings.Demo) return Results.NotFound(); workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    if (string.IsNullOrWhiteSpace(input.Question) || input.Question.Length > 2000) throw new CrmException(400, "Escreva uma mensagem fictícia.");
    const string contact = Store.DemoAiContact; var sender = settings.Inboxes[0].Sender;
    store.Receive([new Incoming(Guid.NewGuid().ToString(), sender, contact, "Paciente · teste da IA", input.Question, "TEXT", DateTimeOffset.UtcNow)]);
    var conversation = store.List().Single(c => c.Contact == contact && c.Sender == sender);
    return Results.Ok(await ai.DemoInboxReply(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, conversation.Id, ctx.RequestAborted));
});
api.MapPost("/demo/ai-reply/{id}", async (string id, HttpContext ctx, ReceptionAi ai) =>
    await ai.DemoInboxReply(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id, ctx.RequestAborted));
api.MapPost("/conversations/{id}/ai-suggestion", async (string id, AiSuggestion input, HttpContext ctx, Store store, ReceptionAi ai) => {
    var c = store.Get(id); var message = c.Messages.LastOrDefault(m => m.Direction == "in");
    if (message is null || message.Type != "TEXT") throw new CrmException(409, "Selecione um atendimento com uma pergunta por texto. Áudios ainda precisam de transcrição pela equipe.");
    return await ai.Generate(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, message.Text, id, input.Version, ctx.RequestAborted);
});
api.MapPost("/demo/human-request/{id}", (string id, HttpContext ctx, AccessPolicy access, Store store) => {
    if (!settings.Demo) return Results.NotFound();
    var c = access.Require(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id);
    store.Receive([new Incoming(Guid.NewGuid().ToString(), c.Sender, c.Contact, c.Name, "Quero falar com um atendente humano", "TEXT", DateTimeOffset.UtcNow)]);
    return Results.Ok();
});
api.MapPost("/conversations/{id}/details", (string id, ConversationDetails input, HttpContext ctx, Store store) => store.Details(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input));
api.MapPost("/conversations/{id}/notes", (string id, InternalNote input, HttpContext ctx, Store store) => store.AddNote(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input));
api.MapGet("/workspace", (WorkspaceStore workspace, AccessPolicy access, Store store, HttpContext ctx) => {var actor=ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;var cabecalhos=store.Cabecalhos();return new { contacts = access.Contacts(actor,cabecalhos), tasks = access.Tasks(actor,cabecalhos), quickReplies = workspace.List<QuickReply>("quick"), rules = workspace.Manager(actor)?workspace.List<RoutingRule>("rule"):[], team = workspace.Team(), teamCapacity=store.Capacities(actor,cabecalhos), teamConnections=store.TeamConnections(), outcomes=Store.Outcomes };});
api.MapPost("/routing-rules", (RoutingRule input, HttpContext ctx, WorkspaceStore workspace) => { var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!; workspace.RequireManager(actor); return workspace.SaveRule(input, actor); });
api.MapPost("/team", (TeamProfile input, HttpContext ctx, WorkspaceStore workspace) => workspace.SaveTeam(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
api.MapPost("/availability", (Availability input, HttpContext ctx, WorkspaceStore workspace) => workspace.SetAvailability(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input.Available));
api.MapPost("/reception/menu", (MenuSave input, HttpContext ctx, WorkspaceStore workspace, Store store) => store.SaveMenu(input,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,workspace));
api.MapGet("/quality", (HttpContext ctx, QualityAudit audit, Store store) => audit.Overview(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, store));
api.MapGet("/quality/painel", (int? dias, HttpContext ctx, QualityAudit audit, Store store, AuditoriaSemanalWorker rodada) => audit.Painel(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, store, dias ?? 7, rodada.Ligada));
api.MapGet("/quality/evolucao", (int? semanas, HttpContext ctx, QualityAudit audit, Store store) => audit.Evolucao(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, store, semanas ?? 8));
api.MapGet("/quality/fila", (HttpContext ctx, QualityAudit audit, Store store) => audit.Fila(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, store));
api.MapGet("/quality/{id}", (string id, HttpContext ctx, QualityAudit audit, Store store) => audit.Detail(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, store));
api.MapPost("/quality", (QualityReview input, HttpContext ctx, QualityAudit audit) => audit.Save(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
api.MapPost("/contacts", (ContactCard input, HttpContext ctx, WorkspaceStore workspace, Store store) => {var actor=ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;ctx.RequestServices.GetRequiredService<AccessPolicy>().ContactWrite(actor,input);return workspace.SaveContact(input, actor, store.List());});
// Avisos da recepção (out/2026): quem confirmou, quem não vem e quem não respondeu ao lembrete.
// Toda a equipe vê — é a recepção quem liga, e quem atende entra pelo login do sistema.
// O que o @SemDor leu como grave vem antes da agenda (ReceptionNotices.DoSemDor).
static ReceptionNotice[] Avisos(Store store) { var snapshot = store.MetricSnapshot();
    return [.. ReceptionNotices.DoSemDor(snapshot.Conversations, store.Triagens()), .. ReceptionNotices.From(store.ClinicData(), snapshot.Conversations, DateTimeOffset.UtcNow)]; }
api.MapGet("/notices", (Store store) => Avisos(store));
// O sino com visto/lido (out/2026): os avisos e, de cada um, se ESTA atendente já viu (número do
// sino) e já leu (destaque). Só as chaves de avisos ativos voltam — o resto é histórico.
api.MapGet("/notices/state", (HttpContext ctx, Store store, WorkspaceStore workspace) => {
    var notices = Avisos(store);
    var marks = workspace.NoticeMarks(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return new { notices, seen = notices.Select(n => n.Id).Where(marks.Seen.Contains).ToArray(), read = notices.Select(n => n.Id).Where(marks.Read.Contains).ToArray() };
});
api.MapPost("/notices/seen", (NoticeKeys input, HttpContext ctx, WorkspaceStore workspace) => {
    var ids = (input.Ids ?? []).Take(200).ToArray();
    var m = workspace.UpdateNoticeMarks(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, x => x.See(ids));
    return new { seen = ids.Where(m.Seen.Contains).ToArray() };
});
api.MapPost("/notices/read", (NoticeKeys input, HttpContext ctx, WorkspaceStore workspace) => {
    var ids = (input.Ids ?? []).Take(200).ToArray();
    var m = workspace.UpdateNoticeMarks(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, x => x.ReadAll(ids));
    return new { read = ids.Where(m.Read.Contains).ToArray() };
});
api.MapGet("/clinic", (Store store, IClinicConnector clinic, ClinicFlowWorker worker, HttpContext ctx, WorkspaceStore workspace) => {
    var manager=workspace.Manager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var visiblePhones = manager ? null : ctx.RequestServices.GetRequiredService<AccessPolicy>().Conversations(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!).Select(c=>c.Contact).ToHashSet();
    return Results.Ok(new { configured=clinic.Configured, worker.ConnectionStatus, worker.LastSync, specialties=store.Specialties(), sectors=store.SectorList(), assistantMode=store.AiConfiguration().Mode, assistantSuspended=settings.AiSuspended,
        appointments=(store.ClinicData()?.Appointments??[]).Where(a=>manager||visiblePhones!.Contains(a.Phone)).Select(ReceptionAppointment.From).ToArray(), config=manager?store.FlowConfig():null,
        jobs=manager?store.Jobs().Take(250).Select(j=>new{j.Id,j.Kind,j.State,j.Description,j.At,j.ConversationId,appointmentId=j.Appointment?.Id}):[] });
});
api.MapGet("/clinic/specialties", (HttpContext ctx, Store store, WorkspaceStore workspace) => { workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!); return store.SpecialtyCatalog(); });
api.MapPost("/clinic/specialties", (SpecialtyEdit input, HttpContext ctx, Store store, WorkspaceStore workspace) => store.SaveSpecialty(input, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, workspace));
api.MapPost("/clinic/config", (ClinicFlowConfig input,HttpContext ctx,Store store,WorkspaceStore workspace)=>store.SaveFlow(input,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,workspace));
api.MapGet("/conversations/{id}/patients", async (string id, string? q, HttpContext ctx, PatientIdentity identity) =>
    await identity.Candidates(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id, q, ctx.RequestAborted));
api.MapPost("/conversations/{id}/patient", (string id, PatientLink input, HttpContext ctx, PatientIdentity identity) =>
    identity.Link(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, id, input));
api.MapGet("/conversations/{id}/clinic-context", (string id,int? patientId,HttpContext ctx,PatientContext context) =>
    context.Get(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,id,DateTimeOffset.UtcNow,patientId));
api.MapGet("/conversations/{id}/scheduling", (string id, Store store, ClinicScheduling scheduling) => new { enabled = scheduling.Enabled, items = store.SchedulingHistory(id) });
api.MapGet("/conversations/{id}/booking", (string id, HttpContext ctx, ClinicBooking booking) => booking.History(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
api.MapGet("/conversations/{id}/booking/catalog", (string id, HttpContext ctx, ClinicBooking booking) => booking.Catalog(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, ctx.RequestAborted));
api.MapPost("/conversations/{id}/booking/calendar", (string id, Clinica.Crm.Contracts.BookingCalendarQuery input, HttpContext ctx, ClinicBooking booking) => booking.Calendar(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/booking/slots", (string id, BookingSearchRequest input, HttpContext ctx, ClinicBooking booking) => booking.Search(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/booking/hold", (string id, BookingHoldRequest input, HttpContext ctx, ClinicBooking booking) => booking.Hold(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/booking/{operation}", (string id, string operation, BookingOperationRequest input, HttpContext ctx, ClinicBooking booking) => booking.Operate(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, operation, ctx.RequestAborted));
// Reserva de horário SEM FICHA (nov/2026): o horário fica ocupado no Clinica sem criar paciente (ClinicReservations).
api.MapGet("/conversations/{id}/reservations", (string id, HttpContext ctx, ClinicReservations r) => r.List(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, ctx.RequestAborted));
api.MapPost("/conversations/{id}/reservations", (string id, ReservationCreateRequest input, HttpContext ctx, ClinicReservations r) => r.Create(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/reservations/{reservationId:int}/cancel", (string id, int reservationId, ReservationCancelRequest input, HttpContext ctx, ClinicReservations r) => r.Cancel(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, reservationId, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/reservations/{reservationId:int}/reschedule", (string id, int reservationId, ReservationRescheduleRequest input, HttpContext ctx, ClinicReservations r) => r.Reschedule(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, reservationId, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/scheduling/slots", async (string id, SlotRequest input, HttpContext ctx, ClinicScheduling scheduling) =>
    await scheduling.Slots(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/scheduling/cancel", (string id, StaffCancelRequest input, HttpContext ctx, ClinicScheduling scheduling) => scheduling.Cancel(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapPost("/conversations/{id}/scheduling/reschedule", async (string id, RescheduleRequest input, HttpContext ctx, ClinicScheduling scheduling) =>
    await scheduling.Reschedule(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input, ctx.RequestAborted));
api.MapGet("/conversations/{id}/scheduling/{offerId}/draft", async (string id, string offerId, HttpContext ctx, ClinicScheduling scheduling) =>
    await scheduling.Draft(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, offerId, ctx.RequestAborted));
// Pedidos de retorno (callback) e captação. A ligação é humana; o CRM guarda prazo,
// tentativas, resultado e confere na agenda da clínica se a pessoa marcou horário.
api.MapGet("/callbacks", (string? state, HttpContext ctx, Store store, AccessPolicy access) => {
    var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!; var now = DateTimeOffset.UtcNow; var clinic = store.ClinicData();
    return store.Callbacks().Where(c => access.CanReadCallback(actor, c) && (state is null or "all" || c.State == (state == "done" ? "done" : "open")))
        .Take(500).Select(c => store.View(c, now, clinic));
});
api.MapGet("/callbacks/summary", (int? days, HttpContext ctx, WorkspaceStore workspace, Store store) => {
    workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var span = Math.Clamp(days ?? 30, 1, 366); var now = DateTimeOffset.UtcNow; return store.CallbackSummary(now.AddDays(-span), now.AddMinutes(1), now);
});
api.MapPost("/callbacks", (CallbackInput input, HttpContext ctx, Store store, AccessPolicy access) => {
    var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    if (input.ConversationId is not null) access.Require(actor, input.ConversationId);
    return store.View(store.CreateCallback(actor, input), DateTimeOffset.UtcNow, store.ClinicData());
});
api.MapPost("/callbacks/{id}/{action:regex(^(assign|attempt|close|reopen)$)}", async (string id, string action, HttpContext ctx, Store store, AccessPolicy access, WorkspaceStore workspace) => {
    var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!; access.RequireCallback(actor, id);
    var body = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
    var json = body.RootElement.GetRawText(); var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    var item = action switch {
        "assign" => store.AssignCallback(id, actor, JsonSerializer.Deserialize<CallbackChange>(json, options)!, workspace.Manager(actor)),
        "attempt" => store.RecordAttempt(id, actor, JsonSerializer.Deserialize<CallbackAttemptInput>(json, options)!),
        "close" => store.CloseCallback(id, actor, JsonSerializer.Deserialize<CallbackClose>(json, options)!),
        _ => store.ReopenCallback(id, actor, JsonSerializer.Deserialize<CallbackChange>(json, options)!.Version) };
    return store.View(item, DateTimeOffset.UtcNow, store.ClinicData());
});
api.MapGet("/channels", () => new {
    whatsapp = settings.Inboxes.Select(i => new { i.Sender, i.Name }),
    sms = new { enabled = settings.Sms.Enabled, sender = SmsChannel.Sender, provider = settings.Sms.Label, from = settings.Sms.From, maxSegments = SmsChannel.MaxSegments },
    leads = settings.LeadToken.Length > 0 });
// Relacionamento: sem vir há N dias, novo no BSV e consulta a renovar, lidos do Clinica,
// com o pedido de ligação e a conversa que o CRM já tem para o mesmo telefone.
api.MapGet("/relationship", (bool? refresh, IClinicConnector clinic, RelationshipBoard board, HttpContext ctx) => board.View(clinic, refresh == true, ctx.RequestAborted));
api.MapPost("/relationship/call", (RelationshipCallInput input, IClinicConnector clinic, RelationshipBoard board, HttpContext ctx) =>
    board.Call(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, clinic, input, ctx.RequestAborted));
api.MapGet("/recall",(HttpContext ctx,WorkspaceStore workspace,Store store,IClinicConnector clinic,ClinicFlowWorker worker)=>{
    workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    return Results.Ok(new {configured=clinic.Configured,worker.RecallStatus,worker.LastRecallSync,config=store.RecallConfig(),inactivityDays=store.RecallData()?.InactivityDays??0,preview=store.RecallPreview(DateTimeOffset.UtcNow),
        jobs=store.Jobs().Where(j=>j.Kind is "recall" or "recall-notice").Take(250).Select(j=>new{j.Id,j.Kind,j.State,j.Description,j.At,j.RespondedAt,j.ConversationId,name=j.Recall?.Name,modality=j.Recall?.Modality})});
});
api.MapPost("/recall/config",(RecallConfig input,HttpContext ctx,WorkspaceStore workspace,Store store)=>store.SaveRecall(input,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,workspace));
api.MapPost("/recall/sync",async(HttpContext ctx,WorkspaceStore workspace,ClinicFlowWorker worker)=>{workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);await worker.SyncRecall(ctx.RequestAborted);return Results.Ok();});
api.MapGet("/operations",(HttpContext ctx,WorkspaceStore workspace,Store store,OperationalHealth health)=>{workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);return store.Operations(DateTimeOffset.UtcNow, health.Inspect());});
// Conversas vindas de anúncio da Meta, por anúncio e por dia (Relatórios, só gestão).
api.MapGet("/ads/summary", (DateOnly? de, DateOnly? ate, HttpContext ctx, WorkspaceStore workspace, Store store) =>
{ workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!); return store.ResumoDosAnuncios(de, ate); });
api.MapGet("/operations/health", (HttpContext ctx, WorkspaceStore workspace, OperationalHealth health) => {
    workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!); return health.Inspect();
});
api.MapPost("/operations/rates",(UsageRates input,HttpContext ctx,WorkspaceStore workspace,Store store)=>store.SaveRates(input,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,workspace));
api.MapPost("/operations/reschedule/{id}",(string id,ResolveRequest input,HttpContext ctx,WorkspaceStore workspace,Store store)=>{store.ResolveReschedule(id,input.Note,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,workspace);return Results.Ok();});
api.MapPost("/clinic/jobs/{id}/retry",(string id,HttpContext ctx,Store store,WorkspaceStore workspace)=>{store.RetryDecision(id,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,workspace);return Results.Ok();});
api.MapGet("/clinical-dispatches", (HttpContext ctx, Store store, AccessPolicy access, WorkspaceStore workspace, ClinicalDispatchWorker worker) => {
    var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var visible = access.Conversations(actor).Select(c => c.Id).ToHashSet();
    return new { enabled = worker.Enabled, status = worker.Status, items = store.ClinicalDispatches().Where(x => workspace.Manager(actor) || x.ConversationId is not null && visible.Contains(x.ConversationId)).Take(200) };
});
api.MapPost("/clinic/sync",async(HttpContext ctx,WorkspaceStore workspace,ClinicFlowWorker worker)=>{workspace.RequireManager(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!);await worker.Sync(ctx.RequestAborted);return Results.Ok();});
api.MapPost("/conversations/{id}/specialty",(string id,SpecialtyChange input,HttpContext ctx,Store store,WorkspaceStore workspace)=>store.SetSpecialty(id,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,input.Version,input.Code,workspace));
api.MapPost("/tasks", (CrmTask input, HttpContext ctx, WorkspaceStore workspace, Store store) => {var actor=ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;ctx.RequestServices.GetRequiredService<AccessPolicy>().TaskWrite(actor,input);return workspace.SaveTask(input,actor,store);});
api.MapPost("/quick-replies", (QuickReply input, HttpContext ctx, WorkspaceStore workspace) => {var actor=ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;workspace.RequireManager(actor);return workspace.SaveQuickReply(input,actor);});
api.MapPost("/conversations/{id}/{action:regex(^(claim|transfer|reopen)$)}", (string id, string action, Change change, HttpContext ctx, Store store) => action == "transfer" ? store.RequestTransfer(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, new(change.Version, Guid.NewGuid().ToString(), change.AgentId, change.Queue ?? "", change.Note)) : store.Change(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, action, change));
api.MapPost("/conversations/{id}/resolved", (string id, MarcarResolvido input, HttpContext ctx, Store store) => store.MarcarSituacao(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, input));
api.MapPost("/conversations/{id}/reassign", (string id, Change change, HttpContext ctx, Store store) => store.Reassign(id, ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!, change));
// Nov/2026: o encerramento saiu das telas (só automático: inatividade e fim do dia). A rota fica para os apps antigos ainda instalados.
api.MapPost("/conversations/{id}/close", (string id, ServiceClose input, HttpContext ctx, Store store) => store.CloseService(id,ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!,input));
api.MapPost("/conversations/{id}/reply", async (string id, Reply reply, HttpContext ctx, Store store, IMessageSender sender, RichMessaging rich, MediaStore media) =>
{
    var c = store.Get(id);
    if (settings.SendRestriction(c.Contact, c.Sender) is {} restriction) throw new CrmException(409, restriction);
    var actor = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    // Resolve idempotent retries before calling the provider's template catalog.
    var prior = c.Messages.FirstOrDefault(m => m.Direction == "out" && m.Id == reply.Id);
    var prepared = prior is not null ? prior : await rich.Prepare(c, actor, reply, media);
    var reservation = store.Reserve(id, actor, reply, prepared);
    if (reservation.Created) store.Complete(id, reply.Id, await sender.Send(reservation.Conversation, reservation.Message));
    return store.Get(id);
});
api.MapPost("/demo/incoming", (Store store) =>
{
    if (!settings.Demo) return Results.NotFound();
    store.Receive([new Incoming(Guid.NewGuid().ToString(), settings.Inboxes[0].Sender, "5511999990001", "Marina • exemplo", "Olá! Gostaria de agendar uma consulta. Quais horários vocês têm disponíveis?", "TEXT", DateTimeOffset.UtcNow)]);
    return Results.Ok();
});
api.MapPost("/demo/incoming-sms", (Store store) =>
{
    if (!settings.Demo || !settings.Sms.Enabled) return Results.NotFound();
    store.Receive([new Incoming("sms:" + Guid.NewGuid(), SmsChannel.Sender, "5511987650001", "5511987650001", "Oi, sou a Carla. Pode me ligar? Quero saber do tratamento para enxaqueca.", "TEXT", DateTimeOffset.UtcNow)]);
    return Results.Ok();
});
// Quem a ponte reconheceu (pela senha ou pelo bilhete da Recepção) entra do mesmo jeito.
async Task<IResult> EntrarComoMembro(ClinicLoginResult r, string recusa, HttpContext ctx, ReceptionSessions sessions)
{
    if (r.Member is not { } m) return Results.Json(new { error = r.Error ?? recusa }, statusCode: r.Status is 403 ? 403 : 401);
    var membro = new Agent(m.Login, m.Name, Admin: m.Admin);
    settings.EnsureAgent(membro); // quem entrou antes da próxima releitura da equipe
    var id = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, membro.Id), new Claim(ClaimTypes.Name, membro.Name),
        new Claim(ReceptionSessions.ClaimType, sessions.Start(membro.Id))], CookieAuthenticationDefaults.AuthenticationScheme);
    await ctx.SignInAsync(new ClaimsPrincipal(id)); return Results.Ok();
}
bool AuthorizedWebhook(HttpContext ctx)
{
    if (settings.WebhookPassword.Length < 24) return false;
    var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.WebhookUser + ":" + settings.WebhookPassword));
    return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(ctx.Request.Headers.Authorization.ToString())));
}
// A API OFICIAL da Meta (Cloud API). O GET é a verificação do "Verificar e salvar" do painel;
// o POST é autenticado pela ASSINATURA do corpo (X-Hub-Signature-256 com o segredo do app),
// não pela senha Basic: a Meta não manda cabeçalho de autorização.
app.MapGet("/webhooks/meta", (HttpContext ctx) =>
    MetaWebhooks.Verificar(ctx.Request.Query["hub.mode"], ctx.Request.Query["hub.verify_token"], ctx.Request.Query["hub.challenge"], settings.Meta) is { } challenge
        ? Results.Text(challenge, "text/plain") : Results.StatusCode(403));
app.MapPost("/webhooks/meta", async (HttpContext ctx, Store store) =>
{
    if (!settings.Meta.Enabled) return Results.NotFound();
    using var buffer = new MemoryStream();
    await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted);
    // Só o histórico do celular (coexistência) pode passar de 1 MB, até o teto dele; o resto continua em 1 MB.
    var historicoLigado = HistoryImport.Ligado(app.Configuration);
    if (buffer.Length > (historicoLigado ? HistoryImport.TetoDoCorpo : 1_000_000)) return Results.StatusCode(413);
    var corpo = buffer.ToArray();
    if (!MetaWebhooks.AssinaturaValida(corpo, ctx.Request.Headers["X-Hub-Signature-256"], settings.Meta.AppSecret)) return Results.Unauthorized();
    // Recusa aqui não aparece em lugar nenhum além do log: a Meta tenta de novo e desiste
    // calada. Por isso toda recusa e todo tipo recebido são registrados (sem o conteúdo).
    var log = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("MetaWebhook");
    try
    {
        using var json = JsonDocument.Parse(corpo);
        // Histórico e contatos do celular (coexistência): vão para a fila da importação (HistoryImportWorker), que
        // não dispara fluxo nenhum. O webhook responde à Meta na hora.
        if (historicoLigado && HistoryImport.TemHistorico(json.RootElement))
        {
            var guardado = store.GuardarLoteDoHistorico(System.Text.Encoding.UTF8.GetString(corpo));
            log.LogInformation("Meta: bloco do histórico do celular {Situacao}", guardado ? "na fila" : "recusado (teto ou fila cheia)");
            return Results.Ok(new { received = 0 });
        }
        if (buffer.Length > 1_000_000) return Results.StatusCode(413);
        var (mensagens, relatorios) = MetaWebhooks.Parse(json.RootElement, settings.Meta);
        // Quem é da equipe pergunta ao sistema (StaffWhatsApp): não abre conversa de paciente.
        var equipe = ctx.RequestServices.GetRequiredService<StaffWhatsApp>();
        var pacientes = equipe.Separar(mensagens);
        var recebidas = pacientes.Count > 0 ? store.Receive(pacientes) : 0;
        if (relatorios.Count > 0) store.Receipts(relatorios);
        // Coexistência (nov/2026): o que a recepção mandou pelo app do celular (eco) e a edição/apagar. O eco a
        // um número da equipe não vira conversa de paciente. Sem coexistência a Meta não manda nada disso.
        var (ecos, alteracoes) = MetaWebhooks.ParseCoexistencia(json.RootElement, settings.Meta);
        var ecosDePacientes = equipe.SemEcosDaEquipe(ecos);
        if (ecosDePacientes.Count > 0) store.ReceberEcos(ecosDePacientes);
        if (alteracoes.Count > 0) store.AplicarAlteracoes(alteracoes);
        if (ecos.Count + alteracoes.Count > 0) log.LogInformation("Meta: {Ecos} eco(s) do celular, {Alteracoes} edição(ões)/apagar", ecos.Count, alteracoes.Count);
        if (mensagens.Count > 0) log.LogInformation("Meta: {Recebidas} nova(s) de {Total} mensagem(ns) — tipos {Tipos}", recebidas, mensagens.Count, string.Join(",", mensagens.Select(m => m.MediaUrl is null ? m.Type : m.Type + "+midia")));
        return Results.Ok(new { received = recebidas });
    }
    catch (Exception ex) when (ex is CrmException or JsonException or InvalidOperationException or KeyNotFoundException)
    {
        log.LogWarning("Meta: webhook recusado ({Erro}: {Mensagem})", ex.GetType().Name, ex.Message);
        throw;
    }
});
// Leads from the clinic site or ad forms. Separate secret from the webhook password: the
// site form runs on another server, and leaking it must not open the WhatsApp webhooks.
app.MapPost("/webhooks/leads", async (HttpContext ctx, Store store) =>
{
    if (settings.LeadToken.Length < 24) return Results.NotFound();
    var token = ctx.Request.Headers["X-CRM-Lead-Token"].ToString();
    if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(token)), SHA256.HashData(Encoding.UTF8.GetBytes(settings.LeadToken)))) return Results.Unauthorized();
    var input = await JsonSerializer.DeserializeAsync<LeadInput>(ctx.Request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web), ctx.RequestAborted)
        ?? throw new CrmException(400, "Cadastro vazio.");
    var item = store.CaptureLead(input);
    return Results.Ok(new { received = true, id = item.Id });
});
// SMS replies and delivery reports, with the Basic webhook credentials:
// the generic API (Brevo) sends the header; Twilio uses https://user:pass@host/...;
// Zenvia accepts a custom Authorization header in its subscription.
app.MapPost("/webhooks/sms/{kind}", async (string kind, HttpContext ctx, Store store) =>
{
    if (!AuthorizedWebhook(ctx)) return Results.Unauthorized();
    if (!settings.Sms.Enabled) return Results.NotFound();
    if (kind == "incoming" && ctx.Request.HasFormContentType)
        return Results.Ok(new { received = store.Receive(SmsWebhooks.ParseForm(await ctx.Request.ReadFormAsync(ctx.RequestAborted))) });
    using var json = await JsonDocument.ParseAsync(ctx.Request.Body);
    if (kind == "incoming") return Results.Ok(new { received = store.Receive(SmsWebhooks.Parse(json.RootElement)) });
    if (kind == "reports") { store.Receipts(SmsWebhooks.ParseReports(json.RootElement)); return Results.Ok(); }
    return Results.NotFound();
});
_ = app.Services.GetRequiredService<Store>();
app.Run();
public partial class Program { }
