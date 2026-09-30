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
    Conversation ReceiveQuestion(string id, string question, DateTimeOffset? at = null) {
        store.Receive([new(id, "sender", "5511999990001", "Pessoa Fictícia", question, "TEXT", at ?? DateTimeOffset.UtcNow)]);
        return store.List().Single();
    }
    string Answer(Conversation c, string text, string status = "simulated", string? replyToId = null) {
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), text, ReplyToId: replyToId);
        store.Reserve(c.Id, "ana", reply, new Message { Text = text, ReplyToId = replyToId });
        store.Complete(c.Id, reply.Id, new(status)); return reply.Id;
    }
    Conversation CloseAndReopen(Conversation c, bool legacy) {
        c = legacy ? store.Change(c.Id, "ana", "close", new(c.Version, null, null))
            : store.CloseService(c.Id, "ana", new(c.Version, "information", "Orientação prestada pela recepção."));
        return store.Change(c.Id, "ana", "reopen", new(c.Version, null, null));
    }
    [Theory][InlineData(false, false)][InlineData(false, true)][InlineData(true, false)][InlineData(true, true)]
    public void ReopenedFollowupDoesNotTeachAnAnswerToThePreviousServiceQuestion(bool legacy, bool explicitReply) {
        Enable(); var c = ReceiveQuestion("old-question", "Como consultar os horários?");
        c = store.TakeHuman(c.Id, "ana", c.Version); c = CloseAndReopen(c, legacy);
        Answer(c, "A recepção está aguardando seu retorno por aqui.", replyToId: explicitReply ? "old-question" : null);
        Assert.Empty(Candidates()); Assert.Empty(store.Knowledge());
    }
    [Fact] public void NewQuestionAfterReopeningProducesLearningFromTheNewServiceOnly() {
        Enable(); var c = ReceiveQuestion("old-question", "Como consultar os horários?");
        c = store.TakeHuman(c.Id, "ana", c.Version); CloseAndReopen(c, false);
        c = ReceiveQuestion("new-question", "Qual é o site oficial da clínica?");
        Answer(c, "O site oficial é https://clinicasemdormacae.com.br/");
        Assert.Equal("Qual é o site oficial da clínica?", Assert.Single(Candidates()).Question);
    }
    [Fact] public void DelayedDeliveryUsesTheCycleAtSendTimeAndNotTheCurrentCycle() {
        Enable(); var c = ReceiveQuestion("old-question", "Como consultar os horários?");
        c = store.TakeHuman(c.Id, "ana", c.Version);
        var messageId = Answer(c, "A recepção consulta os horários disponíveis com você.", "uncertain");
        Assert.Empty(Candidates()); CloseAndReopen(store.Get(c.Id), false);
        ReceiveQuestion("new-question", "Qual é o site oficial da clínica?");
        store.Receipts([new(messageId, "delivered")]);
        Assert.Equal("Como consultar os horários?", Assert.Single(Candidates()).Question);
        store.Receipts([new(messageId, "seen")]); Assert.Equal(1, Assert.Single(Candidates()).Occurrences);
    }
    [Fact] public void DelayedIncomingMessagesDoNotReplaceTheLatestQuestionChronologically() {
        Enable(); var now = DateTimeOffset.UtcNow;
        ReceiveQuestion("new-question", "Qual é o site oficial da clínica?", now.AddMinutes(-1));
        var c = ReceiveQuestion("delayed-question", "Como consultar os horários?", now.AddMinutes(-2));
        c = store.TakeHuman(c.Id, "ana", c.Version);
        Answer(c, "O site oficial é https://clinicasemdormacae.com.br/");
        Assert.Equal("Qual é o site oficial da clínica?", Assert.Single(Candidates()).Question);
    }
    [Fact] public void AQuestionDatedAfterTheAnswerCannotTeachEvenWithAnExplicitReference() {
        Enable(); var c = ReceiveQuestion("future-question", "Qual é o site oficial da clínica?", DateTimeOffset.UtcNow.AddMinutes(1));
        c = store.TakeHuman(c.Id, "ana", c.Version);
        Answer(c, "O site oficial é https://clinicasemdormacae.com.br/", replyToId: "future-question");
        Assert.Empty(Candidates());
    }
    [Fact] public void ExplicitReplyWithinTheSameServiceKeepsItsQuestionInsteadOfTheLatestOne() {
        Enable(); var now = DateTimeOffset.UtcNow;
        ReceiveQuestion("site-question", "Qual é o site oficial da clínica?", now.AddMinutes(-2));
        var c = ReceiveQuestion("hours-question", "Como consultar os horários?", now.AddMinutes(-1));
        c = store.TakeHuman(c.Id, "ana", c.Version);
        Answer(c, "O site oficial é https://clinicasemdormacae.com.br/", replyToId: "site-question");
        Assert.Equal("Qual é o site oficial da clínica?", Assert.Single(Candidates()).Question);
    }
    [Fact] public void LegacyCandidateFromAnotherServiceIsUnavailableAndCannotBeReviewed() {
        Enable(); var c = ReceiveQuestion("old-question", "Como consultar os horários?");
        c = store.TakeHuman(c.Id, "ana", c.Version); c = CloseAndReopen(c, false);
        var answerId = Answer(c, "A recepção está aguardando seu retorno por aqui.");
        // Represent a proposal already stored by the earlier version, without altering its source messages.
        var legacy = new AiLearningCandidate { Id = "legacy-proposal", Version = 1, ConversationId = c.Id,
            QuestionMessageId = "old-question", AnswerMessageId = answerId, AgentId = "ana", UpdatedAt = DateTimeOffset.UtcNow };
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + settings.Database)) {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO workspace(kind,id,data) VALUES('ai-learning',$id,$data)";
            command.Parameters.AddWithValue("$id", legacy.Id); command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(legacy));
            command.ExecuteNonQuery();
        }
        var item = Assert.Single(Candidates()); Assert.False(item.Available);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReviewLearning(item.Id, new(item.Version, General("draft"), true), "ana", workspace)).Status);
        Assert.Empty(store.Knowledge()); Assert.Equal(2, store.Get(c.Id).Messages.Count);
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
