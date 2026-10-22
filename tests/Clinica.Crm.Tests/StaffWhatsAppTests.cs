using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
namespace Clinica.Crm.Tests;

/// <summary>
/// A equipe pergunta ao sistema pelo WhatsApp da clínica (out/2026): a mensagem do celular da
/// equipe não abre conversa de paciente, a ponte responde e a resposta sai pelo mesmo WhatsApp.
/// </summary>
public sealed class StaffWhatsAppTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "staff-whatsapp-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly FakeClinic clinic = new();
    readonly FakeSender sender = new();
    readonly ConfigurationManager config = new();
    const string Clinica = "552225000002";
    public StaffWhatsAppTests() {
        Directory.CreateDirectory(dir);
        settings = new() { BaseUrl = "https://test.api.infobip.com", ApiKey = "fake", Database = Path.Combine(dir, "crm.db"), SendEnabled = true,
            AiSuspended = true, Inboxes = [new(Clinica, "Clínica")], Agents = [new("ana", "Ana")],
            Meta = new(true, "token", "123", Clinica, "verificacao", "segredo", "v25.0") };
        store = new(settings);
        config["CRM_STAFF_WHATSAPP_ENABLED"] = "true";
    }
    StaffWhatsApp Staff() { var s = new StaffWhatsApp(settings, clinic, sender, store, config, NullLogger<StaffWhatsApp>.Instance); s.DefinirNumeros(["5522999422253"]); return s; }
    static Incoming Msg(string id, string contato, string texto) => new(id, Clinica, contato, "Fulano", texto, "TEXT", DateTimeOffset.UtcNow);

    [Theory]
    [InlineData("5522999422253", "5522999422253")]
    [InlineData("552299422253", "5522999422253")]
    [InlineData("552225000002", null)]
    public void A_chave_repoe_o_nono_digito(string entrada, string? chave) => Assert.Equal(chave, StaffPhone.Key(entrada));

    [Fact] public async Task Mensagem_da_equipe_nao_abre_conversa_e_a_ponte_responde() {
        var staff = Staff();
        // A Meta entrega sem o nono dígito; a mensagem do paciente segue o caminho de sempre.
        var pacientes = staff.Separar([Msg("w1", "552299422253", "minha agenda de hoje"), Msg("w2", "5522988887777", "oi")]);
        Assert.Equal("w2", Assert.Single(pacientes).Id);
        Assert.Empty(staff.Separar([Msg("w1", "552299422253", "minha agenda de hoje")])); // a Meta repetiu: não pergunta de novo

        await staff.ResponderUma(Msg("w1", "552299422253", "minha agenda de hoje"), default);
        Assert.Equal("minha agenda de hoje", Assert.Single(clinic.Asks).Text);
        Assert.Equal("*Sua agenda*", sender.Last!.Text);
        Assert.Equal("552299422253", sender.LastContact);
        Assert.DoesNotContain(store.List(), c => c.Contact.EndsWith("99422253"));
    }

    [Fact] public async Task Ponte_fora_do_ar_responde_que_nao_conseguiu() {
        clinic.Fail = true;
        await Staff().ResponderUma(Msg("w3", "5522999422253", "agenda"), default);
        Assert.Contains("Não consegui consultar o sistema", sender.Last!.Text);
    }

    [Fact] public void Desligado_tudo_segue_como_paciente() {
        config["CRM_STAFF_WHATSAPP_ENABLED"] = "false";
        Assert.Single(Staff().Separar([Msg("w4", "5522999422253", "agenda")]));
    }

    [Fact] public async Task O_desfecho_vai_e_a_ponte_fica_sabendo() {
        clinic.Notices.Add(new(7, "5522999422253", "Rayssa concluiu o seu pedido."));
        sender.Result = new("failed", "fora da janela");
        await Staff().EnviarAvisos(default);
        Assert.Equal("Rayssa concluiu o seu pedido.", sender.Last!.Text);
        var ack = Assert.Single(clinic.Acks);
        Assert.False(ack.Delivered); Assert.Contains("fora da janela", ack.Reason);
    }

    sealed class FakeSender : IMessageSender {
        public Message? Last; public string? LastContact; public SendResult Result = new("accepted");
        public Task<SendResult> Send(Conversation c, Message m) { Last = m; LastContact = c.Contact; return Task.FromResult(Result); }
    }
    sealed class FakeClinic : IClinicConnector {
        public bool Fail; public List<StaffAsk> Asks = []; public List<StaffNotice> Notices = []; public List<StaffNoticeAck> Acks = [];
        public bool Configured => true;
        public Task<StaffAnswer> StaffAsk(StaffAsk input, CancellationToken ct) {
            if (Fail) throw new HttpRequestException(); Asks.Add(input); return Task.FromResult(new StaffAnswer(true, "*Sua agenda*", "Helena"));
        }
        public Task<StaffNotice[]> StaffNotices(CancellationToken ct) => Task.FromResult(Notices.ToArray());
        public Task StaffNoticeAck(StaffNoticeAck input, CancellationToken ct) { Acks.Add(input); return Task.CompletedTask; }
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => throw new NotImplementedException();
        public Task<ClinicDecisionResult> Decide(ClinicDecision d, CancellationToken ct) => throw new NotImplementedException();
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
