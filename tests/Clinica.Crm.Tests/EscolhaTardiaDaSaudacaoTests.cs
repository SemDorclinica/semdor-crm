using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// Conversa de 16/12/2026 (dados fictícios aqui): o paciente disse "Bom dia", perguntou "Aceita plano…" e só então respondeu à
/// saudação ("Outras especialidades"). Duas regras: a saudação nunca fica ANTES da mensagem que a causou, e a escolha explícita
/// vale mesmo depois de outras mensagens, enquanto a conversa ainda não tem opção.
/// </summary>
public sealed class EscolhaTardiaDaSaudacaoTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "escolha-tardia-" + Guid.NewGuid());
    readonly Store store; readonly WorkspaceStore workspace;
    public EscolhaTardiaDaSaudacaoTests() {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"),
            Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
        store.ReceptionPreset(0, "ana", workspace);
    }
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    Incoming Input(string text, string? replyTo = null, DateTimeOffset? at = null) => new(Guid.NewGuid().ToString(), "sender", "5511999990001", "Pessoa fictícia", text, "TEXT", at ?? DateTimeOffset.UtcNow) { ReplyTo = replyTo };
    (ClinicFlowJob Job, string MessageId) SendNext() {
        var j = store.Jobs().Single(j => j.State == "queued"); Assert.NotNull(store.TakeFlowJob(j.Id));
        var r = store.ReserveFlowMessage(j, new() { Text = j.Text, Interactive = j.Interactive, Type = "INTERACTIVE" });
        store.Complete(r.Conversation.Id, r.Message.Id, new("simulated")); store.FinishJob(j.Id, "simulated", "Teste"); return (j, r.Message.Id);
    }
    /// <summary>"Bom dia" → saudação → "Aceita plano sulamerica": a conversa já está com a recepção e o menu pendente se foi.</summary>
    (ClinicFlowJob Menu, string MenuMessageId) ComecoDaConversa() {
        store.Receive([Input("Bom dia")]); var menu = SendNext();
        store.Receive([Input("Aceita plano sulamerica")]);
        var c = store.List().Single();
        Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.Menu); Assert.Equal("", c.ReceptionTopic);
        return menu;
    }

    [Fact] public void Toque_na_lista_da_saudacao_depois_de_outras_mensagens_poe_a_opcao() {
        var (menu, _) = ComecoDaConversa();
        store.Receive([Input(menu.Interactive!.Choices[3].Id)]);
        var c = store.List().Single();
        Assert.Equal("Outras especialidades", c.ReceptionTopic); Assert.Equal("Outras especialidades", c.ServiceGroup);
        Assert.Contains(Store.IdDaEtiquetaDoSetor("Outras especialidades"), c.Labels);
        Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.Menu);
        Assert.Single(store.Jobs().Where(j => j.Kind == "route")); // o paciente recebe "encaminhado para…" uma vez
        store.Receive([Input(menu.Interactive.Choices[3].Id)]);
        Assert.Single(store.Jobs().Where(j => j.Kind == "route"));
    }

    [Fact] public void Resposta_citando_a_saudacao_com_o_nome_da_opcao_poe_a_opcao() {
        var (_, menuMessageId) = ComecoDaConversa();
        store.Receive([Input("Outras especialidades", replyTo: menuMessageId)]);
        var c = store.List().Single();
        Assert.Equal("Outras especialidades", c.ReceptionTopic);
        Assert.Contains(Store.IdDaEtiquetaDoSetor("Outras especialidades"), c.Labels);
    }

    [Fact] public void Numero_so_vale_citando_a_saudacao() {
        var (_, menuMessageId) = ComecoDaConversa();
        store.Receive([Input("2")]);
        Assert.Equal("", store.List().Single().ReceptionTopic);
        store.Receive([Input("2", replyTo: menuMessageId)]);
        Assert.Equal("SemDor Acupuntura", store.List().Single().ReceptionTopic);
    }

    [Fact] public void Texto_igual_ao_nome_da_opcao_sem_citar_tambem_vale() {
        ComecoDaConversa();
        store.Receive([Input("outras especialidades")]);
        Assert.Equal("Outras especialidades", store.List().Single().ReceptionTopic);
    }

    [Theory]
    [InlineData("Preciso de outras especialidades para minha mãe")]
    [InlineData("Qual o valor da consulta?")]
    [InlineData("4")]
    public void Texto_livre_solto_nao_e_escolha_e_a_conversa_segue_sem_opcao(string texto) {
        ComecoDaConversa();
        store.Receive([Input(texto)]);
        var c = store.List().Single();
        Assert.Equal("", c.ReceptionTopic); Assert.DoesNotContain(c.Labels, l => l.StartsWith("setor-"));
        Assert.Empty(store.Jobs().Where(j => j.Kind == "route"));
    }

    [Fact] public void Quem_ja_tem_opcao_nao_troca_de_opcao_por_uma_mensagem_tardia() {
        var (menu, _) = ComecoDaConversa();
        store.Receive([Input(menu.Interactive!.Choices[2].Id)]);
        Assert.Equal("Clínica Mater Yang", store.List().Single().ReceptionTopic);
        store.Receive([Input("Outras especialidades")]);
        Assert.Equal("Clínica Mater Yang", store.List().Single().ReceptionTopic);
    }

    [Fact] public void Saudacao_enviada_depois_do_Bom_dia_nunca_fica_antes_dele_mesmo_com_o_relogio_da_Meta_adiantado() {
        // A hora da Meta chega adiantada em relação ao relógio do servidor: sem o piso, a saudação ganhava hora anterior.
        store.Receive([Input("Bom dia", at: DateTimeOffset.UtcNow.AddSeconds(20))]);
        SendNext();
        var c = store.List().Single();
        Assert.Equal(["Bom dia", c.Messages[1].Text], c.Messages.Select(m => m.Text));
        Assert.Equal("in", c.Messages[0].Direction); Assert.Equal("out", c.Messages[1].Direction);
        Assert.True(c.Messages[1].At > c.Messages[0].At);
        var linha = c.Timeline.Where(i => i.Kind == "message").Select(i => i.Ref).ToList();
        Assert.Equal(c.Messages[0].Id, linha[0]); Assert.Equal(c.Messages[1].Id, linha[1]);
    }

    [Fact] public void Piso_da_hora_de_envio_e_um_milissegundo_depois_da_ultima_e_nao_mexe_no_relogio_certo() {
        var agora = DateTimeOffset.UtcNow;
        var c = new Conversation(); c.Messages.Add(new Message { Id = "a", At = agora.AddSeconds(5) });
        Assert.Equal(agora.AddSeconds(5).AddMilliseconds(1), OrdemDaConversa.CarimboDoEnvio(c, agora));
        Assert.Equal(agora.AddSeconds(9), OrdemDaConversa.CarimboDoEnvio(c, agora.AddSeconds(9)));
        Assert.Equal(agora, OrdemDaConversa.CarimboDoEnvio(new Conversation(), agora));
        // Uma mensagem datada minutos à frente (dado estranho) não arrasta a hora da resposta.
        var estranha = new Conversation(); estranha.Messages.Add(new Message { Id = "b", At = agora.AddMinutes(5) });
        Assert.Equal(agora, OrdemDaConversa.CarimboDoEnvio(estranha, agora));
    }
}
