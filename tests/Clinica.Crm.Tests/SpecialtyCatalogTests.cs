using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class SpecialtyCatalogTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-catalog-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    public SpecialtyCatalogTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    [Fact] public void RenameKeepsCodesAssignmentsAndProviderActivityAcrossSync()
    {
        var flow = store.ReceptionPreset(0, "ana", workspace);
        var version = flow.Version;
        var renamed = store.SaveSpecialty(new(0, "ClinicaDaDor", "Tratamento da dor"), "ana", workspace);
        Assert.Equal("ClinicaDaDor", renamed.EditedCode);
        Assert.Equal("Tratamento da dor", new Store(settings).Specialties().Single(x => x.Code == renamed.EditedCode).Name);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [new("ClinicaDaDor", "Nome do sistema da clínica", false)], []));
        var item = store.Specialties().Single(); Assert.False(item.Active); Assert.Equal("Tratamento da dor", item.Name);
        Assert.Equal(version, store.FlowConfig().Version); Assert.Equal(flow.Options, store.FlowConfig().Options);
    }
    [Fact] public void CreatedSpecialtySurvivesSyncAndCanBeUsedInTheFlow()
    {
        var created = store.SaveSpecialty(new(0, null, "Psicologia"), "ana", workspace);
        Assert.StartsWith("local-", created.EditedCode);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [new("external", "Outra especialidade")], []));
        Assert.Equal("Psicologia", store.Specialties().Single(x => x.Code == created.EditedCode).Name);
        var flow = store.FlowConfig(); flow.Options = [new("1", "Conversar sobre Psicologia", "Recepção", "ana", created.EditedCode, true, CoverAgentIds: ["bia"])];
        var saved = store.SaveFlow(flow, "ana", workspace);
        Assert.Equal(created.EditedCode, saved.Options[0].SpecialtyCode); Assert.Equal("ana", saved.Options[0].AgentId); Assert.Equal(["bia"], saved.Options[0].CoverAgentIds);
        store.SaveSpecialty(new(1, created.EditedCode, "Psicologia clínica"), "ana", workspace);
        Assert.Equal("Conversar sobre Psicologia", store.FlowConfig().Options[0].Label);
    }
    [Theory] [InlineData("")] [InlineData("  ")] [InlineData("Psiquiátria")] [InlineData("Psiquiatria\n")]
    public void InvalidOrDuplicateNameCannotOverwriteCatalog(string name)
    {
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveSpecialty(new(0, null, name), "ana", workspace)).Status);
        Assert.Equal(0, store.SpecialtyCatalog().Version);
    }
    [Fact] public void ManagerAndVersionAreRequiredAndUnknownCodesCannotBeCreatedByRename()
    {
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.SaveSpecialty(new(0, null, "Psicologia"), "bia", workspace)).Status);
        store.SaveSpecialty(new(0, null, "Psicologia"), "ana", workspace);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveSpecialty(new(0, "Acupuntura", "Acupuntura clínica"), "ana", workspace)).Status);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveSpecialty(new(1, "unknown", "Outra"), "ana", workspace)).Status);
        Assert.Equal(1, store.SpecialtyCatalog().Version);
    }
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var resolved = Path.GetFullPath(dir);
        if (resolved.StartsWith(Path.Combine(Path.GetTempPath(), "crm-catalog-"), StringComparison.OrdinalIgnoreCase)) Directory.Delete(resolved, true);
    }
}
