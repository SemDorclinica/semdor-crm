using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Clinica.Crm.Tests;

// O chat da equipe no CRM (out/2026): o CRM repassa à ponte EM NOME de quem está logado, desliga
// sem a variável, e os pedidos da equipe entram no sino antes dos avisos da agenda.
public sealed class TeamChatHttpTests : IDisposable
{
    readonly ProductionFixture fixture = new();
    readonly FakeClinic clinic = new();

    WebApplicationFactory<Program> Factory(bool enabled)
    {
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["INFOBIP_TEST_RECIPIENT"] = "5511999990001";
        fixture.Values["AllowedHosts"] = "localhost"; fixture.Values["CRM_WEBHOOK_PORT"] = "5188";
        fixture.Values["CRM_CLINIC_LOGIN"] = "true";
        fixture.Values["CRM_CLINIC_URL"] = "http://10.8.0.1:5190";
        fixture.Values["CRM_CLINIC_KEY"] = new string('k', 48);
        fixture.Values.Remove("CRM_AGENTS_FILE");
        if (enabled) fixture.Values["CRM_TEAM_CHAT_ENABLED"] = "true"; else fixture.Values.Remove("CRM_TEAM_CHAT_ENABLED");
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s => { s.RemoveAll<IHostedService>(); s.RemoveAll<IClinicConnector>(); s.AddSingleton<IClinicConnector>(clinic); });
        });
    }

    static async Task<HttpClient> Entrar(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/login", new Login("ana", "senha"))).StatusCode);
        // O token antifalsificação vale para a identidade: depois de entrar, a tela pega um novo (como o boot do app.js).
        var logged = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", logged.GetProperty("csrf").GetString());
        return client;
    }

    [Fact] public async Task Sem_a_variavel_o_chat_nao_existe_para_a_tela()
    {
        using var factory = Factory(enabled: false);
        var client = await Entrar(factory);
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("teamChat").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/team/panel")).StatusCode);
        Assert.Empty(clinic.Calls);
    }

    [Fact] public async Task O_CRM_fala_com_a_ponte_em_nome_de_quem_entrou()
    {
        using var factory = Factory(enabled: true);
        var client = await Entrar(factory);
        Assert.True((await client.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("teamChat").GetBoolean());
        var panel = await client.GetFromJsonAsync<JsonElement>("/api/team/panel");
        Assert.Equal("Sistema SemDor", panel.GetProperty("items")[0].GetProperty("title").GetString());
        var send = await client.PostAsJsonAsync("/api/team/send", new TeamSendInput("canal:recepcao", "  Dra., a Maria remarcou para sexta.  "));
        Assert.Equal(HttpStatusCode.OK, send.StatusCode);
        var (route, body) = clinic.Calls.Last();
        Assert.Equal("send", route);
        var ask = Assert.IsType<TeamChatAsk>(body);
        Assert.Equal("ana", ask.Login); // o login da SESSÃO — a tela não escolhe em nome de quem fala
        Assert.Equal("Dra., a Maria remarcou para sexta.", ask.Text);
    }

    [Fact] public async Task Conversa_com_chave_estranha_nao_chega_a_ponte()
    {
        using var factory = Factory(enabled: true);
        var client = await Entrar(factory);
        var r = await client.PostAsJsonAsync("/api/team/open", new TeamOpenInput("direta:1:2; drop table"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.DoesNotContain(clinic.Calls, c => c.Route == "open");
    }

    [Fact] public async Task A_recusa_da_ponte_chega_com_a_frase_dela()
    {
        using var factory = Factory(enabled: true);
        var client = await Entrar(factory);
        clinic.Refuse = new CrmException(409, "Este pedido já foi encerrado.");
        var r = await client.PostAsJsonAsync("/api/team/requests/7", new TeamActInput("done", "ok"));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("Este pedido já foi encerrado.", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact] public async Task Pedido_da_equipe_vem_primeiro_no_sino_e_a_ponte_fora_nao_derruba_o_sino()
    {
        using var factory = Factory(enabled: true);
        var client = await Entrar(factory);
        var state = await client.GetFromJsonAsync<JsonElement>("/api/notices/state");
        var first = state.GetProperty("notices")[0];
        Assert.Equal("team-request", first.GetProperty("kind").GetString());
        Assert.Equal("team-request:7", first.GetProperty("id").GetString());
        Assert.Equal("Dra. Helena", first.GetProperty("professional").GetString());
        clinic.Refuse = new CrmException(503, "O chat da equipe ainda não foi liberado para o CRM nesta instalação.");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/notices/state")).StatusCode);
    }

    [Fact] public void So_vira_aviso_o_pedido_aberto_que_a_pessoa_trata_e_liga_a_conversa_do_paciente()
    {
        var conversation = new Conversation { Id = "c1", Contact = "5522999990000", PatientId = 42 };
        TeamRequest R(int id, string state, bool canHandle, int? patient = 42) => new(id, "remarcar", "Remarcar", patient, "Maria", 9, DateTimeOffset.UtcNow.AddDays(1),
            "semana que vem", "Dra. Helena", DateTimeOffset.UtcNow, state, state, "", null, "", null, canHandle, false);
        var notices = TeamRequestNotices.From([R(1, "Aberto", true), R(2, "Concluido", true), R(3, "Aberto", false), R(4, "EmAndamento", true, null)], [conversation]);
        Assert.Equal(["team-request:1", "team-request:4"], notices.Select(n => n.Id).ToArray());
        Assert.Equal("c1", notices[0].ConversationId);
        Assert.Null(notices[1].ConversationId);
        Assert.Equal(1, notices[0].RequestId);
    }

    [Theory]
    [InlineData("canal:recepcao", true)]
    [InlineData("direta:3:7", true)]
    [InlineData("sistema:12", true)]
    [InlineData("direta:3", false)]
    [InlineData("canal:Recepcao", false)]
    [InlineData("", false)]
    public void Chave_da_conversa(string key, bool ok)
    {
        if (ok) Assert.Equal(key, BridgeTeamChat.Valid(key));
        else Assert.Throws<CrmException>(() => BridgeTeamChat.Valid(key));
    }

    public void Dispose() => fixture.Dispose();

    sealed class FakeClinic : IClinicConnector
    {
        public readonly List<(string Route, object Body)> Calls = [];
        public CrmException? Refuse;
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClinicTeamMember[]> Team(CancellationToken ct) => Task.FromResult<ClinicTeamMember[]>([new("ana", "Ana", false)]);
        public Task<ClinicLoginResult> Login(string login, string password, CancellationToken ct) => Task.FromResult(new ClinicLoginResult(new("ana", "Ana", false), null, 200));
        public Task<T> TeamCall<T>(string route, object body, CancellationToken ct)
        {
            Calls.Add((route, body));
            if (Refuse is { } e) return Task.FromException<T>(e);
            object result = route switch
            {
                "panel" => new TeamChatPanel([new("sistema:1", "Sistema SemDor", "Agenda", 0, null, null, "system", null, "S", "online", true)], 0, 1),
                "send" => JsonSerializer.Deserialize<JsonElement>("{\"id\":10}"),
                "requests" => new TeamRequest[] { new(7, "remarcar", "Remarcar", 42, "Maria", 9, DateTimeOffset.UtcNow.AddDays(1), "semana que vem",
                    "Dra. Helena", DateTimeOffset.UtcNow, "Aberto", "Aberto", "", null, "", null, true, false) },
                _ => throw new NotSupportedException(route),
            };
            // A ponte de verdade responde JSON; o fake converte pelo mesmo caminho.
            return Task.FromResult(JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(result), new JsonSerializerOptions(JsonSerializerDefaults.Web))!);
        }
    }
}
