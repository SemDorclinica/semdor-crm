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

// O acesso ao CRM é o do sistema (CRM_CLINIC_LOGIN=true): não há conta no CRM; a ponte diz
// quem é a equipe e confere a senha, e a frase dela chega inteira à tela.
public sealed class ClinicLoginHttpTests : IDisposable
{
    internal const string Senha = "senha-do-sistema"; // também em ApiParaOsAppsTests
    readonly ProductionFixture fixture = new();
    readonly WebApplicationFactory<Program> factory;
    readonly TeamClinic clinic = new();

    public ClinicLoginHttpTests()
    {
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["META_WA_TEST_RECIPIENT"] = "5511999990001";
        fixture.Values["AllowedHosts"] = "localhost"; fixture.Values["CRM_WEBHOOK_PORT"] = "5188";
        fixture.Values["CRM_CLINIC_LOGIN"] = "true";
        fixture.Values["CRM_CLINIC_URL"] = "http://10.8.0.1:5190";
        fixture.Values["CRM_CLINIC_KEY"] = new string('k', 48);
        fixture.Values.Remove("CRM_AGENTS_FILE"); // nenhuma conta no CRM
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            foreach (var (key, value) in fixture.Values) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(fixture.Values));
            b.ConfigureServices(s => { s.RemoveAll<IHostedService>(); s.RemoveAll<IClinicConnector>(); s.AddSingleton<IClinicConnector>(clinic); });
        });
    }

    async Task<(HttpClient Client, HttpResponseMessage Response)> Entrar(string login, string senha)
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.True(session.GetProperty("clinicLogin").GetBoolean());
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        return (client, await client.PostAsJsonAsync("/api/login", new Login(login, senha)));
    }

    [Fact] public async Task Entra_com_o_usuario_e_a_senha_do_sistema()
    {
        var (client, r) = await Entrar("ana", Senha);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.Equal("ana", session.GetProperty("agentId").GetString());
        Assert.Contains(session.GetProperty("agents").EnumerateArray(), a => a.GetProperty("name").GetString() == "Ana do balcão");
    }

    [Fact] public async Task Quem_gerencia_usuarios_no_sistema_e_administrador_do_CRM()
    {
        var settings = factory.Services.GetRequiredService<Settings>();
        settings.ReplaceAgents(ClinicTeamWorker.Agentes(clinic.Membros));
        var team = new WorkspaceStore(settings).Team();
        Assert.Equal("admin", team.Single(t => t.Id == "direcao").Role);
        Assert.Equal("attendant", team.Single(t => t.Id == "ana").Role);
    }

    [Fact] public async Task Senha_errada_traz_a_frase_da_ponte()
    {
        var (_, r) = await Entrar("ana", "errada");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("Usuário ou senha inválidos.", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact] public async Task Sem_acesso_ao_CRM_e_403_com_a_frase_de_acesso()
    {
        var (_, r) = await Entrar("fatura", Senha);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Contains("Acessos", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact] public async Task Ponte_fora_do_ar_e_503_e_nao_deixa_entrar()
    {
        clinic.ForaDoAr = true;
        var (_, r) = await Entrar("ana", Senha);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
    }

    [Fact] public void Login_do_sistema_sem_a_ponte_configurada_e_recusado_na_partida()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(fixture.Values) { ["CRM_CLINIC_URL"] = null }).Build();
        var env = factory.Services.GetRequiredService<IWebHostEnvironment>();
        var e = Assert.Throws<InvalidOperationException>(() => Settings.Read(config, env));
        Assert.Contains("CRM_CLINIC_LOGIN", e.Message);
    }

    [Fact] public void A_equipe_ignora_linha_vazia_e_login_repetido()
    {
        var agentes = ClinicTeamWorker.Agentes([new("ana", "Ana", false), new("ana", "Ana de novo", false), new("", "Sem login", false), new("bia", " ", false)]);
        var a = Assert.Single(agentes);
        Assert.Equal(("ana", "Ana"), (a.Id, a.Name));
    }

    // Modo Recepção: o bilhete do app da Recepção vira sessão sem senha; recusado, a frase da ponte.
    async Task<(HttpClient Client, HttpResponseMessage Response)> EntrarPeloBilhete(string bilhete)
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        return (client, await client.PostAsJsonAsync("/api/login/ticket", new ClinicTicketLogin(bilhete)));
    }

    [Fact] public async Task Bilhete_da_Recepcao_entra_sem_senha()
    {
        var (client, r) = await EntrarPeloBilhete("bilhete-bom");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.Equal("ana", session.GetProperty("agentId").GetString());
    }

    [Fact] public async Task Bilhete_vencido_traz_a_frase_e_nao_entra()
    {
        var (client, r) = await EntrarPeloBilhete("bilhete-velho");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("Bilhete vencido.", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        Assert.Equal(JsonValueKind.Null, session.GetProperty("agentId").ValueKind);
    }

    [Fact] public async Task Bilhete_sem_o_cabecalho_de_CSRF_e_recusado()
    {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        await client.GetAsync("/api/session");
        var r = await client.PostAsJsonAsync("/api/login/ticket", new ClinicTicketLogin("bilhete-bom"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(0, clinic.BilhetesConferidos);
    }

    public void Dispose() { factory.Dispose(); fixture.Dispose(); }

    // A ponte falsa: também sobe o app em memória de ApiParaOsAppsTests (o contrato da API para os apps).
    internal sealed class TeamClinic : IClinicConnector
    {
        public bool ForaDoAr;
        public int BilhetesConferidos;
        public Task<ClinicLoginResult> LoginTicket(string ticket, CancellationToken ct)
        {
            BilhetesConferidos++;
            return Task.FromResult(ticket == "bilhete-bom"
                ? new ClinicLoginResult(Membros[0], null, 200)
                : new ClinicLoginResult(null, "Bilhete vencido.", 401));
        }
        public readonly ClinicTeamMember[] Membros = [new("ana", "Ana do balcão", false), new("direcao", "Direção", true)];
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClinicTeamMember[]> Team(CancellationToken ct) => Task.FromResult(Membros);
        public Task<ClinicLoginResult> Login(string login, string password, CancellationToken ct)
        {
            if (ForaDoAr) throw new HttpRequestException("túnel caiu");
            if (login == "fatura") return Task.FromResult(new ClinicLoginResult(null, "Seu usuário não tem acesso ao CRM. Peça à direção para liberar em Acessos.", 403));
            var m = Membros.FirstOrDefault(x => x.Login == login);
            return Task.FromResult(m is not null && password == Senha
                ? new ClinicLoginResult(m, null, 200)
                : new ClinicLoginResult(null, "Usuário ou senha inválidos.", 401));
        }
    }
}
