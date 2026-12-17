using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;

// O CONTRATO DA API PARA OS APPS (docs/api-para-os-apps.md). A tela nativa do WhatsApp da Recepção
// (repositório Clinica) desserializa as respostas de /api/* nos records de ApiParaOsApps.cs. Cada
// teste chama a rota pelo app em memória, como o app chamaria, e REPROVA quando uma propriedade que
// o record declara não vem no JSON (por reflexão, em camelCase, descendo nos records aninhados).
// Campo NOVO no JSON não quebra nada (o app ignora o que não conhece); campo que some ou muda de
// nome quebra aqui, e não na clínica na segunda de manhã.
public sealed class ApiParaOsAppsTests : IDisposable
{
    // O SHA-256 de src/Clinica.Crm/ApiParaOsApps.cs (com \r\n trocado por \n). O repositório Clinica
    // tem o MESMO teste, com a MESMA constante, sobre src/Clinica.Application/Modelos/Crm/ContratosDoCrm.cs.
    // FALHOU? Alguém mexeu no contrato. Antes de trocar a constante: (1) campo novo só no FIM do record e
    // com valor padrão — nunca renomear nem remover; (2) copie o arquivo inteiro para o Clinica (só o
    // namespace muda — ver o cabeçalho dele) e troque a constante lá também, no PR que sai junto deste;
    // (3) diga no PR que o contrato mudou. Trocar só a constante daqui esconde a quebra até a clínica.
    const string HashDoContrato = "0551ab08cdff67eafd3a2bfe9f26da5ffa0a586f6ca03b05d887538e0ff85f65";

    const string Remetente = "5511000000001", Paciente = "5511999990001", OutroPaciente = "5511999990002";
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    readonly ProductionFixture fixture = new();
    readonly WebApplicationFactory<Program> factory;
    readonly ClinicLoginHttpTests.TeamClinic clinic = new();
    readonly Store store;
    /// <summary>O @SemDor destes testes: as respostas fixas da demonstração, com "desligado" e "não respondeu" à mão.</summary>
    readonly SemDorDeTeste semdor = new();

    public ApiParaOsAppsTests()
    {
        // A instalação da clínica: login do sistema (bilhete da Recepção), envio ligado ao destinatário
        // de teste do piloto, anexos ligados (CRM_PUBLIC_URL https do fixture). O provedor é falso.
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["META_WA_WABA_ID"] = "1234567890"; fixture.Values["META_WA_TEST_RECIPIENT"] = Paciente;
        fixture.Values["AllowedHosts"] = "localhost"; fixture.Values["CRM_WEBHOOK_PORT"] = "5188";
        fixture.Values["CRM_CLINIC_LOGIN"] = "true"; fixture.Values["CRM_SEND_ENABLED"] = "true";
        fixture.Values["CRM_CLINIC_URL"] = "http://10.8.0.1:5190"; fixture.Values["CRM_CLINIC_KEY"] = new string('k', 48);
        fixture.Values.Remove("CRM_AGENTS_FILE");
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s => {
                s.RemoveAll<IHostedService>();
                s.RemoveAll<IClinicConnector>(); s.AddSingleton<IClinicConnector>(clinic);
                s.RemoveAll<IMessageSender>(); s.AddSingleton<IMessageSender>(new ProvedorAceita());
                s.RemoveAll<RichMessaging>();
                s.AddSingleton(sp => new RichMessaging(sp.GetRequiredService<Settings>(), new HttpClient(new ModelosDaMeta())));
                s.RemoveAll<ISemDorSecretaria>(); s.AddSingleton<ISemDorSecretaria>(semdor);
            });
        });
        factory.Services.GetRequiredService<Settings>().ReplaceAgents(ClinicTeamWorker.Agentes(clinic.Membros));
        store = factory.Services.GetRequiredService<Store>();
    }

    // ---------- §4: entrar a partir de um cliente HTTP ----------

    [Fact] public async Task Entrada_pelo_bilhete_segue_o_roteiro_do_paragrafo_4()
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        // 1. anônimo: o csrf e o cookie antiforgery; ninguém logado.
        var anonima = Contrato<AppSession>(await Json(await client.GetAsync("/api/session")));
        Assert.Null(anonima.AgentId); Assert.False(string.IsNullOrEmpty(anonima.Csrf));
        Assert.Empty(anonima.Inboxes); Assert.Null(anonima.Sms);
        // 2. o bilhete, com o X-CSRF-TOKEN do passo 1 (corpo = AppTicketLogin).
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", anonima.Csrf);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/login/ticket", new AppTicketLogin("bilhete-bom"), Web)).StatusCode);
        // 3. logado: agentId e um csrf NOVO (o antiforgery amarra o token à pessoa).
        var logada = Contrato<AppSession>(await Json(await client.GetAsync("/api/session")));
        Assert.Equal("ana", logada.AgentId);
        Assert.NotEqual(anonima.Csrf, logada.Csrf);
        Assert.Contains(logada.Agents, a => a.Id == "ana");
        Assert.Contains(logada.Inboxes, i => i.Sender == Remetente);
        Assert.NotNull(logada.Sms); Assert.True(logada.AttachmentsEnabled); Assert.True(logada.SendEnabled);
        // 4. escrever com o csrf ANTIGO é recusado com AppError; com o novo, passa.
        Assert.Equal(HttpStatusCode.BadRequest, (await Postar(client, "/api/presence", new { }, anonima.Csrf)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Postar(client, "/api/presence", new { }, logada.Csrf)).StatusCode);
    }

    [Fact] public async Task Bilhete_recusado_e_lista_sem_sessao_respondem_AppError()
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/conversations")).StatusCode);
        var anonima = Contrato<AppSession>(await Json(await client.GetAsync("/api/session")));
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", anonima.Csrf);
        var r = await client.PostAsJsonAsync("/api/login/ticket", new AppTicketLogin("bilhete-velho"), Web);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("Bilhete vencido.", Contrato<AppError>(await Json(r, aceitarErro: true)).Error);
    }

    // ---------- A lista ----------

    [Fact] public async Task Lista_traz_o_AppConversationSummary_com_o_tick_da_ultima_mensagem()
    {
        var id = Receber(Paciente, "Paciente fictício", "Bom dia");
        using var ana = await PeloBilhete();
        var linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal((id, "whatsapp", "in", "received", 1, "Bom dia"), (linha.Id, linha.Channel, linha.PreviewDirection, linha.PreviewStatus, linha.Unread, linha.Preview));

        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(linha.Version, Guid.NewGuid().ToString("D"), "Olá! Como posso ajudar?"))));
        linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal(("out", "accepted", "ana"), (linha.PreviewDirection, linha.PreviewStatus, linha.AgentId));

        // O webhook de "lida" (Store.Receipts) chega ao tick da lista.
        store.Receipts([new(c.Messages.Last().Id, "seen")]);
        linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal("seen", linha.PreviewStatus);

        // read → 200 sem corpo; a contagem de não lidas é de QUEM pediu.
        Assert.Equal(HttpStatusCode.OK, (await Postar(ana, $"/api/conversations/{id}/read", new AppReadMarker(1))).StatusCode);
        Assert.Equal(0, Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Unread);
    }

    // Dez/2026: "Resolvido / Não resolvido" nos apps — o AppResolved vai pela rota do CRM e a situação volta na lista e na conversa.
    [Fact] public async Task Resolvido_vai_pelo_AppResolved_e_volta_na_lista_e_na_conversa()
    {
        var id = Receber(Paciente, "Paciente fictício", "Bom dia");
        using var ana = await PeloBilhete();
        var linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal(("attend", (DateTimeOffset?)null), (linha.InboxState, linha.ResolvedAt));

        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/resolved", new AppResolved(linha.Version, true, "scheduled"))));
        Assert.Equal(("resolved", "ana", "scheduled", true), (c.InboxState, c.ResolvedBy, c.ResolvedReason, c.Closed));
        linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal(("resolved", "ana", "scheduled"), (linha.InboxState, linha.ResolvedBy, linha.ResolvedReason));
        Assert.NotNull(linha.ResolvedAt);

        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/resolved", new AppResolved(c.Version, false))));
        Assert.Equal(("attend", false), (c.InboxState, c.Closed));
    }

    [Fact] public async Task Marcar_como_nao_lida_conta_a_ultima_so_para_quem_pediu_volta_no_desde_e_abrir_limpa()
    {
        using var ana = await PeloBilhete();
        using var direcao = await PelaSenha("direcao");
        // Sem mensagem recebida (conversa começada pela clínica): 400 com AppError.
        var nova = Contrato<AppConversation>(await Json(await Postar(ana, "/api/conversations", new AppNewConversation(Remetente, Paciente, "Paciente fictício"))));
        var semRecebida = await Postar(ana, $"/api/conversations/{nova.Id}/unread", new { });
        Assert.Equal(HttpStatusCode.BadRequest, semRecebida.StatusCode);
        Assert.Equal("Não há mensagem recebida para marcar como não lida.", Contrato<AppError>(await Json(semRecebida, aceitarErro: true)).Error);

        var id = Receber(Paciente, "Paciente fictício", "Bom dia"); Receber(Paciente, "Paciente fictício", "Tem horário amanhã?");
        Assert.Equal(nova.Id, id);
        Envelhecer(id); // a conversa "não mudou": o que a traz de volta no desde é só a marca
        var versao = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}"))).Version;
        Assert.Equal(HttpStatusCode.OK, (await Postar(ana, $"/api/conversations/{id}/read", new AppReadMarker(2))).StatusCode);

        // unread → 200 sem corpo ({} é aceito e ignorado); só a última recebida volta a contar, e só para a Ana.
        var r = await Postar(ana, $"/api/conversations/{id}/unread", new { });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.Equal("", await r.Content.ReadAsStringAsync());
        Assert.Equal(1, Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Unread);
        Assert.Equal(2, Contrato<AppConversationSummary[]>(await Json(await direcao.GetAsync("/api/conversations"))).Single(c => c.Id == id).Unread);
        // A conversa não ganhou versão nova (ninguém toma 409 por causa disso).
        Assert.Equal(versao, Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}"))).Version);

        // O desde de quem marcou traz a linha com o unread novo; o de quem não mexeu na marca, não.
        var desde = Url(DateTimeOffset.UtcNow);
        var linha = Assert.Single(Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + desde))).Conversations);
        Assert.Equal((id, 1), (linha.Id, linha.Unread));
        Assert.Empty(Contrato<AppConversationsSince>(await Json(await direcao.GetAsync("/api/conversations?desde=" + desde))).Conversations);

        // Abrir a conversa (o /read de sempre) zera de novo.
        Assert.Equal(HttpStatusCode.OK, (await Postar(ana, $"/api/conversations/{id}/read", new AppReadMarker(2))).StatusCode);
        Assert.Equal(0, Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Unread);

        // Sem o X-CSRF-TOKEN da sessão: recusado como toda escrita, e a marca não muda.
        Assert.Equal(HttpStatusCode.BadRequest, (await Postar(ana, $"/api/conversations/{id}/unread", new { }, "csrf-errado")).StatusCode);
        Assert.Equal(2, store.ReadMarkers("ana")[id]);
    }

    [Fact] public async Task Conversa_nova_sem_mensagem_tem_previa_sem_tick()
    {
        using var ana = await PeloBilhete();
        var nova = Contrato<AppConversation>(await Json(await Postar(ana, "/api/conversations", new AppNewConversation(Remetente, Paciente, "Paciente novo"))));
        Assert.Empty(nova.Messages);
        var linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal((nova.Id, "in", "", "Nova conversa"), (linha.Id, linha.PreviewDirection, linha.PreviewStatus, linha.Preview));
    }

    [Fact] public async Task Figurinha_chega_marcada_na_conversa_e_a_lista_diz_Figurinha()
    {
        // Gravada e relida do banco: a marca sobrevive ao JSON da conversa e chega ao AppMessage.
        store.Receive([new(Guid.NewGuid().ToString("N"), Remetente, Paciente, "Paciente fictício", "", "IMAGE", DateTimeOffset.UtcNow, "meta-media:987654321", Sticker: true)]);
        var id = store.List().Single(c => c.Contact == Paciente).Id;
        using var ana = await PeloBilhete();
        Assert.Equal("Figurinha", Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Preview);
        var m = Assert.Single(Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}"))).Messages);
        Assert.Equal(("IMAGE", true), (m.Type, m.Sticker));
    }

    [Fact] public async Task Lista_desde_traz_so_o_que_mudou_as_encerradas_e_o_agora()
    {
        var a = Receber(Paciente, "Paciente A", "Oi"); var b = Receber(OutroPaciente, "Paciente B", "Olá");
        Envelhecer(a, b);
        using var ana = await PeloBilhete();
        var antes = DateTimeOffset.UtcNow;
        var tudo = Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(antes.AddDays(-1)))));
        Assert.Equal(new[] { a, b }.Order(), tudo.Conversations.Select(c => c.Id).Order());
        Assert.Empty(tudo.Closed);
        Assert.InRange(tudo.Now, antes, DateTimeOffset.UtcNow);

        // Nada mudou desde o "now": a resposta vem vazia (é o que torna a releitura de 7 s barata).
        var nada = Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(tudo.Now))));
        Assert.Empty(nada.Conversations); Assert.Empty(nada.Closed);

        // Assumir A carimba UpdatedAt: só A volta.
        var linhaA = tudo.Conversations.Single(c => c.Id == a);
        var assumida = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{a}/claim", new AppChange(linhaA.Version, null, null))));
        var mudou = Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(nada.Now))));
        Assert.Equal(a, Assert.Single(mudou.Conversations).Id);

        // Encerrar A: ela volta E o id dela vem em "closed".
        Envelhecer(a);
        var desde = DateTimeOffset.UtcNow;
        Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{a}/close", new AppClose(assumida.Version, "resolved", "Dúvida respondida no teste."))));
        var encerrada = Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(desde))));
        var linha = Assert.Single(encerrada.Conversations);
        Assert.True(linha.Closed); Assert.Equal(new[] { a }, encerrada.Closed);
        Assert.Equal("resolved", linha.Resolution!.Outcome);
    }

    [Fact] public async Task Lista_desde_repete_o_que_mudou_na_margem_e_le_o_mais_sem_codificar()
    {
        var id = Receber(Paciente, "Paciente A", "Oi");
        using var ana = await PeloBilhete();
        // Salva AGORA e pergunta "desde agora": a margem (ListaDesde.Margem) devolve a conversa — uma escrita
        // carimbada antes do "desde" e confirmada depois da leitura anterior não se perde.
        var agora = DateTimeOffset.UtcNow;
        Assert.Equal(id, Assert.Single(Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(agora)))).Conversations).Id);
        // "+00:00" sem codificar chega como espaço; o CRM devolve o "+".
        var cru = agora.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffff+00:00");
        Assert.Single(Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + cru))).Conversations);
        // Inválido: 400 com a frase.
        var r = await ana.GetAsync("/api/conversations?desde=ontem");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("desde", Contrato<AppError>(await Json(r, aceitarErro: true)).Error);
    }

    [Fact] public async Task Webhook_de_entrega_e_de_lida_volta_no_desde()
    {
        var id = Receber(Paciente, "Paciente A", "Oi");
        using var ana = await PeloBilhete();
        var linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(linha.Version, Guid.NewGuid().ToString("D"), "Bom dia!"))));
        foreach (var estado in new[] { "delivered", "seen" })
        {
            Envelhecer(id);
            var desde = DateTimeOffset.UtcNow;
            store.Receipts([new(c.Messages.Last().Id, estado)]);
            var r = Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(desde))));
            Assert.Equal(estado, Assert.Single(r.Conversations).PreviewStatus);
        }
    }

    // ---------- A conversa e as escritas ----------

    [Fact] public async Task Conversa_e_cada_escrita_devolvem_o_AppConversation()
    {
        var id = Receber(Paciente, "Paciente fictício", "Preciso remarcar");
        using var ana = await PeloBilhete();
        var c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        Assert.Equal(("in", "received"), (c.Messages.Single().Direction, c.Messages.Single().Status));

        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/claim", new AppChange(c.Version, null, null))));
        Assert.Equal("ana", c.AgentId);
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/notes", new AppNoteRequest(c.Version, Guid.NewGuid().ToString("D"), "Prefere à tarde."))));
        Assert.Equal("Prefere à tarde.", Assert.Single(c.Notes).Text);

        var envio = Guid.NewGuid().ToString("D");
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(c.Version, envio, "Claro! Qual horário?"))));
        Assert.Equal(("out", "accepted", "ana"), (c.Messages.Last().Direction, c.Messages.Last().Status, c.Messages.Last().AgentId));
        // Repetir o MESMO envio (a resposta se perdeu) não cria segunda mensagem (regra 4).
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(c.Version, envio, "Claro! Qual horário?"))));
        Assert.Single(c.Messages, m => m.Id == envio);

        // Modelo aprovado: Template preenchido e Text vazio.
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply",
            new AppReply(c.Version, Guid.NewGuid().ToString("D"), "", Template: new AppTemplateSelection("semdor_confirmacao", "pt_BR", ["Ana"])))));
        Assert.Equal(("TEMPLATE", "semdor_confirmacao"), (c.Messages.Last().Type, c.Messages.Last().Template!.Name));

        // Anexo: multipart → AppAttachment; o Id vai no AppReply.AttachmentId.
        using var form = new MultipartFormDataContent();
        var pdf = new ByteArrayContent("%PDF-1.4\nconteúdo fictício"u8.ToArray()); pdf.Headers.ContentType = new("application/pdf");
        form.Add(pdf, "file", "Orientações.pdf");
        var anexo = Contrato<AppAttachment>(await Json(await ana.PostAsync($"/api/conversations/{id}/attachments", form)));
        Assert.Equal((id, "Orientações.pdf", "application/pdf"), (anexo.ConversationId, anexo.Name, anexo.Mime));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(c.Version, Guid.NewGuid().ToString("D"), "Segue o documento.", anexo.Id))));
        Assert.Equal((anexo.Id, "Orientações.pdf"), (c.Messages.Last().AttachmentId, c.Messages.Last().FileName));

        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/patient", new AppPatientLink(4321, "Paciente Fictício da Silva", c.Version))));
        Assert.Equal((4321, "Paciente Fictício da Silva"), (c.PatientId, c.PatientName));

        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/close", new AppClose(c.Version, "scheduled", "Remarcado para quinta à tarde."))));
        Assert.True(c.Closed); Assert.NotNull(c.ClosedAt);
        Assert.Equal(("scheduled", "ana"), (Assert.Single(c.Resolutions).Outcome, c.Resolutions[0].ActorId));
        Assert.Contains(c.Audit, a => a.Action.StartsWith("Concluiu", StringComparison.Ordinal));

        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reopen", new AppChange(c.Version, null, null))));
        Assert.False(c.Closed);
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/transfer", new AppChange(c.Version, null, "Agendamento", "Paciente quer falar do pacote."))));
        Assert.Equal(id, c.Id);
    }

    // ---------- Transferência para uma pessoa: pedido que espera o aceite ----------

    [Fact] public async Task Transferir_para_uma_pessoa_vira_pedido_que_quem_recebe_ve_e_aceita()
    {
        var id = Receber(Paciente, "Paciente fictício", "Quero falar do pacote");
        using var ana = await PeloBilhete();
        using var direcao = await PelaSenha("direcao");
        var c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        Assert.Null(c.PendingTransfer);
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/claim", new AppChange(c.Version, null, null))));

        // Para uma PESSOA a conversa NÃO muda de mãos: nasce o pedido, e ela continua com quem pediu.
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/transfer",
            new AppChange(c.Version, "direcao", "Recepção", "Paciente quer falar do pacote."))));
        Assert.Equal("ana", c.AgentId);
        var pedido = Assert.IsType<AppPendingTransfer>(c.PendingTransfer);
        Assert.Equal(("ana", "direcao", "Paciente quer falar do pacote."), (pedido.From, pedido.To, pedido.Note));

        // A lista de quem recebe traz o pedido (é o que acende o "Aceitar" na tela dos apps), e o ?desde= também.
        var linha = Contrato<AppConversationSummary[]>(await Json(await direcao.GetAsync("/api/conversations"))).Single(x => x.Id == id);
        Assert.Equal(pedido.Id, linha.PendingTransfer?.Id);
        var desde = Contrato<AppConversationsSince>(await Json(await direcao.GetAsync("/api/conversations?desde=" + Url(DateTimeOffset.UtcNow.AddMinutes(-1)))));
        Assert.Equal(pedido.Id, desde.Conversations.Single(x => x.Id == id).PendingTransfer?.Id);

        // Recusar sem motivo é recusado com a frase; aceitar devolve a conversa, que passa a ser de quem aceitou.
        var semMotivo = await Postar(direcao, $"/api/transfers/{pedido.Id}/reject", new AppTransferDecision());
        Assert.Equal(HttpStatusCode.BadRequest, semMotivo.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(Contrato<AppError>(await Json(semMotivo, aceitarErro: true)).Error));
        var decidido = Contrato<AppTransferDecided>(await Json(await Postar(direcao, $"/api/transfers/{pedido.Id}/accept", new AppTransferDecision())));
        Assert.Equal(id, decidido.ConversationId);
        c = Contrato<AppConversation>(await Json(await direcao.GetAsync($"/api/conversations/{id}")));
        Assert.Equal("direcao", c.AgentId);
        Assert.Null(c.PendingTransfer);
        // Repetir o aceite (a resposta se perdeu) é inofensivo.
        Assert.Equal(id, Contrato<AppTransferDecided>(await Json(await Postar(direcao, $"/api/transfers/{pedido.Id}/accept", new AppTransferDecision()))).ConversationId);
    }

    [Fact] public async Task Quem_pediu_cancela_quem_recebe_recusa_com_motivo_e_o_setor_passa_na_hora()
    {
        var id = Receber(Paciente, "Paciente fictício", "Oi");
        using var ana = await PeloBilhete();
        using var direcao = await PelaSenha("direcao");
        var c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/claim", new AppChange(c.Version, null, null))));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/transfer", new AppChange(c.Version, "direcao", "Recepção"))));
        var primeiro = c.PendingTransfer!.Id;
        // Quem recebe não cancela; quem pediu, sim.
        Assert.Equal(HttpStatusCode.Forbidden, (await Postar(direcao, $"/api/transfers/{primeiro}/cancel", new AppTransferDecision())).StatusCode);
        Contrato<AppTransferDecided>(await Json(await Postar(ana, $"/api/transfers/{primeiro}/cancel", new AppTransferDecision())));
        c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        Assert.Equal("ana", c.AgentId); Assert.Null(c.PendingTransfer);

        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/transfer", new AppChange(c.Version, "direcao", "Recepção"))));
        Contrato<AppTransferDecided>(await Json(await Postar(direcao, $"/api/transfers/{c.PendingTransfer!.Id}/reject", new AppTransferDecision("Estou no caixa agora."))));
        c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        Assert.Equal("ana", c.AgentId); Assert.Null(c.PendingTransfer);

        // Para a FILA (o setor), sem pessoa: passa na hora, sem pedido pendente.
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/transfer", new AppChange(c.Version, null, "Agendamento"))));
        Assert.Null(c.AgentId); Assert.Equal("Agendamento", c.Queue); Assert.Null(c.PendingTransfer);
    }

    [Fact] public async Task Saudacao_traz_as_opcoes_e_a_lista_mostra_o_paciente_depois_da_automatica()
    {
        // Caixa única (dez/2026): cada opção da saudação é um filtro do app, achado pela etiqueta.
        store.ReceptionPreset(store.FlowConfig().Version, "direcao", factory.Services.GetRequiredService<WorkspaceStore>());
        using var ana = await PeloBilhete();
        var saudacao = Contrato<AppGreeting>(await Json(await ana.GetAsync("/api/greeting")));
        Assert.Equal(["Clínica SemDor", "SemDor Acupuntura", "Clínica Mater Yang", "Outras especialidades"], saudacao.Options!.Select(o => o.Label));
        Assert.Equal("setor-clinica-mater-yang", saudacao.Options![2].LabelId);

        // A saudação sai automática: a linha continua mostrando o que o paciente escreveu, sem tick de resposta.
        var id = Receber(Paciente, "Paciente fictício", "Bom dia");
        var menu = store.Jobs().Single(j => j.ConversationId == id && j.Kind == "menu");
        Assert.NotNull(store.TakeFlowJob(menu.Id));
        var enviada = store.ReserveFlowMessage(menu, new() { Text = menu.Text, Interactive = menu.Interactive, Type = "INTERACTIVE" });
        store.Complete(id, enviada.Message.Id, new("simulated")); store.FinishJob(menu.Id, "simulated", "Teste");
        var linha = Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))).Single(c => c.Id == id);
        Assert.Equal(("Bom dia", "in", "received", true), (linha.Preview, linha.PreviewDirection, linha.PreviewStatus, linha.AwaitingMenu));

        // Escolheu: a conversa ganha a etiqueta da opção, que é a do filtro.
        store.Receive([new(Guid.NewGuid().ToString("N"), Remetente, Paciente, "Paciente fictício", menu.Interactive!.Choices[2].Id, "TEXT", DateTimeOffset.UtcNow)]);
        linha = Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))).Single(c => c.Id == id);
        Assert.Contains(saudacao.Options![2].LabelId, linha.Labels!); Assert.Null(linha.AgentId); Assert.Equal("in", linha.PreviewDirection);
    }

    [Fact] public async Task Sessao_diz_se_o_lembrete_automatico_esta_ligado()
    {
        using var ana = await PeloBilhete();
        Assert.False(Contrato<AppSession>(await Json(await ana.GetAsync("/api/session"))).RemindersEnabled);
        var config = store.FlowConfig();
        config.RemindersEnabled = true; config.TemplateName = "semdor_lembrete_sessao"; config.Sender = Remetente;
        store.SaveFlow(config, "direcao", factory.Services.GetRequiredService<WorkspaceStore>());
        Assert.True(Contrato<AppSession>(await Json(await ana.GetAsync("/api/session"))).RemindersEnabled);
    }

    [Fact] public async Task Devolver_a_fila_pela_gestao_devolve_o_AppConversation()
    {
        var id = Receber(Paciente, "Paciente fictício", "Oi");
        using var ana = await PeloBilhete();
        var c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/claim", new AppChange(c.Version, null, null))));
        // Administrador é quem gerencia usuários no Clinica, não o primeiro da lista da ponte: a Ana
        // (primeira) não reorganiza; a direção, sim (Store.TeamProfiles seguia "o primeiro é admin").
        var recusa = await Postar(ana, $"/api/conversations/{id}/reassign", new AppChange(c.Version, null, "Recepção", "Tentativa da própria atendente."));
        Assert.Equal(HttpStatusCode.Forbidden, recusa.StatusCode);
        Contrato<AppError>(await Json(recusa, aceitarErro: true));
        using var direcao = await PelaSenha("direcao");
        c = Contrato<AppConversation>(await Json(await Postar(direcao, $"/api/conversations/{id}/reassign", new AppChange(c.Version, null, "Recepção", "Ana saiu mais cedo; volta para a fila."))));
        Assert.Null(c.AgentId);
    }

    // A DONA devolve à fila pelo /transfer sem responsável (o "Transferir" do CRM web): o /reassign acima é da gestão.
    // É a rota do "Com você → Devolver" e do "Passar o turno" dos apps (25/10).
    [Fact] public async Task Devolver_a_fila_pela_dona_e_o_transfer_sem_responsavel_e_a_nota_fica()
    {
        var id = Receber(Paciente, "Paciente fictício", "Oi");
        using var ana = await PeloBilhete();
        var c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/claim", new AppChange(c.Version, null, null))));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/transfer", new AppChange(c.Version, null, c.Queue, "Fim do turno da manhã."))));
        Assert.Null(c.AgentId);
        Assert.Contains(c.Notes, n => n.Text.Contains("Fim do turno da manhã."));
        Assert.False(c.Closed);
    }

    // ---------- A presença do app (25/10) ----------

    // O app pulsa /api/presence enquanto a pessoa está logada (decisão da direção: o app conta como conectado). A resposta é o
    // AppPresence; depois da saída (logout), o pulso é 401 — e o app para de pulsar antes de sair.
    [Fact] public async Task Pulso_de_presenca_do_app_segue_o_contrato_e_acaba_com_a_saida()
    {
        using var ana = await PeloBilhete();
        var pulso = Contrato<AppPresence>(await Json(await Postar(ana, "/api/presence", new { })));
        Assert.True(pulso.Connected);
        Assert.Equal(ReceptionSessions.LeaseSeconds, pulso.LeaseSeconds);
        Assert.Contains(store.TeamConnections(), t => t.Id == "ana" && t.Connected);

        Assert.Equal(HttpStatusCode.OK, (await Postar(ana, "/api/logout", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Postar(ana, "/api/presence", new { })).StatusCode);
        Assert.Contains(store.TeamConnections(), t => t.Id == "ana" && !t.Connected);
    }

    [Fact] public async Task Escrita_recusada_responde_AppError_e_o_id_do_envio_e_Guid_com_hifens()
    {
        var id = Receber(Paciente, "Paciente fictício", "Oi");
        using var ana = await PeloBilhete();
        var c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        // Version velha: 409 com a frase (o app relê e mostra).
        var r = await Postar(ana, $"/api/conversations/{id}/claim", new AppChange(c.Version - 1, null, null));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(Contrato<AppError>(await Json(r, aceitarErro: true)).Error));
        // ATENÇÃO, app: o servidor exige Guid no formato "D" (com hífens) em AppReply.Id e AppNoteRequest.Id.
        // O comentário de AppReply diz "N"; quem manda "N" recebe 400. (Ver o relatório do PR 0.)
        r = await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(c.Version, Guid.NewGuid().ToString("N"), "Olá"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Contrato<AppError>(await Json(r, aceitarErro: true));
    }

    // ---------- Catálogos ----------

    [Fact] public async Task Modelos_e_area_de_trabalho_seguem_o_contrato()
    {
        var workspace = factory.Services.GetRequiredService<WorkspaceStore>();
        workspace.SaveQuickReply(new QuickReply { Id = Guid.NewGuid().ToString(), Title = "Endereço", Text = "Rua Fictícia, 100." }, "direcao");
        using var ana = await PeloBilhete();
        var modelos = Contrato<AppTemplate[]>(await Json(await ana.GetAsync($"/api/templates/{Remetente}")));
        var modelo = Assert.Single(modelos);
        Assert.Equal(("semdor_confirmacao", 1, true), (modelo.Name, modelo.Parameters, modelo.Supported));
        Assert.Equal(new[] { "Sim, pode falar", "Agora não" }, modelo.Buttons);

        var area = Contrato<AppWorkspace>(await Json(await ana.GetAsync("/api/workspace")));
        Assert.Equal("Endereço", Assert.Single(area.QuickReplies).Title);
        Assert.Equal(Store.Outcomes.Keys.Order(), area.Outcomes.Keys.Order());
    }

    // ---------- O @SemDor das secretárias (a tela de WhatsApp dos apps, 24/10) ----------

    [Fact] public async Task SemDor_estado_sugestao_revisao_e_resumo_seguem_o_contrato()
    {
        var id = Receber(Paciente, "Maria das Graças", "Bom dia, preciso remarcar a sessão de hoje");
        using var ana = await PeloBilhete();
        var estado = Contrato<AppSemDorState>(await Json(await ana.GetAsync("/api/semdor/estado")));
        Assert.True(estado.Ligada); Assert.True(estado.Funcionando); Assert.Equal("", estado.UltimaFalha);

        // Campo vazio: a sugestão (o primeiro nome só, nunca o sobrenome). Nada é enviado: a conversa não muda.
        var antes = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        var sugestao = Contrato<AppSemDorSuggestion>(await Json(await Postar(ana, $"/api/conversations/{id}/semdor/sugestao", new AppSemDorRequest(null))));
        Assert.Equal("sugestao", sugestao.Modo);
        Assert.Contains("Maria", sugestao.Texto); Assert.DoesNotContain("Graças", sugestao.Texto);
        // Campo com texto: a revisão, sem mudar o sentido.
        var revisao = Contrato<AppSemDorSuggestion>(await Json(await Postar(ana, $"/api/conversations/{id}/semdor/sugestao", new AppSemDorRequest("pode vir quinta as 14h"))));
        Assert.Equal(("revisao", "Pode vir quinta as 14h."), (revisao.Modo, revisao.Texto));
        // O resumo vai sem corpo útil (o app manda {}), como o CRM web.
        var resumo = Contrato<AppSemDorSummary>(await Json(await Postar(ana, $"/api/conversations/{id}/semdor/resumo", new { })));
        Assert.Equal("Bom dia, preciso remarcar a sessão de hoje", resumo.Quer);
        var depois = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        Assert.Equal((antes.Version, antes.Messages.Length), (depois.Version, depois.Messages.Length));
    }

    [Fact] public async Task SemDor_desligado_ou_sem_resposta_responde_AppError_com_a_frase_para_a_tela()
    {
        var id = Receber(Paciente, "Paciente fictício", "Oi");
        using var ana = await PeloBilhete();
        semdor.Falhando = true;
        var r = await Postar(ana, $"/api/conversations/{id}/semdor/sugestao", new AppSemDorRequest(null));
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.StartsWith("O @SemDor não respondeu agora.", Contrato<AppError>(await Json(r, aceitarErro: true)).Error);
        r = await Postar(ana, $"/api/conversations/{id}/semdor/resumo", new { });
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Contrato<AppError>(await Json(r, aceitarErro: true));
        // Quem não é da gestão vê que falhou, não o motivo (o motivo pode citar a conta da Anthropic).
        var estado = Contrato<AppSemDorState>(await Json(await ana.GetAsync("/api/semdor/estado")));
        Assert.Equal((true, false, "Fale com a gestão."), (estado.Ligada, estado.Funcionando, estado.UltimaFalha));

        semdor.Ligada = false;
        r = await Postar(ana, $"/api/conversations/{id}/semdor/sugestao", new AppSemDorRequest("oi"));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("O @SemDor está desligado neste CRM.", Contrato<AppError>(await Json(r, aceitarErro: true)).Error);
        Assert.False(Contrato<AppSemDorState>(await Json(await ana.GetAsync("/api/semdor/estado"))).Ligada);
    }

    [Fact] public async Task Etiqueta_do_SemDor_vem_na_lista_e_no_desde_e_some_quando_a_clinica_responde()
    {
        var id = Receber(Paciente, "Paciente fictício", "Quero trocar o horário de amanhã");
        using var ana = await PeloBilhete();
        Assert.Null(Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Semdor);

        // A etiqueta nasce DEPOIS da mensagem e fora da conversa (UpdatedAt não muda): o "desde" a traz assim mesmo.
        Envelhecer(id);
        var desde = DateTimeOffset.UtcNow;
        store.GuardarTriagem(id, new SemDorTriagem(store.Get(id).Messages.Last().Id, "remarcar", false, DateTimeOffset.UtcNow));
        var r = Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(desde))));
        var tag = Assert.Single(r.Conversations).Semdor;
        Assert.Equal(new AppSemDorTag("remarcar", "Remarcar", false), tag);
        // Já entregue: o "desde" seguinte não a repete.
        Assert.Empty(Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(r.Now.AddSeconds(6))))).Conversations);

        // Urgência: vermelha na lista inteira.
        store.GuardarTriagem(id, new SemDorTriagem(store.Get(id).Messages.Last().Id, "urgencia", true, DateTimeOffset.UtcNow));
        var linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        Assert.Equal(new AppSemDorTag("urgencia", "Urgência clínica", true), linha.Semdor);

        // A clínica respondeu: a etiqueta some (a lista e o "desde" trazem nulo).
        Envelhecer(id);
        desde = DateTimeOffset.UtcNow;
        Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(linha.Version, Guid.NewGuid().ToString("D"), "Claro! Qual dia fica melhor?"))));
        Assert.Null(Assert.Single(Contrato<AppConversationsSince>(await Json(await ana.GetAsync("/api/conversations?desde=" + Url(desde)))).Conversations).Semdor);
        Assert.Null(Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Semdor);
    }

    // ---------- A auditoria do atendimento (só a gestão) ----------

    [Fact] public async Task Auditoria_painel_fila_detalhe_e_avaliacao_seguem_o_contrato()
    {
        var id = Receber(Paciente, "Paciente fictício", "Queria marcar uma sessão");
        using var ana = await PeloBilhete();
        var linha = Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations"))));
        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(linha.Version, Guid.NewGuid().ToString("D"), "Bom dia! Tenho quinta às 14h."))));
        Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/close", new AppClose(c.Version, "resolved", "Horário combinado"))));
        var auditoria = factory.Services.GetRequiredService<QualityAudit>();
        Assert.Equal(1, auditoria.SelecionarAmostra(store, DateTimeOffset.UtcNow, 5, new Random(1)));
        await auditoria.PreAvaliarAsync(store, new SemDorAuditoriaDemo(), 10, CancellationToken.None);

        var r = await ana.GetAsync("/api/quality/painel?dias=7");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Contrato<AppError>(await Json(r, aceitarErro: true));

        using var direcao = await PelaSenha("direcao");
        var painel = Contrato<AppQualityPanel>(await Json(await direcao.GetAsync("/api/quality/painel?dias=30")));
        Assert.Equal(1, Assert.Single(painel.Agents).ToReview);
        var item = Assert.Single(Contrato<AppQualityItem[]>(await Json(await direcao.GetAsync("/api/quality/fila"))));
        Assert.Equal((id, "ana", "para-conferir"), (item.ConversationId, item.SubjectId, item.State));
        var detalhe = Contrato<AppQualityDetail>(await Json(await direcao.GetAsync($"/api/quality/{id}")));
        var rascunho = Assert.Single(detalhe.History);
        Assert.Equal(("semdor", 5), (rascunho.ReviewerId, detalhe.Criteria.Length));
        var salvo = Contrato<AppQualityReview>(await Json(await Postar(direcao, "/api/quality", new AppQualitySave(id, "ana", rascunho.Version, detalhe.Fingerprint, "final",
            rascunho.Answers.Select(a => a with { Score = 2, Reason = "Conferido pela gerente." }).ToArray(), "resolved", "Muito bem.", "", null))));
        Assert.Equal((2, "final", 100m), (salvo.Version, salvo.State, salvo.Score));
        var evolucao = Contrato<AppQualityTrend>(await Json(await direcao.GetAsync("/api/quality/evolucao?semanas=4")));
        Assert.Equal((4, 100m), (evolucao.Weeks.Length, Assert.Single(evolucao.Agents).Weeks[^1].AverageScore));
    }

    // ---------- §15: "cara de WhatsApp" (F2a) ----------

    [Fact] public async Task Reacao_etiquetas_estrela_fixar_e_escrevendo_seguem_o_contrato()
    {
        var id = Receber(Paciente, "Paciente fictício", "Bom dia");
        using var ana = await PeloBilhete();
        using var direcao = await PelaSenha("direcao");
        var recebida = store.Get(id).Messages.Single().Id;

        // Reação da clínica: vai à Meta e fica no balão.
        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/react", new AppReact(recebida, "👍"))));
        var reacao = Assert.Single(c.Messages.Single(m => m.Id == recebida).Reactions!);
        Assert.Equal(("👍", "ana", false), (reacao.Emoji, reacao.AgentId, reacao.FromPatient));
        var naoEmoji = await Postar(ana, $"/api/conversations/{id}/react", new AppReact(recebida, "legal"));
        Assert.Equal(HttpStatusCode.BadRequest, naoEmoji.StatusCode);
        Assert.Equal("Escolha um emoji para reagir.", Contrato<AppError>(await Json(naoEmoji, aceitarErro: true)).Error);

        // A reação do paciente à resposta da clínica: o wamid veio no envio; a mensagem "Reagiu com" aponta a reagida.
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(c.Version, Guid.NewGuid().ToString("D"), "Olá!"))));
        var resposta = c.Messages.Last();
        store.Receive([new Incoming("wamid.reacao", Remetente, Paciente, "Paciente fictício", "Reagiu com ❤️", "TEXT", DateTimeOffset.UtcNow) { ReactionTo = "wamid.teste." + resposta.Id, ReactionEmoji = "❤️" }]);
        c = Contrato<AppConversation>(await Json(await ana.GetAsync($"/api/conversations/{id}")));
        Assert.Equal("❤️", Assert.Single(c.Messages.Single(m => m.Id == resposta.Id).Reactions!).Emoji);
        Assert.Equal(resposta.Id, c.Messages.Single(m => m.Id == "wamid.reacao").ReactionTo);

        // Etiquetas: as quatro de partida; só a gestão cria; a conversa leva os ids; a lista mostra.
        var etiquetas = Contrato<AppLabel[]>(await Json(await ana.GetAsync("/api/labels")));
        Assert.Equal(["Agendar", "Convênio", "Novo paciente", "Retorno"], etiquetas.Select(e => e.Name).Order().ToArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await Postar(ana, "/api/labels", new AppLabelSave(null, "Urgente", false, 0))).StatusCode);
        etiquetas = Contrato<AppLabel[]>(await Json(await Postar(direcao, "/api/labels", new AppLabelSave(null, "Urgente", false, 0))));
        var urgente = etiquetas.Single(e => e.Name == "Urgente");
        Assert.Equal(5, etiquetas.Length);
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/labels", new AppConversationLabels(["agendar", urgente.Id]))));
        Assert.Equal(["agendar", urgente.Id], c.Labels);
        Assert.Equal(["agendar", urgente.Id], Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Labels);
        Assert.Equal(HttpStatusCode.BadRequest, (await Postar(ana, $"/api/conversations/{id}/labels", new AppConversationLabels(["inventada"]))).StatusCode);

        // ★ importante.
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/messages/{recebida}/star", new AppStar(true))));
        Assert.True(c.Messages.Single(m => m.Id == recebida).Starred);

        // Fixar: de quem pede.
        var fixadas = Contrato<AppPins>(await Json(await Postar(ana, $"/api/conversations/{id}/pin", new AppPin(true))));
        Assert.Equal([id], fixadas.ConversationIds); Assert.Equal(3, fixadas.Max);
        Assert.True(Assert.Single(Contrato<AppConversationSummary[]>(await Json(await ana.GetAsync("/api/conversations")))).Pinned);
        Assert.False(Assert.Single(Contrato<AppConversationSummary[]>(await Json(await direcao.GetAsync("/api/conversations")))).Pinned);
        Assert.Equal([id], Contrato<AppPins>(await Json(await ana.GetAsync("/api/pins"))).ConversationIds);

        // Escrevendo: a Ana pulsa; a direção a vê, na rota e na conversa; a Ana não vê a si mesma.
        Assert.Empty(Contrato<AppTyping>(await Json(await Postar(ana, $"/api/conversations/{id}/typing", new { }))).Agents);
        Assert.Equal(["ana"], Contrato<AppTyping>(await Json(await direcao.GetAsync($"/api/conversations/{id}/typing"))).Agents);
        Assert.Contains("ana", Contrato<AppConversation>(await Json(await direcao.GetAsync($"/api/conversations/{id}"))).Typing!);
        Assert.Equal(HttpStatusCode.OK, (await Postar(ana, $"/api/conversations/{id}/typing/stop", new { })).StatusCode);
        Assert.Empty(Contrato<AppTyping>(await Json(await direcao.GetAsync($"/api/conversations/{id}/typing"))).Agents);
        Assert.False(Contrato<AppSession>(await Json(await ana.GetAsync("/api/session"))).PatientTyping);
    }

    // ---------- §16: endereço, contato, serviços e enviar mais tarde (F2b) ----------

    [Fact] public async Task Endereco_contato_servico_e_agendamento_seguem_o_contrato()
    {
        var id = Receber(Paciente, "Paciente fictício", "Bom dia");
        using var ana = await PeloBilhete();
        using var direcao = await PelaSenha("direcao");

        var vazio = Contrato<AppShareOptions>(await Json(await ana.GetAsync("/api/share")));
        Assert.Null(vazio.Location); Assert.Empty(vazio.Contacts); Assert.Empty(vazio.Services);
        var semEndereco = await Postar(ana, $"/api/conversations/{id}/share", new AppShare(store.Get(id).Version, Guid.NewGuid().ToString("D"), "location"));
        Assert.Equal(HttpStatusCode.Conflict, semEndereco.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Postar(ana, "/api/share/location", new AppLocation("Clínica Fictícia", "Rua Exemplo, 100", -22.9, -42.1))).StatusCode);

        Contrato<AppShareOptions>(await Json(await Postar(direcao, "/api/share/location", new AppLocation("Clínica Fictícia", "Rua Exemplo, 100", -22.9, -42.1))));
        Contrato<AppShareOptions>(await Json(await Postar(direcao, "/api/share/contacts", new AppContactCard("", "Dra. Fictícia Souza", "5522999991111", "Acupuntura", false, 0))));
        var comPreco = await Postar(direcao, "/api/share/services", new AppService("", "Acupuntura", "Sessão por R$ 150", null, false, 0));
        Assert.Equal("O cartão de serviço não leva preço. Tire o valor do texto.", Contrato<AppError>(await Json(comPreco, aceitarErro: true)).Error);
        var opcoes = Contrato<AppShareOptions>(await Json(await Postar(direcao, "/api/share/services", new AppService("", "Acupuntura", "Sessões com hora marcada.", null, false, 0))));
        Assert.Equal(("Clínica Fictícia", "Dra. Fictícia Souza", "Acupuntura"), (opcoes.Location!.Name, Assert.Single(opcoes.Contacts).Name, Assert.Single(opcoes.Services).Title));

        // Os três saem pela conversa como resposta (idempotente pelo Id).
        var envio = Guid.NewGuid().ToString("D");
        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/share", new AppShare(store.Get(id).Version, envio, "location"))));
        Assert.Equal(("LOCATION", "Clínica Fictícia"), (c.Messages.Last().Type, c.Messages.Last().Location!.Name));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/share", new AppShare(c.Version, envio, "location"))));
        Assert.Single(c.Messages, m => m.Type == "LOCATION");
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/share", new AppShare(c.Version, Guid.NewGuid().ToString("D"), "contact", opcoes.Contacts[0].Id))));
        Assert.Equal(("CONTACTS", "5522999991111"), (c.Messages.Last().Type, c.Messages.Last().SharedContact!.Phone));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/share", new AppShare(c.Version, Guid.NewGuid().ToString("D"), "service", opcoes.Services[0].Id))));
        Assert.Equal(("TEXT", "*Acupuntura*\nSessões com hora marcada."), (c.Messages.Last().Type, c.Messages.Last().Text));

        // Enviar mais tarde: aparece na conversa; quem agendou cancela.
        var ag = Guid.NewGuid().ToString("D");
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/scheduled", new AppSchedule(ag, "Volto a falar amanhã.", DateTimeOffset.UtcNow.AddHours(2)))));
        Assert.Equal(("agendada", "ana"), (Assert.Single(c.Scheduled!).State, c.Scheduled![0].AgentId));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/scheduled/{ag}/cancel", new { })));
        Assert.Equal("cancelada", c.Scheduled![0].State);
    }

    // ---------- §17: opções do @SemDor, transcrição, tentar de novo e saudação (F2c) ----------

    [Fact] public async Task Opcoes_transcricao_tentar_de_novo_e_saudacao_seguem_o_contrato()
    {
        var id = Receber(Paciente, "Paciente fictício", "Tem horário amanhã?");
        using var ana = await PeloBilhete();
        using var direcao = await PelaSenha("direcao");

        // Opções do @SemDor (2 ou 3, para as pílulas); desligado e sem resposta trazem a frase.
        var opcoes = Contrato<AppSemDorOptions>(await Json(await Postar(ana, $"/api/conversations/{id}/semdor/opcoes", new { })));
        Assert.InRange(opcoes.Options.Length, 2, 3);
        semdor.Falhando = true;
        Assert.Equal(HttpStatusCode.BadGateway, (await Postar(ana, $"/api/conversations/{id}/semdor/opcoes", new { })).StatusCode);
        semdor.Falhando = false; semdor.Ligada = false;
        Assert.Equal("O @SemDor está desligado neste CRM.", Contrato<AppError>(await Json(await Postar(ana, $"/api/conversations/{id}/semdor/opcoes", new { }), aceitarErro: true)).Error);
        semdor.Ligada = true;

        // Transcrição: desligada nesta instalação (a IA do @SemDor não ouve áudio).
        Assert.False(Contrato<AppSession>(await Json(await ana.GetAsync("/api/session"))).TranscriptionEnabled);
        var recebida = store.Get(id).Messages.Single().Id;
        var transcrever = await Postar(ana, $"/api/conversations/{id}/messages/{recebida}/transcribe", new { });
        Assert.Equal(HttpStatusCode.Conflict, transcrever.StatusCode);
        Assert.Equal("A transcrição de áudio está desligada neste CRM.", Contrato<AppError>(await Json(transcrever, aceitarErro: true)).Error);

        // Tentar de novo: só a que falhou; envio novo, marcado RetryOf; repetir o mesmo Id não duplica; segunda vez é 409.
        var c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Temos sim!"))));
        var enviada = c.Messages.Last().Id;
        Assert.Equal(HttpStatusCode.Conflict, (await Postar(ana, $"/api/conversations/{id}/messages/{enviada}/retry", new AppRetry(c.Version, Guid.NewGuid().ToString("D")))).StatusCode);
        store.Receipts([new(enviada, "failed", "O número não recebe mensagens do WhatsApp.")]);
        var novo = Guid.NewGuid().ToString("D");
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/messages/{enviada}/retry", new AppRetry(store.Get(id).Version, novo))));
        Assert.Equal(("Temos sim!", enviada, "accepted"), (c.Messages.Last().Text, c.Messages.Last().RetryOf, c.Messages.Last().Status));
        c = Contrato<AppConversation>(await Json(await Postar(ana, $"/api/conversations/{id}/messages/{enviada}/retry", new AppRetry(c.Version, novo))));
        Assert.Single(c.Messages, m => m.RetryOf == enviada);
        Assert.Equal("Esta mensagem já foi enviada de novo.", Contrato<AppError>(await Json(await Postar(ana, $"/api/conversations/{id}/messages/{enviada}/retry", new AppRetry(c.Version, Guid.NewGuid().ToString("D"))), aceitarErro: true)).Error);

        // Saudação do menu: todos leem; só a gestão muda; versão velha é 409.
        var saudacao = Contrato<AppGreeting>(await Json(await ana.GetAsync("/api/greeting")));
        Assert.Equal(HttpStatusCode.Forbidden, (await Postar(ana, "/api/greeting", saudacao with { Text = "Olá! Como podemos ajudar?" })).StatusCode);
        var nova = Contrato<AppGreeting>(await Json(await Postar(direcao, "/api/greeting", saudacao with { Enabled = true, Text = "Olá! Bem-vindo(a) à clínica fictícia." })));
        Assert.Equal((true, "Olá! Bem-vindo(a) à clínica fictícia."), (nova.Enabled, nova.Text));
        Assert.Equal(HttpStatusCode.Conflict, (await Postar(direcao, "/api/greeting", saudacao)).StatusCode);
    }

    // ---------- A identidade do contrato ----------

    [Fact] public void O_contrato_e_o_mesmo_arquivo_nos_dois_repositorios()
    {
        var texto = File.ReadAllText(Path.Combine(Raiz(), "src", "Clinica.Crm", "ApiParaOsApps.cs"), Encoding.UTF8).Replace("\r\n", "\n");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto))).ToLowerInvariant();
        Assert.True(hash == HashDoContrato, $"ApiParaOsApps.cs mudou (SHA-256 {hash}). Leia o comentário de HashDoContrato antes de trocar a constante.");
    }

    [Fact] public void O_conferente_reprova_o_campo_que_some_inclusive_no_aninhado()
    {
        static JsonElement J(string json) { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); }
        Contrato<AppNote>(J("""{"id":"n1","text":"t","agentId":"ana","at":"2026-10-24T12:00:00+00:00","extra":1}"""));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Contrato<AppNote>(J("""{"id":"n1","text":"t","agentId":"ana"}""")));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Contrato<AppWorkspace>(J("""{"quickReplies":[{"id":"q","title":"t","text":"x"}],"outcomes":{}}""")));
    }

    // ---------- Apoio ----------

    /// <summary>Confere a FORMA (toda propriedade do record presente no JSON, em camelCase, nos aninhados também) e desserializa como o app.</summary>
    static T Contrato<T>(JsonElement json)
    {
        Forma(typeof(T), json, typeof(T).Name);
        return json.Deserialize<T>(Web)!;
    }

    static void Forma(Type tipo, JsonElement json, string onde)
    {
        if (json.ValueKind == JsonValueKind.Null) return;
        if (tipo.IsArray)
        {
            Assert.True(json.ValueKind == JsonValueKind.Array, $"{onde}: esperada uma lista, veio {json.ValueKind}.");
            var i = 0; foreach (var item in json.EnumerateArray()) Forma(tipo.GetElementType()!, item, $"{onde}[{i++}]");
            return;
        }
        if (!tipo.IsClass || tipo.Namespace != typeof(AppConversation).Namespace) return; // string, número, data, dicionário
        Assert.True(json.ValueKind == JsonValueKind.Object, $"{onde}: esperado um objeto {tipo.Name}, veio {json.ValueKind}.");
        var chaves = json.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var p in tipo.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var nome = JsonNamingPolicy.CamelCase.ConvertName(p.Name);
            Assert.True(chaves.Contains(nome), $"{onde}: o record {tipo.Name} declara \"{nome}\" e o JSON não traz. Veio: {string.Join(", ", chaves.Order())}.");
            Forma(p.PropertyType, json.GetProperty(nome), $"{onde}.{nome}");
        }
    }

    static async Task<JsonElement> Json(HttpResponseMessage r, bool aceitarErro = false)
    {
        var corpo = await r.Content.ReadAsStringAsync();
        if (!aceitarErro) Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {r.RequestMessage?.RequestUri?.PathAndQuery}: {corpo}");
        using var doc = JsonDocument.Parse(corpo);
        return doc.RootElement.Clone();
    }

    static Task<HttpResponseMessage> Postar<T>(HttpClient client, string rota, T corpo, string? csrf = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, rota) { Content = JsonContent.Create(corpo, options: Web) };
        if (csrf is not null) { client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); request.Headers.Add("X-CSRF-TOKEN", csrf); }
        return client.SendAsync(request);
    }

    static string Url(DateTimeOffset d) => Uri.EscapeDataString(d.ToString("O"));

    /// <summary>A Recepção entra pelo bilhete (a ponte falsa devolve a Ana) e fica com o csrf da sessão.</summary>
    async Task<HttpClient> PeloBilhete()
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Contrato<AppSession>(await Json(await client.GetAsync("/api/session"))).Csrf);
        (await client.PostAsJsonAsync("/api/login/ticket", new AppTicketLogin("bilhete-bom"), Web)).EnsureSuccessStatusCode();
        return await ComCsrfDaSessao(client);
    }

    async Task<HttpClient> PelaSenha(string login)
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", Contrato<AppSession>(await Json(await client.GetAsync("/api/session"))).Csrf);
        (await client.PostAsJsonAsync("/api/login", new Login(login, ClinicLoginHttpTests.Senha))).EnsureSuccessStatusCode();
        return await ComCsrfDaSessao(client);
    }

    static async Task<HttpClient> ComCsrfDaSessao(HttpClient client)
    {
        var sessao = Contrato<AppSession>(await Json(await client.GetAsync("/api/session")));
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", sessao.Csrf);
        return client;
    }

    string Receber(string contato, string nome, string texto)
    {
        store.Receive([new(Guid.NewGuid().ToString("N"), Remetente, contato, nome, texto, "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Contact == contato).Id;
    }

    /// <summary>Põe o UpdatedAt das conversas uma hora para trás (direto no SQLite): "não mudou desde então".</summary>
    void Envelhecer(params string[] ids)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = factory.Services.GetRequiredService<Settings>().Database }.ToString());
        db.Open();
        foreach (var id in ids)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE conversations SET data=json_set(data,'$.UpdatedAt',$at) WHERE id=$id";
            cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.AddHours(-1).ToString("O")); cmd.Parameters.AddWithValue("$id", id);
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }
    }

    static string Raiz()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SemDor.Crm.sln"))) return d.FullName;
        throw new InvalidOperationException("SemDor.Crm.sln não encontrado acima de " + AppContext.BaseDirectory);
    }

    public void Dispose() { factory.Dispose(); SqliteConnection.ClearAllPools(); fixture.Dispose(); }

    /// <summary>O @SemDor dos testes: as respostas da demonstração; <see cref="Ligada"/> falso é o CRM sem a IA e
    /// <see cref="Falhando"/> é a Anthropic sem responder (nulo, como o SemDorIA devolve).</summary>
    sealed class SemDorDeTeste : ISemDorSecretaria
    {
        readonly SemDorSecretariaDemo demo = new();
        public bool Ligada { get; set; } = true;
        public bool Falhando { get; set; }
        public EstadoDoSemDor Estado => Falhando
            ? new(Ligada, false, null, DateTimeOffset.UtcNow, "A Anthropic recusou a chave (conta sem crédito).")
            : new(Ligada, Ligada, Ligada ? DateTimeOffset.UtcNow : null, null, "");
        public Task<SugestaoDoSemDor?> SugerirAsync(ConversaParaIA conversa, string? rascunho, CancellationToken ct)
            => Falhando ? Task.FromResult<SugestaoDoSemDor?>(null) : demo.SugerirAsync(conversa, rascunho, ct);
        public Task<ResumoDoSemDor?> ResumirAsync(ConversaParaIA conversa, CancellationToken ct)
            => Falhando ? Task.FromResult<ResumoDoSemDor?>(null) : demo.ResumirAsync(conversa, ct);
        public Task<TriagemDoSemDor?> TriarAsync(string mensagem, CancellationToken ct) => demo.TriarAsync(mensagem, ct);
        public Task<string[]?> OpcoesAsync(ConversaParaIA conversa, CancellationToken ct)
            => Falhando ? Task.FromResult<string[]?>(null) : demo.OpcoesAsync(conversa, ct);
    }

    /// <summary>O provedor aceita tudo: o contrato é do CRM, não da Meta.</summary>
    sealed class ProvedorAceita : IMessageSender
    {
        public Task<SendResult> Send(Conversation conversation, Message message) => Task.FromResult(new SendResult("accepted", null, "wamid.teste." + message.Id));
    }

    /// <summary>A lista de modelos da Meta (Graph: message_templates) com um modelo aprovado de um parâmetro e dois botões de resposta simples
    /// (os de Confirmar/Remarcar/Cancelar só saem pela automação da agenda).</summary>
    sealed class ModelosDaMeta : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                {"data":[{"name":"semdor_confirmacao","language":"pt_BR","status":"APPROVED","category":"UTILITY",
                  "components":[{"type":"BODY","text":"Olá, {{1}}! A clínica pode falar com você por aqui?"},
                  {"type":"BUTTONS","buttons":[{"type":"QUICK_REPLY","text":"Sim, pode falar"},{"type":"QUICK_REPLY","text":"Agora não"}]}]}]}
                """, Encoding.UTF8, "application/json") });
    }
}
