using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>A API oficial da Meta (Cloud API): webhook, assinatura, envelope, envio e configuração.</summary>
public class MetaCloudTests
{
    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", "1098765432101", "5522999990000",
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v21.0");

    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;

    static string Envelope(string value) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"messages\",\"value\":" + value + "}]}]}";

    static string Meta(string phoneId = "1098765432101") =>
        "\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"5522999990000\",\"phone_number_id\":\"" + phoneId + "\"}";

    [Fact]
    public void Verificacao_devolve_o_challenge_so_com_o_token_certo()
    {
        Assert.Equal("123456", MetaWebhooks.Verificar("subscribe", "token-de-verificacao-com-24-ou-mais", "123456", Opcoes));
        Assert.Null(MetaWebhooks.Verificar("subscribe", "token-errado", "123456", Opcoes));
        Assert.Null(MetaWebhooks.Verificar("unsubscribe", "token-de-verificacao-com-24-ou-mais", "123456", Opcoes));
        Assert.Null(MetaWebhooks.Verificar("subscribe", "token-de-verificacao-com-24-ou-mais", "123456", MetaCloudOptions.Off));
    }

    [Fact]
    public void Assinatura_confere_o_corpo_com_o_segredo_do_app()
    {
        var corpo = Encoding.UTF8.GetBytes("{\"a\":1}");
        var certa = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Opcoes.AppSecret), corpo)).ToLowerInvariant();
        Assert.True(MetaWebhooks.AssinaturaValida(corpo, certa, Opcoes.AppSecret));
        Assert.False(MetaWebhooks.AssinaturaValida(Encoding.UTF8.GetBytes("{\"a\":2}"), certa, Opcoes.AppSecret));
        Assert.False(MetaWebhooks.AssinaturaValida(corpo, null, Opcoes.AppSecret));
        Assert.False(MetaWebhooks.AssinaturaValida(corpo, certa, "outro-segredo"));
    }

    [Fact]
    public void Texto_recebido_vira_mensagem_do_remetente_configurado_com_o_nome_do_perfil()
    {
        var (msgs, rel) = MetaWebhooks.Parse(Json(Envelope("{" + Meta() +
            ",\"contacts\":[{\"profile\":{\"name\":\"Maria Silva\"},\"wa_id\":\"5522988887777\"}]" +
            ",\"messages\":[{\"from\":\"5522988887777\",\"id\":\"wamid.ABC\",\"timestamp\":\"1760000000\",\"type\":\"text\",\"text\":{\"body\":\"Oi, quero marcar\"}}]}")), Opcoes);
        var m = Assert.Single(msgs);
        Assert.Empty(rel);
        Assert.Equal(("wamid.ABC", "5522999990000", "5522988887777", "Maria Silva", "Oi, quero marcar", "TEXT"), (m.Id, m.Sender, m.Contact, m.Name, m.Text, m.Type));
    }

    [Fact]
    public void Resposta_de_botao_e_de_lista_entrega_o_id_e_mostra_o_titulo()
    {
        var (msgs, _) = MetaWebhooks.Parse(Json(Envelope("{" + Meta() + ",\"messages\":[" +
            "{\"from\":\"5522988887777\",\"id\":\"w1\",\"timestamp\":\"1760000000\",\"type\":\"interactive\",\"interactive\":{\"type\":\"list_reply\",\"list_reply\":{\"id\":\"MENU:j:2\",\"title\":\"Remarcar\"}}}," +
            "{\"from\":\"5522988887777\",\"id\":\"w2\",\"timestamp\":\"1760000000\",\"type\":\"button\",\"button\":{\"payload\":\"CONFIRMAR\",\"text\":\"Confirmo\"}}]}")), Opcoes);
        Assert.Equal(("MENU:j:2", "Remarcar"), (msgs[0].Text, msgs[0].DisplayText));
        Assert.Equal(("CONFIRMAR", "Confirmo"), (msgs[1].Text, msgs[1].DisplayText));
    }

    [Fact]
    public void Midia_recebida_guarda_o_id_da_Meta_para_buscar_depois()
    {
        var (msgs, _) = MetaWebhooks.Parse(Json(Envelope("{" + Meta() + ",\"messages\":[{\"from\":\"5522988887777\",\"id\":\"w3\",\"timestamp\":\"1760000000\",\"type\":\"document\",\"document\":{\"id\":\"998877\",\"filename\":\"exame.pdf\",\"mime_type\":\"application/pdf\"}}]}")), Opcoes);
        var m = Assert.Single(msgs);
        Assert.Equal(("DOCUMENT", "meta-media:998877", "exame.pdf"), (m.Type, m.MediaUrl, m.FileName));
    }

    [Fact]
    public void Status_traz_o_nosso_id_e_o_wamid_e_o_sem_id_segue_so_com_o_wamid()
    {
        var (_, rel) = MetaWebhooks.Parse(Json(Envelope("{" + Meta() + ",\"statuses\":[" +
            "{\"id\":\"wamid.X\",\"status\":\"delivered\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-1\"}," +
            "{\"id\":\"wamid.Y\",\"status\":\"read\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-2\"}," +
            "{\"id\":\"wamid.Z\",\"status\":\"failed\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-3\"}," +
            "{\"id\":\"wamid.W\",\"status\":\"delivered\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\"}," +
            "{\"id\":\"wamid.S\",\"status\":\"sent\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-4\"}]}")), Opcoes);
        // out/2026: a falha traz o motivo; sem "errors" no status, a frase genérica do WhatsApp. nov/2026: e o wamid da mensagem.
        Assert.Equal(new[] { new Receipt("nosso-1", "delivered", null, "wamid.X"), new Receipt("nosso-2", "seen", null, "wamid.Y"),
            new Receipt("nosso-3", "failed", "O WhatsApp informou falha na entrega.", "wamid.Z"),
            // dez/2026: sem o nosso id, o recibo segue com o wamid (o Store acha a mensagem por ele); "sent" confirma o envio (✓).
            new Receipt("", "delivered", null, "wamid.W"), new Receipt("nosso-4", "accepted", null, "wamid.S") }, rel);
    }

    [Fact]
    public void Mensagem_de_outro_numero_da_conta_e_ignorada()
    {
        var (msgs, _) = MetaWebhooks.Parse(Json(Envelope("{" + Meta("555") + ",\"messages\":[{\"from\":\"5522988887777\",\"id\":\"w9\",\"timestamp\":\"1760000000\",\"type\":\"text\",\"text\":{\"body\":\"oi\"}}]}")), Opcoes);
        Assert.Empty(msgs);
    }

    [Fact]
    public void Envelope_que_nao_e_do_WhatsApp_e_recusado()
        => Assert.Equal(400, Assert.Throws<CrmException>(() => MetaWebhooks.Parse(Json("{\"object\":\"page\",\"entry\":[]}"), Opcoes)).Status);

    [Fact]
    public void Envio_de_texto_leva_o_nosso_id_no_callback()
    {
        var corpo = JsonSerializer.Serialize(MetaWebhooks.Corpo(new Conversation { Contact = "5522988887777" }, new Message { Id = "nosso-9", Text = "Olá", Type = "TEXT" }));
        var r = Json(corpo);
        Assert.Equal("whatsapp", r.GetProperty("messaging_product").GetString());
        Assert.Equal("nosso-9", r.GetProperty("biz_opaque_callback_data").GetString());
        Assert.Equal("text", r.GetProperty("type").GetString());
        Assert.Equal("Olá", r.GetProperty("text").GetProperty("body").GetString());
    }

    [Fact]
    public void Envio_de_modelo_monta_corpo_e_botoes_no_formato_da_Meta()
    {
        var m = new Message { Id = "nosso-10", Type = "TEMPLATE", Template = new TemplateSelection("lembrete", "pt_BR", ["Maria", "14h"], ["SIM", "NAO"]) };
        var r = Json(JsonSerializer.Serialize(MetaWebhooks.Corpo(new Conversation { Contact = "5522988887777" }, m)));
        var tpl = r.GetProperty("template");
        Assert.Equal("lembrete", tpl.GetProperty("name").GetString());
        Assert.Equal("pt_BR", tpl.GetProperty("language").GetProperty("code").GetString());
        var comps = tpl.GetProperty("components").EnumerateArray().ToArray();
        Assert.Equal("body", comps[0].GetProperty("type").GetString());
        Assert.Equal("14h", comps[0].GetProperty("parameters")[1].GetProperty("text").GetString());
        Assert.Equal(("button", "quick_reply", "1", "NAO"), (comps[2].GetProperty("type").GetString(), comps[2].GetProperty("sub_type").GetString(),
            comps[2].GetProperty("index").GetString(), comps[2].GetProperty("parameters")[0].GetProperty("payload").GetString()));
    }

    static WhatsAppTemplate Modelo(string json) => RichMessaging.ParseTemplate(RichMessaging.EstruturaDaMeta(Json(json)));

    [Fact]
    public void Modelo_do_lembrete_da_Meta_chega_com_dois_campos_e_os_tres_botoes_na_ordem()
    {
        var t = Modelo("{\"name\":\"semdor_lembrete_sessao\",\"language\":\"pt_BR\",\"status\":\"APPROVED\",\"category\":\"UTILITY\",\"components\":[" +
            "{\"type\":\"BODY\",\"text\":\"Olá, {{1}}! Sua sessão está marcada para {{2}}. Você confirma?\"}," +
            "{\"type\":\"BUTTONS\",\"buttons\":[{\"type\":\"QUICK_REPLY\",\"text\":\"Confirmar\"},{\"type\":\"QUICK_REPLY\",\"text\":\"Remarcar\"},{\"type\":\"QUICK_REPLY\",\"text\":\"Cancelar\"}]}]}");
        Assert.True(t.Supported);
        Assert.Equal(("semdor_lembrete_sessao", "pt_BR", "UTILITY", 2), (t.Name, t.Language, t.Category, t.Parameters));
        Assert.Equal(new[] { "Confirmar", "Remarcar", "Cancelar" }, t.Buttons);
    }

    [Fact]
    public void Modelo_pendente_de_aprovacao_ou_com_botao_de_link_nao_e_oferecido()
    {
        var pendente = Modelo("{\"name\":\"a\",\"language\":\"pt_BR\",\"status\":\"PENDING\",\"category\":\"UTILITY\",\"components\":[{\"type\":\"BODY\",\"text\":\"Olá, {{1}}! Aqui é da Clínica SemDor.\"}]}");
        var comLink = Modelo("{\"name\":\"b\",\"language\":\"pt_BR\",\"status\":\"APPROVED\",\"category\":\"MARKETING\",\"components\":[{\"type\":\"BODY\",\"text\":\"Olá, {{1}}! Aqui é da Clínica SemDor.\"},{\"type\":\"BUTTONS\",\"buttons\":[{\"type\":\"URL\",\"text\":\"Site\"}]}]}");
        Assert.False(pendente.Supported);
        Assert.False(comLink.Supported);
    }

    [Fact]
    public void Modelo_com_cabecalho_de_documento_serve_so_para_o_envio_de_PDF()
    {
        var t = Modelo("{\"name\":\"semdor_documento\",\"language\":\"pt_BR\",\"status\":\"APPROVED\",\"category\":\"UTILITY\",\"components\":[" +
            "{\"type\":\"HEADER\",\"format\":\"DOCUMENT\"},{\"type\":\"BODY\",\"text\":\"Olá, {{1}}! Segue o documento da Clínica SemDor.\"}]}");
        Assert.True(t.DocumentSupported);
        Assert.False(t.Supported);
    }

    [Fact]
    public void A_conta_dos_modelos_e_opcional_mas_so_digitos()
    {
        var cheia = new Dictionary<string, string>
        {
            ["META_WA_TOKEN"] = "token-de-acesso-de-teste-123", ["META_WA_PHONE_NUMBER_ID"] = "1098765432101", ["META_WA_SENDER"] = "5522999990000",
            ["META_WA_VERIFY_TOKEN"] = "token-de-verificacao-com-24-ou-mais", ["META_WA_APP_SECRET"] = "segredo-do-app-de-teste"
        };
        Assert.Equal("", MetaCloudOptions.Read(k => cheia.GetValueOrDefault(k, "")).WabaId);
        cheia["META_WA_WABA_ID"] = "1118730531107928";
        Assert.Equal("1118730531107928", MetaCloudOptions.Read(k => cheia.GetValueOrDefault(k, "")).WabaId);
        cheia["META_WA_WABA_ID"] = "abc";
        Assert.Throws<InvalidOperationException>(() => MetaCloudOptions.Read(k => cheia.GetValueOrDefault(k, "")));
    }

    [Fact]
    public void Configuracao_pela_metade_e_recusada_e_nenhuma_variavel_desliga()
    {
        Assert.False(MetaCloudOptions.Read(_ => "").Enabled);
        var meia = new Dictionary<string, string> { ["META_WA_TOKEN"] = "token-de-acesso-de-teste-123" };
        var e = Assert.Throws<InvalidOperationException>(() => MetaCloudOptions.Read(k => meia.GetValueOrDefault(k, "")));
        Assert.Contains("META_WA_PHONE_NUMBER_ID", e.Message);
        var cheia = new Dictionary<string, string>
        {
            ["META_WA_TOKEN"] = "token-de-acesso-de-teste-123", ["META_WA_PHONE_NUMBER_ID"] = "1098765432101", ["META_WA_SENDER"] = "5522999990000",
            ["META_WA_VERIFY_TOKEN"] = "token-de-verificacao-com-24-ou-mais", ["META_WA_APP_SECRET"] = "segredo-do-app-de-teste"
        };
        var o = MetaCloudOptions.Read(k => cheia.GetValueOrDefault(k, ""));
        Assert.True(o.Enabled);
        Assert.Equal("https://graph.facebook.com/v21.0/", o.GraphBase);
    }

    [Fact] public void Falha_de_entrega_traz_o_motivo_da_Meta_em_portugues()
    {
        static System.Text.Json.JsonElement S(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement;
        Assert.StartsWith("O número não recebe mensagens do WhatsApp", MetaWebhooks.MotivoDaFalha(S("{\"status\":\"failed\",\"errors\":[{\"code\":131026,\"title\":\"Message undeliverable\"}]}")));
        Assert.EndsWith("(código 131026)", MetaWebhooks.MotivoDaFalha(S("{\"errors\":[{\"code\":131026}]}")));
        Assert.Contains("Algo novo", MetaWebhooks.MotivoDaFalha(S("{\"errors\":[{\"code\":999999,\"title\":\"Algo novo\"}]}")));
        Assert.Equal("O WhatsApp informou falha na entrega.", MetaWebhooks.MotivoDaFalha(S("{\"status\":\"failed\"}")));
    }
    // 21/10/2026: o DNS da Locaweb falhou por 4 min e três respostas ao paciente se perderam.
    // Falha ANTES de a requisição sair (DNS, conexão) é repetida sozinha — a Meta nunca a recebeu.
    sealed class Roteiro(params Func<HttpResponseMessage>[] passos) : HttpMessageHandler
    {
        public int Chamadas;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(passos[Math.Min(Chamadas++, passos.Length - 1)]());
    }
    static HttpResponseMessage SemDns() => throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.");
    static HttpResponseMessage Aceito() => new(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"messages\":[{\"id\":\"wamid.1\"}]}") };
    static HttpResponseMessage Erro500() => new(System.Net.HttpStatusCode.InternalServerError);
    static MetaCloudSender Remetente(Roteiro h)
    {
        MetaCloudSender.EsperasEntreTentativas = [TimeSpan.Zero, TimeSpan.Zero];
        var s = new Settings { Production = true, SendEnabled = true, Inboxes = [new("5522999990000", "WhatsApp")], Meta = Opcoes };
        return new MetaCloudSender(s, new HttpClient(h));
    }
    static readonly Conversation Paciente = new() { Sender = "5522999990000", Contact = "5522988887777" };

    [Fact]
    public async Task Falha_de_DNS_passageira_e_repetida_e_a_mensagem_sai()
    {
        var h = new Roteiro(SemDns, SemDns, Aceito);
        var r = await Remetente(h).Send(Paciente, new Message { Text = "Oi", Type = "TEXT" }, default);
        Assert.Equal("accepted", r.Status);
        Assert.Equal(3, h.Chamadas);
    }

    [Fact]
    public async Task DNS_fora_do_ar_diz_que_a_mensagem_nao_saiu_em_vez_de_nao_confirmada()
    {
        var h = new Roteiro(SemDns);
        var r = await Remetente(h).Send(Paciente, new Message { Text = "Oi", Type = "TEXT" }, default);
        Assert.Equal("failed", r.Status);
        Assert.Contains("não saiu", r.Error);
        Assert.Equal(3, h.Chamadas);
    }

    [Fact]
    public async Task Resposta_inconclusiva_da_Meta_nao_e_repetida_para_nao_duplicar()
    {
        var h = new Roteiro(Erro500, Aceito);
        var r = await Remetente(h).Send(Paciente, new Message { Text = "Oi", Type = "TEXT" }, default);
        Assert.Equal("uncertain", r.Status);
        Assert.Equal(1, h.Chamadas);
        Assert.DoesNotContain("Infobip", r.Error);
    }

    [Fact]
    public void So_falha_antes_de_conectar_conta_como_nao_saiu()
    {
        Assert.True(MetaCloudSender.NaoSaiu(new HttpRequestException(HttpRequestError.NameResolutionError)));
        Assert.True(MetaCloudSender.NaoSaiu(new HttpRequestException(HttpRequestError.ConnectionError, null, new System.Net.Sockets.SocketException())));
        Assert.False(MetaCloudSender.NaoSaiu(new HttpRequestException(HttpRequestError.ResponseEnded)));
        Assert.False(MetaCloudSender.NaoSaiu(new HttpRequestException(HttpRequestError.ConnectionError)));
    }
}
