using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A IA do @SemDor (out/2026, fase 2): o texto livre depois do lembrete vira pedido de remarcação
/// quando a IA lê isso, e só isso; a equipe tem a pergunta reescrita apenas quando as regras da
/// clínica não a entendem. A IA aqui é FALSA — nenhum teste chama a internet.
/// </summary>
public sealed class SemDorIATests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-ia-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;

    public SemDorIATests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, SemDorAi = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings);
        workspace = new(settings);
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    static ClinicAppointment Sessao() => new(1, 1, "Maria Oliveira", "5511999990001", DateTimeOffset.UtcNow.AddHours(9), "", "", "Equipe", "scheduled", "revision1", "pending");
    static Incoming Entrada(string texto) => new(Guid.NewGuid().ToString(), "sender", "5511999990001", "Maria", texto, "TEXT", DateTimeOffset.UtcNow);

    /// <summary>O lembrete do horário já saiu para a conversa (como no fluxo real).</summary>
    void LembreteEnviado(Store s, Settings cfg)
    {
        var config = s.FlowConfig(); config.RemindersEnabled = true; config.ReminderHour = 0; config.TemplateName = "confirmacao_exemplo";
        s.SaveFlow(config, "ana", new WorkspaceStore(cfg));
        s.SyncClinic(new(DateTimeOffset.UtcNow, [], [Sessao()]));
        s.PlanReminders(DateTimeOffset.UtcNow);
        var job = Assert.Single(s.Jobs(), j => j.Kind == "reminder");
        Assert.NotNull(s.TakeFlowJob(job.Id));
        var r = s.ReserveFlowMessage(job, new() { Type = "TEMPLATE", Template = new("confirmacao_exemplo", "pt_BR", ["Maria", "hoje"]), Text = "Lembrete" });
        s.Complete(r.Conversation.Id, r.Message.Id, new("simulated"));
        s.FinishJob(job.Id, "simulated", "Teste");
    }

    ClinicFlowWorker Worker(FakeIA ia) => new(store, new FakeClinic(), new FakeSender(), new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance, ia: ia);

    [Fact]
    public async Task Texto_livre_lido_como_remarcacao_vira_o_pedido_com_a_preferencia()
    {
        LembreteEnviado(store, settings);
        store.Receive([Entrada("quinta não vai dar, tem sexta de tarde?")]);
        Assert.Single(store.Jobs(), j => j.Kind == "ai-intent");

        var ia = new FakeIA { Leitura = new("remarcar", "sexta à tarde") };
        await Worker(ia).Tick(default);

        Assert.Equal("quinta não vai dar, tem sexta de tarde?", Assert.Single(ia.Lidas));
        var decisao = Assert.Single(store.Jobs(), j => j.Kind == "decision");
        Assert.Equal(("reschedule", "sexta à tarde"), (decisao.Decision!.Decision, decisao.Decision.Note));
        Assert.Contains(store.Jobs(), j => j.Kind == "reschedule" && j.Description.Contains("sexta à tarde"));
        Assert.Contains(store.Jobs(), j => j.Kind == "ack" && j.Text.StartsWith("Recebemos seu pedido de remarcação"));
        Assert.Equal("done", store.Jobs().Single(j => j.Kind == "ai-intent").State);
    }

    [Fact]
    public async Task O_que_nao_e_remarcacao_segue_para_a_recepcao_sem_decidir_nada()
    {
        LembreteEnviado(store, settings);
        store.Receive([Entrada("vou sim, obrigada! quanto custa a sessão de BSV?")]);
        await Worker(new FakeIA { Leitura = new("confirmar", "") }).Tick(default);
        Assert.DoesNotContain(store.Jobs(), j => j.Kind is "decision" or "reschedule");
        Assert.Equal("done", store.Jobs().Single(j => j.Kind == "ai-intent").State);
    }

    [Fact]
    public async Task Com_a_ia_falhando_segue_para_a_recepcao()
    {
        LembreteEnviado(store, settings);
        store.Receive([Entrada("quinta não dá")]);
        await Worker(new FakeIA { Leitura = null }).Tick(default);
        Assert.DoesNotContain(store.Jobs(), j => j.Kind is "decision" or "reschedule");
    }

    [Fact]
    public void Com_a_ia_desligada_nada_muda()
    {
        var semIa = new Settings { Demo = true, SemDorAi = false, Database = Path.Combine(dir, "sem-ia.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        var s = new Store(semIa);
        LembreteEnviado(s, semIa);
        s.Receive([Entrada("quinta não dá, tem sexta?")]);
        Assert.DoesNotContain(s.Jobs(), j => j.Kind == "ai-intent");
    }

    [Fact]
    public async Task Equipe_so_tem_a_pergunta_reescrita_quando_as_regras_nao_entendem()
    {
        var config = new ConfigurationManager();
        config["CRM_STAFF_WHATSAPP_ENABLED"] = "true";
        var staffSettings = new Settings { Database = Path.Combine(dir, "staff.db"), SendEnabled = true, AiSuspended = true, SemDorAi = true,
            Inboxes = [new("552225000002", "Clínica")], Agents = [new("ana", "Ana")], Meta = new(true, "token", "123", "552225000002", "verificacao", "segredo", "v25.0") };
        var clinic = new FakeClinic();
        var ia = new FakeIA { Reescrita = "quem não confirmou sexta" };
        var staff = new StaffWhatsApp(staffSettings, clinic, new FakeSender(), new Store(staffSettings), config, NullLogger<StaffWhatsApp>.Instance, ia);

        clinic.Entende = false;
        await staff.ResponderUma(new("w1", "552225000002", "5522999422253", "Dra.", "quem falta me responder pra sexta?", "TEXT", DateTimeOffset.UtcNow), default);
        Assert.Equal([(true, "quem falta me responder pra sexta?"), (false, "quem não confirmou sexta")], clinic.Perguntas.Select(p => (p.Probe, p.Text)));

        clinic.Perguntas.Clear();
        clinic.Entende = true;
        await staff.ResponderUma(new("w2", "552225000002", "5522999422253", "Dra.", "minha agenda de hoje", "TEXT", DateTimeOffset.UtcNow), default);
        Assert.Equal([(true, "minha agenda de hoje"), (false, "minha agenda de hoje")], clinic.Perguntas.Select(p => (p.Probe, p.Text)));
        Assert.Single(ia.Reescritas);
    }

    sealed class FakeIA : ISemDorIA
    {
        public LeituraDoPaciente? Leitura { get; set; }
        public string? Reescrita { get; set; }
        public List<string> Lidas { get; } = [];
        public List<string> Reescritas { get; } = [];
        public bool Ligada => true;
        public Task<LeituraDoPaciente?> LerPacienteAsync(string texto, DateTimeOffset sessao, CancellationToken ct) { Lidas.Add(texto); return Task.FromResult(Leitura); }
        public Task<string?> ReescreverEquipeAsync(string texto, CancellationToken ct) { Reescritas.Add(texto); return Task.FromResult(Reescrita); }
    }

    sealed class FakeSender : IMessageSender { public Task<SendResult> Send(Conversation c, Message m) => Task.FromResult(new SendResult("simulated")); }

    sealed class FakeClinic : IClinicConnector
    {
        public bool Entende { get; set; } = true;
        public List<StaffAsk> Perguntas { get; } = [];
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], [Sessao()]));
        public Task<ClinicDecisionResult> Decide(ClinicDecision c, CancellationToken ct) => Task.FromResult(new ClinicDecisionResult("reschedule-requested", "Pedido registrado"));
        public Task<RecallSnapshot> Recall(CancellationToken ct) => Task.FromException<RecallSnapshot>(new CrmException(409, "sem recall no teste"));
        public Task<StaffAnswer> StaffAsk(StaffAsk input, CancellationToken ct)
        {
            Perguntas.Add(input);
            return Task.FromResult(input.Probe ? new StaffAnswer(true, Understood: Entende) : new StaffAnswer(true, "resposta da clínica", "Dra."));
        }
    }
}
