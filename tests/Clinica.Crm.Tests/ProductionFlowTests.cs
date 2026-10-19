using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ProductionFlowTests : IDisposable {
    readonly ProductionFixture fixture = new();
    [Theory][InlineData(true)][InlineData(false)] public void ProductionSuspendsAiByDefaultAndKeepsHistoricalObservationOptIn(bool suspended) {
        if (!suspended) fixture.Values["CRM_AI_SUSPENDED"] = "false";
        var settings = Settings.Read(fixture.Config(), fixture.Environment()); var store = new Store(settings); var workspace = new WorkspaceStore(settings);
        Assert.Equal(suspended, settings.AiSuspended);
        Assert.Equal("observer", store.AiConfiguration().Mode); Assert.Equal(!suspended, store.AiConfiguration().Enabled);
        var state = JsonSerializer.SerializeToElement(store.LearningState("ana", workspace)); Assert.Equal(!suspended, state.GetProperty("config").GetProperty("Enabled").GetBoolean());
        Assert.Empty(store.Knowledge()); Assert.Empty(store.TrainingCases());
        var config = store.AiConfiguration(); var version = config.Version;
        var again = new Store(settings); Assert.Equal(version, again.AiConfiguration().Version);
        config.Mode = "automatic"; Assert.Equal(409, Assert.Throws<CrmException>(() => store.SaveAiConfig(config, "ana", workspace)).Status);
        Assert.Equal("observer", store.AiConfiguration().Mode);
    }
    [Fact] public void ImportedActiveBaseCannotStartAsProductionAndIsNotSilentlyDeleted() {
        // Historical observer mode is available only through explicit opt-in.
        fixture.Values["CRM_AI_SUSPENDED"] = "false";
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["INFOBIP_TEST_RECIPIENT"] = "5511999990001";
        var pilot = Settings.Read(fixture.Config(), fixture.Environment()); var store = new Store(pilot); var workspace = new WorkspaceStore(pilot);
        var knowledge = store.SaveKnowledge(new() { Title = "Fonte fictícia", Question = "Como consultar horários?", Answer = "A recepção confirma a disponibilidade.", Status = "published" }, "ana", workspace);
        var config = store.AiConfiguration(); config.Mode = "observer"; config.Enabled = true; store.SaveAiConfig(config, "ana", workspace);
        fixture.Values["CRM_PROFILE"] = "production";
        Assert.Throws<InvalidOperationException>(() => new Store(Settings.Read(fixture.Config(), fixture.Environment())));
        Assert.Equal("published", store.Knowledge().Single(k => k.Id == knowledge.Id).Status);
        store.StartObservation(store.AiConfiguration().Version, "ana", workspace);
        var production = new Store(Settings.Read(fixture.Config(), fixture.Environment())); Assert.Equal("archived", Assert.Single(production.Knowledge()).Status);
    }
    [Fact] public void SuspendedProductionPreservesImportedKnowledgeWithoutActivatingIt() {
        fixture.Values["CRM_AI_SUSPENDED"] = "false";
        fixture.Values["CRM_PROFILE"] = "pilot"; fixture.Values["INFOBIP_TEST_RECIPIENT"] = "5511999990001";
        var pilot = Settings.Read(fixture.Config(), fixture.Environment()); var store = new Store(pilot); var workspace = new WorkspaceStore(pilot);
        var knowledge = store.SaveKnowledge(new() { Title = "Fonte fictícia", Question = "Como consultar horários?", Answer = "A recepção confirma a disponibilidade.", Status = "published" }, "ana", workspace);
        fixture.Values.Remove("CRM_AI_SUSPENDED"); fixture.Values["CRM_PROFILE"] = "production";
        var production = new Store(Settings.Read(fixture.Config(), fixture.Environment()));
        Assert.Equal("published", Assert.Single(production.Knowledge()).Status);
        Assert.Equal(knowledge.Id, Assert.Single(production.Knowledge()).Id);
        Assert.False(production.AiConfiguration().Enabled);
    }
    [Theory][InlineData("pilot", 1)][InlineData("production", 2)]
    public void ReminderPlanningUsesProfilePolicyAndPauseBlocksDelivery(string profile, int expected) {
        fixture.Values["CRM_PROFILE"] = profile; fixture.Values["INFOBIP_TEST_RECIPIENT"] = "5511999990001";
        var settings = Settings.Read(fixture.Config(), fixture.Environment()); var store = new Store(settings); var workspace = new WorkspaceStore(settings);
        var config = store.FlowConfig(); config.RemindersEnabled = true; config.ReminderHour = 0; config.TemplateName = "semdor_ficticio"; store.SaveFlow(config, "ana", workspace);
        var now = DateTimeOffset.UtcNow;
        store.SyncClinic(new(now, [], [Appointment(1), Appointment(2)])); store.PlanReminders(now); store.PlanReminders(now);
        Assert.Equal(expected, store.Jobs().Count);
        foreach (var job in store.Jobs()) { Assert.Null(store.TakeFlowJob(job.Id)); Assert.Equal("blocked", store.Jobs().Single(j => j.Id == job.Id).State); }
        Assert.All(store.List(), c => Assert.Empty(c.Messages));
    }
    [Theory][InlineData("5511999990001", "5511000000001", true, true)]
    [InlineData("5511999990002", "5511000000001", true, true)]
    [InlineData("5511999990002", "5511000000002", true, false)]
    [InlineData("invalid-phone", "5511000000001", true, false)]
    [InlineData("5511999990002", "5511000000001", false, false)]
    public async Task ProductionProviderUsesOneSenderAndRefusesInvalidOrPausedRequestsBeforeHttp(string contact, string source, bool enabled, bool allowed) {
        fixture.Values["CRM_SEND_ENABLED"] = enabled ? "true" : "false";
        var settings = Settings.Read(fixture.Config(), fixture.Environment()); var handler = new Handler();
        var sender = new InfobipSender(settings, new HttpClient(handler)); var message = new Message { Id = Guid.NewGuid().ToString(), Text = "Orientação fictícia" };
        var result = await sender.Send(new() { Contact = contact, Sender = source }, message);
        Assert.Equal(allowed ? "accepted" : "failed", result.Status); Assert.Equal(allowed ? 1 : 0, handler.Calls);
        if (allowed) { Assert.Equal(contact, handler.Last.GetProperty("to").GetString()); Assert.Equal(source, handler.Last.GetProperty("from").GetString()); }
    }
    [Theory][InlineData("pilot", false)][InlineData("production", true)]
    public void NewConversationUsesSameRecipientPolicy(string profile, bool allowed) {
        fixture.Values["CRM_PROFILE"] = profile; fixture.Values["INFOBIP_TEST_RECIPIENT"] = "5511999990001";
        var settings = Settings.Read(fixture.Config(), fixture.Environment()); var store = new Store(settings);
        var input = new NewConversation(settings.Inboxes[0].Sender, "5511999990002", "Pessoa fictícia");
        if (allowed) Assert.Equal(input.Contact, store.Start("ana", input).Contact);
        else Assert.Equal(409, Assert.Throws<CrmException>(() => store.Start("ana", input)).Status);
    }
    static ClinicAppointment Appointment(int id) => new(id, id, "Pessoa fictícia", "551199999000" + id, DateTimeOffset.UtcNow.AddHours(23), "ClinicaDaDor", "Clínica da Dor", "Equipe", "scheduled", "revision1", "pending");
    sealed class Handler : HttpMessageHandler {
        public int Calls; public JsonElement Last;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Calls++; Last = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { messageId = Last.GetProperty("messageId").GetString(), status = new { groupName = "PENDING" } }) };
        }
    }
    public void Dispose() => fixture.Dispose();
}
