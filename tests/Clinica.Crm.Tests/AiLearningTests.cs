using System.Text.Json;
using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class AiLearningTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-learning-" + Guid.NewGuid().ToString("N"));
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public AiLearningTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    void Enable() => store.SaveLearningConfig(new() { Enabled = true }, "ana", workspace);
    AiLearningPreview[] Candidates(string actor = "ana") => JsonSerializer.SerializeToElement(store.LearningState(actor, workspace)).GetProperty("candidates").Deserialize<AiLearningPreview[]>()!;
    (Conversation C, string MessageId) Send(string question = "Qual o site oficial?", string answer = "O site oficial é https://clinicasemdormacae.com.br/", string status = "simulated") {
        store.Receive([new(Guid.NewGuid().ToString(), "sender", "5511999990001", "Pessoa Fictícia", question, "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.TakeHuman(store.List().Single().Id, "ana", store.List().Single().Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), answer);
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new(status));
        return (store.Get(c.Id), reply.Id);
    }
    static AiKnowledge General(string status = "published") => new() { Title = "Site oficial", Question = "Qual o site oficial?", Answer = "O site oficial é https://clinicasemdormacae.com.br/", Status = status };

    [Fact] public void CollectionIsOptInAndDoesNotPublishOrInvalidateTests() {
        Send(); Assert.Empty(Candidates()); Enable(); var before = store.AiFingerprint(store.AiConfiguration());
        var sent = Send(); var candidate = Assert.Single(Candidates());
        Assert.Equal("pending", candidate.Status); Assert.True(candidate.Available); Assert.Empty(store.Knowledge());
        Assert.Equal(before, store.AiFingerprint(store.AiConfiguration()));
        store.Complete(sent.C.Id, sent.MessageId, new("simulated"));
        store.Receipts([new(sent.MessageId, "delivered"), new(sent.MessageId, "seen")]);
        Assert.Single(Candidates());
        Assert.True(JsonSerializer.SerializeToElement(new Store(settings).LearningState("ana", workspace)).GetProperty("config").Deserialize<AiLearningConfig>()!.Enabled);
    }
    [Theory][InlineData("failed")][InlineData("uncertain")]
    public void UnsuccessfulOrUncertainSendsDoNotTeach(string status) { Enable(); Send(status: status); Assert.Empty(Candidates()); }
    [Fact] public void LateReceiptsDoNotCollectAnswersSentBeforeActivation() {
        var sent = Send(status: "accepted"); Enable();
        store.Receipts([new(sent.MessageId, "delivered")]); Assert.Empty(Candidates());
    }
    [Theory][InlineData("Qual dose devo tomar?", "Converse com a equipe antes de usar medicamento.")]
    [InlineData("Quantas horas de jejum para BSV?", "A equipe precisa confirmar o preparo individual.")]
    [InlineData("Quero falar com humano", "A recepção continuará o atendimento por aqui.")]
    public void ClinicalAndHandoffAnswersDoNotBecomeGeneralLearning(string question, string answer) {
        Enable(); Send(question, answer); Assert.Empty(Candidates());
    }
    [Fact] public void ReviewRequiresGeneralInformationAndProtectsPersonalData() {
        Enable(); Send("Sou Pessoa Fictícia, meu CPF é 123.456.789-01. Qual o site?", "Pessoa Fictícia, o site é https://clinicasemdormacae.com.br/");
        var item = Assert.Single(Candidates()); Assert.DoesNotContain("123.456", item.Question); Assert.DoesNotContain("Pessoa Fictícia", item.Answer);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, General(), false), "ana", workspace)).Status);
        var personal = General(); personal.Answer = "Pessoa Fictícia, confira o site oficial na próxima visita.";
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, personal, true), "ana", workspace)).Status);
        var namedTitle = General(); namedTitle.Title = "Orientação para Pessoa Fictícia";
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, namedTitle, true), "ana", workspace)).Status);
        var masked = General(); masked.Question = item.Question;
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, masked, true), "ana", workspace)).Status);
        Assert.Empty(store.Knowledge());
    }
    [Fact] public async Task ReviewedLearningAnswersFutureQuestionsAndCannotBeAppliedTwice() {
        Enable(); Send(); var item = Assert.Single(Candidates()); var before = store.AiFingerprint(store.AiConfiguration());
        var learned = store.ReviewLearning(item.Id, new(item.Version, General(), true), "ana", workspace);
        Assert.NotEqual(before, store.AiFingerprint(store.AiConfiguration()));
        Assert.Equal("reviewed", Assert.Single(Candidates()).Status);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, General(), true), "ana", workspace)).Status);
        var ai = new ReceptionAi(store, settings, new ConfigurationBuilder().Build(), null!);
        var run = await ai.Generate("ana", "Qual o site oficial?", null, null, default);
        Assert.False(run.Handoff); Assert.Equal(learned.Answer, run.Answer); Assert.Single(run.SourceIds);
        Send(); var another = Candidates().Single(x => x.Status == "pending");
        Assert.Equal(learned.Id, store.ReviewLearning(another.Id, new(another.Version, General(), true), "ana", workspace).Id);
        Assert.Single(store.Knowledge());
    }
    [Fact] public void DraftLearningIsNotRetrievedAndDismissalPreservesConversation() {
        Enable(); var sent = Send(); var item = Assert.Single(Candidates()); var before = store.AiFingerprint(store.AiConfiguration());
        store.ReviewLearning(item.Id, new(item.Version, General("draft"), true), "ana", workspace);
        Assert.Empty(ReceptionAi.Retrieve("site", store.Knowledge())); Assert.Equal(before, store.AiFingerprint(store.AiConfiguration()));
        Send(); item = Candidates().Single(x => x.Status == "pending");
        var count = store.Get(sent.C.Id).Messages.Count; store.DismissLearning(item.Id, new(item.Version), "ana", workspace);
        Assert.Equal(count, store.Get(sent.C.Id).Messages.Count); Assert.Empty(Candidates().Where(x => x.Status == "pending"));
    }
    [Fact] public void LateDeliveryFailureAndUnauthorizedReviewAreRejected() {
        Enable(); var sent = Send(status: "accepted"); var item = Assert.Single(Candidates());
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.LearningState("bia", workspace)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, General(), true), "bia", workspace)).Status);
        store.Receipts([new(sent.MessageId, "failed")]); Assert.False(Assert.Single(Candidates()).Available);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, General(), true), "ana", workspace)).Status);
    }
    [Fact] public void EquivalentPendingAnswersAreGroupedAndReceiptReplaysDoNotIncreaseOccurrences() {
        Enable(); var first = Send(); var original = Assert.Single(Candidates()); var second = Send();
        var grouped = Assert.Single(Candidates()); Assert.Equal(original.Id, grouped.Id); Assert.Equal(2, grouped.Occurrences);
        Assert.True(grouped.Version > original.Version); Assert.Equal("pending", grouped.Status);
        store.Complete(second.C.Id, second.MessageId, new("simulated"));
        store.Receipts([new(first.MessageId, "delivered"), new(second.MessageId, "seen")]);
        Assert.Equal(2, Assert.Single(Candidates()).Occurrences);
        var restored = JsonSerializer.SerializeToElement(new Store(settings).LearningState("ana", workspace)).GetProperty("candidates").Deserialize<AiLearningPreview[]>()!;
        Assert.Equal(2, Assert.Single(restored).Occurrences); Assert.Empty(store.Knowledge());
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReviewLearning(original.Id, new(original.Version, General("draft"), true), "ana", workspace)).Status);
    }
    [Fact] public void OnlyEquivalentQuestionsAndAnswersAreGrouped() {
        Enable(); Send(); Send(answer: "O canal oficial pode ser consultado diretamente com a recepção.");
        Send(question: "Como confirmar o endereço oficial?");
        Assert.Equal(3, Candidates().Length); Assert.All(Candidates(), item => Assert.Equal(1, item.Occurrences));
    }
    [Fact] public void FullQueuePreservesReferencesAndPromotesWaitingItemsAfterReviewOrDismissal() {
        Enable();
        for (var i = 0; i < 202; i++) {
            var suffix = "" + (char)('a' + i / 26) + (char)('a' + i % 26);
            Send("Qual o site oficial para o setor " + suffix + "?", "O site oficial é https://clinicasemdormacae.com.br/" + suffix);
        }
        var state = JsonSerializer.SerializeToElement(store.LearningState("ana", workspace));
        Assert.Equal(200, state.GetProperty("counts").GetProperty("Pending").GetInt32());
        Assert.Equal(2, state.GetProperty("counts").GetProperty("Queued").GetInt32());
        Assert.Equal(200, Candidates().Length);
        var item = Candidates()[0]; store.DismissLearning(item.Id, new(item.Version), "ana", workspace);
        Assert.Equal(200, Candidates().Count(x => x.Status == "pending"));
        Assert.Contains(Candidates(), x => x.Question.EndsWith("setor hs?"));
        item = Candidates().First(x => x.Status == "pending");
        store.ReviewLearning(item.Id, new(item.Version, General("draft"), true), "ana", workspace);
        state = JsonSerializer.SerializeToElement(new Store(settings).LearningState("ana", workspace));
        Assert.Equal(200, state.GetProperty("counts").GetProperty("Pending").GetInt32());
        Assert.Equal(0, state.GetProperty("counts").GetProperty("Queued").GetInt32());
        Assert.Contains(Candidates(), x => x.Question.EndsWith("setor ht?"));
        Assert.Empty(ReceptionAi.Retrieve("site", store.Knowledge()));
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
