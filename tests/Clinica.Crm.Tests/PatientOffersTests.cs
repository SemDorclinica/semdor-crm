using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A remarcação pedida pelo PACIENTE (PatientOffers, out/2026): a oferta da recepção sai como botões na
/// conversa, o resultado volta à clínica, e o toque num horário vai à clínica e volta como resposta.
/// </summary>
public sealed class PatientOffersTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-offers-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly IConfiguration ligado = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [PatientOffers.ChaveDeLigar] = "true" }).Build();

    public PatientOffersTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings);
    }

    static Incoming Entrada(string texto, DateTimeOffset? em = null) =>
        new(Guid.NewGuid().ToString(), "sender", "551199990001", "Maria", texto, "TEXT", em ?? DateTimeOffset.UtcNow);

    static PatientMessage Oferta(string id = "oferta:7:1A2B3C4D") => new(id, "5511999990001", "Olá, Maria! Para remarcar a sua sessão, temos estes horários.",
        [new("OFERTA 1A2B3C4D 1", "sex 24/10 14:00"), new("OFERTA 1A2B3C4D 2", "sex 24/10 15:30")]);

    ClinicFlowWorker Worker(FakeClinic clinic, FakeSender sender) =>
        new(store, clinic, sender, new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance, configuration: ligado);

    [Fact]
    public async Task Oferta_sai_como_botoes_uma_vez_e_a_clinica_sabe_que_chegou()
    {
        store.Receive([Entrada("REMARCAR")]); // a conversa existe e a janela está aberta
        var clinic = new FakeClinic { Mensagens = [Oferta()] };
        var sender = new FakeSender();
        await Worker(clinic, sender).Tick(default);
        await Worker(clinic, sender).Tick(default); // a clínica ainda devolve a mesma: não sai de novo

        var enviada = Assert.Single(sender.Enviadas);
        Assert.Equal("INTERACTIVE", enviada.Type);
        Assert.False(enviada.Interactive!.UsesList); // até 3 opções curtas = botões, não lista
        Assert.Equal(["OFERTA 1A2B3C4D 1", "OFERTA 1A2B3C4D 2"], enviada.Interactive.Choices.Select(c => c.Id));
        var ack = Assert.Single(clinic.Acks);
        Assert.Equal(("oferta:7:1A2B3C4D", true), (ack.Id, ack.Delivered));
    }

    [Fact]
    public async Task Sem_conversa_ou_com_a_janela_fechada_a_clinica_recebe_o_motivo_e_nada_sai()
    {
        var clinic = new FakeClinic { Mensagens = [Oferta()] };
        var sender = new FakeSender();
        await Worker(clinic, sender).Tick(default);
        Assert.Contains("Sem conversa", Assert.Single(clinic.Acks).Reason);

        store.Receive([Entrada("Oi", DateTimeOffset.UtcNow.AddHours(-25))]);
        Assert.Contains("24 h", store.PlanPatientMessage(Oferta("oferta:8:1A2B3C4D")));
        Assert.Empty(sender.Enviadas);
    }

    [Fact]
    public async Task Toque_num_horario_vai_a_clinica_e_a_resposta_dela_volta_ao_paciente()
    {
        store.Receive([Entrada("REMARCAR")]);
        store.Receive([Entrada("OFERTA 1A2B3C4D 2")]);
        var escolha = Assert.Single(store.Jobs(), j => j.Kind == "offer-choice");
        var clinic = new FakeClinic { Resposta = new(true, "Recebemos a sua escolha: sexta, 24/10, às 15:30. A recepção confirma em seguida.") };
        await Worker(clinic, new FakeSender()).Tick(default);

        var pedido = Assert.Single(clinic.Escolhas);
        Assert.Equal(("551199990001", "OFERTA 1A2B3C4D 2"), (pedido.Phone, pedido.Payload));
        Assert.Equal("done", store.Jobs().Single(j => j.Id == escolha.Id).State);
        Assert.Contains(store.Jobs(), j => j.Kind == "ack" && j.Text.StartsWith("Recebemos a sua escolha"));
    }

    [Fact]
    public async Task Desligado_nao_busca_a_fila_da_clinica()
    {
        store.Receive([Entrada("REMARCAR")]);
        var clinic = new FakeClinic { Mensagens = [Oferta()] };
        var sender = new FakeSender();
        await new ClinicFlowWorker(store, clinic, sender, new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance).Tick(default);
        Assert.Equal(0, clinic.Buscas);
        Assert.Empty(sender.Enviadas);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    sealed class FakeSender : IMessageSender
    {
        public List<Message> Enviadas { get; } = [];
        public Task<SendResult> Send(Conversation c, Message m) { Enviadas.Add(m); return Task.FromResult(new SendResult("simulated")); }
    }

    sealed class FakeClinic : IClinicConnector
    {
        public PatientMessage[] Mensagens { get; set; } = [];
        public PatientChoiceAnswer Resposta { get; set; } = new(false);
        public List<PatientMessageAck> Acks { get; } = [];
        public List<PatientChoice> Escolhas { get; } = [];
        public int Buscas;
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision c, CancellationToken ct) => Task.FromResult(new ClinicDecisionResult("confirmed", "ok"));
        public Task<RecallSnapshot> Recall(CancellationToken ct) => Task.FromException<RecallSnapshot>(new CrmException(409, "sem recall no teste"));

        // A clínica tira da fila o que já foi tratado (como RemarcacaoPeloPacienteService.ConfirmarMensagemAsync).
        public Task<PatientMessage[]> PatientMessages(CancellationToken ct)
        {
            Buscas++;
            return Task.FromResult(Mensagens.Where(m => !Acks.Any(a => a.Id == m.Id)).ToArray());
        }
        public Task PatientMessageAck(PatientMessageAck input, CancellationToken ct) { Acks.Add(input); return Task.CompletedTask; }
        public Task<PatientChoiceAnswer> PatientChoice(PatientChoice input, CancellationToken ct) { Escolhas.Add(input); return Task.FromResult(Resposta); }
    }
}
