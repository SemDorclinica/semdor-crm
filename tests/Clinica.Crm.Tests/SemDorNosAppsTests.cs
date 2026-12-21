using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// O @SemDor nos apps (Clinica#307, sem IA desde 17/12/2026): o CRM manda ao sino da Recepção só os
/// avisos "Atenção", com o primeiro nome e o link da conversa. Desligado, não chama a ponte.
/// </summary>
public sealed class SemDorNosAppsTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-apps-" + Guid.NewGuid());
    readonly Store store;
    readonly FakeClinic clinic = new();

    public SemDorNosAppsTests()
    {
        Directory.CreateDirectory(dir);
        store = new(new Settings { Demo = true, SemDorAi = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] });
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    SemDorNosAppsWorker Worker(bool ligado = true, string? tela = "https://crm.exemplo") => new(store, clinic,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SemDorNosAppsWorker.ChaveDeLigar] = ligado ? "true" : null, ["CRM_UI_URL"] = tela,
        }).Build(), NullLogger<SemDorNosAppsWorker>.Instance);

    [Fact]
    public async Task Desligado_nao_manda_avisos()
    {
        Assert.False(await Worker(ligado: false).EnviarAvisosAsync(default));
        Assert.Empty(clinic.Avisos);
    }

    [Fact]
    public void Os_avisos_levam_so_o_atencao_com_o_primeiro_nome_e_o_link()
    {
        var agora = DateTimeOffset.UtcNow;
        ReceptionNotice[] avisos =
        [
            new("semdor:abc", ReceptionNotices.KindSemDor, 0, "Maria José Fictícia", "5522999990001", agora, "", "Sintoma grave", agora, "conv/1"),
            new("not-coming:9", "not-coming", 9, "João", "5522999990002", agora, "Dra.", "Acupuntura", agora, "conv2"),
        ];

        var lista = SemDorNosAppsWorker.Avisos(avisos, "https://crm.exemplo/", agora)!;

        var a = Assert.Single(lista.Alerts);
        Assert.Equal(("semdor:abc", "Maria", "Sintoma grave", "https://crm.exemplo/#inbox/conv%2F1"), (a.Key, a.FirstName, a.Topic, a.Link));
        Assert.Null(SemDorNosAppsWorker.Avisos(avisos, "http://crm.exemplo", agora));
        Assert.Null(SemDorNosAppsWorker.Avisos(avisos, null, agora));
    }

    [Fact]
    public async Task Manda_a_lista_mesmo_vazia_para_o_aviso_resolvido_sumir_la()
    {
        Assert.True(await Worker().EnviarAvisosAsync(default));
        Assert.Empty(Assert.Single(clinic.Avisos).Alerts);
        Assert.False(await Worker(tela: null).EnviarAvisosAsync(default));
    }

    sealed class FakeClinic : IClinicConnector
    {
        public List<SemDorAlerts> Avisos { get; } = [];
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision c, CancellationToken ct) => throw new NotImplementedException();
        public Task<ClinicDecisionResult> SemDorAlerts(SemDorAlerts input, CancellationToken ct) { Avisos.Add(input); return Task.FromResult(new ClinicDecisionResult("recorded", "")); }
    }
}
