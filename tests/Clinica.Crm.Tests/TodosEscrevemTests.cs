using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>Nov/2026, pedido da direção: (1) todos escrevem — quem não é o responsável também responde e anota, e a
/// conversa segue com o responsável; (2) "alguém mexeu" só quando alguém mexeu — mensagem do paciente que chega,
/// "entregue", "lido" e a conclusão do envio não invalidam o clique de quem está com a conversa aberta.</summary>
public sealed class TodosEscrevemTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-todos-escrevem-" + Guid.NewGuid());
    readonly Store store;
    public TodosEscrevemTests()
    {
        Directory.CreateDirectory(dir);
        store = new(new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] });
    }
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    static Incoming Entrada(string texto) => new(Guid.NewGuid().ToString(), "sender", "5522999990001", "Pessoa fictícia", texto, "TEXT", DateTimeOffset.UtcNow);
    Conversation DaAna() { store.Receive([Entrada("Olá")]); var c = store.List().Single(); return store.Change(c.Id, "ana", "claim", new(c.Version, null, null)); }

    [Fact]
    public void Quem_nao_e_o_responsavel_responde_e_a_conversa_segue_com_o_responsavel()
    {
        var c = DaAna();
        var (depois, mensagem, criada) = store.Reserve(c.Id, "bia", new Reply(c.Version, Guid.NewGuid().ToString(), "Oi! Aqui é a Bia, posso ajudar."));
        Assert.True(criada);
        Assert.Equal("bia", mensagem.AgentId);
        Assert.Equal("ana", depois.AgentId);
        Assert.Contains(depois.Audit, a => a.Action.Contains("Respondeu na conversa de Ana"));
    }

    [Fact]
    public void Quem_nao_e_o_responsavel_escreve_nota_interna()
    {
        var c = DaAna();
        var depois = store.AddNote(c.Id, "bia", new InternalNote(c.Version, Guid.NewGuid().ToString(), "Paciente pediu retorno à tarde."));
        Assert.Contains(depois.Notes, n => n.AgentId == "bia");
        Assert.Equal("ana", depois.AgentId);
    }

    [Fact]
    public void Mensagem_do_paciente_e_recibos_nao_derrubam_o_clique_de_quem_esta_com_a_conversa_aberta()
    {
        var c = DaAna();
        var tela = c.Version; // o que a secretária tem na tela
        var (_, enviada, _) = store.Reserve(c.Id, "ana", new Reply(tela, Guid.NewGuid().ToString(), "Bom dia!"));
        tela = store.Get(c.Id).Version;
        store.Complete(c.Id, enviada.Id, new SendResult("accepted", null));
        store.Receipts([new Receipt(enviada.Id, "delivered"), new Receipt(enviada.Id, "seen")]);
        store.Receive([Entrada("Obrigada!")]);
        var agora = store.Get(c.Id);
        Assert.True(agora.Version > tela);          // a versão técnica andou (a IA usa isso)…
        Assert.Equal(tela, agora.TeamVersion);       // …mas a da equipe, não
        // E o próximo passo dela passa, sem "Alguém mexeu nesta conversa".
        store.Reserve(c.Id, "ana", new Reply(tela, Guid.NewGuid().ToString(), "Disponha!"));
    }

    [Fact]
    public void Acao_de_outra_pessoa_continua_avisando()
    {
        var c = DaAna();
        var tela = c.Version;
        store.Change(c.Id, "ana", "transfer", new(c.Version, null, c.Queue));
        var erro = Assert.Throws<CrmException>(() => store.AddNote(c.Id, "bia", new InternalNote(tela, Guid.NewGuid().ToString(), "Nota com a tela velha.")));
        Assert.Equal(409, erro.Status);
    }
}
