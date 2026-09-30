using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class RecoveryGuardTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-recovery-" + Guid.NewGuid());
    public RecoveryGuardTests() { Directory.CreateDirectory(dir); }
    [Fact] public void RestoredDataCannotStartARealPilotBeforeReconciliation() {
        File.WriteAllText(Path.Combine(dir, RecoveryGuard.Marker), "{\"requiresReconciliation\":true}");
        Assert.Throws<InvalidOperationException>(() => RecoveryGuard.ValidateStartup(new() { Database = Path.Combine(dir, "crm.db") }));
    }
    [Fact] public void MalformedMarkerStillPreventsStartingARealPilot() {
        File.WriteAllText(Path.Combine(dir, RecoveryGuard.Marker), "unfinished");
        Assert.Throws<InvalidOperationException>(() => RecoveryGuard.ValidateStartup(new() { Database = Path.Combine(dir, "crm.db") }));
    }
    [Fact] public void DemonstrationCanInspectAnIsolatedRestoreWithoutRealSending() {
        File.WriteAllText(Path.Combine(dir, RecoveryGuard.Marker), "{\"requiresReconciliation\":true}");
        RecoveryGuard.ValidateStartup(new() { Demo = true, Database = Path.Combine(dir, "crm.db") });
        Assert.True(File.Exists(Path.Combine(dir, RecoveryGuard.Marker)));
    }
    [Fact] public void AnExistingInstallationWithoutRecoveryMarkerKeepsItsNormalStartup() {
        RecoveryGuard.ValidateStartup(new() { Database = Path.Combine(dir, "crm.db") });
    }
    [Theory][InlineData("CRM_CLINIC_URL")][InlineData("CRM_OLLAMA_URL")][InlineData("OPENAI_API_KEY")]
    public void AnIsolatedRestoreCannotStartWithAClinicOrModelConnection(string key) {
        File.WriteAllText(Path.Combine(dir, RecoveryGuard.Marker), "{}");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = "http://localhost:1234" }).Build();
        Assert.Throws<InvalidOperationException>(() => RecoveryGuard.ValidateStartup(new() { Demo = true, Database = Path.Combine(dir, "crm.db") }, config));
    }
    public void Dispose() { Directory.Delete(dir, true); }
}
