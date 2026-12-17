using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// "Resolvido / Não resolvido" (dez/2026): a marcação, a volta sozinha para "A atender", a janela fechada e a migração das notas.
public sealed class SituacaoDaConversaTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-situacao-" + Guid.NewGuid());
    readonly Store store;
    public SituacaoDaConversaTests()
    {
        Directory.CreateDirectory(dir);
        store = new Store(new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender1", "WhatsApp")] });
    }
    string Conversa(string contato, DateTimeOffset? at = null)
    {
        store.Receive([new(Guid.NewGuid().ToString(), "sender1", contato, "Paciente fictício", "Olá", "TEXT", at ?? DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Contact == contato).Id;
    }

    [Fact] public void Marcar_resolvido_conclui_e_a_mensagem_nova_do_paciente_devolve_para_a_atender()
    {
        var id = Conversa("5522900000001");
        Assert.Equal("attend", store.Get(id).InboxState);
        var c = store.MarcarSituacao(id, "bia", new(store.Get(id).Version, true, "scheduled")); // quem não é o dono também marca
        Assert.Equal(("resolved", "bia", "scheduled", true), (c.InboxState, c.ResolvedBy, c.ResolvedReason, c.Closed));
        Assert.Equal("scheduled", c.Resolutions.Last().Outcome);
        Assert.Equal(c.Version, store.MarcarSituacao(id, "bia", new(c.Version, true, "scheduled")).Version); // idempotente

        store.Receive([new("in-depois", "sender1", "5522900000001", "Paciente fictício", "Mais uma dúvida", "TEXT", DateTimeOffset.UtcNow.AddSeconds(5))]);
        c = store.Get(id);
        Assert.Equal(("attend", (DateTimeOffset?)null, false), (c.InboxState, c.ResolvedAt, c.Closed));
        Assert.Contains(c.Audit, a => a.Action.Contains("voltou para A atender"));
    }

    [Fact] public void Resolver_e_reabrir_nao_mexem_na_atividade_que_ordena_a_lista_e_a_nota_nao_reabre()
    {
        var id = Conversa("5522900000009");
        var atividade = store.Get(id).UpdatedAt;
        Thread.Sleep(20);
        var c = store.MarcarSituacao(id, "ana", new(store.Get(id).Version, true));
        Assert.Equal(atividade, c.UpdatedAt); // a resolvida não salta ao topo da busca
        c = store.AddNote(id, "ana", new(c.Version, Guid.NewGuid().ToString(), "Nota da equipe depois de resolver"));
        Assert.Equal("resolved", c.InboxState); // só mensagem do PACIENTE reabre
        c = store.MarcarSituacao(id, "ana", new(c.Version, false));
        Assert.Equal("attend", c.InboxState);
    }

    [Fact] public void Nao_resolvido_reabre_e_versao_velha_e_recusada()
    {
        var id = Conversa("5522900000002");
        var antes = store.Get(id).Version;
        var c = store.MarcarSituacao(id, "ana", new(antes, true));
        Assert.Throws<CrmException>(() => store.MarcarSituacao(id, "ana", new(antes, false)));
        c = store.MarcarSituacao(id, "ana", new(c.Version, false));
        Assert.Equal(("attend", false), (c.InboxState, c.Closed));
        Assert.Throws<CrmException>(() => store.MarcarSituacao(id, "ana", new(c.Version, true, "qualquer")));
    }

    [Fact] public void Janela_fechada_e_calculada_pelas_24_horas_do_whatsapp()
    {
        var id = Conversa("5522900000003", DateTimeOffset.UtcNow.AddHours(-25));
        Assert.Equal("window-closed", store.Get(id).InboxState);
        store.Receive([new("in-hoje", "sender1", "5522900000003", "Paciente fictício", "Voltei", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal("attend", store.Get(id).InboxState);
    }

    [Theory]
    [InlineData("resolvido", true, null)]
    [InlineData("Resolvido. Janela fechada", true, null)]
    [InlineData("consulta agendada. resolvido", true, "scheduled")]
    [InlineData("AGENDADO", true, "scheduled")]
    [InlineData("resovlido parte 2", true, null)]
    [InlineData("não resolvido", false, null)]
    [InlineData("janela fechada não consigo responder mais", false, null)]
    [InlineData("Flavia, pode verificar, por favor?", false, null)]
    public void A_nota_de_status_e_reconhecida(string texto, bool status, string? motivo)
    {
        var r = SituacaoDaConversa.DaNota(texto);
        Assert.Equal(status, r is not null);
        if (r is { } x) Assert.Equal(motivo, x.Motivo);
    }

    [Fact] public void Migracao_usa_so_a_nota_mais_recente_sem_mensagem_depois_e_nao_apaga_nada()
    {
        var resolvida = Conversa("5522900000010", DateTimeOffset.UtcNow.AddHours(-2));
        store.AddNote(resolvida, "ana", new(store.Get(resolvida).Version, Guid.NewGuid().ToString(), "Resolvido"));
        var agendada = Conversa("5522900000011", DateTimeOffset.UtcNow.AddHours(-2));
        store.AddNote(agendada, "bia", new(store.Get(agendada).Version, Guid.NewGuid().ToString(), "agendado"));
        var escreveuDepois = Conversa("5522900000012", DateTimeOffset.UtcNow.AddHours(-2));
        store.AddNote(escreveuDepois, "ana", new(store.Get(escreveuDepois).Version, Guid.NewGuid().ToString(), "resolvido"));
        store.Receive([new("in-x", "sender1", "5522900000012", "Paciente fictício", "e agora?", "TEXT", DateTimeOffset.UtcNow.AddMinutes(1))]);
        var notaLivreDepois = Conversa("5522900000013", DateTimeOffset.UtcNow.AddHours(-2));
        store.AddNote(notaLivreDepois, "ana", new(store.Get(notaLivreDepois).Version, Guid.NewGuid().ToString(), "resolvido"));
        store.AddNote(notaLivreDepois, "ana", new(store.Get(notaLivreDepois).Version, Guid.NewGuid().ToString(), "Paciente vai ligar amanhã"));

        var r = store.MigrarNotasDeStatus();
        Assert.Equal((1, 1, 1, 1), (r.Resolvidas, r.Agendadas, r.PacienteEscreveuDepois, r.NotaMaisRecenteNaoEStatus));
        Assert.Equal(("resolved", "ana", false), (store.Get(resolvida).InboxState, store.Get(resolvida).ResolvedBy, store.Get(resolvida).Closed));
        Assert.Equal("scheduled", store.Get(agendada).ResolvedReason);
        Assert.Null(store.Get(escreveuDepois).ResolvedAt);
        Assert.Null(store.Get(notaLivreDepois).ResolvedAt);
        Assert.Single(store.Get(resolvida).Notes); // as notas ficam como estão

        store.AddNote(escreveuDepois, "ana", new(store.Get(escreveuDepois).Version, Guid.NewGuid().ToString(), "resolvido"));
        Assert.Equal(r, store.MigrarNotasDeStatus()); // única: a segunda partida não converte de novo
        Assert.Null(store.Get(escreveuDepois).ResolvedAt);
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
