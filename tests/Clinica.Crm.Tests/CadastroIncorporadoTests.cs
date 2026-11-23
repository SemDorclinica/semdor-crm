using System.Net;
using System.Text;
using Clinica.Crm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>Cadastro incorporado em coexistência e migração de modelos. A Graph é falsa; os números e ids são fictícios.</summary>
public class CadastroIncorporadoTests
{
    static readonly MetaCloudOptions Meta = new(true, "token-do-usuario-do-sistema-ficticio", "1098765432101", "5522999990000",
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-ficticio", "v21.0") { WabaId = "111111111111111" };

    const string TokenDaEmpresa = "EAAG-token-da-empresa-ficticio-0123456789";

    sealed class GraphFalsa : HttpMessageHandler
    {
        public readonly List<(HttpMethod Metodo, string Url, string Corpo, string? Autorizacao)> Pedidos = [];
        public Func<HttpRequestMessage, string, (HttpStatusCode, string)> Responder = (_, _) => (HttpStatusCode.OK, "{}");
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var corpo = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            Pedidos.Add((r.Method, r.RequestUri!.ToString(), corpo, r.Headers.Authorization?.ToString()));
            var (status, json) = Responder(r, corpo);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    sealed class Relogio(DateTimeOffset agora) : TimeProvider
    {
        public DateTimeOffset Agora { get; set; } = agora;
        public override DateTimeOffset GetUtcNow() => Agora;
    }

    static (CadastroIncorporado Cadastro, GraphFalsa Graph, Relogio Relogio, string Arquivo) Montar()
    {
        var pasta = Directory.CreateTempSubdirectory("crm-coex-").FullName;
        var graph = new GraphFalsa();
        graph.Responder = (r, _) => r.RequestUri!.AbsolutePath switch
        {
            "/v21.0/oauth/access_token" => (HttpStatusCode.OK, "{\"access_token\":\"" + TokenDaEmpresa + "\",\"token_type\":\"bearer\"}"),
            "/v21.0/222222222222222/subscribed_apps" => (HttpStatusCode.OK, "{\"success\":true}"),
            "/v21.0/3333333333333" => (HttpStatusCode.OK, "{\"display_phone_number\":\"+55 22 99999-0001\",\"is_on_biz_app\":true,\"platform_type\":\"CLOUD_API\",\"id\":\"3333333333333\"}"),
            "/v21.0/3333333333333/smb_app_data" => (HttpStatusCode.OK, "{\"success\":true}"),
            _ => (HttpStatusCode.NotFound, "{\"error\":{\"message\":\"rota inesperada\"}}"),
        };
        var relogio = new Relogio(new DateTimeOffset(2026, 11, 23, 13, 0, 0, TimeSpan.Zero));
        var arquivo = Path.Combine(pasta, "numero-oficial.json");
        return (new CadastroIncorporado(Meta, new HttpClient(graph), new EphemeralDataProtectionProvider(), relogio, arquivo) { AppId = "123456789012345" }, graph, relogio, arquivo);
    }

    [Fact]
    public async Task Concluir_troca_o_code_assina_o_app_confere_a_coexistencia_e_nao_registra_o_numero()
    {
        var (cadastro, graph, _, arquivo) = Montar();

        var n = await cadastro.ConcluirAsync("code-ficticio", "222222222222222", "3333333333333", "ana");

        Assert.Equal(["oauth/access_token", "222222222222222/subscribed_apps", "3333333333333"],
            graph.Pedidos.Select(p => new Uri(p.Url).AbsolutePath["/v21.0/".Length..]).ToArray());
        Assert.DoesNotContain(graph.Pedidos, p => p.Url.Contains("/register", StringComparison.Ordinal));
        Assert.Contains("client_id=123456789012345", graph.Pedidos[0].Url);
        Assert.Equal(HttpMethod.Post, graph.Pedidos[1].Metodo);
        Assert.Equal("Bearer " + TokenDaEmpresa, graph.Pedidos[1].Autorizacao);
        Assert.True(n.EmCoexistencia);
        Assert.Equal("5522999990001", n.Numero);
        Assert.Equal("222222222222222", n.WabaId);
        // O token fica cifrado no arquivo: nunca em claro.
        Assert.DoesNotContain(TokenDaEmpresa, File.ReadAllText(arquivo));
        Assert.Equal(TokenDaEmpresa, cadastro.TokenDoNumeroOficial());
    }

    [Fact]
    public async Task Code_vencido_vira_frase_sem_o_segredo_e_nao_grava_nada()
    {
        var (cadastro, graph, _, arquivo) = Montar();
        graph.Responder = (_, _) => (HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"This authorization code has expired.\"}}");

        var e = await Assert.ThrowsAsync<FalhaNaMeta>(() => cadastro.ConcluirAsync("code-velho", "222222222222222", "3333333333333", "ana"));

        Assert.Contains("5 minutos", e.Message);
        Assert.Contains("expired", e.Message);
        Assert.DoesNotContain(Meta.AppSecret, e.Message);
        Assert.False(File.Exists(arquivo));
    }

    [Fact]
    public async Task Numero_que_nao_esta_no_app_fica_marcado_sem_coexistencia()
    {
        var (cadastro, graph, _, _) = Montar();
        var original = graph.Responder;
        graph.Responder = (r, c) => r.RequestUri!.AbsolutePath == "/v21.0/3333333333333"
            ? (HttpStatusCode.OK, "{\"display_phone_number\":\"5522999990001\",\"is_on_biz_app\":false,\"platform_type\":\"CLOUD_API\"}") : original(r, c);

        var n = await cadastro.ConcluirAsync("code-ficticio", "222222222222222", "3333333333333", "ana");

        Assert.False(n.EmCoexistencia);
    }

    [Theory]
    [InlineData("", "222222222222222", "3333333333333")]
    [InlineData("code", "abc", "3333333333333")]
    [InlineData("code", "222222222222222", "")]
    public async Task Sem_code_ou_ids_validos_nada_vai_a_Meta(string code, string waba, string phone)
    {
        var (cadastro, graph, _, _) = Montar();
        await Assert.ThrowsAsync<CrmException>(() => cadastro.ConcluirAsync(code, waba, phone, "ana"));
        Assert.Empty(graph.Pedidos);
    }

    [Fact]
    public async Task Sincronizacao_pede_contatos_e_historico_uma_vez_e_so_nas_24_horas()
    {
        var (cadastro, graph, relogio, _) = Montar();
        await cadastro.ConcluirAsync("code-ficticio", "222222222222222", "3333333333333", "ana");

        var n = await cadastro.PedirSincronizacaoAsync();
        await cadastro.PedirSincronizacaoAsync();

        var pedidos = graph.Pedidos.Where(p => p.Url.EndsWith("/smb_app_data", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, pedidos.Count);
        Assert.Contains("\"sync_type\":\"smb_app_state_sync\"", pedidos[0].Corpo);
        Assert.Contains("\"sync_type\":\"history\"", pedidos[1].Corpo);
        Assert.NotNull(n.HistoricoPedidoEm);

        var (outro, _, relogio2, _) = Montar();
        await outro.ConcluirAsync("code-ficticio", "222222222222222", "3333333333333", "ana");
        relogio2.Agora += TimeSpan.FromHours(25);
        var e = await Assert.ThrowsAsync<CrmException>(() => outro.PedirSincronizacaoAsync());
        Assert.Contains("24 horas", e.Message);
        _ = relogio;
    }

    [Fact]
    public void Sem_as_variaveis_fica_desligado_e_pela_metade_avisa()
    {
        IConfiguration Config(params (string, string)[] v) => new ConfigurationBuilder().AddInMemoryCollection(v.ToDictionary(x => x.Item1, x => (string?)x.Item2)).Build();

        Assert.False(CadastroIncorporadoOpcoes.Ler(Config(), Meta).Ligado);
        Assert.Null(CadastroIncorporadoOpcoes.Ler(Config(), Meta).Pendencia);
        Assert.Contains("pela metade", CadastroIncorporadoOpcoes.Ler(Config(("META_ES_APP_ID", "123")), Meta).Pendencia);
        Assert.Contains("só dígitos", CadastroIncorporadoOpcoes.Ler(Config(("META_ES_APP_ID", "12a"), ("META_ES_CONFIG_ID", "9")), Meta).Pendencia);
        Assert.Contains("META_WA_", CadastroIncorporadoOpcoes.Ler(Config(("META_ES_APP_ID", "1"), ("META_ES_CONFIG_ID", "2")), MetaCloudOptions.Off).Pendencia);
        Assert.True(CadastroIncorporadoOpcoes.Ler(Config(("META_ES_APP_ID", "1"), ("META_ES_CONFIG_ID", "2")), Meta).Ligado);
    }

    // ---------------- Migração de modelos ----------------

    static GraphFalsa GraphDeModelos(string resposta)
    {
        var g = new GraphFalsa();
        g.Responder = (r, _) => r.RequestUri!.AbsolutePath switch
        {
            "/v21.0/111111111111111/message_templates" => (HttpStatusCode.OK, """
                {"data":[
                 {"id":"1","name":"confirmacao_consulta","language":"pt_BR","status":"APPROVED","quality_score":{"score":"GREEN"}},
                 {"id":"2","name":"recall_semdor","language":"pt_BR","status":"APPROVED"},
                 {"id":"3","name":"aviso_antigo","language":"pt_BR","status":"APPROVED","quality_score":{"score":"RED"}},
                 {"id":"4","name":"rascunho","language":"pt_BR","status":"PENDING"},
                 {"id":"5","name":"lembrete","language":"pt_BR","status":"APPROVED","quality_score":{"score":"UNKNOWN"}}]}
                """),
            "/v21.0/222222222222222/message_templates" => (HttpStatusCode.OK, """{"data":[{"id":"90","name":"lembrete","language":"pt_BR","status":"APPROVED"}]}"""),
            "/v21.0/222222222222222/migrate_message_templates" => (HttpStatusCode.OK, resposta),
            _ => (HttpStatusCode.NotFound, "{}"),
        };
        return g;
    }

    [Fact]
    public async Task Simular_separa_quem_migra_sem_pedir_a_migracao()
    {
        var graph = GraphDeModelos("{}");
        var r = await new TemplateMigration(Meta, new HttpClient(graph)).MigrarAsync("111111111111111", "222222222222222", simular: true);

        Assert.DoesNotContain(graph.Pedidos, p => p.Url.Contains("migrate_message_templates"));
        Assert.Equal(2, r.Migrados);
        Assert.Equal("vai migrar", r.Modelos.Single(m => m.Nome == "confirmacao_consulta").Situacao);
        Assert.Equal("vai migrar", r.Modelos.Single(m => m.Nome == "recall_semdor").Situacao); // sem nota de qualidade = UNKNOWN
        Assert.Contains("qualidade RED", r.Modelos.Single(m => m.Nome == "aviso_antigo").Motivo);
        Assert.Contains("status PENDING", r.Modelos.Single(m => m.Nome == "rascunho").Motivo);
        Assert.Equal("já existe no destino", r.Modelos.Single(m => m.Nome == "lembrete").Situacao);
        Assert.All(graph.Pedidos, p => Assert.Equal("Bearer " + Meta.Token, p.Autorizacao));
    }

    [Fact]
    public async Task Migrar_manda_so_os_aptos_e_relata_migrado_falha_e_sem_resposta()
    {
        var graph = GraphDeModelos("""{"migrated_templates":["1"],"failed_templates":{"2":"Template name already in use"}}""");
        var r = await new TemplateMigration(Meta, new HttpClient(graph)).MigrarAsync("111111111111111", "222222222222222", simular: false);

        var pedido = graph.Pedidos.Single(p => p.Url.EndsWith("/222222222222222/migrate_message_templates", StringComparison.Ordinal));
        Assert.Contains("\"source_waba_id\":\"111111111111111\"", pedido.Corpo);
        Assert.Contains("\"template_ids\":[\"1\",\"2\"]", pedido.Corpo);
        Assert.Equal("migrado", r.Modelos.Single(m => m.Id == "1").Situacao);
        Assert.Equal("falhou", r.Modelos.Single(m => m.Id == "2").Situacao);
        Assert.Equal("Template name already in use", r.Modelos.Single(m => m.Id == "2").Motivo);
        Assert.Equal((1, 1, 3), (r.Migrados, r.Falharam, r.Ignorados));
    }

    [Fact]
    public async Task Resposta_sem_o_modelo_vira_sem_resposta_e_recusa_da_Meta_vira_frase()
    {
        var graph = GraphDeModelos("""{"migrated_templates":[]}""");
        var r = await new TemplateMigration(Meta, new HttpClient(graph)).MigrarAsync("111111111111111", "222222222222222", simular: false);
        Assert.All(r.Modelos.Where(m => m.Id is "1" or "2"), m => Assert.Equal("sem resposta", m.Situacao));

        var recusa = new GraphFalsa { Responder = (_, _) => (HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Source and destination must belong to the same business\"}}") };
        var e = await Assert.ThrowsAsync<FalhaNaMeta>(() => new TemplateMigration(Meta, new HttpClient(recusa)).MigrarAsync("111111111111111", "222222222222222", false));
        Assert.Contains("same business", e.Message);
        Assert.DoesNotContain(Meta.Token, e.Message);
    }

    [Theory]
    [InlineData("", "222")]
    [InlineData("111", "")]
    [InlineData("111", "111")]
    public async Task Origem_e_destino_invalidos_nao_chamam_a_Meta(string origem, string destino)
    {
        var graph = new GraphFalsa();
        await Assert.ThrowsAsync<CrmException>(() => new TemplateMigration(Meta, new HttpClient(graph)).MigrarAsync(origem, destino, true));
        Assert.Empty(graph.Pedidos);
    }
}
