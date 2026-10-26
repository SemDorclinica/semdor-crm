using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// Imagem, figurinha e reação vindas da Meta (out/2026 — a clínica não via figurinhas, e a reação
/// aparecia como "[REACTION: mensagem recebida]"). O caminho testado é o do webhook: envelope →
/// MetaWebhooks.Parse → Store.Receive, que é por onde a mensagem entra na conversa.
/// </summary>
public sealed class MidiaRecebidaTests : IDisposable
{
    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", "1098765432101", "5522999990000",
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v21.0");
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-midia-" + Guid.NewGuid());
    readonly Store store;

    public MidiaRecebidaTests()
    {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("5522999990000", "WhatsApp")] };
        store = new(settings);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }

    static List<Incoming> Parse(string mensagem) => MetaWebhooks.Parse(JsonDocument.Parse(
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"messages\",\"value\":{" +
        "\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"5522999990000\",\"phone_number_id\":\"1098765432101\"}," +
        "\"messages\":[" + mensagem + "]}}]}]}").RootElement, Opcoes).Mensagens;

    Message Recebe(string mensagem)
    {
        Assert.Equal(1, store.Receive(Parse(mensagem)));
        return store.List().Single().Messages.Last();
    }

    [Fact]
    public void Imagem_entra_na_conversa_com_o_endereco_da_meta_e_a_legenda()
    {
        var m = Recebe("{\"from\":\"5522988887777\",\"id\":\"w-img\",\"timestamp\":\"1760000000\",\"type\":\"image\",\"image\":{\"id\":\"123456789\",\"mime_type\":\"image/jpeg\",\"sha256\":\"x\",\"caption\":\"Meu exame\"}}");
        Assert.Equal(("IMAGE", "meta-media:123456789", "Meu exame"), (m.Type, m.MediaUrl, m.Text));
    }

    [Fact]
    public void Imagem_sem_legenda_entra_igual()
    {
        var m = Recebe("{\"from\":\"5522988887777\",\"id\":\"w-img2\",\"timestamp\":\"1760000000\",\"type\":\"image\",\"image\":{\"id\":\"123456780\",\"mime_type\":\"image/jpeg\"}}");
        Assert.Equal(("IMAGE", "meta-media:123456780"), (m.Type, m.MediaUrl));
    }

    [Fact]
    public void Figurinha_entra_como_imagem()
    {
        var m = Recebe("{\"from\":\"5522988887777\",\"id\":\"w-stk\",\"timestamp\":\"1760000000\",\"type\":\"sticker\",\"sticker\":{\"id\":\"987654321\",\"mime_type\":\"image/webp\",\"animated\":false}}");
        Assert.Equal(("IMAGE", "meta-media:987654321"), (m.Type, m.MediaUrl));
        Assert.True(m.Sticker); // a marca é o que faz a tela a desenhar pequena, sem moldura
    }

    [Fact]
    public void Foto_comum_nao_vem_marcada_como_figurinha()
        => Assert.False(Recebe("{\"from\":\"5522988887777\",\"id\":\"w-img3\",\"timestamp\":\"1760000000\",\"type\":\"image\",\"image\":{\"id\":\"123456781\",\"mime_type\":\"image/jpeg\"}}").Sticker);

    [Fact]
    public void Reacao_mostra_o_emoji_e_nao_o_tipo_cru()
    {
        var m = Recebe("{\"from\":\"5522988887777\",\"id\":\"w-rea\",\"timestamp\":\"1760000000\",\"type\":\"reaction\",\"reaction\":{\"message_id\":\"wamid.X\",\"emoji\":\"👍\"}}");
        Assert.Equal("Reagiu com 👍", m.Text);
        Assert.DoesNotContain("REACTION", m.Text);
    }

    [Fact]
    public void Reacao_removida_diz_isso()
    {
        var m = Recebe("{\"from\":\"5522988887777\",\"id\":\"w-rea2\",\"timestamp\":\"1760000000\",\"type\":\"reaction\",\"reaction\":{\"message_id\":\"wamid.X\",\"emoji\":\"\"}}");
        Assert.Equal("Removeu a reação", m.Text);
    }

    [Fact]
    public void Tipo_que_o_crm_nao_mostra_pede_para_ver_no_celular()
    {
        var m = Recebe("{\"from\":\"5522988887777\",\"id\":\"w-un\",\"timestamp\":\"1760000000\",\"type\":\"unsupported\",\"errors\":[{\"code\":131051}]}");
        Assert.DoesNotContain("[", m.Text);
        Assert.Contains("celular", m.Text);
    }

    [Fact]
    public void Webp_e_gif_sao_reconhecidos_como_imagem()
    {
        var webp = "RIFF\0\0\0\0WEBPVP8 "u8.ToArray();
        Assert.Equal(("image/webp", "IMAGE"), (MediaStore.Identify(webp).Mime, MediaStore.Identify(webp).Type));
        var gif = "GIF89a\0\0"u8.ToArray();
        Assert.Equal(("image/gif", "IMAGE"), (MediaStore.Identify(gif).Mime, MediaStore.Identify(gif).Type));
    }
}
