using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A ORIGEM "ANÚNCIO" (25/11/2026, pedido do dono): a primeira mensagem vinda de um anúncio Click-to-WhatsApp traz o
/// <c>referral</c> da Cloud API; o CRM o grava na conversa uma vez, põe a etiqueta "Anúncio" e conta por anúncio e por dia.
/// As conversas que vieram antes deste código são marcadas pelo texto pronto do anúncio. Só dados fictícios.
/// </summary>
public sealed class OrigemDoAnuncioTests : IDisposable
{
    const string Oficial = "5522999990000";
    const string Paciente = "5522988887777";
    readonly string dir = Path.Combine(Path.GetTempPath(), "anuncio-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;

    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", "1098765432101", Oficial,
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v25.0");

    public OrigemDoAnuncioTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana")], Inboxes = [new(Oficial, "WhatsApp 1")], Meta = Opcoes };
        store = new(settings);
    }
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    static string Envelope(string mensagem) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"messages\",\"value\":{\"messaging_product\":\"whatsapp\","
        + "\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"1098765432101\"},\"messages\":[" + mensagem + "]}}]}]}";
    static string Ts(int minutos) => DateTimeOffset.UtcNow.AddMinutes(minutos).ToUnixTimeSeconds().ToString();
    static Incoming Uma(string corpo) { var (ms, _) = MetaWebhooks.Parse(JsonDocument.Parse(Envelope(corpo)).RootElement, Opcoes); return Assert.Single(ms); }

    static string DoAnuncio(string id, int minutos, string anuncio = "999000111", string titulo = "Avaliação de dor (fictício)") =>
        "{\"from\":\"" + Paciente + "\",\"id\":\"" + id + "\",\"timestamp\":\"" + Ts(minutos) + "\",\"type\":\"text\",\"text\":{\"body\":\"Quero agendar uma avaliação\"},"
        + "\"referral\":{\"source_url\":\"https://fb.me/ficticio\",\"source_id\":\"" + anuncio + "\",\"source_type\":\"ad\",\"headline\":\"" + titulo + "\","
        + "\"body\":\"Texto do anúncio fictício\",\"media_type\":\"image\",\"ctwa_clid\":\"clid-ficticio-123\"}}";

    [Fact]
    public void Referral_vira_origem_e_etiqueta_uma_vez_so_sem_sobrescrever()
    {
        var primeira = Uma(DoAnuncio("wamid.a1", -10));
        Assert.Equal(("ad", "999000111", "Avaliação de dor (fictício)", "clid-ficticio-123"),
            (primeira.Anuncio!.Tipo, primeira.Anuncio.AnuncioId, primeira.Anuncio.Titulo, primeira.Anuncio.Clique));
        store.Receive([primeira]);
        // Um segundo clique, de OUTRO anúncio, na mesma conversa: a origem continua a primeira.
        store.Receive([Uma(DoAnuncio("wamid.a2", -5, anuncio: "999000222", titulo: "Outro"))]);
        var c = store.List().Single();
        Assert.Equal("999000111", c.Anuncio!.AnuncioId);
        Assert.Equal("wamid.a1", c.Anuncio.MensagemId);
        Assert.Single(c.Labels, Store.EtiquetaDoAnuncio);
        Assert.Single(c.Audit, a => a.Action.StartsWith("Origem: anúncio da Meta", StringComparison.Ordinal));
        // A etiqueta existe no cadastro (a lista e o cabeçalho a mostram como as outras).
        Assert.Contains(new WorkspaceStore(settings).Etiquetas(), e => e.Id == Store.EtiquetaDoAnuncio && e.Name == "Anúncio");
    }

    [Fact]
    public void Mensagem_sem_referral_nao_e_anuncio()
    {
        var m = Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.n1\",\"timestamp\":\"" + Ts(-3) + "\",\"type\":\"text\",\"text\":{\"body\":\"Oi\"}}");
        Assert.Null(m.Anuncio);
        store.Receive([m]);
        Assert.Null(store.List().Single().Anuncio);
        Assert.Empty(store.ResumoDosAnuncios());
    }

    [Fact]
    public void Contador_por_anuncio_e_dia_conta_resposta_de_gente_e_nao_a_da_automacao()
    {
        store.Receive([Uma(DoAnuncio("wamid.c1", -10))]);
        var c = store.List().Single();
        var linha = Assert.Single(store.ResumoDosAnuncios());
        Assert.Equal(("999000111", 1, 0, 0), (linha.AnuncioId, linha.Conversas, linha.RespondidasPorGente, linha.Agendadas));
        Assert.Equal("Avaliação de dor (fictício)", linha.Titulo);
        // Fora do período: some.
        Assert.Empty(store.ResumoDosAnuncios(de: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3))));
    }

    [Fact]
    public void Retroativo_marca_pelo_texto_pronto_uma_vez_e_ignora_as_outras()
    {
        // Duas conversas de antes do código (sem referral): uma com o texto pronto, outra não.
        store.Receive([Uma("{\"from\":\"" + Paciente + "\",\"id\":\"wamid.r1\",\"timestamp\":\"" + Ts(-30) + "\",\"type\":\"text\",\"text\":{\"body\":\"Quero agendar uma avaliação\"}}"),
                       Uma("{\"from\":\"5522977776666\",\"id\":\"wamid.r2\",\"timestamp\":\"" + Ts(-20) + "\",\"type\":\"text\",\"text\":{\"body\":\"Bom dia\"}}")]);
        var desde = DateTimeOffset.UtcNow.AddDays(-1);
        Assert.Equal(1, store.MarcarAnunciosRetroativos(desde));
        Assert.Equal(0, store.MarcarAnunciosRetroativos(desde)); // idempotente
        var marcada = store.List().Single(x => x.Contact == Paciente);
        Assert.True(marcada.Anuncio!.Retroativa);
        Assert.Contains(Store.EtiquetaDoAnuncio, marcada.Labels);
        Assert.Contains(marcada.Audit, a => a.Action.Contains("texto pronto do anúncio", StringComparison.Ordinal));
        Assert.Null(store.List().Single(x => x.Contact != Paciente).Anuncio);
        var linha = Assert.Single(store.ResumoDosAnuncios());
        Assert.Equal(("", 1), (linha.AnuncioId, linha.Conversas));
    }
}
