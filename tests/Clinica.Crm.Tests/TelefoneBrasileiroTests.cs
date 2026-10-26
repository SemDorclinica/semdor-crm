using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// A recepção digita o celular como fala: (22) 99942-2253. Sem o 55 o provedor de SMS lê "22"
// como o DDI de outro país e a mensagem não chega a ninguém.
public sealed class TelefoneBrasileiroTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-telefone-" + Guid.NewGuid());

    [Theory]
    [InlineData("(22) 99942-2253", "5522999422253")]
    [InlineData("22999422253", "5522999422253")]
    [InlineData("2233334444", "552233334444")]
    [InlineData("5522999422253", "5522999422253")]
    [InlineData("+55 22 99942-2253", "5522999422253")]
    [InlineData("441234567890", "441234567890")]
    public void Ddd_e_numero_ganham_o_55(string digitado, string esperado) =>
        Assert.Equal(esperado, Store.BrazilianPhone(digitado));

    // Produção, out/2026: "022998999334" foi à Meta assim e nunca chegou. O 0 é de discagem
    // (com ou sem os 2 dígitos da operadora); "00" é ligação internacional e fica como veio.
    [Theory]
    [InlineData("022998999334", "5522998999334")]
    [InlineData("(022) 99899-9334", "5522998999334")]
    [InlineData("015 22 99899-9334", "5522998999334")]
    [InlineData("02233334444", "552233334444")]
    [InlineData("0 21 22 3333-4444", "552233334444")]
    [InlineData("0044 20 7946 0958", "00442079460958")]
    [InlineData("0999", "0999")]
    public void Zero_de_discagem_sai_antes_do_55(string digitado, string esperado) =>
        Assert.Equal(esperado, Store.BrazilianPhone(digitado));

    [Theory]
    [InlineData("022998999334", "22998999334")]
    [InlineData("01522998999334", "22998999334")]
    [InlineData("00442079460958", "00442079460958")]
    [InlineData("0229989993", "0229989993")]
    [InlineData("5522998999334", "5522998999334")]
    public void Sem_zero_de_tronco_copia_a_regra_do_Clinica(string digitos, string esperado) =>
        Assert.Equal(esperado, Store.SemZeroDeTronco(digitos));

    // Rede de segurança: o que ainda começa com 0 depois de normalizado não vai a provedor nenhum.
    [Fact]
    public void Destino_com_zero_na_frente_e_recusado_com_motivo()
    {
        var s = new Settings { SendEnabled = true, Production = true, Inboxes = [new("5522000000001", "WhatsApp")], Sms = new("demo", "SemDor") };
        Assert.Equal(Store.ZeroNaFrente, s.SendRestriction("022998999334", "5522000000001"));
        Assert.Equal(Store.ZeroNaFrente, s.SendRestriction("00442079460958", SmsChannel.Sender));
        Assert.Null(s.SendRestriction("5522998999334", "5522000000001"));
        Assert.Equal(Store.ZeroNaFrente, NumeroWhatsApp.Problema("022998999334", null));
        Assert.Null(NumeroWhatsApp.Problema("5522998999334", null));
        Assert.False(SmsChannel.Mobile("022998999334"));
        Assert.False(SmsChannel.Mobile("00442079460958"));
    }

    [Fact]
    public async Task Provedores_nao_recebem_destino_com_zero()
    {
        var s = new Settings { SendEnabled = true, Production = true, Inboxes = [new("5522000000001", "WhatsApp")], Sms = new("demo", "SemDor") };
        var rede = new Contador(); using var http = new HttpClient(rede);
        var whatsapp = new Conversation { Sender = "5522000000001", Contact = "022998999334" };
        var sms = new Conversation { Sender = SmsChannel.Sender, Contact = "022998999334" };
        foreach (var r in new[] { await new MetaCloudSender(s, http).Send(whatsapp, new Message { Text = "Oi" }), await new InfobipSender(s, http).Send(whatsapp, new Message { Text = "Oi" }), await new SmsSender(s, http).Send(sms, new Message { Text = "Oi" }) })
        {
            Assert.Equal("failed", r.Status); Assert.Equal(Store.ZeroNaFrente, r.Error);
        }
        Assert.Equal(0, rede.Chamadas);
    }

    [Fact]
    public void Recepcao_digita_com_zero_e_o_CRM_grava_o_numero_certo()
    {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")], Sms = new("demo", "SemDor") };
        var store = new Store(settings); var workspace = new WorkspaceStore(settings);
        Assert.Equal("5522998999334", store.Start("ana", new("sender", "(022) 99899-9334", "Pessoa")).Contact);
        Assert.Equal("5522998999334", store.Start("ana", new(SmsChannel.Sender, "015 22 99899-9334", "Pessoa")).Contact);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Start("ana", new("sender", "0044 20 7946 0958", "Pessoa"))).Status);
        Assert.Equal("5522998999334", store.CreateCallback("ana", new("Pessoa", "022998999334", null, null, null, null, null, null, null)).Phone);
        Assert.Equal("5522988887777", workspace.SaveContact(new() { Name = "Pessoa", Phone = "022988887777" }, "ana", store.List()).Phone);
        var e = Assert.Throws<CrmException>(() => workspace.SaveContact(new() { Name = "Outra", Phone = "00442079460958" }, "ana", store.List()));
        Assert.Equal(Store.ZeroNaFrente, e.Message);
    }

    sealed class Contador : HttpMessageHandler
    {
        public int Chamadas;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Chamadas++; throw new InvalidOperationException("Não devia sair."); }
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
}
