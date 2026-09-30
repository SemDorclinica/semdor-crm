using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class JadeObserverTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "jade-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public JadeObserverTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    static AiKnowledge Knowledge(string status = "published") => new() { Title = "Orientação antiga", Question = "Como consultar horários?", Answer = "Uma resposta anterior que deve sair de uso.", Status = status };
    void Observe() => store.StartObservation(store.AiConfiguration().Version, "ana", workspace);
    [Fact] public void WithdrawalIsAtomicVersionedAndKeepsAuditableHistory() {
        var k = store.SaveKnowledge(Knowledge(), "ana", workspace);
        store.SaveTraining(new() { Title = "Exemplo antigo", Question = "Oi", ExampleAnswer = "Olá, uma resposta antiga.", Status = "published" }, "ana", workspace);
        Observe();
        Assert.Equal("observer", store.AiConfiguration().Mode); Assert.Equal("Jade", store.AiConfiguration().AssistantName);
        Assert.All(store.Knowledge(), x => Assert.Equal("archived", x.Status)); Assert.All(store.TrainingCases(), x => Assert.Equal("archived", x.Status));
        Assert.Empty(ReceptionAi.Retrieve(k.Question, store.Knowledge())); Assert.False(store.AiReadiness().Ready);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.StartObservation(0, "ana", workspace)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.StartObservation(store.AiConfiguration().Version, "bia", workspace)).Status);
    }
    [Fact] public async Task ObserverNeverGeneratesEvenWhenAnOldPublishedSourceExists() {
        store.SaveKnowledge(Knowledge(), "ana", workspace);
        var c = store.AiConfiguration(); c.Mode = "observer"; c.Enabled = true; store.SaveAiConfig(c, "ana", workspace);
        var ai = new ReceptionAi(store, settings, new ConfigurationBuilder().Build(), new NoHttp());
        Assert.Equal(409, (await Assert.ThrowsAsync<CrmException>(() => ai.Generate("ana", "Como consultar horários?", null, null, default))).Status);
        Assert.Empty(store.AiRuns());
        store.Receive([new("incoming", "sender", "5511999990001", "Pessoa fictícia", "Como consultar horários?", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Empty(store.AiJobs()); Assert.Empty(store.Jobs());
    }
    [Fact] public void HumanRepliesStillProduceReviewableDraftsButCannotBecomePatientAnswers() {
        Observe();
        store.Receive([new("incoming", "sender", "5511999990001", "Pessoa fictícia", "Como consultar horários?", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "A recepção consulta os horários e confirma com você.");
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new("simulated"));
        var item = JsonSerializer.SerializeToElement(store.LearningState("ana", workspace)).GetProperty("candidates").Deserialize<AiLearningPreview[]>()!.Single();
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, Knowledge(), true), "ana", workspace)).Status);
        Assert.Equal("pending", JsonSerializer.SerializeToElement(store.LearningState("ana", workspace)).GetProperty("candidates")[0].GetProperty("Status").GetString());
        var draft = store.ReviewLearning(item.Id, new(item.Version, Knowledge("draft"), true), "ana", workspace);
        Assert.Equal("draft", draft.Status); Assert.Empty(ReceptionAi.Retrieve(draft.Question, store.Knowledge()));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveTraining(new() { Title = "Exemplo", Question = "Oi", ExampleAnswer = "Uma resposta para revisão.", Status = "published" }, "ana", workspace)).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReturnToAi(c.Id, "ana", store.Get(c.Id).Version, workspace)).Status);
    }
    sealed class NoHttp : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new Xunit.Sdk.XunitException("Observer attempted an external model call."); }
    [Fact] public void ObserverRejectsPublishedReviewEvenWhenAnEquivalentPublishedItemAlreadyExists() {
        store.SaveKnowledge(Knowledge(), "ana", workspace);
        var config = store.AiConfiguration(); config.Mode = "observer"; config.Enabled = true; store.SaveAiConfig(config, "ana", workspace);
        store.SaveLearningConfig(new() { Enabled = true }, "ana", workspace);
        store.Receive([new("incoming", "sender", "5511999990001", "Pessoa fictícia", "Como consultar horários?", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "A recepção consulta os horários e confirma com você.");
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new("simulated"));
        var item = JsonSerializer.SerializeToElement(store.LearningState("ana", workspace)).GetProperty("candidates").Deserialize<AiLearningPreview[]>()!.Single();
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, Knowledge(), true), "ana", workspace)).Status);
        Assert.Equal("pending", JsonSerializer.SerializeToElement(store.LearningState("ana", workspace)).GetProperty("candidates")[0].GetProperty("Status").GetString());
    }
    [Fact] public void LearningSkipsMenuPayloadsAndKeepsThePatientsOriginalQuestion() {
        Observe(); store.ReceptionPreset(0, "ana", workspace);
        store.Receive([new("question", "sender", "5511999990001", "Pessoa fictícia", "Como consultar horários?", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single();
        store.Receive([new("choice", "sender", c.Contact, c.Name, "MENU:outro:1", "TEXT", DateTimeOffset.UtcNow)]);
        c = store.Get(c.Id); c = store.TakeHuman(c.Id, "ana", c.Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "A recepção verifica os horários disponíveis com você.");
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new("simulated"));
        var candidate = JsonSerializer.SerializeToElement(store.LearningState("ana", workspace)).GetProperty("candidates").Deserialize<AiLearningPreview[]>()!.Single();
        Assert.Equal("Como consultar horários?", candidate.Question);
    }
    [Fact] public void ExplicitEmergencyBypassesMenuEvenWithoutHumanKeywordWhileJadeObserves() {
        Observe(); store.ReceptionPreset(0, "ana", workspace);
        var input = new Incoming("question", "sender", "5511999990001", "Pessoa fictícia", "Estou com dor no peito", "TEXT", DateTimeOffset.UtcNow);
        store.Receive([input, input]); var c = store.List().Single();
        Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.Menu); Assert.Empty(store.AiJobs());
        var ack = Assert.Single(store.Jobs()); Assert.Equal("human-ack", ack.Kind); Assert.Contains("SAMU 192", ack.Text);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
