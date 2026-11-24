using System.Collections.Concurrent;
using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// Correção de 23/11/2026, depois da troca real para o número oficial: (1) quem NÃO traz mensagem nova (importação
/// do histórico, troca de número, junção, edição/apagar) não reordena a lista — a caixa do CRM e a aba WhatsApp da
/// Recepção ordenam por UpdatedAt; o eco É mensagem nova e sobe. (2) Os tipos da Meta que caíam em "tipo que o CRM
/// ainda não mostra". Números, nomes e textos FICTÍCIOS.
/// </summary>
public sealed class OrdemDaListaETipoTests : IDisposable
{
    const string Antigo = "5522911110000";
    const string Oficial = "5522999990000";
    const string PhoneId = "1098765432101";
    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", PhoneId, Oficial,
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v25.0");

    readonly string directory = Path.Combine(Path.GetTempPath(), "crm-ordem-" + Guid.NewGuid());
    readonly Store store;

    public OrdemDaListaETipoTests()
    {
        Directory.CreateDirectory(directory);
        store = new Store(new Settings
        {
            Demo = true, Database = Path.Combine(directory, "crm.db"), Agents = [new("ana", "Ana Souza")],
            Inboxes = [new(Oficial, "WhatsApp oficial"), new(Antigo, "WhatsApp anterior")], Meta = Opcoes
        });
    }

    public void Dispose() { MetaWebhooks.AoTipoNaoMostrado = null; try { Directory.Delete(directory, true); } catch (IOException) { } }

    void Receber(string sender, string contato, string id)
    {
        store.Receive([new(id, sender, contato, "Paciente " + contato[^4..], "Oi", "TEXT", DateTimeOffset.UtcNow)]);
        Thread.Sleep(15); // UpdatedAt de cada conversa diferente, para a ordem ser conferível
    }

    (string Contato, DateTimeOffset UpdatedAt)[] Ordem() => store.List().Select(c => (c.Contact, c.UpdatedAt)).ToArray();

    // Número aposentado (23/11/2026): em produção, só os números configurados aparecem na caixa.
    [Fact]
    public void Em_producao_a_caixa_mostra_so_os_numeros_configurados()
    {
        var producao = new Store(new Settings
        {
            Production = true, Database = Path.Combine(directory, "crm-prod.db"), Agents = [new("ana", "Ana Souza")],
            Inboxes = [new(Oficial, "WhatsApp oficial")], Meta = Opcoes
        });
        Assert.True(producao.NaCaixa(Oficial));
        Assert.False(producao.NaCaixa(Antigo));
        Assert.True(store.NaCaixa(Antigo)); // fora de produção nada some
    }

    // ---------- (1) a ordem da lista ----------

    [Fact]
    public void Importar_historico_numa_conversa_existente_deixa_UpdatedAt_e_a_ordem_iguais()
    {
        Receber(Oficial, "5522980000001", "w1"); Receber(Oficial, "5522980000002", "w2"); Receber(Oficial, "5522980000003", "w3");
        var antes = Ordem();
        var json = "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"history\",\"value\":{\"messaging_product\":\"whatsapp\"," +
            "\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"" + PhoneId + "\"},\"history\":[{\"metadata\":{\"phase\":1,\"chunk_order\":1,\"progress\":50}," +
            "\"threads\":[{\"id\":\"5522980000001\",\"context\":{\"wa_id\":\"5522980000001\"},\"messages\":[{\"from\":\"5522980000001\",\"from_user_id\":\"BR.1\",\"id\":\"h1\"," +
            "\"timestamp\":\"" + DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds() + "\",\"type\":\"text\",\"text\":{\"body\":\"antiga\"}}]}]}]}}]}]}";
        using var d = JsonDocument.Parse(json);
        Assert.Equal(1, store.ImportarHistorico(HistoryImport.Ler(d.RootElement, Opcoes, DateTimeOffset.UtcNow)).Importadas);
        Assert.Equal(antes, Ordem());
    }

    [Fact]
    public void Trocar_de_numero_nao_reordena_a_lista_nem_quando_junta_conversas()
    {
        Receber(Antigo, "5522980000001", "a1");
        Receber(Oficial, "5522980000002", "o2");
        Receber(Antigo, "5522980000002", "a2");   // o mesmo contato nos dois números: vão virar uma
        Receber(Antigo, "5522980000003", "a3");
        var antes = store.List().ToDictionary(c => c.Id, c => c.UpdatedAt);
        var maisRecenteDo2 = store.List().Where(c => c.Contact == "5522980000002").Max(c => c.UpdatedAt);
        var ordemDosContatos = store.List().Select(c => c.Contact).Distinct().ToArray();

        Assert.Equal(3, store.MigrarRemetente(Antigo, Oficial));

        var depois = store.List();
        Assert.All(depois, c => Assert.Equal(Oficial, c.Sender));
        Assert.Equal(3, depois.Count);
        Assert.Equal(ordemDosContatos, depois.Select(c => c.Contact).ToArray());
        Assert.All(depois.Where(c => c.Contact != "5522980000002"), c => Assert.Equal(antes[c.Id], c.UpdatedAt));
        Assert.Equal(maisRecenteDo2, depois.Single(c => c.Contact == "5522980000002").UpdatedAt);
    }

    [Fact]
    public void Editar_ou_apagar_nao_reordena_e_o_eco_que_e_mensagem_nova_sobe()
    {
        Receber(Oficial, "5522980000001", "e1"); Receber(Oficial, "5522980000002", "e2");
        var antes = Ordem();
        Assert.Equal(1, store.AplicarAlteracoes([new(Oficial, "5522980000001", "e1", "Oi, corrigido", false, DateTimeOffset.UtcNow, false)]));
        Assert.Equal(1, store.AplicarAlteracoes([new(Oficial, "5522980000001", "e1", null, true, DateTimeOffset.UtcNow, false)]));
        Assert.Equal(antes, Ordem());

        Thread.Sleep(15);
        Assert.Equal(1, store.ReceberEcos([new("eco1", Oficial, "5522980000001", "5522980000001", "Respondido pelo celular", "TEXT", DateTimeOffset.UtcNow)]));
        Assert.Equal("5522980000001", store.List().First().Contact);
    }

    // ---------- (2) os tipos da Meta ----------

    static JsonElement Envelope(string campo, string lista, string mensagens) => JsonDocument.Parse(
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"" + campo + "\",\"value\":{\"messaging_product\":\"whatsapp\"," +
        "\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"" + PhoneId + "\"},\"" + lista + "\":[" + mensagens + "]}}]}]}").RootElement;

    static string Msg(string id, string tipo, string corpo = "") =>
        "{\"from\":\"5522980000009\",\"id\":\"" + id + "\",\"timestamp\":\"" + DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds() + "\",\"type\":\"" + tipo + "\"" + corpo + "}";

    // Nov/2026: o "unsupported" com o subtipo da doc da Meta (webhooks/reference/messages/unsupported) vira a frase do caso.
    [Theory]
    [InlineData("edit", "✏️ Mensagem editada")]
    [InlineData("poll_creation", "📊 Enquete")]
    [InlineData("poll_update", "📊 Voto em enquete")]
    [InlineData("image", "📷 Foto que só abre no celular")]
    [InlineData("media_placeholder", "📎 Mídia que só abre no celular")]
    [InlineData("pin", "📌 Fixou")]
    [InlineData("keep_in_chat", "📌 Guardou")]
    [InlineData("group_invite", "👥 Convite")]
    [InlineData("gif", "🎞️ GIF")]
    [InlineData("view_once_video", "🎥 Vídeo · visualização única")]
    [InlineData("errors", "Mensagem que só abre no celular")]
    [InlineData("tipo_novo_da_meta", "Mensagem que só abre no celular")]
    public void Unsupported_com_subtipo_mostra_o_que_foi_e_o_log_leva_so_metadados(string subtipo, string inicio)
    {
        var log = new ConcurrentBag<string>();
        MetaWebhooks.AoTipoNaoMostrado = log.Add;
        var (msgs, _) = MetaWebhooks.Parse(Envelope("messages", "messages", Msg("s1", "unsupported",
            ",\"unsupported\":{\"type\":\"" + subtipo + "\"},\"errors\":[{\"code\":131051,\"title\":\"Message type unknown\",\"message\":\"Message type unknown\",\"error_data\":{\"details\":\"Message type is currently not supported.\"}}]")), Opcoes);
        Assert.StartsWith(inicio, Assert.Single(msgs).Text);
        var linha = Assert.Single(log);
        Assert.Contains("código 131051", linha); Assert.Contains("subtipo " + subtipo, linha);
        Assert.Contains("detalhe 'Message type is currently not supported.'", linha);
        Assert.DoesNotContain("5522980000009", linha);
    }

    [Fact]
    public void Unsupported_131060_primeira_mensagem_em_coexistencia_diz_que_esta_indisponivel()
    {
        MetaWebhooks.AoTipoNaoMostrado = null;
        var (msgs, _) = MetaWebhooks.Parse(Envelope("messages", "messages", Msg("s2", "unsupported",
            ",\"errors\":[{\"code\":131060,\"title\":\"This message is currently unavailable.\"}]")), Opcoes);
        Assert.Equal(MensagemNaoSuportada.Indisponivel, Assert.Single(msgs).Text);
    }

    [Fact]
    public void Metadado_com_numero_longo_nao_vai_ao_log()
    {
        var log = new ConcurrentBag<string>();
        MetaWebhooks.AoTipoNaoMostrado = log.Add;
        MetaWebhooks.Parse(Envelope("messages", "messages", Msg("s3", "unsupported",
            ",\"errors\":[{\"code\":131051,\"title\":\"Type unknown for 5522977776666\"}]")), Opcoes);
        Assert.DoesNotContain(log, l => l.Contains("5522977776666"));
    }

    [Fact]
    public void Tipos_da_Meta_tratados_descartados_e_o_desconhecido_vai_ao_log_so_com_o_nome()
    {
        var log = new ConcurrentBag<string>();
        MetaWebhooks.AoTipoNaoMostrado = log.Add;
        var (msgs, _) = MetaWebhooks.Parse(Envelope("messages", "messages", string.Join(",",
            Msg("u1", "unsupported", ",\"errors\":[{\"code\":131051,\"title\":\"Message type unknown\"}]"),
            Msg("u2", "request_welcome"),
            Msg("u3", "system", ",\"system\":{\"body\":\"O contato trocou de numero\",\"type\":\"user_changed_number\"}"),
            Msg("u4", "ephemeral"),
            Msg("u5", "poll", ",\"poll\":{\"question\":\"Segredo do paciente\"}"),
            Msg("u6", "interactive", ",\"interactive\":{\"type\":\"nfm_reply\",\"nfm_reply\":{\"name\":\"flow\",\"body\":\"Sent\",\"response_json\":\"{}\"}}"))), Opcoes);

        Assert.Equal(new[] { "u1", "u5", "u6" }, msgs.Select(m => m.Id));     // request_welcome, system e ephemeral não são conversa
        Assert.Equal(MensagemNaoSuportada.Neutra, msgs[0].Text); // sem subtipo: a Meta não diz o que foi
        Assert.Equal("Mensagem de um tipo que o CRM ainda não mostra (poll) — veja no celular da clínica.", msgs[1].Text);
        Assert.Contains("Formulário do WhatsApp respondido", msgs[2].Text);
        Assert.Contains("unsupported (código 131051, subtipo ausente, título 'Message type unknown', caso não identificado)", log);
        Assert.Contains("poll", log);
        Assert.Contains("request_welcome (descartado)", log);
        Assert.Contains("system (descartado)", log);
        Assert.DoesNotContain(log, l => l.Contains("Segredo") || l.Contains("trocou") || l.Contains("5522980000009"));

        // No eco do celular, o aviso de sistema também não vira mensagem "pelo celular".
        var (ecos, _) = MetaWebhooks.ParseCoexistencia(Envelope("smb_message_echoes", "message_echoes",
            "{\"from\":\"" + Oficial + "\",\"to\":\"5522980000009\",\"id\":\"s1\",\"timestamp\":\"" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "\",\"type\":\"system\",\"system\":{\"body\":\"x\"}}"), Opcoes);
        Assert.Empty(ecos);
    }

    [Fact]
    public void O_nome_do_tipo_no_log_e_so_letras_numeros_e_sublinhado()
    {
        Assert.Equal("poll", MetaWebhooks.NomeDoTipo("poll"));
        Assert.Equal("abc_1", MetaWebhooks.NomeDoTipo("a<b>c_1 \"x\"".Replace("x", "")));
        Assert.Equal("sem tipo", MetaWebhooks.NomeDoTipo(""));
        Assert.True(MetaWebhooks.NomeDoTipo(new string('a', 80)).Length <= 30);
    }
}
