using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class AiSuspensionTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-pause-" + Guid.NewGuid());
    Settings Config(bool suspended) => new() { Demo = true, AiSuspended = suspended, Database = Path.Combine(dir, "test.db"),
        Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
    public AiSuspensionTests() => Directory.CreateDirectory(dir);
    [Fact] public void RestartSuspendsExistingSettingsWithoutDeletingKnowledgeOrHistory() {
        var settings = Config(false); var store = new Store(settings); var workspace = new WorkspaceStore(settings);
        var config = store.AiConfiguration(); config.Enabled = true; store.SaveAiConfig(config, "ana", workspace);
        store.SaveLearningConfig(new() { Enabled = true }, "ana", workspace);
        var k = store.SaveKnowledge(new() { Title = "Horário da clínica", Question = "Qual o horário de funcionamento?", Answer = "Consulte o horário publicado pela clínica.", Status = "published" }, "ana", workspace);
        store.Receive([new("incoming", "sender", "5511999990001", "Fictício", "Bom dia", "TEXT", DateTimeOffset.UtcNow)]);
        store = new Store(Config(true));
        Assert.False(store.AiConfiguration().Enabled); Assert.Equal("observer", store.AiConfiguration().Mode);
        Assert.Equal(k.Answer, Assert.Single(store.Knowledge()).Answer); Assert.Equal("published", Assert.Single(store.Knowledge()).Status);
        Assert.Equal("Bom dia", Assert.Single(Assert.Single(store.List()).Messages).Text);
        var v = store.AiConfiguration().Version; store = new Store(Config(true)); Assert.Equal(v, store.AiConfiguration().Version);
        using var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + settings.Database); db.Open();
        using var command = db.CreateCommand(); command.CommandText = "SELECT json_extract(data,'$.Enabled') FROM workspace WHERE kind='ai-learning-config' AND id='main'";
        Assert.Equal(0L, command.ExecuteScalar());
    }
    [Fact] public void SuspensionCannotBeReenabledFromAnyConfigurationAction() {
        var settings = Config(true); var store = new Store(settings); var workspace = new WorkspaceStore(settings);
        var c = store.AiConfiguration(); c.Enabled = true;
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveAiConfig(c, "ana", workspace)).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveLearningConfig(new() { Enabled = true }, "ana", workspace)).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.StartObservation(c.Version, "ana", workspace)).Status);
    }
    [Fact] public async Task SuspensionPreventsSimulationAndConnectionFromReachingProvider() {
        var settings = Config(true); var store = new Store(settings);
        var environment = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["OPENAI_API_KEY"]="fake-test", ["CRM_OLLAMA_URL"]="https://ai.invalid/" }).Build();
        var ai = new ReceptionAi(store, settings, environment, new NoClient());
        Assert.False(ai.Configured); await ai.Connection(default);
        Assert.Equal(409, (await Assert.ThrowsAsync<CrmException>(() => ai.Generate("ana", "Qual o horário?", null, null, default))).Status);
        Assert.Empty(store.AiRuns());
    }
    sealed class NoClient : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new Exception("Provider must not be called"); }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
