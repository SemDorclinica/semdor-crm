using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class AiAutomationTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-ai-auto-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    AiKnowledge knowledge = null!;
    AiTrainingCase example = null!;
    public AiAutomationTests() {
        Directory.CreateDirectory(dir); settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    ReceptionAi Service(Handler? handler = null) => new(store, settings, new ConfigurationBuilder().AddInMemoryCollection(handler is null ? [] : new Dictionary<string, string?> { ["CRM_OLLAMA_URL"] = "https://ollama.internal/" }).Build(), new Factory(handler ?? new("{}")));
    async Task Configure(int maxTurns = 8) {
        knowledge = store.SaveKnowledge(new() { Title = "Documentos necessários", Question = "Quais documentos levar?", Answer = "Confira com a recepção os documentos para sua consulta.", Status = "published" }, "ana", workspace);
        var config = store.AiConfiguration(); config.Mode = "automatic"; config.MaxTurns = maxTurns; store.SaveAiConfig(config, "ana", workspace);
        example = store.SaveTraining(new() { Title = "Documentos na consulta", Question = "Quais documentos levar?", ExampleAnswer = knowledge.Answer, RequiredTerms = ["documentos"], Status = "published" }, "ana", workspace);
        var run = await Service().TestTraining(example.Id, "ana", default); Assert.True(run.ChecksPassed);
        store.ReviewAiRun(run.Id, new(run.Version, "approved", "Conferido com dados fictícios"), "ana", workspace);
        config = store.AiConfiguration(); config.Enabled = true; store.SaveAiConfig(config, "ana", workspace);
    }
    Incoming Input(string text, string? id = null) => new(id ?? Guid.NewGuid().ToString(), "sender", "5511999990001", "Paciente fictício", text, "TEXT", DateTimeOffset.UtcNow);
    Conversation Receive(string text, string? id = null) { store.Receive([Input(text, id)]); return store.List().Single(); }
    async Task Process(ReceptionAi? ai = null) { var job = store.TakeAiJob(store.AiJobs().Single(j => j.State == "queued").Id)!; await (ai ?? Service()).ProcessAutomatic(job, default); }
    async Task Send(FakeSender? sender = null) => await new ClinicFlowWorker(store, new FakeClinic(), sender ?? new(), new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance).Tick(default);
    string Response() => JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = knowledge.Answer, sourceIds = new[] { knowledge.Id }, handoff = false }) } });

    [Fact] public void AutomaticActivationRequiresPublishedReviewedTests() {
        var config = store.AiConfiguration(); config.Enabled = true; config.Mode = "automatic";
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveAiConfig(config, "ana", workspace)).Status);
    }
    [Fact] public async Task AutomaticReceptionOverridesMenuSendsOnceAndOffersHumanChoice() {
        await Configure(); var flow = store.FlowConfig(); flow.MenuEnabled = true; store.SaveFlow(flow, "ana", workspace);
        var c = Receive("Quais documentos levar?", "same-input"); store.Receive([Input("Quais documentos levar?", "same-input")]);
        Assert.Equal("ai", c.AttendanceMode); Assert.Null(c.Menu); Assert.Single(store.AiJobs()); Assert.Null(Store.WaitingSince(c));
        await Process(); var sender = new FakeSender(); await Send(sender); await Send(sender);
        c = store.Get(c.Id); Assert.Equal(1, sender.Count); Assert.Equal(1, c.AiTurnCount); Assert.Null(c.AgentId);
        var message = Assert.Single(c.Messages.Where(m => m.Direction == "out")); Assert.Equal("automation", message.AgentId);
        Assert.Contains("assistente virtual", message.Text); Assert.Equal("HUMAN:" + c.Id, message.Interactive!.Choices.Single().Id);
    }
    [Fact] public async Task HumanRequestDuringGenerationDiscardsLateAnswerAndKeepsHandoffSticky() {
        await Configure(); var c = Receive("Quais documentos levar?"); var handler = new Handler(Response()) { During = () => Receive("HUMANO") };
        await Process(Service(handler)); c = store.Get(c.Id);
        Assert.Equal("waiting-human", c.AttendanceMode); Assert.Empty(store.Jobs().Where(j => j.Kind == "ai-reply")); Assert.Empty(c.Messages.Where(m => m.Direction == "out"));
        Assert.Contains(c.Notes, n => n.Text.Contains("Passagem da IA")); Assert.NotNull(Store.WaitingSince(c));
        Receive("Quais documentos levar novamente?"); Assert.Empty(store.AiJobs().Where(j => j.State == "queued"));
    }
    [Fact] public async Task ClaimAfterGenerationAndBeforeReservationStopsTheSend() {
        await Configure(); var c = Receive("Quais documentos levar?"); await Process(); var job = store.TakeFlowJob(store.Jobs().Single(j => j.Kind == "ai-reply").Id)!;
        c = store.Get(c.Id); c = store.TakeHuman(c.Id, "ana", c.Version);
        Assert.Throws<CrmException>(() => store.ReserveFlowMessage(job, new() { Text = job.Text })); Assert.Empty(store.Get(c.Id).Messages.Where(m => m.Direction == "out"));
    }
    [Fact] public async Task NewPatientMessageInvalidatesQueuedResponseAndUsesLatestQuestion() {
        await Configure(); Receive("Quais documentos levar?"); await Process(); var old = store.Jobs().Single(j => j.Kind == "ai-reply");
        Receive("Quero falar com uma pessoa"); Assert.Null(store.TakeFlowJob(old.Id)); await Send();
        Assert.DoesNotContain(store.List().Single().Messages, m => m.Text.Contains(knowledge.Answer));
    }
    [Fact] public async Task ConversationHistoryAndPublishedExamplesReachModelWithoutPrivateRecords() {
        await Configure(); var c = Receive("Quais documentos levar?"); await Process(); await Send();
        c = Receive("E os documentos para menores?"); var handler = new Handler(Response()); await Process(Service(handler));
        using var body = JsonDocument.Parse(handler.Body); var messages = body.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Contains(messages, m => m.GetProperty("role").GetString() == "assistant" && m.GetProperty("content").GetString()!.Contains(knowledge.Answer));
        Assert.Contains("ExampleAnswer", handler.Body); Assert.Contains("E os documentos para menores?", handler.Body);
        Assert.DoesNotContain(c.Contact, handler.Body); Assert.DoesNotContain(c.Name, handler.Body); Assert.DoesNotContain("\"tools\"", handler.Body);
    }
    [Fact] public async Task ProviderFailureRoutesToHumanInsteadOfRetryingOrSendingGeneratedText() {
        await Configure(); var c = Receive("Quais documentos levar?"); var job = store.TakeAiJob(store.AiJobs().Single().Id)!;
        await Assert.ThrowsAsync<CrmException>(() => Service(new("bad", HttpStatusCode.ServiceUnavailable)).ProcessAutomatic(job, default));
        store.FailAi(job, "Servidor indisponível"); c = store.Get(c.Id); Assert.Equal("waiting-human", c.AttendanceMode); Assert.Single(store.Jobs().Where(j => j.Kind == "human-ack"));
    }
    [Theory][InlineData("Qual medicamento devo tomar?")][InlineData("Tenho uma reclamação")][InlineData("Não ajudou")][InlineData("Qual o preço desconhecido?")]
    public async Task ClinicalRestrictedFrustratedAndUnknownQuestionsTransfer(string question) {
        await Configure(); var c = Receive(question); var handler = new Handler("bad"); await Process(Service(handler));
        Assert.Equal("waiting-human", store.Get(c.Id).AttendanceMode); Assert.Equal(0, handler.Count); Assert.Empty(store.Jobs().Where(j => j.Kind == "ai-reply"));
    }
    [Fact] public async Task AudioRequiresHumanAndNoGenerationIsEnqueued() {
        await Configure(); store.Receive([Input("Áudio") with { Type = "AUDIO" }]); Assert.Equal("waiting-human", store.List().Single().AttendanceMode); Assert.Empty(store.AiJobs());
    }
    [Fact] public async Task MaxTurnsTransfersAndReturnToAiWaitsForNewMessage() {
        await Configure(2); var c = Receive("Quais documentos levar?"); await Process(); await Send(); Receive("Quais documentos levar?");
        var second = JsonSerializer.Serialize(new { message = new { content = JsonSerializer.Serialize(new { answer = "A recepção pode conferir a lista de documentos para a sua consulta.", sourceIds = new[] { knowledge.Id }, handoff = false }) } });
        await Process(Service(new(second))); await Send();
        c = Receive("Quais documentos levar?"); Assert.Equal("waiting-human", c.AttendanceMode);
        c = store.TakeHuman(c.Id, "ana", c.Version); Assert.Throws<CrmException>(() => store.ReturnToAi(c.Id, "bia", c.Version, workspace));
        c = store.ReturnToAi(c.Id, "ana", c.Version, workspace); Assert.Equal("ai", c.AttendanceMode); Assert.Null(c.AgentId); Assert.Equal(0, c.AiTurnCount);
        Assert.Empty(store.AiJobs().Where(j => j.State == "queued")); Receive("Quais documentos levar?"); Assert.Single(store.AiJobs().Where(j => j.State == "queued"));
    }
    [Fact] public async Task UnknownQuestionAfterReturnExplainsMissingKnowledgeInsteadOfRepeatingPatientRequest() {
        await Configure(); var c = Receive("Quais documentos levar?"); await Process(); await Send();
        c = Receive("HUMANO"); await Send();
        var acknowledgement = store.Get(c.Id).Messages.Last(m => m.Direction == "out").Text;
        Assert.Equal(store.AiConfiguration().HandoffMessage, acknowledgement);

        c = store.Get(c.Id); c = store.ReturnToAi(c.Id, "ana", c.Version, workspace);
        Assert.Empty(store.AiJobs().Where(j => j.State == "queued"));
        Assert.Equal(2, c.Messages.Count(m => m.Direction == "out"));

        Receive("Quais especialidades cadastradas?"); await Process(); await Send();
        c = store.Get(c.Id); var transfer = c.Messages.Last(m => m.Direction == "out");
        Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Equal("Sem informação administrativa suficiente", c.HandoffReason);
        Assert.Contains("informação confirmada na base", transfer.Text);
        Assert.NotEqual(acknowledgement, transfer.Text);
        Assert.DoesNotContain("Seu pedido de atendimento humano", transfer.Text);
        Assert.Equal(transfer.Text, store.AiRuns().First(r => r.Automatic && r.Handoff).Answer);

        Receive("Olá?"); await Send();
        Assert.Equal(3, store.Get(c.Id).Messages.Count(m => m.Direction == "out"));
    }
    [Fact] public async Task ClinicalTransferDoesNotUseThePatientHumanRequestAcknowledgement() {
        await Configure(); var c = Receive("Qual medicamento devo tomar?"); await Process(); await Send();
        var message = store.Get(c.Id).Messages.Single(m => m.Direction == "out");
        Assert.Contains("precisa ser avaliada pela equipe", message.Text);
        Assert.NotEqual(store.AiConfiguration().HandoffMessage, message.Text);
    }
    [Theory][InlineData("Estou com dor no peito e falta de ar")][InlineData("Estou com dor no peito e quero falar com humano")]
    public async Task ExplicitEmergencyMentionDoesNotTellThePatientToWaitForReception(string text) {
        await Configure(); var c = Receive(text);
        if (store.AiJobs().Any(j => j.State == "queued")) await Process();
        await Send();
        var message = store.Get(c.Id).Messages.Single(m => m.Direction == "out");
        Assert.Contains("SAMU 192", message.Text); Assert.Contains("Não aguarde", message.Text);
        Assert.Equal("waiting-human", store.Get(c.Id).AttendanceMode);
    }
    [Fact] public async Task RepeatedAnswerAfterReturnTransfersInsteadOfResendingIt() {
        await Configure(); var c = Receive("Quais documentos levar?"); await Process(); await Send();
        c = store.Get(c.Id); c = store.ReturnToAi(c.Id, "ana", c.Version, workspace);
        Receive("Me explique os documentos de novo"); await Process(); await Send();
        c = store.Get(c.Id);
        Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Equal("Resposta automática repetiria a orientação anterior", c.HandoffReason);
        Assert.Equal(2, c.Messages.Count(m => m.Direction == "out"));
        Assert.Contains("Para avançarmos", c.Messages.Last(m => m.Direction == "out").Text);
        Assert.Single(store.Jobs().Where(j => j.Kind == "ai-reply"));
    }
    [Fact] public async Task RepeatedHandoffAfterReturnDoesNotRepeatTheAcknowledgement() {
        await Configure(); var c = Receive("HUMANO"); await Send();
        c = store.Get(c.Id); c = store.ReturnToAi(c.Id, "ana", c.Version, workspace);
        Receive("HUMANO"); await Send();
        c = store.Get(c.Id);
        Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Single(c.Messages.Where(m => m.Direction == "out"));
        Assert.Contains(c.Audit, a => a.Action.Contains("repetição suprimida"));
    }
    [Fact] public async Task AHumanReplyAllowsANewHandoffAcknowledgement() {
        await Configure(); var c = Receive("HUMANO"); await Send();
        c = store.Get(c.Id); c = store.TakeHuman(c.Id, "ana", c.Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "Confira os documentos com a recepção.");
        store.Reserve(c.Id, "ana", reply, new() { Text = reply.Text }); store.Complete(c.Id, reply.Id, new("simulated"));
        c = store.Get(c.Id); store.ReturnToAi(c.Id, "ana", c.Version, workspace);
        Receive("HUMANO"); await Send();
        Assert.Equal(3, store.Get(c.Id).Messages.Count(m => m.Direction == "out"));
    }
    [Fact] public async Task PausingAutomaticModeHandsOffActiveConversations() {
        await Configure(); var c = Receive("Quais documentos levar?"); var config = store.AiConfiguration(); config.Enabled = false; store.SaveAiConfig(config, "ana", workspace);
        Assert.Equal("waiting-human", store.Get(c.Id).AttendanceMode); Assert.Empty(store.AiJobs().Where(j => j.State == "queued"));
    }
    [Fact] public async Task KnowledgeRevisionInvalidatesReadinessAndQueuedSends() {
        await Configure(); var c = Receive("Quais documentos levar?"); await Process(); knowledge.Answer += " Confira a lista atualizada."; store.SaveKnowledge(knowledge, "ana", workspace);
        Assert.False(store.AiReadiness().Ready); Assert.Null(store.TakeFlowJob(store.Jobs().Single(j => j.Kind == "ai-reply").Id)); Assert.Equal("waiting-human", store.Get(c.Id).AttendanceMode);
    }
    [Fact] public async Task TestsCompareHandoffAndRequiredTermsAndNeedHumanReview() {
        await Configure(); example = store.TrainingCases().Single(); example.RequiredTerms = ["termo que não existe"]; store.SaveTraining(example, "ana", workspace);
        Assert.False(store.AiReadiness().Ready); var run = await Service().TestTraining(example.Id, "ana", default);
        Assert.False(run.ChecksPassed); Assert.Single(run.CheckFailures); store.ReviewAiRun(run.Id, new(run.Version, "approved", ""), "ana", workspace); Assert.False(store.AiReadiness().Ready);
        Assert.Throws<CrmException>(() => store.SaveTraining(example, "bia", workspace));
    }
    [Fact] public async Task RestartNeverResendsUncertainAiSubmission() {
        await Configure(); var c = Receive("Quais documentos levar?"); await Process(); var job = store.TakeFlowJob(store.Jobs().Single(j => j.Kind == "ai-reply").Id)!;
        store.ReserveFlowMessage(job, new() { Text = job.Text }); var restarted = new Store(settings); restarted.RecoverFlowJobs(); restarted.RecoverAiJobs();
        Assert.Equal("waiting-human", restarted.Get(c.Id).AttendanceMode); Assert.Null(restarted.TakeFlowJob(job.Id)); Assert.Single(restarted.Get(c.Id).Messages.Where(m => m.Status == "uncertain"));
    }
    [Fact] public async Task LateOldIncomingDoesNotCancelNewerPendingGeneration() {
        await Configure(); var c = Receive("Quais documentos levar?", "new"); store.Receive([Input("Pergunta antiga", "old") with { At = DateTimeOffset.UtcNow.AddMinutes(-10) }]);
        Assert.Single(store.AiJobs().Where(j => j.State == "queued")); await Process(); await Send(); Assert.Equal(1, store.Get(c.Id).AiTurnCount);
    }
    [Fact] public async Task HumanClaimWhileModelRunsDiscardsAnswerAndRecordsHandoffContext() {
        await Configure(); var c=Receive("Quais documentos levar?"); var handler=new Handler(Response()){During=()=>{var latest=store.Get(c.Id);store.TakeHuman(c.Id,"ana",latest.Version);}};
        await Process(Service(handler)); c=store.Get(c.Id); Assert.Equal("human",c.AttendanceMode); Assert.NotNull(c.AiHandoffAt);
        Assert.Contains(c.Notes,n=>n.Text.Contains("Equipe assumiu"));Assert.Empty(store.Jobs().Where(j=>j.Kind=="ai-reply"));
    }
    [Fact] public async Task TrainingChangesDuringModelGenerationPreventUnreviewedAutomaticSend() {
        await Configure(); var c=Receive("Quais documentos levar?"); var handler=new Handler(Response()){During=()=>{example=store.TrainingCases().Single();example.ExampleAnswer+=" Confira com a equipe.";store.SaveTraining(example,"ana",workspace);}};
        await Process(Service(handler));Assert.Equal("waiting-human",store.Get(c.Id).AttendanceMode);Assert.Empty(store.Jobs().Where(j=>j.Kind=="ai-reply"));
    }
    [Fact] public async Task FailedSubmissionTransfersWithoutResubmittingTheMessage() {
        await Configure();var c=Receive("Quais documentos levar?");await Process();var sender=new FakeSender{Status="failed"};await Send(sender);await Send(sender);
        Assert.Equal(1,sender.Count);Assert.Equal("waiting-human",store.Get(c.Id).AttendanceMode);Assert.Equal("failed",store.AiRuns().Single(r=>r.Automatic).SendStatus);
    }
    sealed class Factory(Handler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler {
        public string Body = ""; public Action? During; public int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Count++; Body = await request.Content!.ReadAsStringAsync(ct); During?.Invoke(); return new(status) { Content = new StringContent(response) }; }
    }
    sealed class FakeSender : IMessageSender { public int Count; public string Status="simulated"; public Task<SendResult> Send(Conversation c, Message m) { Count++; return Task.FromResult(new SendResult(Status)); } }
    sealed class FakeClinic : IClinicConnector { public bool Configured => false; public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => throw new NotImplementedException(); public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotImplementedException(); }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
