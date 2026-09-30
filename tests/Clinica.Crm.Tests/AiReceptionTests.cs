using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class AiReceptionTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "crm-ai-" + Guid.NewGuid());
    private readonly Settings settings;
    private readonly Store store;
    private readonly WorkspaceStore workspace;
    public AiReceptionTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    private AiKnowledge Knowledge(string status = "published") => store.SaveKnowledge(new() {
        Title = "Documentos na consulta", Question = "Quais documentos devo levar?", Answer = "Leve os documentos informados pela recepção ao confirmar a consulta.", Status = status
    }, "ana", workspace);
    private Conversation Conversation(string text = "Quais documentos devo levar?") {
        store.Receive([new(Guid.NewGuid().ToString(), "sender", "5511999990001", "Pessoa fictícia", text, "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single();
    }
    private ReceptionAi Service(Handler? handler = null) {
        var config = new ConfigurationBuilder().AddInMemoryCollection(handler is null ? [] : new Dictionary<string, string?> { ["CRM_OLLAMA_URL"] = "https://ai.internal/", ["CRM_OLLAMA_KEY"] = "fake-test-key" }).Build();
        return new(store, settings, config, new Factory(handler ?? new Handler("{}")));
    }
    private void Enable() { var c = store.AiConfiguration(); c.Enabled = true; store.SaveAiConfig(c, "ana", workspace); }

    [Theory]
    [InlineData("HUMANO")][InlineData("Quero falar com um atendente")][InlineData("Gostaria de falar com a recepção")]
    [InlineData("Não quero robô, quero uma pessoa")][InlineData("Prefiro atendimento humano")]
    public void HumanRequestsAreRecognized(string text) => Assert.True(Store.RequestsHuman(text));
    [Theory]
    [InlineData("Qual o horário da recepção?")][InlineData("Gostaria de saber o horário da recepção")][InlineData("Quero conhecer os serviços da recepção")][InlineData("Não quero falar com humano")][InlineData("Qual a dose do medicamento?")]
    public void GeneralReceptionQuestionsDoNotForceHandoff(string text) => Assert.False(Store.RequestsHuman(text));

    [Fact] public void PatientHandoffCancelsMenuAndSurvivesLaterMessagesUntilClaimed() {
        var f = store.FlowConfig(); f.MenuEnabled = true; store.SaveFlow(f, "ana", workspace);
        var c = Conversation("Olá"); Assert.NotNull(c.Menu); var menu = store.Jobs().Single();
        store.Receive([new("human", "sender", c.Contact, c.Name, "HUMANO", "TEXT", DateTimeOffset.UtcNow)]);
        c = store.Get(c.Id); Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.Menu);
        Assert.Equal("skipped", store.Jobs().Single(j => j.Id == menu.Id).State);
        Assert.Single(store.Jobs().Where(j => j.Kind == "human-ack"));
        store.Receive([new("human", "sender", c.Contact, c.Name, "HUMANO", "TEXT", DateTimeOffset.UtcNow), new("later", "sender", c.Contact, c.Name, "MENU", "TEXT", DateTimeOffset.UtcNow)]);
        c = store.Get(c.Id); Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
        c = store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        Assert.Equal("human", c.AttendanceMode); Assert.NotNull(c.HumanTakenAt);
        Assert.Null(store.TakeFlowJob(store.Jobs().Single(j => j.Kind == "human-ack").Id));
        Assert.Throws<CrmException>(() => store.TakeHuman(c.Id, "bia", c.Version));
    }
    [Fact] public void ClaimBetweenTakingAndReservingMenuPreventsLateAutomaticSend() {
        var f = store.FlowConfig(); f.MenuEnabled = true; store.SaveFlow(f, "ana", workspace);
        var c = Conversation("Olá"); var job = store.TakeFlowJob(store.Jobs().Single().Id)!;
        c = store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        Assert.Throws<CrmException>(() => store.ReserveFlowMessage(job, new() { Text = job.Text }));
        Assert.Single(store.Get(c.Id).Messages);
    }
    [Fact] public void NumberAndNativeMenuButtonCanRequestHumanWithoutLosingExistingDestinations() {
        var f = store.FlowConfig(); f.MenuEnabled = true; f.Options = [new("1", "Recepção", "Recepção", null, "", true)]; store.SaveFlow(f, "ana", workspace);
        var c = Conversation("Olá"); var job = store.Jobs().Single(); store.FinishJob(job.Id, "simulated", "Teste");
        store.Receive([new("choice", "sender", c.Contact, c.Name, "MENU:" + job.Id + ":1", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal("waiting-human", store.Get(c.Id).AttendanceMode); Assert.Empty(store.Jobs().Where(j => j.Kind == "route"));
    }
    [Fact] public void PublishedKnowledgeOnlyAndRevisionConflictsAreEnforced() {
        var draft = Knowledge("draft"); Assert.Empty(ReceptionAi.Retrieve("documentos", store.Knowledge()));
        var stale = JsonSerializer.Deserialize<AiKnowledge>(JsonSerializer.Serialize(draft))!;
        draft.Status = "published"; var published = store.SaveKnowledge(draft, "ana", workspace);
        Assert.Single(ReceptionAi.Retrieve("documentos", store.Knowledge()));
        Assert.Throws<CrmException>(() => store.SaveKnowledge(stale, "ana", workspace));
        published.Status = "archived"; store.SaveKnowledge(published, "ana", workspace); Assert.Empty(ReceptionAi.Retrieve("documentos", store.Knowledge()));
        Assert.Throws<CrmException>(() => store.SaveKnowledge(new(), "bia", workspace));
    }
    [Fact] public async Task DemoUsesPublishedKnowledgeWithoutSendingAndRecordsReview() {
        var k = Knowledge(); var run = await Service().Generate("ana", "Quais documentos devo levar?", null, null, default);
        Assert.True(run.Simulated); Assert.False(run.Handoff); Assert.Equal(k.Answer, run.Answer); Assert.Empty(store.List());
        run = store.ReviewAiRun(run.Id, new(run.Version, "approved", "Conferido"), "ana", workspace);
        Assert.Equal("approved", run.Feedback); Assert.Empty(store.List());
    }
    [Theory][InlineData("Qual medicamento devo tomar?")][InlineData("Qual é o preço da consulta?")][InlineData("Quero um humano")]
    public async Task UnsupportedOrClinicalQuestionsHandOffWithoutInventingAnswers(string question) {
        Knowledge(); var handler = new Handler("invalid"); var run = await Service(handler).Generate("ana", question, null, null, default);
        Assert.True(run.Handoff); Assert.Empty(run.SourceIds); Assert.Equal(0, handler.Calls);
    }
    [Fact] public async Task PausedCopilotBlocksConversationsButAllowsManagerToTest() {
        Knowledge(); var c = Conversation(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var error = await Assert.ThrowsAsync<CrmException>(() => Service().Generate("ana", "documentos", c.Id, c.Version, default)); Assert.Equal(409, error.Status);
        Assert.NotNull(await Service().Generate("ana", "documentos", null, null, default));
        await Assert.ThrowsAsync<CrmException>(() => Service().Generate("bia", "documentos", null, null, default));
    }
    [Fact] public async Task OllamaReceivesOnlyQuestionAndPublishedKnowledgeWithNoToolsOrSender() {
        var k = Knowledge(); Enable(); var c = Conversation(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var handler = new Handler(JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = k.Answer, sourceIds = new[] { k.Id }, handoff = false }) }, prompt_eval_count = 100, eval_count = 20 }));
        var run = await Service(handler).Generate("ana", "documentos", c.Id, c.Version, default);
        Assert.False(run.Simulated); Assert.Equal(100, run.InputTokens); Assert.Equal("Bearer fake-test-key", handler.Authorization);
        Assert.DoesNotContain(c.Contact, handler.Body); Assert.DoesNotContain(c.Name, handler.Body); Assert.DoesNotContain("\"tools\"", handler.Body);
        Assert.Single(store.Get(c.Id).Messages);
        Assert.Equal("https://ai.internal/api/chat", handler.Url);
        using var payload = JsonDocument.Parse(handler.Body);
        Assert.Equal(k.Id, payload.RootElement.GetProperty("format").GetProperty("properties").GetProperty("sourceIds").GetProperty("items").GetProperty("enum").EnumerateArray().Single().GetString());
    }
    [Fact] public async Task InvalidSourcesAreRejectedAndNotStored() {
        Knowledge(); var handler = new Handler("{\"message\":{\"content\":\"{\\\"answer\\\":\\\"Resposta inventada\\\",\\\"sourceIds\\\":[\\\"unknown\\\"],\\\"handoff\\\":false}\"}}");
        var e = await Assert.ThrowsAsync<CrmException>(() => Service(handler).Generate("ana", "documentos", null, null, default));
        Assert.Equal(502, e.Status); Assert.Empty(store.AiRuns());
    }
    [Fact] public async Task SimulatorTransfersWhenTheModelRepeatsItsLastAnswer() {
        var k = Knowledge();
        var handler = new Handler(JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = k.Answer, sourceIds = new[] { k.Id }, handoff = false }) } }));
        var run = await Service(handler).Generate("ana", "E os documentos?", null, null, default, [new("assistant", k.Answer)]);
        Assert.True(run.Handoff); Assert.Contains("Para avançarmos", run.Answer);
    }
    [Fact] public async Task UnrelatedTrainingExamplesDoNotReachTheModel() {
        var k = Knowledge();
        store.SaveTraining(new() { Title = "Exemplo sobre preços", Question = "Quanto custa particular?", ExampleAnswer = "A recepção informa os preços atuais para atendimento particular.", Status = "published" }, "ana", workspace);
        var handler = new Handler(JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = k.Answer, sourceIds = new[] { k.Id }, handoff = false }) } }));
        await Service(handler).Generate("ana", "Quais documentos devo levar?", null, null, default);
        Assert.DoesNotContain("Quanto custa particular?", handler.Body);
    }
    [Theory][InlineData("javascript:alert(1)")][InlineData("https://user:password@example.test/")][InlineData("http://example.test/")]
    public void UnsafeKnowledgeSourceLinksAreRejected(string url) {
        var k = Knowledge(); k.SourceUrl = url;
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveKnowledge(k, "ana", workspace)).Status);
    }
    [Fact] public void PendingKnowledgeMustBeFilledBeforePublication() {
        var k = Knowledge("draft"); k.Answer = "PENDENTE DE CONFIRMAÇÃO DA CLÍNICA. Verificar a informação com a equipe.";
        k = store.SaveKnowledge(k, "ana", workspace); k.Status = "published";
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveKnowledge(k, "ana", workspace)).Status);
        Assert.Empty(ReceptionAi.Retrieve("documentos", store.Knowledge()));
        k.Answer = "Leve os documentos informados pela recepção ao confirmar a consulta.";
        Assert.Equal("published", store.SaveKnowledge(k, "ana", workspace).Status);
    }
    [Fact] public async Task PatientRequestDuringGenerationInvalidatesTheSuggestion() {
        var k = Knowledge(); Enable(); var c = Conversation(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var handler = new Handler(JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = k.Answer, sourceIds = new[] { k.Id }, handoff = false }) } })) {
            DuringRequest = () => store.Receive([new("human-during-generation", "sender", c.Contact, c.Name, "HUMANO", "TEXT", DateTimeOffset.UtcNow)])
        };
        var e = await Assert.ThrowsAsync<CrmException>(() => Service(handler).Generate("ana", "documentos", c.Id, c.Version, default));
        Assert.Equal(409, e.Status); Assert.Empty(store.AiRuns()); Assert.Empty(store.Get(c.Id).Messages.Where(m => m.Direction == "out"));
    }
    [Fact] public async Task KnowledgeUnpublishedDuringGenerationInvalidatesTheSuggestion() {
        var k = Knowledge(); var handler = new Handler(JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = k.Answer, sourceIds = new[] { k.Id }, handoff = false }) } })) {
            DuringRequest = () => { k.Status = "draft"; store.SaveKnowledge(k, "ana", workspace); }
        };
        var e = await Assert.ThrowsAsync<CrmException>(() => Service(handler).Generate("ana", "documentos", null, null, default)); Assert.Equal(409, e.Status); Assert.Empty(store.AiRuns());
    }
    [Fact] public async Task ProviderFailureLeavesHumanConversationAvailable() {
        Knowledge(); Enable(); var c = Conversation(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var e = await Assert.ThrowsAsync<CrmException>(() => Service(new Handler("", HttpStatusCode.ServiceUnavailable)).Generate("ana", "documentos", c.Id, c.Version, default));
        Assert.Equal(503, e.Status); Assert.Equal(c.Version, store.Get(c.Id).Version); Assert.Empty(store.AiRuns());
    }
    [Fact] public async Task NewIncomingAfterGenerationPreventsApprovalOfStaleDraft() {
        Knowledge(); Enable(); var c = Conversation(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var run = await Service().Generate("ana", "documentos", c.Id, c.Version, default);
        Assert.Equal(store.Get(c.Id).Version, run.ConversationVersion);
        store.Receive([new("new-question", "sender", c.Contact, c.Name, "Quero outra orientação", "TEXT", DateTimeOffset.UtcNow)]);
        var e = Assert.Throws<CrmException>(() => store.ReviewAiRun(run.Id, new(run.Version, "approved", ""), "ana", workspace));
        Assert.Equal(409, e.Status); Assert.Equal("pending", store.AiRuns().Single().Feedback);
    }
    [Fact] public async Task NativeHumanChoiceIsIdempotentAndPatientButtonPreservesHumanOwner() {
        var c = Conversation(); c = store.TakeHuman(c.Id, "ana", c.Version);
        var input = new Reply(c.Version, Guid.NewGuid().ToString(), "Escolha atendimento humano", HumanChoice: true);
        var rich = new RichMessaging(settings, new HttpClient()); var prepared = await rich.Prepare(c, "ana", input, null!);
        var reservation = store.Reserve(c.Id, "ana", input, prepared); Assert.True(reservation.Created);
        Assert.Equal("HUMAN:" + c.Id, reservation.Message.Interactive!.Choices.Single().Id);
        store.Complete(c.Id, input.Id, new("simulated"));
        Assert.False(store.Reserve(c.Id, "ana", input, prepared).Created);
        Assert.Throws<CrmException>(() => store.Reserve(c.Id, "ana", input with { HumanChoice = false }, prepared));
        store.Receive([new("native-button", "sender", c.Contact, c.Name, "HUMAN:" + c.Id, "TEXT", DateTimeOffset.UtcNow, DisplayText: "Falar com atendente")]);
        c = store.Get(c.Id); Assert.Equal("ana", c.AgentId); Assert.Equal("human", c.AttendanceMode); Assert.NotNull(c.HumanRequestedAt);
    }
    private sealed class Factory(Handler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    private sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler {
        public string Body = "", Authorization = "", Url = ""; public int Calls; public Action? DuringRequest;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Calls++; Url = request.RequestUri!.ToString(); Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct); Authorization = request.Headers.Authorization?.ToString() ?? "";
            DuringRequest?.Invoke(); return new(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
