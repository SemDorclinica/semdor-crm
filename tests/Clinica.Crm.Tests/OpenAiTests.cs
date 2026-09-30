using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class OpenAiTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-openai-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    readonly AiKnowledge knowledge;
    public OpenAiTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
        var config = store.AiConfiguration(); config.Provider = "openai"; config.Model = "gpt-6-luna";
        store.SaveAiConfig(config, "ana", workspace);
        knowledge = store.SaveKnowledge(new() { Title = "Documentos fictícios", Question = "Quais documentos levar?", Answer = "Para o teste fictício, leve um documento com foto.", Status = "published" }, "ana", workspace);
    }
    ReceptionAi Service(Handler handler, string? key = "fake-key", string limit = "2") => new(store, settings,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["OPENAI_API_KEY"] = key, ["CRM_OPENAI_DAILY_REQUEST_LIMIT"] = limit }).Build(), new Factory(handler));
    Task<AiRun> Generate(ReceptionAi ai, string question = "Quais documentos levar?") => ai.Generate("ana", question, null, null, default);
    string Response(string status = "completed", string? source = null, string? answer = null, bool refusal = false, string kind = "answer", bool noSources = false) => JsonSerializer.Serialize(new {
        status, usage = new { input_tokens = 1000, output_tokens = 100, input_tokens_details = new { cached_tokens = 200 } },
        output = new[] { new { type = "message", content = new[] { new { type = refusal ? "refusal" : "output_text", text = JsonSerializer.Serialize(new { answer = answer ?? knowledge.Answer, sourceIds = noSources ? Array.Empty<string>() : new[] { source ?? knowledge.Id }, handoff = false, kind }) } } } }
    });
    [Fact] public async Task LunaUsesResponsesWithReadOnlyKnowledgeToolAndRecordsMeasuredUsage() {
        var handler = new Handler(Response()); var run = await Generate(Service(handler));
        Assert.Equal("https://api.openai.com/v1/responses", handler.Url);
        Assert.Equal("Bearer fake-key", handler.Authorization);
        using var body = JsonDocument.Parse(handler.Body); var root = body.RootElement;
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.Equal("none", root.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal(800, root.GetProperty("max_output_tokens").GetInt32());
        Assert.True(root.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
        Assert.Equal("read_knowledge", root.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.False(root.GetProperty("parallel_tool_calls").GetBoolean());
        Assert.DoesNotContain("fake-key", handler.Body);
        Assert.False(run.Simulated); Assert.True(run.ModelCalled); Assert.Equal("openai", run.Provider);
        Assert.Equal(1000, run.InputTokens); Assert.Equal(200, run.CachedInputTokens); Assert.Equal(100, run.OutputTokens);
        Assert.Equal(0.000132m, run.EstimatedCostUsd); Assert.Single(run.SourceIds); Assert.Empty(store.List());
    }
    [Theory][InlineData("incomplete", false)][InlineData("completed", true)]
    public async Task PartialAndRefusedResponsesAreNeverSaved(string status, bool refusal) {
        var error = await Assert.ThrowsAsync<CrmException>(() => Generate(Service(new(Response(status, refusal: refusal)))));
        Assert.Equal(502, error.Status); Assert.Empty(store.AiRuns());
    }
    [Theory][InlineData("foreign", null)][InlineData(null, "Agendei sua consulta para amanhã.")]
    public async Task ForeignSourcesAndInventedActionsAreRejected(string? source, string? answer) {
        Assert.Equal(502, (await Assert.ThrowsAsync<CrmException>(() => Generate(Service(new(Response(source: source, answer: answer)))))).Status);
        Assert.Empty(store.AiRuns());
    }
    [Theory][InlineData(401,503)][InlineData(403,503)][InlineData(404,503)][InlineData(429,429)][InlineData(500,503)]
    public async Task ProviderErrorsDoNotLeakBodies(int status, int expected) {
        var error = await Assert.ThrowsAsync<CrmException>(() => Generate(Service(new("secret-provider-body", (HttpStatusCode)status))));
        Assert.Equal(expected, error.Status); Assert.DoesNotContain("secret", error.Message); Assert.Empty(store.AiRuns());
    }
    [Fact] public async Task MissingKeyNeverFallsBackToSimulator() {
        var handler = new Handler(Response());
        Assert.Equal(503, (await Assert.ThrowsAsync<CrmException>(() => Generate(Service(handler, key: null)))).Status);
        Assert.Equal(0, handler.Calls);
    }
    [Theory][InlineData("insufficient_quota", "current quota", "créditos")][InlineData("rate_limit_exceeded", "Please try again", "temporário")][InlineData("rate_limit_exceeded", "Request too large", "excedeu")]
    public async Task QuotaAndRateLimitsHaveDistinctSafeMessages(string code, string message, string expected) {
        var payload = JsonSerializer.Serialize(new { error = new { code, message = message + " private-provider-value" } });
        var error = await Assert.ThrowsAsync<CrmException>(() => Generate(Service(new(payload, HttpStatusCode.TooManyRequests))));
        Assert.Contains(expected, error.Message); Assert.DoesNotContain("private-provider-value", error.Message);
        Assert.Equal(error.Message, store.OpenAiUsage().LastLimitMessage);
    }
    [Fact] public async Task RateLimitRetryHintIsSanitizedAndSuccessClearsNotice() {
        var payload = JsonSerializer.Serialize(new { error = new { code = "rate_limit_exceeded", message = "Try again in 6h39m36s. secret-project-details" } });
        var error = await Assert.ThrowsAsync<CrmException>(() => Generate(Service(new(payload, HttpStatusCode.TooManyRequests))));
        Assert.Contains("6h39m36s", error.Message); Assert.DoesNotContain("secret", error.Message);
        await Generate(Service(new(Response()))); Assert.Empty(store.OpenAiUsage().LastLimitMessage);
    }
    [Fact] public async Task DailyAttemptLimitSurvivesServiceRestartAndIncludesFailures() {
        var handler = new Handler("{}", HttpStatusCode.TooManyRequests);
        await Assert.ThrowsAsync<CrmException>(() => Generate(Service(handler, limit: "1")));
        var error = await Assert.ThrowsAsync<CrmException>(() => Generate(Service(handler, limit: "1")));
        Assert.Contains("diário", error.Message); Assert.Equal(1, handler.Calls);
    }
    [Theory][InlineData("Quero falar com humano")][InlineData("Qual medicamento devo tomar?")]
    public async Task ClinicalAndHumanRequestsDoNotCallApi(string question) {
        var handler = new Handler("invalid"); var run = await Generate(Service(handler), question);
        Assert.True(run.Handoff); Assert.False(run.ModelCalled); Assert.Equal(0, handler.Calls);
    }
    [Fact] public void SwitchingProviderInvalidatesTrainingFingerprint() {
        var c = store.AiConfiguration(); var fingerprint = store.AiFingerprint(c); c.Provider = "ollama";
        Assert.NotEqual(fingerprint, store.AiFingerprint(c));
    }
    string Tool(string? id = null, string name = "read_knowledge") => JsonSerializer.Serialize(new {
        status = "completed", usage = new { input_tokens = 1000, output_tokens = 100 },
        output = new[] { new { type = "function_call", name, call_id = "call_test", arguments = JsonSerializer.Serialize(new { ids = new[] { id ?? knowledge.Id } }) } }
    });
    [Fact] public async Task NoKeywordMatchCanAskUsefulClarificationWithoutHandoff() {
        var handler = new Handler(Response(answer: "Qual especialidade você procura?", kind: "clarify", noSources: true));
        var result = await Generate(Service(handler), "Quero marcar um atendimento");
        Assert.True(result.ModelCalled); Assert.False(result.Handoff); Assert.Equal("clarify", result.ResponseKind); Assert.Empty(result.SourceIds);
    }
    [Fact] public async Task AgentReadsCatalogSourceAndAccountsForEachStepExactlyOnce() {
        var handler = new Handler("") { Respond = (n, _) => n == 1 ? Tool() : Response() };
        var result = await Generate(Service(handler), "O que preciso trazer?");
        Assert.Equal(2, handler.Calls); Assert.Single(result.ToolsUsed); Assert.Equal(2000, result.InputTokens);
        Assert.Equal(2000, store.OpenAiUsage().InputTokens); Assert.Equal(result.EstimatedCostUsd, store.OpenAiUsage().EstimatedCostUsd);
        Assert.Contains("function_call_output", handler.Body); Assert.Contains("call_test", handler.Body);
    }
    [Theory][InlineData("foreign", "read_knowledge")][InlineData(null, "send_whatsapp")]
    public async Task AgentRejectsUnpublishedSourcesAndUnauthorizedTools(string? id, string tool) {
        var handler = new Handler(Tool(id, tool));
        Assert.Equal(502, (await Assert.ThrowsAsync<CrmException>(() => Generate(Service(handler), "Olá Jade"))).Status);
        Assert.Equal(1, handler.Calls); Assert.Empty(store.AiRuns());
    }
    [Fact] public async Task SourceInCatalogButNotReadCannotBeCited() {
        Assert.Equal(502, (await Assert.ThrowsAsync<CrmException>(() => Generate(Service(new(Response())), "Olá Jade"))).Status);
    }
    [Fact] public async Task ToolLoopHasThreeCallBoundAndDisablesToolsOnLastStep() {
        var handler = new Handler(Tool());
        Assert.Equal(502, (await Assert.ThrowsAsync<CrmException>(() => Generate(Service(handler, limit: "10"), "Olá Jade"))).Status);
        Assert.Equal(3, handler.Calls); Assert.Equal(3000, store.OpenAiUsage().InputTokens);
        using var body = JsonDocument.Parse(handler.Body); Assert.Equal("none", body.RootElement.GetProperty("tool_choice").GetString());
    }
    [Fact] public async Task SimulationRemembersBeyondEightMessagesPersistsAndCanForget() {
        var handler = new Handler("") { Respond = (n, _) => Response(answer: "Entendi sua mensagem número " + n + ". Como posso ajudar?", kind: "clarify", noSources: true) };
        var ai = Service(handler, limit: "20");
        await ai.Simulate("ana", new("Prefiro pela manhã.", SimulationVersion: 0), default);
        for (var i = 0; i < 5; i++) await ai.Simulate("ana", new("Outra dúvida " + i, SimulationVersion: store.Simulation("ana").Version), default);
        var restored = new Store(settings).Simulation("ana");
        Assert.Equal(8, restored.History.Length); Assert.DoesNotContain(restored.History, h => h.Content.Contains("Prefiro"));
        Assert.Single(restored.Memory); Assert.Equal("Prefiro pela manhã.", restored.Memory[0].Statement);
        using (var body = JsonDocument.Parse(handler.Body)) {
            using var context = JsonDocument.Parse(body.RootElement.GetProperty("input")[1].GetProperty("content").GetString()!);
            Assert.Equal("Prefiro pela manhã.", context.RootElement.GetProperty("patientStatements")[0].GetProperty("Statement").GetString());
        }
        var calls = handler.Calls;
        await ai.Simulate("ana", new("Esqueça minhas preferências", SimulationVersion: restored.Version), default);
        Assert.Equal(calls, handler.Calls); Assert.Empty(store.Simulation("ana").Memory); Assert.Equal(2, store.Simulation("ana").History.Length);
        await ai.Simulate("ana", new("Como podemos continuar?", SimulationVersion: store.Simulation("ana").Version), default);
        Assert.DoesNotContain("Prefiro", handler.Body);
    }
    [Fact] public async Task SimulationIsOwnerScopedAndResetInvalidatesInFlightAnswer() {
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.Simulation("intruso")).Status);
        var handler = new Handler("") { Respond = (_, _) => { store.ResetSimulation("ana", 0); return Response(answer: "Qual período prefere?", kind: "clarify", noSources: true); } };
        Assert.Equal(409, (await Assert.ThrowsAsync<CrmException>(() => Service(handler).Simulate("ana", new("Prefiro à tarde", SimulationVersion: 0), default))).Status);
        Assert.Empty(store.Simulation("ana").Memory); Assert.Empty(store.Simulation("ana").History); Assert.Empty(store.AiRuns());
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ResetSimulation("ana", 0)).Status);
    }
    [Fact] public void MemoryKeepsCorrectionsAsStatementsAndExpiresWithoutPublishingKnowledge() {
        var now = DateTimeOffset.UtcNow;
        var memory = ReceptionMemory.Remember([], "Tenho Amil", "one", now.AddDays(-2), now);
        memory = ReceptionMemory.Remember(memory, "Não tenho mais Amil. Agora é particular.", "two", now, now);
        Assert.Single(memory); Assert.Equal("two", memory[0].MessageId); Assert.StartsWith("Não tenho", memory[0].Statement);
        memory = ReceptionMemory.Remember(memory, "Qual é meu plano?", "question", now, now);
        Assert.Equal("two", memory.Single().MessageId);
        Assert.Empty(ReceptionMemory.Remember(memory, "Olá", "three", now.AddDays(31), now.AddDays(31)));
        Assert.Single(store.Knowledge());
    }
    [Fact] public void QuestionsAboutMemoryDoNotOverwriteActualPreference() {
        var now = DateTimeOffset.UtcNow;
        var memory = ReceptionMemory.Remember([], "Prefiro manhã.", "one", now, now);
        Assert.Single(memory);
        memory = ReceptionMemory.Remember(memory, "Qual período eu disse que prefiro?", "question", now, now);
        Assert.Equal("one", memory.Single().MessageId);
        memory = ReceptionMemory.Remember(memory, "Agora prefiro à tarde, não pela manhã.", "correction", now, now);
        Assert.Equal("correction", memory.Single().MessageId); Assert.Contains("não pela manhã", memory[0].Statement);
        Assert.Equal("à tarde", memory[0].Value);
        Assert.Equal("Você informou que prefere à tarde.", ReceptionMemory.Recall("Qual é minha preferência atual?", memory));
    }
    [Theory][InlineData("Não posso de manhã nem à tarde.")][InlineData("Prefiro manhã ou tarde.")]
    public void AmbiguousOrNegativeAvailabilityIsNotTurnedIntoSinglePreference(string statement) => Assert.Null(ReceptionMemory.PeriodValue(statement));
    [Fact] public void ConversationMemoryIsIsolatedAndIgnoresStaffAssertions() {
        var now = DateTimeOffset.UtcNow;
        var a = new Conversation { Messages = [new() { Id = "a", Text = "Prefiro pela manhã", At = now.AddMinutes(-3) },
            new() { Id = "bot", Direction = "out", Text = "Prefiro à noite", At = now.AddMinutes(-2) }] };
        var b = new Conversation { Messages = [new() { Id = "b", Text = "Prefiro à tarde", At = now.AddMinutes(-1) }] };
        Assert.Equal("a", ReceptionMemory.FromConversation(a, now).Single().MessageId);
        Assert.Equal("b", ReceptionMemory.FromConversation(b, now).Single().MessageId);
        a.Messages.Add(new() { Id = "forget", Text = "Esqueça minhas preferências", At = now });
        Assert.Empty(ReceptionMemory.FromConversation(a, now));
        Assert.Single(ReceptionMemory.FromConversation(b, now));
    }
    Conversation DemoConversation(string text, string contact = "5511999990888") {
        var config = store.AiConfiguration(); config.Enabled = true; store.SaveAiConfig(config, "ana", workspace);
        store.Receive([new(Guid.NewGuid().ToString(), "sender", contact, "Paciente fictício", text, "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Contact == contact);
    }
    AiKnowledge Hours(string status = "published") => store.SaveKnowledge(new() { Title = "Horários de funcionamento", Question = "Qual o horário?",
        Answer = "De segunda a sexta, das 8h às 18h; sábados sob agendamento.", SourceUrl = "https://clinicasemdormacae.com.br/contato/", Status = status }, "ana", workspace);
    [Fact] public async Task CopilotDemoRepliesInInboxFromPublishedHoursWithoutProviderOrOutboxAndRetryDoesNotDuplicate() {
        var hours = Hours(); var c = DemoConversation("Bom dia!Que horas abre a clinica?");
        var handler = new Handler("never"); var ai = Service(handler);
        var result = await ai.DemoInboxReply("ana", c.Id, default);
        Assert.Equal("answered", result.State); Assert.Equal(hours.Answer, result.Conversation.Messages.Single(m => m.Direction == "out").Text);
        Assert.Equal("simulated", result.Conversation.Messages.Single(m => m.Direction == "out").Status);
        Assert.Equal(0, handler.Calls); Assert.DoesNotContain(store.Jobs(), j => j.Kind == "ai-reply");
        Assert.Equal("copilot", store.AiConfiguration().Mode); Assert.True(store.AiRuns().Single().InboxSimulation);
        Assert.Equal("answered", (await ai.DemoInboxReply("ana", c.Id, default)).State);
        Assert.Single(store.Get(c.Id).Messages.Where(m => m.Direction == "out"));
    }
    [Theory][InlineData("draft")][InlineData("archived")]
    public async Task DirectHoursNeverUsesUnpublishedKnowledge(string status) {
        Hours(status); var handler = new Handler(Response(answer: "Qual informação precisa confirmar?", noSources: true, kind: "clarify"));
        await Generate(Service(handler), "Que horas abre a clinica?"); Assert.Equal(1, handler.Calls);
    }
    [Fact] public async Task IndividualAppointmentTimeIsNotAnsweredWithBusinessHours() {
        Hours(); var handler = new Handler(Response(answer: "A recepção precisa conferir sua consulta.", noSources: true, kind: "clarify"));
        await Generate(Service(handler), "Qual o horário da minha consulta?"); Assert.Equal(1, handler.Calls);
    }
    [Fact] public async Task ProviderFailureLeavesVisibleDemoNoteNotFakePatientReply() {
        var c = DemoConversation("Quero marcar uma consulta"); var handler = new Handler("{}", HttpStatusCode.TooManyRequests);
        var result = await Service(handler).DemoInboxReply("ana", c.Id, default);
        Assert.Equal("blocked", result.State); Assert.Contains("OpenAI", result.Notice);
        Assert.Empty(result.Conversation.Messages.Where(m => m.Direction == "out"));
        Assert.Contains(result.Conversation.Notes, n => n.Text.Contains("resposta não foi gerada"));
        Assert.Empty(store.AiRuns());
    }
    [Fact] public async Task DemoReplyCannotBypassHumanControlOrTargetOtherPatients() {
        var c = DemoConversation("documentos"); c = store.TakeHuman(c.Id, "ana", c.Version);
        var handler = new Handler("never"); var ai = Service(handler);
        Assert.Equal("human", (await ai.DemoInboxReply("ana", c.Id, default)).State);
        var other = DemoConversation("documentos", "5511999990777");
        Assert.Equal(404, (await Assert.ThrowsAsync<CrmException>(() => ai.DemoInboxReply("ana", other.Id, default))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<CrmException>(() => ai.DemoInboxReply("intruso", c.Id, default))).Status);
        Assert.Equal(0, handler.Calls);
    }
    [Fact] public async Task DemoReplyIsUnavailableOutsideDemoEvenForTheSamePhone() {
        var c = DemoConversation("documentos");
        var real = new Settings { Database = settings.Database, Demo = false, Agents = settings.Agents, Inboxes = settings.Inboxes };
        var service = new ReceptionAi(new Store(real), real, new ConfigurationBuilder().Build(), new Factory(new Handler("never")));
        Assert.Equal(404, (await Assert.ThrowsAsync<CrmException>(() => service.DemoInboxReply("ana", c.Id, default))).Status);
    }
    [Fact] public async Task NewPatientMessageDuringGenerationPreventsOldDemoReply() {
        var c = DemoConversation("Quais documentos levar?");
        var handler = new Handler("") { Respond = (_, _) => {
            store.Receive([new("new-message", c.Sender, c.Contact, c.Name, "Outra pergunta", "TEXT", DateTimeOffset.UtcNow)]);
            return Response();
        }};
        Assert.Equal(409, (await Assert.ThrowsAsync<CrmException>(() => Service(handler).DemoInboxReply("ana", c.Id, default))).Status);
        Assert.Empty(store.Get(c.Id).Messages.Where(m => m.Direction == "out")); Assert.Empty(store.AiRuns());
    }
    sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler {
        public string Body = "", Url = "", Authorization = ""; public int Calls;
        public Func<int, string, string>? Respond;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Calls++; Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Url = request.RequestUri!.ToString(); Authorization = request.Headers.Authorization!.ToString();
            return new(status) { Content = new StringContent(Respond?.Invoke(Calls, Body) ?? response, Encoding.UTF8, "application/json") };
        }
    }
    sealed class Factory(Handler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
