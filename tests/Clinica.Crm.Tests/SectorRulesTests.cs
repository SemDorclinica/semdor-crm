using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// Menu dos quatro setores (out/2026): reconhecer o setor, entregar à equipe dele e as regras de
// assumir e de transferir. Ana é a gestão; Bia responde pela acupuntura; Duda pela Mater Yang; Caio não é de setor nenhum.
public sealed class SectorRulesTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "setores-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    readonly ReceptionSessions sessions; readonly PresenceClock clock = new(); int number;
    public SectorRulesTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia"), new("caio", "Caio"), new("duda", "Duda")], Inboxes = [new("sender", "Teste")] };
        store = new(settings, clock); workspace = new(settings); sessions = new(settings, clock);
        var config = store.ReceptionPreset(0, "ana", workspace);
        config.Options[1] = config.Options[1] with { AgentId = "bia" };
        config.Options[2] = config.Options[2] with { AgentId = "duda" };
        store.SaveFlow(config, "ana", workspace);
    }
    void Connect(string actor) { var id = sessions.Start(actor); sessions.Touch(id, actor); }
    Incoming Input(string phone, string text) => new(Guid.NewGuid().ToString(), "sender", phone, "Pessoa fictícia", text, "TEXT", clock.GetUtcNow());
    (Conversation Conversation, ClinicFlowJob Menu) Menu() {
        var phone = "551199999" + (++number).ToString("0000");
        store.Receive([Input(phone, "Bom dia")]); var c = store.List().Single(c => c.Contact == phone);
        var job = store.Jobs().Single(j => j.ConversationId == c.Id && j.Kind == "menu");
        Assert.NotNull(store.TakeFlowJob(job.Id));
        var reservation = store.ReserveFlowMessage(job, new() { Text = job.Text, Interactive = job.Interactive, Type = "INTERACTIVE" });
        store.Complete(c.Id, reservation.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Teste");
        return (store.Get(c.Id), job);
    }
    Conversation Answer(string text) { var (c, _) = Menu(); store.Receive([Input(c.Contact, text)]); return store.Get(c.Id); }

    [Theory]
    [InlineData("Quero engravidar", "Clínica Mater Yang")]
    [InlineData("é pra acupuntura", "SemDor Acupuntura")]
    [InlineData("opção 2", "SemDor Acupuntura")]
    [InlineData("2.", "SemDor Acupuntura")]
    [InlineData("Infiltração no joelho", "Clínica SemDor")]
    [InlineData("tenho muita dor na coluna", "Clínica SemDor")]
    [InlineData("psiquiatra", "Outras especialidades")]
    [InlineData("Clínica Mater Yang", "Clínica Mater Yang")]
    public void Texto_livre_reconhece_o_setor(string text, string sector) {
        var c = Answer(text);
        Assert.Equal(sector, c.ReceptionTopic); Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
    }

    [Theory] [InlineData("dor ou acupuntura?")] [InlineData("tudo bem")] [InlineData("99")]
    public void Resposta_ambigua_ou_sem_setor_vai_para_a_recepcao_sem_mensagem(string text) {
        var c = Answer(text);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode); Assert.Equal("", c.ReceptionTopic);
        Assert.DoesNotContain(store.Jobs(), j => j.ConversationId == c.Id && j.State == "queued");
    }

    [Fact] public void Responsavel_conectada_recebe_e_o_paciente_ainda_ouve_que_foi_encaminhado() {
        Connect("bia"); var (c, menu) = Menu();
        store.Receive([Input(c.Contact, menu.Interactive!.Choices[1].Id)]); c = store.Get(c.Id);
        Assert.Equal("bia", c.AgentId); Assert.Equal("human", c.AttendanceMode);
        var ack = store.Jobs().Single(j => j.ConversationId == c.Id && j.Kind == "route");
        Assert.Contains("*SemDor Acupuntura*", ack.Text); Assert.NotNull(store.TakeFlowJob(ack.Id));
    }

    [Fact] public void Equipe_do_setor_tem_prioridade_de_10_minutos_para_assumir() {
        var c = Answer("acupuntura"); Assert.Null(c.AgentId);
        var blocked = Assert.Throws<CrmException>(() => store.Change(c.Id, "caio", "claim", new(c.Version, null, null)));
        Assert.Equal(409, blocked.Status); Assert.Contains("Bia", blocked.Message); Assert.Contains("SemDor Acupuntura", blocked.Message);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.TakeHuman(c.Id, "caio", c.Version)).Status);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal("caio", store.Change(c.Id, "caio", "claim", new(c.Version, null, null)).AgentId);
    }

    [Fact] public void Responsavel_e_gestao_assumem_na_hora_e_setor_sem_equipe_e_de_todos() {
        var c = Answer("acupuntura"); Assert.Equal("bia", store.TakeHuman(c.Id, "bia", c.Version).AgentId);
        c = Answer("Quero engravidar"); Assert.Equal("ana", store.Change(c.Id, "ana", "claim", new(c.Version, null, null)).AgentId);
        c = Answer("psiquiatra"); Assert.Equal("caio", store.Change(c.Id, "caio", "claim", new(c.Version, null, null)).AgentId);
    }

    [Fact] public void Transferir_para_setor_entrega_na_hora_a_equipe_dele_sem_aceite() {
        Connect("bia"); Connect("duda"); var c = Answer("acupuntura"); Assert.Equal("bia", c.AgentId);
        c = store.RequestTransfer(c.Id, "bia", new(c.Version, Guid.NewGuid().ToString(), null, "Recepção", "Paciente quer falar de fertilidade", "Clínica Mater Yang"));
        Assert.Equal("duda", c.AgentId); Assert.Equal("Clínica Mater Yang", c.ReceptionTopic); Assert.Equal("Clínica Mater Yang", c.ServiceGroup);
        Assert.Equal("released", c.Transfers.Single().Status); Assert.Equal("Clínica Mater Yang", c.Transfers.Single().Sector);
        Assert.Contains(c.Notes, n => n.Text.Contains("fertilidade"));
    }

    [Fact] public void Quem_passa_para_o_proprio_setor_nao_recebe_de_volta_sozinha() {
        Connect("bia"); var c = Answer("acupuntura"); Assert.Equal("bia", c.AgentId);
        c = store.RequestTransfer(c.Id, "bia", new(c.Version, Guid.NewGuid().ToString(), null, "Recepção", null, "SemDor Acupuntura"));
        Assert.Null(c.AgentId); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Equal(0, store.AssignPendingSpecialtyConversations()); Assert.Null(store.Get(c.Id).AgentId);
    }

    [Fact] public void Transferir_para_pessoa_com_setor_muda_o_setor_so_no_aceite() {
        Connect("bia"); var c = Answer("acupuntura"); var request = Guid.NewGuid().ToString();
        c = store.RequestTransfer(c.Id, "bia", new(c.Version, request, "caio", "Recepção", null, "Clínica Mater Yang"));
        Assert.Equal("bia", c.AgentId); Assert.Equal("SemDor Acupuntura", c.ReceptionTopic);
        store.DecideTransfer(request, "caio", "accept", new()); c = store.Get(c.Id);
        Assert.Equal("caio", c.AgentId); Assert.Equal("Clínica Mater Yang", c.ReceptionTopic);
    }

    [Fact] public void Setor_desconhecido_e_recusado() {
        Connect("bia"); var c = Answer("acupuntura");
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.RequestTransfer(c.Id, "bia", new(c.Version, Guid.NewGuid().ToString(), null, "Recepção", null, "Cardiologia"))).Status);
    }

    [Fact] public void Lista_de_setores_traz_quem_responde() {
        var sectors = store.SectorList();
        Assert.Equal(["Clínica SemDor", "SemDor Acupuntura", "Clínica Mater Yang", "Outras especialidades"], sectors.Select(s => s.Label));
        Assert.Equal(["bia"], sectors[1].Members); Assert.Empty(sectors[3].Members);
    }

    ReceptionRules Rules(Action<ReceptionRules> change) { var r = store.Rules(); change(r); return store.SaveRules(r, "ana", workspace); }
    Conversation Close(Conversation c, string owner) {
        c = store.Get(c.Id); if (c.AgentId is null) c = store.TakeHuman(c.Id, owner, c.Version);
        return store.Change(c.Id, owner, "close", new(c.Version, null, null));
    }

    [Fact] public void Paciente_que_volta_vai_ao_mesmo_setor_e_a_quem_atendeu_sem_menu() {
        Connect("bia"); var c = Answer("acupuntura"); Assert.Equal("bia", c.AgentId); Close(c, "bia");
        clock.Advance(TimeSpan.FromDays(2)); Connect("bia"); Connect("caio"); store.Receive([Input(c.Contact, "Oi, sou eu de novo")]); c = store.Get(c.Id);
        Assert.Equal("bia", c.AgentId); Assert.Equal("SemDor Acupuntura", c.ReceptionTopic); Assert.Null(c.Menu);
        var job = store.Jobs().Where(j => j.ConversationId == c.Id).OrderBy(j => j.At).Last();
        Assert.Equal("route", job.Kind); Assert.Contains("de novo", job.Text);
    }

    [Fact] public void Quem_atendeu_fora_vai_para_a_equipe_do_setor() {
        var c = Answer("acupuntura"); Close(c, "ana"); Connect("bia");
        store.Receive([Input(c.Contact, "Oi")]); c = store.Get(c.Id);
        Assert.Equal("bia", c.AgentId); Assert.Null(c.Menu);
    }

    [Fact] public void Retorno_depois_do_prazo_ou_desligado_recebe_o_menu() {
        var c = Answer("acupuntura"); Close(c, "ana"); clock.Advance(TimeSpan.FromDays(8));
        store.Receive([Input(c.Contact, "Oi")]); Assert.NotNull(store.Get(c.Id).Menu);
        Rules(r => r.ReturnDays = 0); var d = Answer("acupuntura"); Close(d, "ana");
        store.Receive([Input(d.Contact, "Oi")]); Assert.NotNull(store.Get(d.Id).Menu);
    }

    [Fact] public void Quem_pede_atendente_vai_ao_setor_padrao() {
        Connect("duda"); Rules(r => r.DefaultSector = "Clínica Mater Yang");
        var (c, _) = Menu(); store.Receive([Input(c.Contact, "Quero falar com um atendente")]); c = store.Get(c.Id);
        Assert.Equal("Clínica Mater Yang", c.ReceptionTopic); Assert.Equal("duda", c.AgentId);
        Assert.Single(store.Jobs().Where(j => j.ConversationId == c.Id && j.Kind == "human-ack" && j.State == "queued"));
    }

    [Fact] public void Sem_setor_padrao_quem_pede_atendente_fica_para_qualquer_atendente() {
        var (c, _) = Menu(); store.Receive([Input(c.Contact, "HUMANO")]); c = store.Get(c.Id);
        Assert.Equal("", c.ReceptionTopic); Assert.Null(c.AgentId);
        Assert.Equal("caio", store.Change(c.Id, "caio", "claim", new(c.Version, null, null)).AgentId);
    }

    [Fact] public void Prioridade_zero_libera_para_qualquer_atendente_na_hora() {
        Rules(r => r.SectorPriorityMinutes = 0); var c = Answer("acupuntura");
        Assert.Equal("caio", store.Change(c.Id, "caio", "claim", new(c.Version, null, null)).AgentId);
    }

    [Theory] [InlineData(7, 3, "")] [InlineData(10, 31, "")] [InlineData(10, 3, "Cardiologia")]
    public void Regras_fora_das_opcoes_sao_recusadas(int minutes, int days, string sector) {
        var r = store.Rules(); r.SectorPriorityMinutes = minutes; r.ReturnDays = days; r.DefaultSector = sector;
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveRules(r, "ana", workspace)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.SaveRules(store.Rules(), "caio", workspace)).Status);
    }

    [Fact] public void Salvar_menu_troca_setores_sem_mexer_nos_lembretes() {
        var before = store.FlowConfig(); before.RemindersEnabled = true; before.TemplateName = "semdor_lembrete_sessao"; before = store.SaveFlow(before, "ana", workspace);
        var saved = store.SaveMenu(new(before.Version, true, "Olá! Escolha o setor:", [
            new("9", "Acupuntura", "Recepção", "bia", "Acupuntura", Description: "Sessões", CoverAgentIds: ["bia", "caio"]),
            new("9", "Mater Yang", "Recepção", "duda", "", Group: "Clínica Mater Yang")]), "ana", workspace);
        Assert.True(saved.MenuEnabled); Assert.Equal(["1", "2"], saved.Options.Select(o => o.Key));
        Assert.Equal(["caio"], saved.Options[0].CoverAgentIds); Assert.True(saved.RemindersEnabled); Assert.Equal("semdor_lembrete_sessao", saved.TemplateName);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveMenu(new(saved.Version, true, "Olá! Escolha o setor:", [
            new("1", "Mater Yang", "Recepção", null, ""), new("2", "mater yang", "Recepção", null, "")]), "ana", workspace)).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveMenu(new(before.Version, true, "Olá! Escolha o setor:", saved.Options), "ana", workspace)).Status);
    }

    [Fact] public void Escrever_numa_conversa_concluida_reabre_com_quem_escreve_sem_botao_reabrir() {
        var c = Answer("acupuntura"); c = Close(c, "ana");
        var sent = store.Reserve(c.Id, "caio", new(c.Version, Guid.NewGuid().ToString(), "Oi, tudo bem? Podemos continuar?")).Conversation;
        Assert.False(sent.Closed); Assert.Equal("caio", sent.AgentId); Assert.Equal("ana", sent.ReturnAgentId);
        Assert.Contains(sent.Audit, a => a.Action == "Reabriu ao escrever para o paciente");
    }

    [Fact] public void Conversa_de_outra_pessoa_aceita_a_resposta_e_continua_com_ela() {
        // Todos escrevem (nov/2026, decisão da direção): antes pedia transferência.
        var c = Answer("acupuntura"); c = store.TakeHuman(c.Id, "bia", c.Version);
        var (depois, _, criada) = store.Reserve(c.Id, "caio", new(c.Version, Guid.NewGuid().ToString(), "Oi"));
        Assert.True(criada); Assert.Equal("bia", depois.AgentId); Assert.Contains(depois.Audit, a => a.Action.Contains("Bia"));
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
