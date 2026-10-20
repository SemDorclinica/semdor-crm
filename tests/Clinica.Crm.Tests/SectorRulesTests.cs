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
    public void Resposta_ambigua_ou_sem_setor_mostra_o_menu_de_novo(string text) {
        var c = Answer(text);
        Assert.NotNull(c.Menu); Assert.Equal(1, c.Menu!.InvalidAttempts); Assert.Equal("", c.ReceptionTopic);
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
        clock.Advance(Store.SectorPriority);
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

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
