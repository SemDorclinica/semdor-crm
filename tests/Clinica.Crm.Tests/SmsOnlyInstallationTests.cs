using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

// A instalação da VPS (out/2026): o CRM sobe em produção SÓ com SMS e o WhatsApp entra
// depois. As recusas valem tanto quanto a aceitação: configuração pela metade da Meta
// continua sendo erro, e sem canal nenhum a central não sobe.
public sealed class SmsOnlyInstallationTests : IDisposable
{
    readonly ProductionFixture fixture = new();

    void SemWhatsApp() { foreach (var k in new[] { "META_WA_TOKEN", "META_WA_PHONE_NUMBER_ID", "META_WA_SENDER", "META_WA_VERIFY_TOKEN", "META_WA_APP_SECRET" }) fixture.Values.Remove(k); }
    void ComSms() { fixture.Values["CRM_SMS_PROVIDER"] = "zenvia"; fixture.Values["CRM_SMS_TOKEN"] = "synthetic-zenvia-token"; fixture.Values["CRM_SMS_FROM"] = "SemDor"; }
    Settings Read() => Settings.Read(fixture.Config(), fixture.Environment());

    [Fact] public void Producao_sobe_so_com_SMS()
    {
        SemWhatsApp(); ComSms();
        var s = Read();
        Assert.True(s.Production); Assert.True(s.WhatsAppOff); Assert.False(s.WhatsAppEnabled); Assert.True(s.Sms.Enabled);
        Assert.Empty(s.Inboxes);
    }

    [Fact] public void Sem_WhatsApp_e_sem_SMS_a_central_nao_sobe()
    {
        SemWhatsApp();
        var e = Assert.Throws<InvalidOperationException>(Read);
        Assert.Contains("SMS", e.Message);
    }

    [Theory]
    [InlineData("META_WA_TOKEN")]
    [InlineData("META_WA_PHONE_NUMBER_ID")]
    [InlineData("META_WA_SENDER")]
    public void Meta_pela_metade_continua_sendo_erro(string sobra)
    {
        var valor = fixture.Values[sobra];
        SemWhatsApp(); ComSms(); fixture.Values[sobra] = valor;
        Assert.Throws<InvalidOperationException>(Read);
    }

    // nov/2026: a Infobip saiu do CRM. Variável dela que sobrou é recusada na partida, com o nome — calada,
    // esconderia um arquivo de segredos antigo (CRM_INFOBIP_ENV) e desligaria o WhatsApp sem ninguém ver.
    [Theory]
    [InlineData("INFOBIP_API_KEY")]
    [InlineData("INFOBIP_BASE_URL")]
    [InlineData("CRM_INFOBIP_ENV")]
    public void Variavel_da_Infobip_que_sobrou_impede_a_partida_com_o_nome(string sobra)
    {
        fixture.Values[sobra] = "valor-ficticio";
        var e = Assert.Throws<InvalidOperationException>(Read);
        Assert.Contains(sobra, e.Message);
        fixture.Values[sobra] = ""; // vazia não conta
        Assert.True(Read().WhatsAppEnabled);
    }

    [Fact] public void Sem_WhatsApp_o_envio_por_WhatsApp_e_recusado_com_a_frase_e_o_SMS_passa()
    {
        SemWhatsApp(); ComSms(); fixture.Values["CRM_SEND_ENABLED"] = "true";
        var s = Read();
        Assert.Contains("WhatsApp não está ligado", s.SendRestriction("5511999990001", "5511000000001"));
        Assert.Null(s.SendRestriction("5511999990001", SmsChannel.Sender));
    }

    [Fact] public void Com_WhatsApp_nada_muda()
    {
        var s = Read();
        Assert.True(s.WhatsAppEnabled); Assert.Single(s.Inboxes);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5190", true)]
    [InlineData("http://10.8.0.1:5190", true)]      // a ponte do outro lado do túnel WireGuard
    [InlineData("http://192.168.0.5:5190", true)]
    [InlineData("https://ponte.clinica.example", true)]
    [InlineData("http://200.150.10.20:5190", false)] // IP público: http iria aberto pela internet
    [InlineData("http://ponte.clinica.example:5190", false)]
    [InlineData("http://172.32.0.1:5190", false)]
    public void Endereco_da_ponte(string url, bool aceito)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["CRM_CLINIC_URL"] = url, ["CRM_CLINIC_KEY"] = new string('k', 40) }).Build();
        Assert.Equal(aceito, ClinicConnector.HasConfiguration(config));
    }

    public void Dispose() => fixture.Dispose();
}
