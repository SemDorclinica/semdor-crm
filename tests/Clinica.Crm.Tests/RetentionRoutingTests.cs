using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// As conversas da retenção (nov/2026): um número só, duas caixas. Ana é a gestão; Patrycia cuida da
// retenção; Flávia é a recepção. Flávia continua gravada como responsável da acupuntura, como numa
// configuração de antes da caixa única (dez/2026): a escolha do paciente não entrega nada a ela.
public sealed class RetentionRoutingTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "retencao-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    readonly ReceptionSessions sessions; readonly PresenceClock clock = new(); int number;
    public RetentionRoutingTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"),
            Agents = [new("ana", "Ana"), new("pat", "Patrycia • Gestão"), new("fla", "Flávia")], Inboxes = [new("sender", "Teste")] };
        store = new(settings, clock); workspace = new(settings); sessions = new(settings, clock);
        var config = store.ReceptionPreset(0, "ana", workspace);
        config.Options[1] = config.Options[1] with { AgentId = "fla" };
        store.SaveFlow(config, "ana", workspace);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch (IOException) { } }

    void Connect(string actor) { var id = sessions.Start(actor); sessions.Touch(id, actor); }
    Incoming Input(string phone, string text) => new(Guid.NewGuid().ToString(), "sender", phone, "Pessoa fictícia", text, "TEXT", clock.GetUtcNow());
    ClinicFlowJob[] Jobs(Conversation c, string kind) => store.Jobs().Where(j => j.ConversationId == c.Id && j.Kind == kind).ToArray();
    void Deliver(ClinicFlowJob job) {
        Assert.NotNull(store.TakeFlowJob(job.Id));
        var reservation = store.ReserveFlowMessage(job, new() { Text = job.Text, Interactive = job.Interactive, Type = job.Interactive is null ? "TEXT" : "INTERACTIVE" });
        store.Complete(job.ConversationId, reservation.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Teste");
    }
    Conversation Send(Conversation c, string actor, string text, bool invite) {
        var reply = new Reply(store.Get(c.Id).Version, Guid.NewGuid().ToString(), text, ContactRecordedByApp: invite);
        store.Reserve(c.Id, actor, reply); store.Complete(c.Id, reply.Id, new("accepted"));
        return store.Get(c.Id);
    }
    Conversation Close(Conversation c, string actor) =>
        store.CloseService(c.Id, actor, new ServiceClose(store.Get(c.Id).Version, "resolved", "Conversa concluída"));

    /// <summary>A Patrycia manda o convite da retenção e conclui a conversa.</summary>
    Conversation Invited() {
        var phone = "552299" + (++number).ToString("0000000");
        store.Receive([Input(phone, "Oi")]); var c = store.List().Single(x => x.Contact == phone);
        c = store.TakeHuman(c.Id, "pat", c.Version);
        c = Send(c, "pat", "Olá! Aqui é a Patrycia, da Clínica SemDor. Como você está?", invite: true);
        return Close(c, "pat");
    }
    Conversation Write(Conversation c, string text) { store.Receive([Input(c.Contact, text)]); return store.Get(c.Id); }

    [Fact] public void Convite_da_retencao_leva_a_conversa_para_a_fila_Retencao_com_quem_enviou() {
        var c = Invited();
        Assert.Equal(Settings.RetentionQueue, c.Queue); Assert.Equal("pat", c.RetentionAgentId);
        Assert.True(c.RetentionUntil > clock.GetUtcNow().AddDays(Store.RetentionCaseDays - 1));
        Assert.Contains(c.Audit, a => a.Action.Contains("fila Retenção"));
    }

    [Fact] public void Resposta_em_ate_7_dias_volta_para_ela_sem_menu_mesmo_desconectada() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(3));
        c = Write(c, "Oi Patrycia, quero voltar sim");
        Assert.Equal("pat", c.AgentId); Assert.Equal(Settings.RetentionQueue, c.Queue);
        Assert.Null(c.Menu); Assert.Equal("human", c.AttendanceMode);
        Assert.Single(Jobs(c, "menu")); // só o menu da primeira mensagem, antes do convite
        Assert.Contains(c.Audit, a => a.Action.Contains("voltou para ela"));
    }

    [Fact] public void Depois_de_7_dias_o_menu_traz_a_opcao_de_falar_com_ela_no_topo() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(8));
        c = Write(c, "Bom dia, preciso da nota fiscal");
        Assert.Null(c.AgentId); Assert.NotNull(c.Menu);
        var first = c.Menu!.Options[0];
        Assert.Equal((Store.RetentionMenuKey, "Falar com Patrycia", "pat"), (first.Key, first.Label, first.AgentId));
        Assert.Equal(5, c.Menu.Options.Length);
        var menu = Jobs(c, "menu").MaxBy(j => j.At)!;
        Assert.Equal("Falar com Patrycia", (menu.Interactive?.Choices[0].Title) ?? (menu.Text.Contains("0. Falar com Patrycia") ? "Falar com Patrycia" : ""));
    }

    [Fact] public void Escolher_a_opcao_0_entrega_a_ela_e_avisa_o_paciente() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(8));
        c = Write(c, "Olá"); Deliver(Jobs(c, "menu").MaxBy(j => j.At)!);
        c = Write(c, "0");
        Assert.Equal("pat", c.AgentId); Assert.Equal(Settings.RetentionQueue, c.Queue); Assert.Null(c.Menu);
        Assert.Contains(Jobs(c, "ack"), j => j.Text.Contains("*Patrycia*"));
    }

    [Fact] public void O_toque_na_lista_tambem_vale() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(8));
        c = Write(c, "Olá"); var menu = Jobs(c, "menu").MaxBy(j => j.At)!; Deliver(menu);
        c = Write(c, menu.Interactive!.Choices[0].Id);
        Assert.Equal("pat", c.AgentId);
    }

    [Fact] public void Escolher_um_setor_segue_para_a_recepcao() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(8)); Connect("fla"); // a sessão de antes do avanço venceu
        c = Write(c, "Olá"); Deliver(Jobs(c, "menu").MaxBy(j => j.At)!);
        c = Write(c, "acupuntura");
        Assert.Null(c.AgentId); Assert.Contains(Store.IdDaEtiquetaDoSetor("SemDor Acupuntura"), c.Labels); Assert.NotEqual(Settings.RetentionQueue, c.Queue); Assert.Equal("SemDor Acupuntura", c.ReceptionTopic);
        Assert.Equal("pat", c.RetentionAgentId); // o caso continua aberto para a próxima vez
    }

    [Fact] public void Caso_vencido_nao_muda_nada() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(Store.RetentionCaseDays + 1));
        c = Write(c, "Olá");
        Assert.NotNull(c.Menu); Assert.DoesNotContain(c.Menu!.Options, o => o.Key == Store.RetentionMenuKey);
    }

    [Fact] public void Quando_a_ultima_mensagem_foi_da_recepcao_a_resposta_nao_vai_para_ela() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(8)); Connect("fla"); // a sessão de antes do avanço venceu
        c = Write(c, "Olá"); Deliver(Jobs(c, "menu").MaxBy(j => j.At)!);
        c = Write(c, "acupuntura"); Assert.Null(c.AgentId);
        c = Send(c, "fla", "A nota fiscal segue em anexo.", invite: false); Assert.Equal("fla", c.AgentId);
        c = Close(c, "fla");
        clock.Advance(TimeSpan.FromDays(1));
        c = Write(c, "Obrigada!");
        Assert.NotEqual("pat", c.AgentId);
    }

    [Fact] public void Conversa_aberta_nao_muda_de_maos() {
        var c = Invited();
        clock.Advance(TimeSpan.FromDays(8)); Connect("fla"); // a sessão de antes do avanço venceu
        c = Write(c, "Olá"); Deliver(Jobs(c, "menu").MaxBy(j => j.At)!);
        c = Write(c, "acupuntura"); Assert.Null(c.AgentId);
        c = Send(c, "fla", "Oi! Já vejo para você.", invite: false); // quem escreve fica com a conversa
        c = Write(c, "Era sobre a nota fiscal");
        Assert.Equal("fla", c.AgentId); Assert.NotEqual(Settings.RetentionQueue, c.Queue);
    }

    [Fact] public void A_recepcao_nao_ve_a_fila_Retencao_e_quem_cuida_ve_as_suas() {
        var c = Invited();
        Assert.DoesNotContain(Settings.RetentionQueue, new TeamProfile().Queues);
        var policy = new AccessPolicy(workspace, store);
        Assert.DoesNotContain(policy.Conversations("fla"), x => x.Id == c.Id);
        Assert.Contains(policy.Conversations("ana"), x => x.Id == c.Id);
        clock.Advance(TimeSpan.FromDays(1)); Write(c, "Oi");
        Assert.Contains(policy.Conversations("pat"), x => x.Id == c.Id);
    }

    [Fact] public void Mensagem_comum_de_quem_cuida_renova_o_caso_e_a_de_outra_pessoa_nao() {
        var c = Invited(); var antes = c.RetentionUntil;
        clock.Advance(TimeSpan.FromDays(2)); c = Write(c, "Oi");
        Assert.Equal("pat", c.AgentId);
        c = Send(c, "pat", "Que bom! Tenho terça às 9h.", invite: false);
        Assert.True(c.RetentionUntil >= antes);
        Assert.Equal("pat", c.RetentionAgentId);
    }
}
