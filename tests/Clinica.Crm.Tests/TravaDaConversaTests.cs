using System.Net;
using System.Net.Http.Json;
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
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A TRAVA DA CONVERSA (dez/2026, TravaDaConversa.cs) no Store: quem digita ou envia segura a conversa por 15 min depois da
/// última atividade; ninguém fura; a nota passa; Resolvido de quem tem a trava libera; a automática não pega nem respeita; de
/// dois envios ao mesmo tempo só um passa; a trava está no banco. O relógio é o do Store (trocável). Dados fictícios.
/// </summary>
public sealed class TravaDaConversaTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-trava-" + Guid.NewGuid());
    readonly Settings settings;
    readonly PresenceClock relogio = new();
    readonly Store store;

    public TravaDaConversaTests()
    {
        Directory.CreateDirectory(dir);
        settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new Store(settings, relogio);
    }

    public void Dispose() { QuemEscreve.Limpar(); SqliteConnection.ClearAllPools(); }

    string Conversa(string contato = "5511999990001")
    {
        store.Receive([new(Guid.NewGuid().ToString(), "sender", contato, "Paciente fictício", "Bom dia", "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Contact == contato).Id;
    }

    (Conversation C, Message M, bool Criada) Enviar(string id, string quem, string texto = "Olá! Como podemos ajudar?")
    {
        var r = store.Reserve(id, quem, new(store.Get(id).Version, Guid.NewGuid().ToString("D"), texto));
        if (r.Created) store.Complete(id, r.Message.Id, new("simulated"));
        return r;
    }

    static AppLockedError Travada(Action envio)
    {
        var e = Assert.Throws<CrmException>(envio);
        Assert.Equal(409, e.Status);
        var corpo = Assert.IsType<AppLockedError>(e.Corpo);
        Assert.Equal((TravaDaConversa.Codigo, e.Message), (corpo.Code, corpo.Error));
        return corpo;
    }

    [Fact] public void Quem_envia_pega_a_trava_e_a_outra_pessoa_recebe_409_com_a_frase_pronta()
    {
        var id = Conversa();
        Enviar(id, "ana");
        var antes = store.Get(id).Messages.Count;

        var recusa = Travada(() => Enviar(id, "bia", "Eu também respondo."));
        Assert.Equal(("ana", "Ana", relogio.GetUtcNow() + TravaDaConversa.Duracao), (recusa.Lock.AgentId, recusa.Lock.Name, recusa.Lock.Until));
        Assert.Equal($"Ana está respondendo esta conversa. Libera às {TravaDaConversa.Hora(recusa.Lock.Until)} se parar de responder.", recusa.Error);
        // A recusa não deixa rastro: nenhuma mensagem nova, nada reservado.
        Assert.Equal(antes, store.Get(id).Messages.Count);
        // Quem tem a trava continua respondendo; a trava é de outra pessoa só para quem não a tem.
        Assert.True(Enviar(id, "ana", "Segunda resposta.").Criada);
        Assert.Null(store.TravaDeOutra(id, "ana"));
        Assert.Equal("ana", store.TravaDeOutra(id, "bia")!.AgentId);
    }

    [Fact] public void A_hora_da_frase_e_a_de_Brasilia_arredondada_para_cima()
    {
        Assert.Equal("14:33", TravaDaConversa.Hora(new DateTimeOffset(2026, 12, 16, 17, 32, 1, TimeSpan.Zero)));
        Assert.Equal("14:32", TravaDaConversa.Hora(new DateTimeOffset(2026, 12, 16, 17, 32, 0, TimeSpan.Zero)));
    }

    [Fact] public void A_nota_interna_passa_com_a_trava_de_outra_pessoa()
    {
        var id = Conversa();
        Enviar(id, "ana");
        var c = store.AddNote(id, "bia", new(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Paciente pediu retorno à tarde."));
        Assert.Equal(("bia", "Paciente pediu retorno à tarde."), (c.Notes.Last().AgentId, c.Notes.Last().Text));
        // A nota não pega a trava: continua com quem respondeu.
        Assert.Equal("ana", store.TravaDeOutra(id, "bia")!.AgentId);
    }

    [Fact] public void Digitar_pega_a_trava_e_o_pulso_da_outra_pessoa_nao_fura()
    {
        var id = Conversa();
        Assert.Null(store.PulsarTrava(id, "ana")); // sem trava: fica com quem digita
        var deOutra = store.PulsarTrava(id, "bia"); // a Bia digita depois: recebe a da Ana, e ela continua da Ana
        Assert.Equal(("ana", "Ana"), (deOutra!.AgentId, deOutra.Name));
        Travada(() => Enviar(id, "bia"));
        Assert.True(Enviar(id, "ana").Criada);
    }

    [Fact] public void Cada_atividade_renova_e_15_minutos_sem_atividade_liberam()
    {
        var id = Conversa();
        Enviar(id, "ana");
        relogio.Advance(TimeSpan.FromMinutes(14));
        Assert.Null(store.PulsarTrava(id, "ana")); // digitar renova
        relogio.Advance(TimeSpan.FromMinutes(14)); // 28 min depois do envio, 14 depois do pulso: ainda dela
        Assert.Equal(relogio.GetUtcNow() + TimeSpan.FromMinutes(1), Travada(() => Enviar(id, "bia")).Lock.Until);
        relogio.Advance(TimeSpan.FromMinutes(1)); // 15 min sem atividade: libera
        Assert.Null(store.TravaDeOutra(id, "bia"));
        Assert.True(Enviar(id, "bia", "Agora sou eu.").Criada);
        // E a trava passou para quem enviou.
        Assert.Equal("bia", Travada(() => Enviar(id, "ana")).Lock.AgentId);
    }

    [Fact] public void Resolvido_por_quem_tem_a_trava_libera_e_por_outra_pessoa_nao()
    {
        var id = Conversa();
        Enviar(id, "ana");
        var c = store.MarcarSituacao(id, "bia", new(store.Get(id).Version, true));
        Assert.True(c.Closed);
        Travada(() => Enviar(id, "bia")); // a Bia marcou, mas a trava é da Ana

        store.MarcarSituacao(id, "ana", new(store.Get(id).Version, true)); // já resolvida: o clique de quem tem a trava libera
        Assert.Null(store.TravaDeOutra(id, "bia"));
        Assert.True(Enviar(id, "bia", "Reabrindo com uma dúvida.").Criada);
    }

    [Fact] public void A_trava_esta_no_banco_e_sobrevive_a_recarregar_o_Store()
    {
        var id = Conversa();
        Enviar(id, "ana");
        SqliteConnection.ClearAllPools();
        var depoisDoReinicio = new Store(settings, relogio);
        Assert.Equal("ana", depoisDoReinicio.TravaDeOutra(id, "bia")!.AgentId);
        var e = Assert.Throws<CrmException>(() => depoisDoReinicio.Reserve(id, "bia", new(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Depois do reinício.")));
        Assert.Equal(TravaDaConversa.Codigo, Assert.IsType<AppLockedError>(e.Corpo).Code);
    }

    [Fact] public async Task De_dois_envios_ao_mesmo_tempo_so_um_passa_e_o_outro_recebe_a_trava()
    {
        var segundo = new Store(settings, relogio); // outra conexão, como outro pedido HTTP
        for (var i = 0; i < 8; i++)
        {
            var id = Conversa("55119999900" + (10 + i));
            var versao = store.Get(id).Version;
            async Task<string> Tentar(Store s, string quem) => await Task.Run(() =>
            {
                try { s.Reserve(id, quem, new(versao, Guid.NewGuid().ToString("D"), "Resposta de " + quem)); return "passou"; }
                catch (CrmException e) when (e.Corpo is AppLockedError { Code: TravaDaConversa.Codigo }) { return "travada"; }
            });
            var r = await Task.WhenAll(Tentar(store, "ana"), Tentar(segundo, "bia"));
            Assert.Equal(new[] { "passou", "travada" }, r.Order().ToArray());
            Assert.Single(store.Get(id).Messages, m => m.Direction == "out");
        }
    }

    [Fact] public void A_reacao_e_o_agendamento_respeitam_a_trava()
    {
        var id = Conversa();
        Enviar(id, "ana");
        Travada(() => store.TravarParaEnviar(id, "bia"));
        Travada(() => store.Agendar(id, "bia", new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Mais tarde.", At = DateTimeOffset.UtcNow.AddHours(1) }, DateTimeOffset.UtcNow));
        Assert.Empty(store.Get(id).Scheduled);
        // Quem tem a trava agenda normalmente — e agendar não pega a trava de ninguém.
        Assert.Single(store.Agendar(id, "ana", new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Mais tarde.", At = DateTimeOffset.UtcNow.AddHours(1) }, DateTimeOffset.UtcNow).Scheduled);
    }

    sealed class Provedor : IMessageSender
    {
        public Task<SendResult> Send(Conversation c, Message m) => Task.FromResult(new SendResult("accepted", null, "wamid." + m.Id));
    }

    [Fact] public async Task A_agendada_de_quem_nao_tem_a_trava_nao_sai_e_diz_por_que()
    {
        var id = Conversa();
        var agendada = new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Lembrete fictício.", At = DateTimeOffset.UtcNow.AddMinutes(5) };
        store.Agendar(id, "bia", agendada, DateTimeOffset.UtcNow); // sem trava: pode agendar
        Enviar(id, "ana"); // depois, a Ana responde e pega a trava
        var worker = new EnviosAgendadosWorker(store, new Provedor(), new RichMessaging(settings, new HttpClient()), null!, NullLogger<EnviosAgendadosWorker>.Instance);
        await worker.EnviarVencidosAsync(DateTimeOffset.UtcNow.AddMinutes(6));
        var c = store.Get(id);
        Assert.Equal("falhou", c.Scheduled.Single().State);
        Assert.StartsWith("Ana está respondendo esta conversa.", c.Scheduled.Single().Error);
        Assert.DoesNotContain(c.Messages, m => m.AgentId == "bia");
    }

    [Fact] public void A_automatica_nao_pega_nem_respeita_a_trava_e_a_mensagem_do_paciente_nao_libera()
    {
        var workspace = new WorkspaceStore(settings); var sessions = new ReceptionSessions(settings);
        foreach (var a in settings.Agents) sessions.Touch(sessions.Start(a.Id), a.Id);
        var config = store.FlowConfig(); config.MenuEnabled = true; config.TemplateName = "confirmacao_exemplo";
        config.Options = [new("1", "Clínica da Dor", "Agendamento", "bia", "ClinicaDaDor"), new("2", "Recepção", "Recepção", null, "")];
        store.SaveFlow(config, "ana", workspace);
        var id = Conversa();
        Assert.Null(store.PulsarTrava(id, "ana")); // a Ana começou a digitar

        var job = store.TakeFlowJob(store.Jobs().Single().Id)!; // a saudação do menu
        var r = store.ReserveFlowMessage(job, new() { Text = job.Text });
        store.Complete(id, r.Message.Id, new("simulated"));
        Assert.Equal("automation", store.Get(id).Messages.Last().AgentId); // saiu com a trava da Ana
        Assert.Equal("ana", store.TravaDeOutra(id, "bia")!.AgentId);      // e não pegou a trava

        store.Receive([new(Guid.NewGuid().ToString(), "sender", "5511999990001", "Paciente fictício", "1", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal("ana", store.TravaDeOutra(id, "bia")!.AgentId); // a mensagem do paciente não libera
    }
}

/// <summary>
/// A TRAVA pelas ROTAS, como os apps e a caixa de entrada web chamam: a segunda pessoa (aqui a direção — não há exceção de
/// perfil) tenta TODOS os caminhos que falam com o paciente e recebe 409 <see cref="AppLockedError"/>; a nota passa; a trava
/// vem em Lock só para quem não a tem (conversa, lista, pulso); Resolvido de quem a tem libera; 15 min no relógio liberam.
/// </summary>
public sealed class TravaDaConversaHttpTests : IDisposable
{
    const string Remetente = "5511000000001", Paciente = "5511999990001";
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    readonly ProductionFixture fixture = new();
    readonly PresenceClock relogio = new();
    readonly WebApplicationFactory<Program> factory;
    readonly ClinicLoginHttpTests.TeamClinic clinic = new();
    readonly Store store;

    public TravaDaConversaHttpTests()
    {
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
                s.RemoveAll<TimeProvider>(); s.AddSingleton<TimeProvider>(relogio);
                s.RemoveAll<IClinicConnector>(); s.AddSingleton<IClinicConnector>(clinic);
                s.RemoveAll<IMessageSender>(); s.AddSingleton<IMessageSender>(new Aceita());
                s.RemoveAll<RichMessaging>(); s.AddSingleton(sp => new RichMessaging(sp.GetRequiredService<Settings>(), new HttpClient()));
            });
        });
        factory.Services.GetRequiredService<Settings>().ReplaceAgents(ClinicTeamWorker.Agentes(clinic.Membros));
        store = factory.Services.GetRequiredService<Store>();
    }

    public void Dispose() { factory.Dispose(); QuemEscreve.Limpar(); SqliteConnection.ClearAllPools(); fixture.Dispose(); }

    sealed class Aceita : IMessageSender
    {
        public Task<SendResult> Send(Conversation c, Message m) => Task.FromResult(new SendResult("accepted", null, "wamid.teste." + m.Id));
    }

    async Task<HttpClient> Entrar(string login)
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        async Task<string> Csrf() => (await (await client.GetAsync("/api/session")).Content.ReadFromJsonAsync<AppSession>(Web))!.Csrf;
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await Csrf());
        (await client.PostAsJsonAsync("/api/login", new Login(login, ClinicLoginHttpTests.Senha))).EnsureSuccessStatusCode();
        var novo = await Csrf();
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", novo);
        return client;
    }

    static Task<HttpResponseMessage> Postar<T>(HttpClient client, string rota, T corpo) => client.PostAsJsonAsync(rota, corpo, Web);

    static async Task<T> Ler<T>(HttpResponseMessage r)
    {
        var corpo = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {r.RequestMessage?.RequestUri?.PathAndQuery}: {corpo}");
        return JsonSerializer.Deserialize<T>(corpo, Web)!;
    }

    static async Task<AppLockedError> Travada(Task<HttpResponseMessage> pedido)
    {
        var r = await pedido;
        var corpo = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.Conflict, $"{(int)r.StatusCode} {r.RequestMessage?.RequestUri?.PathAndQuery}: {corpo}");
        var erro = JsonSerializer.Deserialize<AppLockedError>(corpo, Web)!;
        Assert.Equal(TravaDaConversa.Codigo, erro.Code);
        Assert.Equal(erro.Error, JsonSerializer.Deserialize<AppError>(corpo, Web)!.Error); // o app antigo lê a mesma frase
        return erro;
    }

    string Receber(string texto = "Bom dia")
    {
        store.Receive([new(Guid.NewGuid().ToString("N"), Remetente, Paciente, "Paciente fictício", texto, "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Contact == Paciente).Id;
    }

    [Fact] public async Task A_segunda_pessoa_recebe_409_em_todos_os_caminhos_de_envio_e_a_nota_passa()
    {
        var id = Receber("Tem horário amanhã?");
        var recebida = store.Get(id).Messages.Single().Id;
        using var ana = await Entrar("ana");
        using var direcao = await Entrar("direcao");
        await Ler<AppShareOptions>(await Postar(direcao, "/api/share/location", new AppLocation("Clínica Fictícia", "Rua Exemplo, 100", -22.9, -42.1)));

        // A Ana responde e uma mensagem dela falha (para o "Tentar de novo").
        var c = await Ler<AppConversation>(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Temos sim!")));
        var falhou = c.Messages.Last().Id;
        store.Receipts([new(falhou, "failed", "Falha fictícia do provedor.")]);
        var v = store.Get(id).Version;

        var recusa = await Travada(Postar(direcao, $"/api/conversations/{id}/reply", new AppReply(v, Guid.NewGuid().ToString("D"), "Eu também respondo.")));
        Assert.Equal(("ana", "Ana do balcão"), (recusa.Lock.AgentId, recusa.Lock.Name));
        Assert.StartsWith("Ana está respondendo esta conversa. Libera às ", recusa.Error);
        await Travada(Postar(direcao, $"/api/conversations/{id}/share", new AppShare(v, Guid.NewGuid().ToString("D"), "location")));
        await Travada(Postar(direcao, $"/api/conversations/{id}/scheduled", new AppSchedule(Guid.NewGuid().ToString("D"), "Mais tarde.", DateTimeOffset.UtcNow.AddHours(1))));
        await Travada(Postar(direcao, $"/api/conversations/{id}/react", new AppReact(recebida, "👍")));
        await Travada(Postar(direcao, $"/api/conversations/{id}/messages/{falhou}/retry", new AppRetry(v, Guid.NewGuid().ToString("D"))));
        // Nada saiu em nome da direção.
        Assert.DoesNotContain(store.Get(id).Messages, m => m.AgentId == "direcao");
        Assert.Empty(store.Get(id).Scheduled);

        // A nota interna passa.
        c = await Ler<AppConversation>(await Postar(direcao, $"/api/conversations/{id}/notes", new AppNoteRequest(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Prefere à tarde.")));
        Assert.Equal("direcao", c.Notes.Last().AgentId);
        // E a Ana segue: responder, reagir e tentar de novo são dela.
        await Ler<AppConversation>(await Postar(ana, $"/api/conversations/{id}/react", new AppReact(recebida, "👍")));
        await Ler<AppConversation>(await Postar(ana, $"/api/conversations/{id}/messages/{falhou}/retry", new AppRetry(store.Get(id).Version, Guid.NewGuid().ToString("D"))));
    }

    [Fact] public async Task A_trava_vem_so_para_quem_nao_a_tem_na_conversa_na_lista_e_no_pulso()
    {
        var id = Receber();
        using var ana = await Entrar("ana");
        using var direcao = await Entrar("direcao");
        var antes = DateTimeOffset.UtcNow;
        var lista0 = await Ler<AppConversationsSince>(await direcao.GetAsync("/api/conversations?desde=" + Uri.EscapeDataString(antes.ToString("O"))));

        // A Ana digita: o pulso pega a trava (e volta sem trava, porque é dela).
        Assert.Null((await Ler<AppTyping>(await Postar(ana, $"/api/conversations/{id}/typing", new { }))).Lock);
        // A direção pulsa: recebe a da Ana, sem furar.
        Assert.Equal("ana", (await Ler<AppTyping>(await Postar(direcao, $"/api/conversations/{id}/typing", new { }))).Lock!.AgentId);
        Assert.Equal("ana", (await Ler<AppTyping>(await direcao.GetAsync($"/api/conversations/{id}/typing"))).Lock!.AgentId);

        Assert.Null((await Ler<AppConversation>(await ana.GetAsync($"/api/conversations/{id}"))).Lock);
        var vista = (await Ler<AppConversation>(await direcao.GetAsync($"/api/conversations/{id}"))).Lock!;
        Assert.Equal(("ana", "Ana do balcão", relogio.GetUtcNow() + TravaDaConversa.Duracao), (vista.AgentId, vista.Name, vista.Until));

        Assert.Null((await Ler<AppConversationSummary[]>(await ana.GetAsync("/api/conversations"))).Single().Lock);
        Assert.Equal("ana", (await Ler<AppConversationSummary[]>(await direcao.GetAsync("/api/conversations"))).Single().Lock!.AgentId);
        // O ?desde= devolve a conversa quando a trava muda, mesmo sem a conversa mudar (a trava fica fora dela).
        var desde = await Ler<AppConversationsSince>(await direcao.GetAsync("/api/conversations?desde=" + Uri.EscapeDataString(lista0.Now.ToString("O"))));
        Assert.Equal("ana", Assert.Single(desde.Conversations).Lock!.AgentId);

        // Toda escrita que devolve a conversa também traz a trava (a nota da direção, por exemplo).
        var nota = await Ler<AppConversation>(await Postar(direcao, $"/api/conversations/{id}/notes", new AppNoteRequest(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Nota.")));
        Assert.Equal("ana", nota.Lock!.AgentId);
    }

    [Fact] public async Task Resolvido_de_quem_tem_a_trava_libera_e_15_minutos_no_relogio_tambem()
    {
        var id = Receber();
        using var ana = await Entrar("ana");
        using var direcao = await Entrar("direcao");
        await Ler<AppConversation>(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Olá!")));
        var c = await Ler<AppConversation>(await Postar(ana, $"/api/conversations/{id}/resolved", new AppResolved(store.Get(id).Version, true)));
        Assert.Null(c.Lock);
        Assert.Null((await Ler<AppConversation>(await direcao.GetAsync($"/api/conversations/{id}"))).Lock);
        await Ler<AppConversation>(await Postar(direcao, $"/api/conversations/{id}/reply", new AppReply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Complemento da direção.")));

        // Agora é a direção que tem a trava; 15 min sem atividade no relógio liberam para a Ana.
        await Travada(Postar(ana, $"/api/conversations/{id}/reply", new AppReply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Ainda não.")));
        relogio.Advance(TravaDaConversa.Duracao);
        await Ler<AppConversation>(await Postar(ana, $"/api/conversations/{id}/reply", new AppReply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Agora sim.")));
    }
}
