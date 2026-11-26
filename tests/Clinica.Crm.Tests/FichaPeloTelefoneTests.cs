using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A FICHA SE VINCULA PELO TELEFONE (26/11/2026, decisão do dono, "Agenda na conversa"): com exatamente UMA ficha marcada
/// pela ponte (AutoVincular — a regra mora no Clinica), o CRM a vincula sozinho, com a trilha; com duas ou mais, nada;
/// a ponte antiga (sem o campo) não vincula nada; e a escolha da recepção nunca é desfeita. Só dados fictícios.
/// </summary>
public sealed class FichaPeloTelefoneTests : IDisposable
{
    const string Telefone = "5522988887777";
    readonly string dir = Path.Combine(Path.GetTempPath(), "ficha-telefone-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;

    public FichaPeloTelefoneTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    static ClinicPatientCard Ficha(int id, string nome, bool auto) => new(id, nome, Telefone, null, "Particular", "", true, null, "", [], auto);

    Conversation Conversa() { store.Receive([new Incoming("wamid.f1", "sender", Telefone, "Maria", "Oi", "TEXT", DateTimeOffset.UtcNow)]); return store.List().Single(); }
    PatientIdentity Identidade(params ClinicPatientCard[] fichas) => new(store, new AccessPolicy(workspace, store), new Ponte(fichas));

    [Fact]
    public async Task Ficha_unica_do_telefone_se_vincula_sozinha_com_a_trilha()
    {
        var c = Conversa();
        await Identidade(Ficha(1042, "Maria Fictícia", true)).Candidates("ana", c.Id, null, default);
        var depois = store.Get(c.Id);
        Assert.Equal((1042, "Maria Fictícia"), (depois.PatientId!.Value, depois.PatientName));
        Assert.Contains(depois.Audit, a => a.Actor == "Sistema" && a.Action.StartsWith("Ficha vinculada pelo telefone (única com este número)", StringComparison.Ordinal));
        Assert.True(depois.Version > c.Version);
    }

    [Fact]
    public async Task Duas_fichas_ponte_antiga_ou_busca_por_nome_nao_vinculam()
    {
        var c = Conversa();
        await Identidade(Ficha(1, "Maria A", false), Ficha(2, "Maria B", false)).Candidates("ana", c.Id, null, default);
        await Identidade(Ficha(1, "Maria A", false)).Candidates("ana", c.Id, null, default); // ponte antiga: AutoVincular falso
        await Identidade(Ficha(1, "Maria A", true)).Candidates("ana", c.Id, "Maria", default); // a recepção buscando outra ficha
        Assert.Null(store.Get(c.Id).PatientId);
    }

    [Fact]
    public async Task A_escolha_da_recepcao_nao_e_desfeita()
    {
        var c = Conversa();
        var identidade = Identidade(Ficha(7, "Outra Pessoa", true));
        identidade.Link("ana", c.Id, new PatientLink(5, "Escolhida Pela Recepção"));
        await identidade.Candidates("ana", c.Id, null, default);
        Assert.Equal(5, store.Get(c.Id).PatientId);
        // Desligou de propósito ("Não é esta pessoa"): a regra não vincula de novo.
        identidade.Link("ana", c.Id, new PatientLink(null));
        await identidade.Candidates("ana", c.Id, null, default);
        Assert.Null(store.Get(c.Id).PatientId);
    }

    sealed class Ponte(ClinicPatientCard[] fichas) : IClinicConnector
    {
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision c, CancellationToken ct) => Task.FromResult(new ClinicDecisionResult("ok", "ok"));
        public Task<ClinicPatientCard[]> Patients(ClinicPatientLookup input, CancellationToken ct) => Task.FromResult(fichas);
    }
}
