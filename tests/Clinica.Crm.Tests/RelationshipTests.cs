using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

// A tela Relacionamento: as listas vêm do Clinica; o CRM só junta o que ele sabe (fila e conversa).
public sealed class RelationshipTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-rel-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly RelationshipBoard board;
    const string Phone = "5511987650003";
    public RelationshipTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); board = new(store, settings);
    }
    static RelationshipEntry Entry(string list = "absent", int id = 7, string phone = Phone) =>
        new(list, id, "Joana", phone, new DateOnly(2026, 9, 20), 22, "Última sessão: Acupuntura em 20/09/2026", "Sem horário marcado", true, "", null, "Unimed", 4);
    sealed class Clinic(params RelationshipEntry[] entries) : IClinicConnector
    {
        public int Reads;
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipSnapshot> Relationship(CancellationToken ct) { Reads++; return Task.FromResult(new RelationshipSnapshot(DateTimeOffset.UtcNow, entries)); }
    }
    sealed class Broken : IClinicConnector
    {
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => throw new NotSupportedException();
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelationshipSnapshot> Relationship(CancellationToken ct) => throw new HttpRequestException("off");
    }

    [Fact] public async Task Lista_traz_o_que_a_clinica_disse_e_le_a_clinica_uma_vez_por_minuto()
    {
        var clinic = new Clinic(Entry(), Entry("renew", 8, "5511987650004"));
        var view = await board.View(clinic, false, default);
        Assert.Null(view.Error); Assert.Equal(2, view.Rows.Length);
        await board.View(clinic, false, default); Assert.Equal(1, clinic.Reads);
        await board.View(clinic, true, default); Assert.Equal(2, clinic.Reads);
    }
    [Fact] public async Task Clinica_fora_do_ar_e_um_aviso_escrito_e_nao_uma_lista_vazia()
    {
        var view = await board.View(new Broken(), false, default);
        Assert.NotNull(view.Error); Assert.Empty(view.Rows);
    }
    [Fact] public async Task Por_na_fila_cria_o_pedido_de_retorno_e_a_lista_passa_a_mostrar_quem_esta_com_ele()
    {
        var clinic = new Clinic(Entry());
        var cb = await board.Call("ana", clinic, new("absent", 7, "Prefere manhã"), default);
        Assert.Equal("relacionamento", cb.Item.Origin); Assert.Equal("Sem vir", cb.Item.Campaign); Assert.Equal("ana", cb.Item.AgentId);
        Assert.Contains("Não vem há 22 dias", cb.Item.Reason); Assert.Contains("Prefere manhã", cb.Item.Reason);
        var row = Assert.Single((await board.View(clinic, false, default)).Rows);
        Assert.Equal(cb.Item.Id, row.CallbackId); Assert.Equal("Ana", row.CallbackAgent);
        await board.Call("ana", clinic, new("absent", 7, null), default);
        Assert.Single(store.Callbacks()); // o segundo clique soma ao pedido aberto, não abre outro
    }
    [Fact] public async Task Paciente_que_saiu_da_lista_ou_sem_telefone_nao_entra_na_fila()
    {
        var clinic = new Clinic(Entry(phone: ""));
        await Assert.ThrowsAsync<CrmException>(() => board.Call("ana", clinic, new("absent", 99, null), default));
        await Assert.ThrowsAsync<CrmException>(() => board.Call("ana", clinic, new("absent", 7, null), default));
        await Assert.ThrowsAsync<CrmException>(() => board.Call("ana", clinic, new("marketing", 7, null), default));
        Assert.Empty(store.Callbacks());
    }
    [Fact] public void Conversa_do_mesmo_telefone_aparece_na_linha()
    {
        store.Receive([new(Guid.NewGuid().ToString(), "sender", Phone, "Joana", "oi", "TEXT", DateTimeOffset.UtcNow)]);
        var row = Assert.Single(board.Join([Entry()], store.Callbacks(), store.List()));
        Assert.NotNull(row.ConversationId); Assert.Equal("whatsapp", row.ConversationChannel);
        Assert.Null(board.Join([Entry(phone: "")], store.Callbacks(), store.List())[0].ConversationId);
    }
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }
}
