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

    // Coexistência (nov/2026, tudo no número oficial): o eco do que foi mandado pelo app do celular a um
    // número da EQUIPE não vira conversa de paciente nem pergunta da equipe.
    [Fact]
    public void Eco_para_numero_da_equipe_nao_vira_conversa_de_paciente()
    {
        var staff = Staff();
        var ecos = new[] { Msg("e1", "5522999422253", "Sua agenda de hoje: 3 pacientes (fictícios)"), Msg("e2", "5522988887777", "Até amanhã!") };
        var paraPacientes = staff.SemEcosDaEquipe(ecos);
        Assert.Equal(new[] { "e2" }, paraPacientes.Select(e => e.Id));
        store.ReceberEcos(paraPacientes);
        Assert.DoesNotContain(store.List(), c => c.Contact == "5522999422253");
        Assert.Single(store.List(), c => c.Contact == "5522988887777");
    }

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

    // O pedido de liberação da trava de consulta (nov/2026): o Clinica manda o nome do modelo, os
    // campos e o que cada botão devolve. Aprovado na conta, sai como MODELO — o que chega fora da
    // janela de 24 h; o toque em "Liberar" volta como o texto "liberar 12" e segue para a ponte.
    static readonly StaffNotice Pedido = new(-3, "5522999422253", "Pedido de liberação nº 12 (texto livre)", "liberacao_de_consulta",
        ["12", "Mariane Carvalho", "Sul América (uma consulta a cada 15 dias)", "10/11/2026", "15/11/2026 às 14:00", "Retorno com exames", "Rayssa"],
        ["liberar 12", "negar 12"]);
    static WhatsAppTemplate Modelo(int campos, params string[] botoes) => new("liberacao_de_consulta", "pt_BR", "APPROVED",
        "Pedido nº {{1}}: " + string.Join(" | ", Enumerable.Range(2, campos - 1).Select(i => "{{" + i + "}}")), campos, true, "") { Buttons = botoes };

    [Fact] public async Task Aviso_com_modelo_aprovado_sai_como_modelo_com_os_campos_e_os_botoes() {
        clinic.Notices.Add(Pedido);
        var staff = Staff();
        staff.Modelos = _ => Task.FromResult(new[] { Modelo(7, "Liberar", "Negar") });
        await staff.EnviarAvisos(default);
        Assert.Equal("TEMPLATE", sender.Last!.Type);
        Assert.Equal(("liberacao_de_consulta", "pt_BR"), (sender.Last.Template!.Name, sender.Last.Template.Language));
        Assert.Equal(Pedido.Parameters, sender.Last.Template.Parameters);
        Assert.Equal(["liberar 12", "negar 12"], sender.Last.Template.ButtonPayloads);
        Assert.Contains("Mariane Carvalho", sender.Last.Text);   // o que fica registrado é o modelo preenchido
        var ack = Assert.Single(clinic.Acks);
        Assert.Equal(-3, ack.RequestId); Assert.True(ack.Delivered);
    }

    [Fact] public async Task Sem_o_modelo_aprovado_ou_com_campos_diferentes_o_aviso_vai_como_texto() {
        clinic.Notices.Add(Pedido);
        var staff = Staff();
        // Na conta existe um modelo com o mesmo nome e SEIS campos: mandar sete seria recusado pela Meta.
        staff.Modelos = _ => Task.FromResult(new[] { Modelo(6, "Liberar", "Negar") });
        await staff.EnviarAvisos(default);
        Assert.Equal("TEXT", sender.Last!.Type);
        Assert.Equal("Pedido de liberação nº 12 (texto livre)", sender.Last.Text);

        // Catálogo fora do ar: também vai o texto, e a ponte fica sabendo do resultado.
        clinic.Notices.Clear(); clinic.Notices.Add(Pedido); clinic.Acks.Clear();
        staff.Modelos = _ => throw new HttpRequestException("meta fora");
        await staff.EnviarAvisos(default);
        Assert.Equal("TEXT", sender.Last!.Type);
        Assert.Single(clinic.Acks);
    }

    [Fact] public async Task O_toque_no_botao_do_modelo_chega_a_ponte_como_a_decisao() {
        // A Meta entrega o toque em "Liberar" com o payload do botão como texto (MetaWebhook).
        await Staff().ResponderUma(Msg("w9", "5522999422253", "liberar 12"), default);
        Assert.Equal("liberar 12", Assert.Single(clinic.Asks).Text);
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
