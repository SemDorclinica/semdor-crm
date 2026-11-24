using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>F2a "cara de WhatsApp" (docs/api-para-os-apps.md §15): o lado da Meta e do Store. Dados fictícios.</summary>
public class RecursosDaConversaTests : IDisposable
{
    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", "1098765432101", "5522999990000",
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v21.0");
    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;
    static string Envelope(string value) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"messages\",\"value\":{\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"5522999990000\",\"phone_number_id\":\"1098765432101\"}," + value + "}}]}]}";
    static string Agora() => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

    readonly string dir = Directory.CreateTempSubdirectory("crm-f2a-").FullName;
    readonly Store store;
    readonly Settings settings;

    public RecursosDaConversaTests()
    {
        settings = new Settings { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("5522999990000", "WhatsApp")] };
        store = new Store(settings);
        QuemEscreve.Limpar();
    }

    public void Dispose() { QuemEscreve.Relogio = () => DateTimeOffset.UtcNow; QuemEscreve.Limpar(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); }

    string Receber(string id, string texto = "Bom dia", string? reacaoA = null, string emoji = "")
    {
        store.Receive([new Incoming(id, "5522999990000", "5522988887777", "Paciente fictício", texto, "TEXT", DateTimeOffset.UtcNow) { ReactionTo = reacaoA, ReactionEmoji = emoji }]);
        return store.List().Single().Id;
    }

    // ---------- Meta: leitura ----------

    [Fact] public void Reacao_recebida_aponta_a_mensagem_e_reacao_tirada_vem_sem_emoji()
    {
        var (msgs, _) = MetaWebhooks.Parse(Json(Envelope("\"messages\":[" +
            "{\"from\":\"5522988887777\",\"id\":\"wamid.r1\",\"timestamp\":\"" + Agora() + "\",\"type\":\"reaction\",\"reaction\":{\"message_id\":\"wamid.clinica\",\"emoji\":\"👍\"}}," +
            "{\"from\":\"5522988887777\",\"id\":\"wamid.r2\",\"timestamp\":\"" + Agora() + "\",\"type\":\"reaction\",\"reaction\":{\"message_id\":\"wamid.clinica\"}}]")), Opcoes);
        Assert.Equal(("wamid.clinica", "👍", "Reagiu com 👍"), (msgs[0].ReactionTo, msgs[0].ReactionEmoji, msgs[0].Text));
        Assert.Equal(("wamid.clinica", "", "Removeu a reação"), (msgs[1].ReactionTo, msgs[1].ReactionEmoji, msgs[1].Text));
    }

    [Fact] public void Recibo_traz_o_wamid_da_mensagem_enviada()
    {
        var (_, rel) = MetaWebhooks.Parse(Json(Envelope("\"statuses\":[{\"id\":\"wamid.saida\",\"status\":\"delivered\",\"timestamp\":\"" + Agora() + "\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-1\"}]")), Opcoes);
        Assert.Equal(new Receipt("nosso-1", "delivered", null, "wamid.saida"), Assert.Single(rel));
    }

    // ---------- Meta: envio ----------

    [Fact] public void Reacao_vai_com_o_wamid_da_mensagem_reagida_e_a_citacao_tambem()
    {
        var c = new Conversation { Sender = "5522999990000", Contact = "5522988887777" };
        c.Messages.Add(new Message { Id = "nossa-1", Direction = "out", Text = "Olá", ProviderId = "wamid.nossa" });
        c.Messages.Add(new Message { Id = "wamid.dele", Direction = "in", Text = "Oi" });

        var reacao = JsonSerializer.SerializeToElement(MetaWebhooks.Corpo(c, new Message { Id = "r", Type = MetaWebhooks.TipoReacao, Text = "❤️", ReplyToId = "nossa-1" }));
        Assert.Equal("reaction", reacao.GetProperty("type").GetString());
        Assert.Equal("wamid.nossa", reacao.GetProperty("reaction").GetProperty("message_id").GetString());
        Assert.Equal("❤️", reacao.GetProperty("reaction").GetProperty("emoji").GetString());
        Assert.False(reacao.TryGetProperty("context", out _));

        var citacao = JsonSerializer.SerializeToElement(MetaWebhooks.Corpo(c, new Message { Id = "x", Type = "TEXT", Text = "Sim", ReplyToId = "nossa-1" }));
        Assert.Equal("wamid.nossa", citacao.GetProperty("context").GetProperty("message_id").GetString());
        var aDele = JsonSerializer.SerializeToElement(MetaWebhooks.Corpo(c, new Message { Id = "y", Type = "TEXT", Text = "Sim", ReplyToId = "wamid.dele" }));
        Assert.Equal("wamid.dele", aDele.GetProperty("context").GetProperty("message_id").GetString());
    }

    [Fact] public void Digitando_marca_como_lida_e_pede_o_indicador_de_texto()
    {
        var corpo = JsonSerializer.SerializeToElement(MetaWebhooks.CorpoDoDigitando("wamid.dele"));
        Assert.Equal(("whatsapp", "read", "wamid.dele", "text"), (corpo.GetProperty("messaging_product").GetString(), corpo.GetProperty("status").GetString(),
            corpo.GetProperty("message_id").GetString(), corpo.GetProperty("typing_indicator").GetProperty("type").GetString()));
        Assert.False(corpo.TryGetProperty("to", out _));
    }

    sealed class UmaResposta(string json) : HttpMessageHandler
    {
        public string? Corpo;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { Corpo = r.Content is null ? null : await r.Content.ReadAsStringAsync(ct); return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) }; }
    }

    [Fact] public async Task Envio_aceito_devolve_o_wamid_e_o_digitando_chama_a_Meta()
    {
        var s = new Settings { Production = true, SendEnabled = true, Inboxes = [new("5522999990000", "WhatsApp")], Meta = Opcoes };
        var h = new UmaResposta("{\"messages\":[{\"id\":\"wamid.novo\"}]}");
        var r = await new MetaCloudSender(s, new HttpClient(h)).Send(new Conversation { Sender = "5522999990000", Contact = "5522988887777" }, new Message { Id = "n1", Text = "Oi", Type = "TEXT" }, default);
        Assert.Equal(("accepted", "wamid.novo"), (r.Status, r.ProviderId));

        var d = new UmaResposta("{\"success\":true}");
        Assert.True(await new MetaCloudSender(s, new HttpClient(d)).Digitando("wamid.dele"));
        Assert.Contains("\"typing_indicator\"", d.Corpo);
    }

    // ---------- Store ----------

    [Fact] public void Wamid_chega_pelo_envio_ou_pelo_recibo_e_a_reacao_do_paciente_vai_para_o_balao()
    {
        var id = Receber("wamid.p1");
        var r = store.Reserve(id, "ana", new Reply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Olá!"));
        store.Complete(id, r.Message.Id, new SendResult("accepted", null, "wamid.nossa"));
        Assert.Equal("wamid.nossa", store.Get(id).Messages.Single(m => m.Id == r.Message.Id).ProviderId);

        Receber("wamid.r1", "Reagiu com 👍", "wamid.nossa", "👍");
        var c = store.Get(id);
        var reagida = c.Messages.Single(m => m.Id == r.Message.Id);
        Assert.Equal(("👍", true), (Assert.Single(reagida.Reactions).Emoji, reagida.Reactions[0].FromPatient));
        Assert.Equal(r.Message.Id, c.Messages.Single(m => m.Id == "wamid.r1").ReactionTo);

        Receber("wamid.r2", "Removeu a reação", "wamid.nossa", "");
        Assert.Empty(store.Get(id).Messages.Single(m => m.Id == r.Message.Id).Reactions);

        // Sem wamid no envio, o recibo o traz.
        var r2 = store.Reserve(id, "ana", new Reply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Mais uma"));
        store.Complete(id, r2.Message.Id, new SendResult("accepted"));
        store.Receipts([new(r2.Message.Id, "delivered", null, "wamid.segunda")]);
        Assert.Equal("wamid.segunda", store.Get(id).Messages.Single(m => m.Id == r2.Message.Id).ProviderId);
    }

    [Fact] public void Reacao_da_clinica_e_uma_por_mensagem_e_respeita_as_regras_da_Meta()
    {
        var id = Receber("wamid.p1");
        Assert.Equal("wamid.p1", store.PodeReagir(id, "wamid.p1", "👍").Id);
        store.RegistrarReacao(id, "ana", "wamid.p1", "👍");
        store.RegistrarReacao(id, "bia", "wamid.p1", "🙏");
        Assert.Equal(("🙏", "bia"), (Assert.Single(store.Get(id).Messages[0].Reactions).Emoji, store.Get(id).Messages[0].Reactions[0].AgentId));
        store.RegistrarReacao(id, "bia", "wamid.p1", "");
        Assert.Empty(store.Get(id).Messages[0].Reactions);

        Assert.Equal(400, Assert.Throws<CrmException>(() => store.PodeReagir(id, "wamid.p1", "ok")).Status);
        Assert.Equal(404, Assert.Throws<CrmException>(() => store.PodeReagir(id, "nao-existe", "👍")).Status);
        Receber("wamid.r1", "Reagiu com 👍", "wamid.p1", "👍");
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.PodeReagir(id, "wamid.r1", "👍")).Status);
    }

    [Fact] public void Etiquetas_estrela_e_fixar()
    {
        var id = Receber("wamid.p1");
        var conhecidas = EtiquetaDaConversa.DePartida.Select(e => e.Id).ToHashSet();
        Assert.Equal(["agendar", "retorno"], store.Etiquetar(id, "ana", ["agendar", "retorno", "agendar"], conhecidas).Labels);
        Assert.Contains(store.Get(id).Audit, a => a.Action == "Etiquetas: agendar, retorno");
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Etiquetar(id, "ana", ["inventada"], conhecidas)).Status);
        // Etiqueta arquivada que a conversa já tem continua aceita.
        Assert.Equal(["agendar"], store.Etiquetar(id, "ana", ["agendar"], new HashSet<string> { "retorno" }).Labels);

        Assert.True(store.Estrelar(id, "ana", "wamid.p1", true).Messages[0].Starred);
        Assert.False(store.Estrelar(id, "bia", "wamid.p1", false).Messages[0].Starred);

        var ids = new List<string> { id };
        for (var i = 2; i <= 4; i++)
        {
            store.Receive([new Incoming("wamid.x" + i, "5522999990000", "552298888777" + i, "Paciente " + i, "Oi", "TEXT", DateTimeOffset.UtcNow)]);
            ids.Add(store.List().Single(c => c.Contact == "552298888777" + i).Id);
        }
        foreach (var c in ids.Take(3)) store.Fixar(c, "ana", true);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Fixar(ids[3], "ana", true)).Status);
        Assert.Empty(store.Fixadas("bia"));
        store.Fixar(ids[0], "ana", false);
        Assert.Equal([ids[1], ids[2], ids[3]], store.Fixar(ids[3], "ana", true));
    }

    [Fact] public void Quem_escreve_vale_seis_segundos_e_some_ao_parar()
    {
        var agora = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        QuemEscreve.Relogio = () => agora;
        QuemEscreve.Pulsar("c1", "bia"); QuemEscreve.Pulsar("c1", "ana");
        Assert.Equal(["ana", "bia"], QuemEscreve.Agora("c1"));
        QuemEscreve.Parou("c1", "ana");
        Assert.Equal(["bia"], QuemEscreve.Agora("c1"));
        agora += TimeSpan.FromSeconds(7);
        Assert.Empty(QuemEscreve.Agora("c1"));
    }

    [Fact] public void Digitando_so_aponta_a_ultima_recebida_dentro_da_janela()
    {
        var id = Receber("wamid.p1");
        Assert.Equal("wamid.p1", Store.UltimaRecebidaNaJanela(store.Get(id)));
        var velha = store.Get(id); velha.LastIncoming = DateTimeOffset.UtcNow.AddHours(-25);
        Assert.Null(Store.UltimaRecebidaNaJanela(velha));
    }
}
