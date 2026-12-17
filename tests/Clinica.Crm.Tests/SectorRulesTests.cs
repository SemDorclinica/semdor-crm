using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// As quatro opções da saudação (out/2026) e a caixa única (dez/2026): a escolha do paciente põe a conversa
// no filtro da opção e ninguém a recebe sozinho. Ana é a gestão; Caio não é de setor nenhum. Bia e Duda
// continuam gravadas como "responsáveis" de duas opções, como numa configuração salva antes de dez/2026:
// é o que prova que o responsável antigo não recebe mais nada.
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
        return (Deliver(c, job), job);
    }
    // A saudação só vale como pergunta depois de entregue ao paciente.
    Conversation Deliver(Conversation c, ClinicFlowJob job) {
        Assert.NotNull(store.TakeFlowJob(job.Id));
        var reservation = store.ReserveFlowMessage(job, new() { Text = job.Text, Interactive = job.Interactive, Type = "INTERACTIVE" });
        store.Complete(c.Id, reservation.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Teste");
        return store.Get(c.Id);
    }
    Conversation Answer(string text) { var (c, _) = Menu(); store.Receive([Input(c.Contact, text)]); return store.Get(c.Id); }
    Conversation Owned(string text, string owner) { var c = Answer(text); return store.TakeHuman(c.Id, owner, c.Version); }
    Conversation Resolve(Conversation c) { c = store.Get(c.Id); return store.MarcarSituacao(c.Id, "ana", new(c.Version, true)); }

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
        Assert.Equal([Store.IdDaEtiquetaDoSetor(sector)], c.Labels);
    }

    [Theory] [InlineData("dor ou acupuntura?")] [InlineData("tudo bem")] [InlineData("99")]
    public void Resposta_ambigua_ou_sem_setor_vai_para_a_recepcao_sem_mensagem(string text) {
        var c = Answer(text);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode); Assert.Equal("", c.ReceptionTopic);
        Assert.Empty(c.Labels); Assert.DoesNotContain(store.Jobs(), j => j.ConversationId == c.Id && j.State == "queued");
    }

    [Fact] public void Escolher_a_opcao_poe_no_filtro_dela_e_ninguem_recebe_a_conversa() {
        // A "responsável" da acupuntura conectada: antes de dez/2026 ela recebia a conversa sozinha.
        Connect("bia"); Connect("caio"); var (c, menu) = Menu();
        store.Receive([Input(c.Contact, menu.Interactive!.Choices[1].Id)]); c = store.Get(c.Id);
        Assert.Null(c.AgentId); Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.Menu);
        Assert.Equal(("SemDor Acupuntura", Store.SectorChosen), (c.ReceptionTopic, c.HandoffReason));
        Assert.Equal(["setor-semdor-acupuntura"], c.Labels);
        Assert.Contains(c.Audit, a => a.Action == "Escolheu SemDor Acupuntura");
        var ack = store.Jobs().Single(j => j.ConversationId == c.Id && j.Kind == "route");
        Assert.Contains("*SemDor Acupuntura*", ack.Text); Assert.NotNull(store.TakeFlowJob(ack.Id));
    }

    [Fact] public void Escrever_nunca_e_barrado_nem_pela_opcao_nem_pelo_limite_de_atendimentos() {
        var caio = workspace.Team().Single(p => p.Id == "caio"); caio.MaxOpenConversations = 1; workspace.SaveTeam(caio, "ana");
        Connect("bia"); var primeira = Answer("acupuntura"); var segunda = Answer("Quero engravidar");
        primeira = store.Reserve(primeira.Id, "caio", new(primeira.Version, Guid.NewGuid().ToString(), "Oi! Já vejo para você.")).Conversation;
        Assert.Equal("caio", primeira.AgentId);
        // A segunda passa do limite de Caio: escrever responde mesmo assim, e a conversa fica com ele.
        var (depois, _, criada) = store.Reserve(segunda.Id, "caio", new(segunda.Version, Guid.NewGuid().ToString(), "Oi! Um instante."));
        Assert.True(criada); Assert.Equal("caio", depois.AgentId); Assert.Equal("Clínica Mater Yang", depois.ReceptionTopic);
    }

    [Fact] public void Resolvida_e_o_paciente_volta_em_ate_24_h_segue_na_mesma_opcao_sem_saudacao() {
        var c = Resolve(Owned("acupuntura", "caio")); Assert.True(c.Closed); Assert.NotNull(c.ResolvedAt);
        var jobs = store.Jobs().Count(j => j.ConversationId == c.Id);
        clock.Advance(TimeSpan.FromHours(23)); Connect("bia");
        store.Receive([Input(c.Contact, "Oi, sou eu de novo")]); c = store.Get(c.Id);
        Assert.False(c.Closed); Assert.Null(c.ResolvedAt); Assert.Null(c.Menu); Assert.Null(c.AgentId);
        Assert.Equal(("SemDor Acupuntura", Store.SectorReturned, "waiting-human"), (c.ReceptionTopic, c.HandoffReason, c.AttendanceMode));
        Assert.Equal(["setor-semdor-acupuntura"], c.Labels);
        // Em silêncio: nem saudação nem "encaminhado" de novo.
        Assert.Equal(jobs, store.Jobs().Count(j => j.ConversationId == c.Id));
        Assert.Contains(c.Audit, a => a.Action == "Paciente voltou em até 24 h: seguiu em SemDor Acupuntura sem a saudação");
    }

    [Fact] public void Depois_de_24_h_a_saudacao_volta_e_a_opcao_sai_mas_as_etiquetas_da_equipe_ficam() {
        var c = Owned("acupuntura", "caio");
        c = store.Etiquetar(c.Id, "ana", [.. c.Labels, "retorno"], new HashSet<string> { "retorno" });
        c = Resolve(c); clock.Advance(TimeSpan.FromHours(25));
        store.Receive([Input(c.Contact, "Oi")]); c = store.Get(c.Id);
        Assert.NotNull(c.Menu); Assert.Equal(("", "", ""), (c.ReceptionTopic, c.ServiceGroup, c.SpecialtyCode));
        Assert.Equal(["retorno"], c.Labels);
        // Paciente escolhe de novo: a opção nova entra no lugar.
        var menu = store.Jobs().Single(j => j.ConversationId == c.Id && j.Kind == "menu" && j.State == "queued"); Deliver(c, menu);
        store.Receive([Input(c.Contact, menu.Interactive!.Choices[2].Id)]); c = store.Get(c.Id);
        Assert.Equal("Clínica Mater Yang", c.ReceptionTopic); Assert.Equal(["retorno", "setor-clinica-mater-yang"], c.Labels);
    }

    [Fact] public void Concluir_sem_marcar_resolvida_tambem_conta_o_prazo_de_24_h() {
        var c = Owned("Quero engravidar", "caio"); c = store.Change(c.Id, "caio", "close", new(c.Version, null, null));
        store.Receive([Input(c.Contact, "Esqueci de perguntar uma coisa")]); c = store.Get(c.Id);
        Assert.Null(c.Menu); Assert.Equal("Clínica Mater Yang", c.ReceptionTopic); Assert.Null(c.AgentId);
    }

    [Fact] public void Transferir_para_setor_poe_no_filtro_dele_sem_responsavel() {
        var c = Owned("acupuntura", "bia");
        c = store.RequestTransfer(c.Id, "bia", new(c.Version, Guid.NewGuid().ToString(), null, "Recepção", "Paciente quer falar de fertilidade", "Clínica Mater Yang"));
        Assert.Null(c.AgentId); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Equal(("Clínica Mater Yang", "Clínica Mater Yang", Store.SectorTransferred), (c.ReceptionTopic, c.ServiceGroup, c.HandoffReason));
        Assert.Equal(["setor-clinica-mater-yang"], c.Labels);
        Assert.Equal("released", c.Transfers.Single().Status); Assert.Equal("Clínica Mater Yang", c.Transfers.Single().Sector);
        Assert.Contains(c.Notes, n => n.Text.Contains("fertilidade"));
        Assert.Contains(c.Audit, a => a.Action == "Encaminhou para o setor Clínica Mater Yang, sem responsável");
    }

    [Fact] public void Transferir_para_pessoa_com_setor_muda_o_setor_so_no_aceite() {
        var c = Owned("acupuntura", "bia"); var request = Guid.NewGuid().ToString();
        c = store.RequestTransfer(c.Id, "bia", new(c.Version, request, "caio", "Recepção", null, "Clínica Mater Yang"));
        Assert.Equal("bia", c.AgentId); Assert.Equal("SemDor Acupuntura", c.ReceptionTopic);
        store.DecideTransfer(request, "caio", "accept", new()); c = store.Get(c.Id);
        Assert.Equal("caio", c.AgentId); Assert.Equal("Clínica Mater Yang", c.ReceptionTopic);
    }

    [Fact] public void Setor_desconhecido_e_recusado() {
        var c = Owned("acupuntura", "bia");
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.RequestTransfer(c.Id, "bia", new(c.Version, Guid.NewGuid().ToString(), null, "Recepção", null, "Cardiologia"))).Status);
    }

    [Fact] public void Lista_de_setores_e_opcoes_da_saudacao_saem_na_ordem_do_menu() {
        Assert.Equal(["Clínica SemDor", "SemDor Acupuntura", "Clínica Mater Yang", "Outras especialidades"], store.SectorList().Select(s => s.Label));
        var opcoes = Store.OpcoesDaSaudacao(store.FlowConfig());
        Assert.Equal(["setor-clinica-semdor", "setor-semdor-acupuntura", "setor-clinica-mater-yang", "setor-outras-especialidades"], opcoes.Select(o => o.LabelId));
        Assert.Equal(store.SectorList().Select(s => s.Label), opcoes.Select(o => o.Label));
    }

    [Fact] public void Sem_setor_padrao_quem_pede_atendente_fica_para_qualquer_atendente() {
        var (c, _) = Menu(); store.Receive([Input(c.Contact, "HUMANO")]); c = store.Get(c.Id);
        Assert.Equal("", c.ReceptionTopic); Assert.Null(c.AgentId);
        Assert.Equal("caio", store.Change(c.Id, "caio", "claim", new(c.Version, null, null)).AgentId);
    }

    [Fact] public void Salvar_menu_troca_as_opcoes_sem_responsavel_e_sem_mexer_nos_lembretes() {
        var before = store.FlowConfig(); before.RemindersEnabled = true; before.TemplateName = "semdor_lembrete_sessao"; before = store.SaveFlow(before, "ana", workspace);
        // Uma tela antiga ainda manda responsável e cobertura: a opção salva sem eles.
        var saved = store.SaveMenu(new(before.Version, true, "Olá! Escolha o setor:", [
            new("9", "Acupuntura", "Recepção", "bia", "Acupuntura", Description: "Sessões", CoverAgentIds: ["bia", "caio"]),
            new("9", "Mater Yang", "Recepção", "duda", "", Group: "Clínica Mater Yang")]), "ana", workspace);
        Assert.True(saved.MenuEnabled); Assert.Equal(["1", "2"], saved.Options.Select(o => o.Key));
        Assert.All(saved.Options, o => { Assert.Null(o.AgentId); Assert.True(o.CoverAgentIds is null or { Length: 0 }); });
        Assert.True(saved.RemindersEnabled); Assert.Equal("semdor_lembrete_sessao", saved.TemplateName);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveMenu(new(saved.Version, true, "Olá! Escolha o setor:", [
            new("1", "Mater Yang", "Recepção", null, ""), new("2", "mater yang", "Recepção", null, "")]), "ana", workspace)).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveMenu(new(before.Version, true, "Olá! Escolha o setor:", saved.Options), "ana", workspace)).Status);
    }

    [Fact] public void Escrever_numa_conversa_concluida_reabre_com_quem_escreve_sem_botao_reabrir() {
        var c = Owned("acupuntura", "ana"); c = store.Change(c.Id, "ana", "close", new(c.Version, null, null));
        var sent = store.Reserve(c.Id, "caio", new(c.Version, Guid.NewGuid().ToString(), "Oi, tudo bem? Podemos continuar?")).Conversation;
        Assert.False(sent.Closed); Assert.Equal("caio", sent.AgentId); Assert.Equal("ana", sent.ReturnAgentId);
        Assert.Contains(sent.Audit, a => a.Action == "Reabriu ao escrever para o paciente");
    }

    [Fact] public void Conversa_de_outra_pessoa_aceita_a_resposta_e_continua_com_ela() {
        // Todos escrevem (nov/2026, decisão da direção): antes pedia transferência.
        var c = Owned("acupuntura", "bia");
        var (depois, _, criada) = store.Reserve(c.Id, "caio", new(c.Version, Guid.NewGuid().ToString(), "Oi"));
        Assert.True(criada); Assert.Equal("bia", depois.AgentId); Assert.Contains(depois.Audit, a => a.Action.Contains("Bia"));
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}

// A linha da lista mostra o que o paciente disse, mesmo depois da saudação automática (dez/2026).
public sealed class VitrineDaListaTests {
    static Message Entrou(string texto) => new() { Id = Guid.NewGuid().ToString(), Direction = "in", Text = texto };
    static Message Saiu(string texto, string? quem) => new() { Id = Guid.NewGuid().ToString(), Direction = "out", Text = texto, AgentId = quem, Status = "accepted" };
    static Conversation Com(params Message[] mensagens) => new() { Messages = [.. mensagens] };

    [Fact] public void A_automatica_depois_do_paciente_nao_tira_a_fala_dele_da_linha() =>
        Assert.Equal("Quero marcar", VitrineDaLista.Mensagem(Com(Entrou("Quero marcar"), Saiu("Certo! Seu atendimento foi encaminhado", "automation")))!.Text);

    [Fact] public void Mensagem_sem_autor_tambem_e_automatica() =>
        Assert.Equal("Oi", VitrineDaLista.Mensagem(Com(Entrou("Oi"), Saiu("Lembrete", null), Saiu("Outro", "")))!.Text);

    [Fact] public void Depois_da_resposta_da_equipe_a_linha_mostra_a_ultima_mensagem() =>
        Assert.Equal("Lembrete da sessão", VitrineDaLista.Mensagem(Com(Entrou("Oi"), Saiu("Olá!", "ana"), Saiu("Lembrete da sessão", "automation")))!.Text);

    [Fact] public void So_automaticas_mostra_a_ultima_e_sem_mensagem_nada() {
        Assert.Equal("Segunda", VitrineDaLista.Mensagem(Com(Saiu("Primeira", "automation"), Saiu("Segunda", "automation")))!.Text);
        Assert.Null(VitrineDaLista.Mensagem(Com()));
    }

    [Fact] public void Resposta_pela_clinica_conta_como_da_equipe() =>
        Assert.Equal("Seu exame está pronto", VitrineDaLista.Mensagem(Com(Entrou("Oi"), Saiu("Seu exame está pronto", "clinic")))!.Text);
}
