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
    public void Status_casa_pelo_nosso_id_e_ignora_o_que_nao_e_nosso()
    {
        var (_, rel) = MetaWebhooks.Parse(Json(Envelope("{" + Meta() + ",\"statuses\":[" +
            "{\"id\":\"wamid.X\",\"status\":\"delivered\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-1\"}," +
            "{\"id\":\"wamid.Y\",\"status\":\"read\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-2\"}," +
            "{\"id\":\"wamid.Z\",\"status\":\"failed\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\",\"biz_opaque_callback_data\":\"nosso-3\"}," +
            "{\"id\":\"wamid.W\",\"status\":\"delivered\",\"timestamp\":\"1760000000\",\"recipient_id\":\"5522988887777\"}]}")), Opcoes);
        Assert.Equal(new[] { new Receipt("nosso-1", "delivered"), new Receipt("nosso-2", "seen"), new Receipt("nosso-3", "failed") }, rel);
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
}
