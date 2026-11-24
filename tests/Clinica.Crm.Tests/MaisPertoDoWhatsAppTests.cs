using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// O CRM MAIS PERTO DO WHATSAPP NO QUE CHEGA E NO HISTÓRICO (24/11/2026, pedido do dono: "figurinhas, animações enviadas,
/// correção do tempo e histórico das conversas/respostas"). Figurinha e animação chegam marcadas; a resposta que cita uma
/// mensagem liga a citada; a conversa fica em ordem de hora (uma regra só) e a gravada com o relógio atrasado é corrigida
/// sem trocar quem veio antes de quem. Só dados fictícios.
/// </summary>
public sealed class MaisPertoDoWhatsAppTests : IDisposable
{
    const string Oficial = "5522999990000";
    const string Paciente = "5522988887777";
    readonly string dir = Path.Combine(Path.GetTempPath(), "mais-whatsapp-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;

    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", "1098765432101", Oficial,
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v25.0");

    public MaisPertoDoWhatsAppTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana")], Inboxes = [new(Oficial, "WhatsApp 1")], Meta = Opcoes };
        store = new(settings);
    }
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;
    static string Envelope(string mensagem) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"messages\",\"value\":{\"messaging_product\":\"whatsapp\","
        + "\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"1098765432101\"},\"messages\":[" + mensagem + "]}}]}]}";
    static string Ts(int minutos = -5) => DateTimeOffset.UtcNow.AddMinutes(minutos).ToUnixTimeSeconds().ToString();

    static Incoming Uma(string corpo) { var (mensagens, _) = MetaWebhooks.Parse(Json(Envelope(corpo)), Opcoes); return Assert.Single(mensagens); }

    /// <summary>Grava a mensagem direto no documento da conversa, no FIM da lista (como o CRM gravava antes da regra da ordem).</summary>
    void GravarCru(string conversaId, Message m)
    {
        using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + settings.Database); db.Open();
        using var ler = db.CreateCommand(); ler.CommandText = "SELECT data FROM conversations WHERE id=$id"; ler.Parameters.AddWithValue("$id", conversaId);
        var c = JsonSerializer.Deserialize<Conversation>((string)ler.ExecuteScalar()!)!;
        c.Messages.Add(m);
        using var gravar = db.CreateCommand(); gravar.CommandText = "UPDATE conversations SET data=$d WHERE id=$id";
        gravar.Parameters.AddWithValue("$d", JsonSerializer.Serialize(c)); gravar.Parameters.AddWithValue("$id", conversaId); gravar.ExecuteNonQuery();
    }

    [Fact]
    public void Figurinha_animada_e_GIF_chegam_marcados_e_a_estatica_nao_e_animada()
    {
        var animada = Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.fig1\",\"timestamp\":\"" + Ts() + "\",\"type\":\"sticker\",\"sticker\":{\"id\":\"111\",\"mime_type\":\"image/webp\",\"animated\":true}}");
        Assert.Equal(("IMAGE", true, true), (animada.Type, animada.Sticker, animada.Animated));
        var estatica = Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.fig2\",\"timestamp\":\"" + Ts() + "\",\"type\":\"sticker\",\"sticker\":{\"id\":\"112\",\"mime_type\":\"image/webp\",\"animated\":false}}");
        Assert.Equal((true, false), (estatica.Sticker, estatica.Animated));
        var gif = Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.gif\",\"timestamp\":\"" + Ts() + "\",\"type\":\"video\",\"video\":{\"id\":\"113\",\"mime_type\":\"video/mp4\",\"animated\":true}}");
        Assert.Equal(("VIDEO", false, true), (gif.Type, gif.Sticker, gif.Animated));
        var video = Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.vid\",\"timestamp\":\"" + Ts() + "\",\"type\":\"video\",\"video\":{\"id\":\"114\",\"mime_type\":\"video/mp4\"}}");
        Assert.False(video.Animated);

        store.Receive([animada]);
        var m = Assert.Single(store.List().Single().Messages);
        Assert.True(m.Sticker && m.Animated);
    }

    [Fact]
    public void Resposta_que_cita_liga_a_mensagem_citada_recebida_ou_enviada()
    {
        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.pergunta\",\"timestamp\":\"" + Ts(-9) + "\",\"type\":\"text\",\"text\":{\"body\":\"Tem horário amanhã?\"}}")]);
        // Uma mensagem da clínica, já com o wamid que a Meta devolveu (ProviderId).
        var c = store.List().Single();
        var enviada = new Message { Id = Guid.NewGuid().ToString("D"), Direction = "out", AgentId = "ana", Text = "Tem às 9h.", At = DateTimeOffset.UtcNow.AddMinutes(-8), Status = "delivered", ProviderId = "wamid.clinica" };
        GravarCru(c.Id, enviada);

        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.r1\",\"timestamp\":\"" + Ts(-7) + "\",\"context\":{\"from\":\"" + Oficial + "\",\"id\":\"wamid.clinica\"},\"type\":\"text\",\"text\":{\"body\":\"Pode ser\"}}"),
                       Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.r2\",\"timestamp\":\"" + Ts(-6) + "\",\"context\":{\"from\":\"" + Paciente + "\",\"id\":\"wamid.pergunta\"},\"type\":\"text\",\"text\":{\"body\":\"Repetindo\"}}"),
                       Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.r3\",\"timestamp\":\"" + Ts(-5) + "\",\"context\":{\"forwarded\":true},\"type\":\"text\",\"text\":{\"body\":\"Encaminhada\"}}")]);
        var ms = store.List().Single().Messages;
        Assert.Equal(enviada.Id, ms.Single(m => m.Id == "wamid.r1").ReplyToId);     // a enviada, pelo wamid guardado
        Assert.Equal("wamid.pergunta", ms.Single(m => m.Id == "wamid.r2").ReplyToId); // a recebida, que já é o wamid
        Assert.Null(ms.Single(m => m.Id == "wamid.r3").ReplyToId);                    // encaminhada não é citação
    }

    [Fact]
    public void A_mensagem_que_chega_atrasada_cai_no_lugar_da_hora_dela()
    {
        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.b\",\"timestamp\":\"" + Ts(-5) + "\",\"type\":\"text\",\"text\":{\"body\":\"Segunda\"}}")]);
        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.a\",\"timestamp\":\"" + Ts(-9) + "\",\"type\":\"text\",\"text\":{\"body\":\"Primeira\"}}")]);
        Assert.Equal(["wamid.a", "wamid.b"], store.List().Single().Messages.Select(m => m.Id));
    }

    [Fact]
    public void Gravada_com_o_relogio_atrasado_corrige_a_hora_sem_trocar_a_ordem_e_e_idempotente()
    {
        var t = new DateTimeOffset(2026, 11, 24, 13, 0, 0, TimeSpan.Zero);
        var c = new Conversation
        {
            Messages =
            [
                new() { Id = "p1", Direction = "in", At = t },
                // A resposta da clínica foi gravada DEPOIS da pergunta, mas o relógio atrasado deu hora anterior.
                new() { Id = "c1", Direction = "out", AgentId = "ana", Status = "delivered", At = t.AddSeconds(-30) },
                // O eco do celular e a importada têm a hora da Meta: atrasados na lista, vão para o lugar deles.
                new() { Id = "eco", Direction = "out", AgentId = Store.AgenteCelular, Status = "accepted", At = t.AddSeconds(-60) },
            ]
        };
        Assert.Equal(1, OrdemDaConversa.Corrigir(c));
        Assert.Equal(["eco", "p1", "c1"], c.Messages.Select(m => m.Id));
        Assert.Equal(t.AddMilliseconds(1), c.Messages.Single(m => m.Id == "c1").At);
        Assert.Equal(0, OrdemDaConversa.Corrigir(c)); // a segunda vez não muda nada
    }

    [Fact]
    public void A_correcao_na_partida_nao_mexe_na_caixa_de_entrada()
    {
        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.p\",\"timestamp\":\"" + Ts(-5) + "\",\"type\":\"text\",\"text\":{\"body\":\"Oi\"}}")]);
        var c = store.List().Single();
        var atrasada = new Message { Id = Guid.NewGuid().ToString("D"), Direction = "out", AgentId = "ana", Status = "delivered", At = c.Messages[0].At.AddSeconds(-30) };
        GravarCru(c.Id, atrasada);
        var antes = store.Get(c.Id);
        Assert.Equal((1, 1), store.CorrigirOrdemDasConversas());
        var depois = store.Get(c.Id);
        Assert.Equal((antes.Version, antes.UpdatedAt), (depois.Version, depois.UpdatedAt));
        Assert.Equal(["wamid.p", atrasada.Id], depois.Messages.Select(m => m.Id));
        Assert.Equal((0, 0), store.CorrigirOrdemDasConversas());
    }

    [Fact]
    public void Linha_do_tempo_intercala_mensagem_nota_e_evento_pela_hora_real_com_desempate_estavel()
    {
        var t = new DateTimeOffset(2026, 11, 24, 13, 0, 0, TimeSpan.Zero);
        var c = new Conversation
        {
            Messages =
            [
                new() { Id = "m-ao-vivo", Direction = "in", At = t.AddMinutes(5) },
                new() { Id = "m-enviada", Direction = "out", AgentId = "ana", Status = "seen", At = t.AddMinutes(7) },
            ],
            Notes = [new("n1", "Nota fictícia", "ana", t.AddMinutes(6)), new("n-empate", "Outra", "ana", t.AddMinutes(7))],
            Audit = [new(t.AddMinutes(8), "Sistema", "Transferiu"), new(t.AddMinutes(-1), "Sistema", "Lembrete enviado")]
        };
        // A importação do histórico chega DEPOIS das ao vivo, com mensagens de horas anteriores.
        c.Messages.Add(new() { Id = "m-importada", Direction = "in", Status = "importada", At = t });
        OrdemDaConversa.Ordenar(c.Messages);

        var ordem = c.Timeline.Select(x => x.Kind + ":" + x.Ref).ToArray();
        Assert.Equal(["event:1", "message:m-importada", "message:m-ao-vivo", "note:n1", "message:m-enviada", "note:n-empate", "event:0"], ordem);
        Assert.Equal(ordem, c.Timeline.Select(x => x.Kind + ":" + x.Ref).ToArray()); // a mesma ordem a cada leitura
        Assert.All(c.Timeline, x => Assert.Equal(TimeSpan.Zero, x.At.Offset)); // UTC
    }

    [Fact]
    public void A_linha_do_tempo_sai_na_API_e_nao_vai_ao_banco()
    {
        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.t\",\"timestamp\":\"" + Ts(-5) + "\",\"type\":\"text\",\"text\":{\"body\":\"Oi\"}}")]);
        var c = store.List().Single();
        Assert.Equal("message:wamid.t", Assert.Single(c.Timeline, x => x.Kind == "message").Kind + ":" + c.Timeline.First(x => x.Kind == "message").Ref);
        Assert.Contains("\"timeline\"", JsonSerializer.Serialize(c, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + settings.Database); db.Open();
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM conversations";
        Assert.DoesNotContain("Timeline", (string)cmd.ExecuteScalar()!);
    }
}
