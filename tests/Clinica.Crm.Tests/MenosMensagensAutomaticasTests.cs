using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// Nov/2026, reclamação do dono: "mensagem poluída, sendo que o atendimento sequer foi iniciado por alguém da clínica".
// Regra: no começo do atendimento sai NO MÁXIMO uma mensagem automática além do menu — e nenhuma quando a equipe já vê a conversa.
// As duas sequências reais são reproduzidas aqui com textos e telefones FICTÍCIOS (docs/menos-mensagens-automaticas.md).
public sealed class MenosMensagensAutomaticasTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "menos-msgs-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace; int number;
    public MenosMensagensAutomaticasTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "Teste")] };
        store = new(settings); workspace = new(settings);
        store.ReceptionPreset(0, "ana", workspace);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(dir, true); } catch { } }

    string Telefone() => "551199988" + (++number).ToString("0000");
    Incoming Input(string phone, string text, string type = "TEXT") => new(Guid.NewGuid().ToString(), "sender", phone, "Pessoa fictícia", text, type, DateTimeOffset.UtcNow);
    Conversation Conversa(string phone) => store.List().Single(c => c.Contact == phone);
    List<ClinicFlowJob> Saidas(Conversation c) => store.Jobs().Where(j => j.ConversationId == c.Id).ToList();
    void Entrega(ClinicFlowJob job) {
        Assert.NotNull(store.TakeFlowJob(job.Id));
        var r = store.ReserveFlowMessage(job, new() { Text = job.Text, Interactive = job.Interactive, Type = job.Interactive is null ? "TEXT" : "INTERACTIVE" });
        store.Complete(r.Conversation.Id, r.Message.Id, new("simulated")); store.FinishJob(job.Id, "simulated", "Teste");
    }
    (string Phone, ClinicFlowJob Menu) Saudacao(string texto = "Oiii") {
        var phone = Telefone(); store.Receive([Input(phone, texto)]);
        var menu = Saidas(Conversa(phone)).Single(j => j.Kind == "menu"); Entrega(menu); return (phone, menu);
    }

    [Fact] public void Menu_com_botoes_tem_corpo_curto_sem_a_lista_numerada() {
        var (_, menu) = Saudacao();
        Assert.NotNull(menu.Interactive); Assert.Equal(4, menu.Interactive!.Choices.Length);
        Assert.EndsWith(Store.MenuCurto, menu.Text);
        Assert.DoesNotContain("1. ", menu.Text); Assert.DoesNotContain("4. ", menu.Text);
    }

    [Fact] public void Sem_botoes_o_menu_continua_com_a_lista_numerada() {
        var config = store.FlowConfig(); config.InteractiveMenuEnabled = false; store.SaveFlow(config, "ana", workspace);
        var (_, menu) = Saudacao();
        Assert.Null(menu.Interactive);
        Assert.Contains("1. ", menu.Text); Assert.Contains("4. ", menu.Text);
    }

    // Print 2: menu e, em vez de escolher, uma rajada de linhas. Antes saía "Vou encaminhar seu atendimento…" (com a IA suspensa).
    [Fact] public void Sequencia_2_rajada_de_linhas_no_lugar_da_escolha_nao_gera_mensagem() {
        var (phone, _) = Saudacao("Boa tarde");
        store.Receive([
            Input(phone, "Queria ver um horário"), Input(phone, "pra semana que vem"), Input(phone, "de manhã de preferência"),
            Input(phone, "é para retorno"), Input(phone, "obrigada"),
        ]);
        var c = Conversa(phone);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.DoesNotContain(Saidas(c), j => j.State == "queued");
        Assert.Single(Saidas(c)); // só o menu, do começo ao fim
        Assert.Equal(5, c.Messages.Count(m => m.Direction == "in") - 1);
    }

    // Print 1: menu e um pedido longo em texto livre. Antes o texto "batia" num setor e saía a confirmação de encaminhamento;
    // depois o paciente respondia "Clínica SemDor" e nada acontecia. Agora o pedido vai calado para a recepção.
    [Fact] public void Sequencia_1_pedido_longo_no_lugar_da_escolha_vai_para_a_recepcao_sem_confirmacao() {
        var (phone, _) = Saudacao("Olá bom dia");
        store.Receive([Input(phone, "Bom dia, gostaria de marcar uma consulta para minha mãe, ela sente dor no joelho há meses e tem plano de saúde")]);
        var c = Conversa(phone);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.DoesNotContain(Saidas(c), j => j.Kind == "route" || j.State == "queued");
        // Dez/2026: a resposta à saudação, mesmo depois de outras mensagens, põe a opção (escolha tardia) e confirma UMA vez.
        store.Receive([Input(phone, "Clínica SemDor")]);
        var depois = Conversa(phone);
        Assert.Equal("Clínica SemDor", depois.ReceptionTopic); Assert.Equal("waiting-human", depois.AttendanceMode);
        Assert.Single(Saidas(depois), j => j.Kind == "route");
        store.Receive([Input(phone, "Clínica SemDor")]);
        Assert.Single(Saidas(Conversa(phone)), j => j.Kind == "route");
    }

    [Fact] public void Escolha_curta_encaminha_com_uma_confirmacao_so() {
        var (phone, _) = Saudacao();
        store.Receive([Input(phone, "acupuntura")]);
        var c = Conversa(phone);
        Assert.Equal("SemDor Acupuntura", c.ReceptionTopic); Assert.Equal("waiting-human", c.AttendanceMode);
        var route = Assert.Single(Saidas(c), j => j.Kind == "route"); Entrega(route);
        store.Receive([Input(phone, "acupuntura")]); store.Receive([Input(phone, "2")]);
        Assert.Single(Saidas(Conversa(phone)), j => j.Kind == "route");
        Assert.DoesNotContain(Saidas(Conversa(phone)), j => j.State == "queued");
    }

    // Nov/2026: a escolha do menu vira a etiqueta do setor na conversa (uma de setor por vez; as manuais ficam).
    [Fact] public void Escolha_do_menu_vira_etiqueta_do_setor_e_troca_sem_tirar_as_manuais() {
        var (phone, menu) = Saudacao();
        store.Etiquetar(Conversa(phone).Id, "ana", ["convenio"], workspace.Etiquetas().Select(e => e.Id).ToHashSet());
        store.Receive([Input(phone, menu.Interactive!.Choices[1].Id)]);
        var c = Conversa(phone);
        var setor = Store.IdDaEtiquetaDoSetor(c.ReceptionTopic);
        Assert.Equal(["convenio", setor], c.Labels);
        var etiquetas = workspace.Etiquetas();
        Assert.Equal(c.ReceptionTopic, etiquetas.Single(e => e.Id == setor).Name);
        Assert.Contains(etiquetas, e => e.Id == "agendar"); // as de partida não somem ao criar a do setor
        Assert.DoesNotContain(Saidas(c), j => j.State == "queued" && j.Kind != "route");
        // A equipe tira à mão e a etiqueta não volta sozinha numa mensagem qualquer.
        c = store.Etiquetar(c.Id, "ana", ["convenio"], etiquetas.Select(e => e.Id).ToHashSet());
        store.Receive([Input(phone, "obrigada")]);
        Assert.Equal(["convenio"], Conversa(phone).Labels);
    }

    [Fact] public void Escrever_numa_conversa_encerrada_reabre() {
        var (phone, menu) = Saudacao(); store.Receive([Input(phone, "acupuntura")]);
        var c = Conversa(phone); c = store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        c = store.Change(c.Id, "ana", "close", new(c.Version, null, null)); Assert.True(c.Closed);
        var r = store.Reserve(c.Id, "ana", new Reply(c.Version, Guid.NewGuid().ToString(), "Olá, voltamos a falar", null, null));
        Assert.False(r.Conversation.Closed); Assert.Equal("ana", r.Conversation.AgentId);
    }

    [Fact] public void Primeira_mensagem_que_ja_e_pedido_pula_o_menu_e_recebe_uma_mensagem_so() {
        var phone = Telefone();
        store.Receive([Input(phone, "Oi, gostaria de marcar fisioterapia da mão, meu plano é fictício"), Input(phone, "pode ser de tarde")]);
        var c = Conversa(phone);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.DoesNotContain(Saidas(c), j => j.Kind == "menu");
        var ack = Assert.Single(Saidas(c)); Assert.Equal("human-ack", ack.Kind); Assert.Equal(PrimeiraMensagem.Recebido, ack.Text);
        store.Receive([Input(phone, "aguardo")]);
        Assert.Single(Saidas(Conversa(phone)));
    }

    [Theory] [InlineData("Oiii")] [InlineData("Boa noite, tudo bem?")] [InlineData("Gostaria de saber os horários")] [InlineData("Olá, alguém aí?")]
    public void Saudacao_ou_frase_vaga_recebe_o_menu(string texto) {
        var phone = Telefone(); store.Receive([Input(phone, texto)]);
        Assert.Single(Saidas(Conversa(phone)), j => j.Kind == "menu");
        Assert.NotNull(Conversa(phone).Menu);
    }

    [Fact] public void Audio_no_lugar_da_escolha_vai_para_a_recepcao_sem_mensagem() {
        var (phone, _) = Saudacao();
        store.Receive([Input(phone, "", "AUDIO")]);
        var c = Conversa(phone);
        Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.DoesNotContain(Saidas(c), j => j.State == "queued");
    }
}
