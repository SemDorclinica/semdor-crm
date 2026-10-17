using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class SmsChannelTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-sms-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    const string Mobile = "5511987650001";
    public SmsChannelTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")], Sms = new("demo", "SemDor") };
        store = new(settings); workspace = new(settings);
    }
    Conversation IncomingSms(string text = "Olá, quero marcar", string id = "m1")
    {
        store.Receive([new("sms:" + id, SmsChannel.Sender, Mobile, Mobile, text, "TEXT", DateTimeOffset.UtcNow)]);
        return store.List().Single(c => c.Sender == SmsChannel.Sender);
    }

    [Fact] public void GsmRemovesAccentsSoOneSegmentCosts160Characters()
    {
        Assert.Equal("Sessao amanha as 14h - confirme", SmsChannel.ToGsm("Sessão amanhã às 14h — confirme"));
        Assert.Equal(1, SmsChannel.Segments(new string('a', 160)));
        Assert.Equal(2, SmsChannel.Segments(new string('a', 161)));
        Assert.Equal(1, SmsChannel.Segments("ção " + new string('a', 150)));
        Assert.Equal(400, Assert.Throws<CrmException>(() => SmsChannel.Prepare(new string('a', 460))).Status);
    }
    [Theory] [InlineData("5511987654321", true)] [InlineData("551133334444", false)] [InlineData("5501987654321", false)] [InlineData("447860088970", true)]
    public void OnlyMobilesReceiveSms(string phone, bool expected) => Assert.Equal(expected, SmsChannel.Mobile(phone));

    [Fact] public async Task InfobipRequestUsesTheSameAccountAndOurIdForReports()
    {
        using var r = SmsSender.Build(new("infobip", "SemDor", "key"), "https://x.api.infobip.com/", Mobile, "Texto", "id-1");
        Assert.Equal("https://x.api.infobip.com/sms/2/text/advanced", r.RequestUri!.ToString());
        Assert.Equal("App key", r.Headers.Authorization!.ToString());
        using var body = JsonDocument.Parse(await r.Content!.ReadAsStringAsync());
        var m = body.RootElement.GetProperty("messages")[0];
        Assert.Equal("SemDor", m.GetProperty("from").GetString());
        Assert.Equal("id-1", m.GetProperty("destinations")[0].GetProperty("messageId").GetString());
        Assert.Equal(Mobile, m.GetProperty("destinations")[0].GetProperty("to").GetString());
    }
    [Fact] public async Task OtherProvidersFollowTheirFormats()
    {
        using var twilio = SmsSender.Build(new("twilio", "+15550001", "tok", "AC" + new string('a', 32), "https://api.twilio.com/x"), "", Mobile, "Oi", "id");
        Assert.Contains("To=%2B" + Mobile, await twilio.Content!.ReadAsStringAsync());
        using var zenvia = SmsSender.Build(new("zenvia", "semdor", "tok", Endpoint: "https://api.zenvia.com/v2/channels/sms/messages"), "", Mobile, "Oi", "id");
        Assert.Equal("tok", zenvia.Headers.GetValues("X-API-TOKEN").Single());
        using var filled = JsonDocument.Parse(SmsSender.Fill(SmsOptions.DefaultBody, "5511", "a \"b\"", "", "id"));
        Assert.Equal("+5511", filled.RootElement.GetProperty("to").GetString()); Assert.Equal("a \"b\"", filled.RootElement.GetProperty("message").GetString());
    }
    [Fact] public void InboundParsersUnderstandInfobipZenviaAndGeneric()
    {
        using var infobip = JsonDocument.Parse($$$"""{"results":[{"messageId":"a1","from":"{{{Mobile}}}","to":"SemDor","text":"LIGAR","receivedAt":"2026-10-01T10:00:00.000+0000"}]}""");
        var a = Assert.Single(SmsWebhooks.Parse(infobip.RootElement));
        Assert.Equal(SmsChannel.Sender, a.Sender); Assert.Equal(Mobile, a.Contact); Assert.Equal("LIGAR", a.Text); Assert.Equal("sms:a1", a.Id);
        using var zenvia = JsonDocument.Parse($$$"""{"type":"MESSAGE","message":{"id":"z1","from":"{{{Mobile}}}","direction":"IN","contents":[{"type":"text","text":"Oi"}]}}""");
        Assert.Equal("Oi", Assert.Single(SmsWebhooks.Parse(zenvia.RootElement)).Text);
        using var generic = JsonDocument.Parse("""{"id":"g1","from":"+55 (11) 98765-0001","text":"Bom dia"}""");
        Assert.Equal(Mobile, Assert.Single(SmsWebhooks.Parse(generic.RootElement)).Contact);
        using var report = JsonDocument.Parse("""[{"id":"x","status":"DELIVERED"},{"id":"y","status":"pending"}]""");
        Assert.Equal("delivered", Assert.Single(SmsWebhooks.ParseReports(report.RootElement)).Status);
    }
    [Fact] public void SmsIsRejectedWhenTheChannelIsOff()
    {
        var off = new Settings { Demo = true, Database = Path.Combine(dir, "off.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        Assert.Equal(400, Assert.Throws<CrmException>(() => new Store(off).Receive([new("sms:1", SmsChannel.Sender, Mobile, Mobile, "Oi", "TEXT", DateTimeOffset.UtcNow)])).Status);
    }
    [Fact] public void IncomingSmsOpensAConversationOfTheSmsChannel()
    {
        var c = IncomingSms();
        Assert.Equal("sms", c.Channel); Assert.Equal("Recepção", c.Queue);
        Assert.Equal("whatsapp", new Conversation { Sender = "sender" }.Channel);
    }
    [Fact] public void ReplyIsStoredAsTheGsmTextThatLeavesAndHasNo24hWindow()
    {
        var c = IncomingSms();
        c = store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        // Force an old conversation: SMS has no WhatsApp 24h window.
        var id = Guid.NewGuid().ToString();
        var r = store.Reserve(c.Id, "ana", new(c.Version, id, "Olá! Sessão confirmada às 14h."));
        Assert.Equal("Ola! Sessao confirmada as 14h.", r.Message.Text);
        // A retry with the same id and the same typed text is idempotent.
        var again = store.Reserve(c.Id, "ana", new(c.Version, id, "Olá! Sessão confirmada às 14h."));
        Assert.False(again.Created);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Reserve(c.Id, "ana", new(store.Get(c.Id).Version, Guid.NewGuid().ToString(), "Modelo", Template: new("x", "pt_BR", [])))).Status);
    }
    [Fact] public async Task ChannelSenderRoutesByConversationChannel()
    {
        var sender = new ChannelSender(new InfobipSender(settings, new HttpClient()), new SmsSender(settings, new HttpClient()));
        Assert.Equal("simulated", (await sender.Send(new Conversation { Sender = SmsChannel.Sender, Contact = Mobile }, new Message { Text = "Oi" })).Status);
        Assert.Equal("failed", (await sender.Send(new Conversation { Sender = SmsChannel.Sender, Contact = "551133334444" }, new Message { Text = "Oi" })).Status);
        Assert.Equal("failed", (await sender.Send(new Conversation { Sender = SmsChannel.Sender, Contact = Mobile }, new Message { Text = "Oi", AttachmentId = "a" })).Status);
        Assert.Equal("simulated", (await sender.Send(new Conversation { Sender = "sender", Contact = Mobile }, new Message { Text = "Oi" })).Status);
    }
    [Fact] public void MenusBecomeNumberedLines()
    {
        var text = SmsChannel.Render(new Message { Interactive = new("Escolha:", [new("MENU:j:1", "Agendar"), new("MENU:j:2", "Financeiro"), new("HUMAN:c", "Falar com atendente")]) });
        Assert.Equal("Escolha:\n1 - Agendar\n2 - Financeiro\nResponda ATENDENTE para falar com a equipe.", text);
    }
    [Fact] public void StopBySmsSuspendsMarketingOnWhatsAppToo()
    {
        IncomingSms("PARAR");
        var whatsapp = store.Start("ana", new("sender", Mobile, "Pessoa"));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.Reserve(whatsapp.Id, "ana", new(whatsapp.Version, Guid.NewGuid().ToString(), "x"),
            new Message { Type = "TEMPLATE", Template = new("promo", "pt_BR", []), Text = "Promo", TemplateCategory = "MARKETING" })).Status);
        var ack = store.Jobs().Single(j => j.Kind == "ack");
        Assert.Contains("WhatsApp e no SMS", ack.Text);
    }
    [Fact] public void StartingAnSmsConversationRequiresAMobile()
    {
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Start("ana", new(SmsChannel.Sender, "551133334444", "Fixo"))).Status);
        Assert.Equal("sms", store.Start("ana", new(SmsChannel.Sender, Mobile, "Pessoa")).Channel);
    }

    // Recall by SMS.
    static RecallCandidate Candidate(int id = 1, string phone = Mobile) => new("bsv:" + id, id, "Maria Silva", phone, "bsv", "BSV", DateOnly.FromDateTime(DateTime.Today.AddDays(-90)), 90, null, "rev", true, "", null, null);
    RecallConfig Configure(string channel, string template = "recall_semdor")
    {
        var c = store.RecallConfig(); c.Enabled = true; c.TemplateName = template; c.StartHour = 0; c.EndHour = 24; c.WeekdaysOnly = false; c.Channel = channel;
        foreach (var r in c.Rules) r.Enabled = true; return store.SaveRecall(c, "ana", workspace);
    }
    [Fact] public void SmsRecallTextMustOfferStopAndFitTwoParts()
    {
        var c = store.RecallConfig(); c.Channel = "sms"; c.SmsText = "Ola {nome}, volte!";
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveRecall(c, "ana", workspace)).Status);
        c.SmsText = "Ola {nome}, " + new string('a', 320) + " PARAR";
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveRecall(c, "ana", workspace)).Status);
        c.SmsText = "Olá {nome}! Responda PARAR para não receber."; var saved = store.SaveRecall(c, "ana", workspace);
        Assert.Equal("Ola {nome}! Responda PARAR para nao receber.", saved.SmsText);
    }
    [Fact] public async Task SmsRecallSendsTheInvitationByTheSmsChannel()
    {
        Configure("sms"); var clinic = new FakeClinic(Candidate(), Candidate(2, "551133334444")); var sender = new RecordingSender();
        var worker = new ClinicFlowWorker(store, clinic, sender, new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance);
        await worker.Tick(default);
        var sent = Assert.Single(sender.Sent);
        Assert.Equal("sms", sent.Conversation.Channel); Assert.StartsWith("Ola Maria,", sent.Message.Text); Assert.Contains("PARAR", sent.Message.Text);
        Assert.Contains(store.RecallPreview(DateTimeOffset.UtcNow), p => p.Reason == "Sem celular para SMS");
        await worker.Tick(default); // the clinic history is written on the next round, never by resending
        Assert.Single(sender.Sent); Assert.Equal("sms", clinic.Notices.Single().Channel);
    }
    [Fact] public async Task FailedWhatsAppRecallGoesOnceBySmsWithoutUsingTheDailyLimit()
    {
        var config = Configure("whatsapp-sms"); config.DailyLimit = 1; store.SaveRecall(config, "ana", workspace);
        var clinic = new FakeClinic(Candidate()); var sender = new RecordingSender { WhatsAppResult = "failed" };
        var worker = new ClinicFlowWorker(store, clinic, sender, new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance);
        await worker.Tick(default); await worker.Tick(default); await worker.Tick(default);
        Assert.Equal(["whatsapp", "sms"], sender.Sent.Select(s => s.Conversation.Channel));
        Assert.Equal("sms-fallback", store.Jobs().Single(j => j.Kind == "recall" && j.State == "simulated").Channel);
        Assert.Single(clinic.Notices);
    }
    [Fact] public async Task MissingWhatsAppTemplateFallsBackToSms()
    {
        Configure("whatsapp-sms", "modelo_inexistente"); var clinic = new FakeClinic(Candidate()); var sender = new RecordingSender();
        var worker = new ClinicFlowWorker(store, clinic, sender, new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance);
        await worker.Tick(default); await worker.Tick(default);
        Assert.Equal("sms", Assert.Single(sender.Sent).Conversation.Channel);
        Assert.Contains(store.Jobs(), j => j.State == "skipped" && j.Description.Contains("reprogramado por SMS"));
    }
    [Fact] public async Task OnlyWhatsAppChannelNeverFallsBack()
    {
        Configure("whatsapp"); var clinic = new FakeClinic(Candidate()); var sender = new RecordingSender { WhatsAppResult = "failed" };
        var worker = new ClinicFlowWorker(store, clinic, sender, new RichMessaging(settings, new HttpClient()), NullLogger<ClinicFlowWorker>.Instance);
        await worker.Tick(default); await worker.Tick(default);
        Assert.Single(sender.Sent);
    }

    sealed class RecordingSender : IMessageSender
    {
        public string WhatsAppResult = "simulated"; public List<(Conversation Conversation, Message Message)> Sent = [];
        public Task<SendResult> Send(Conversation c, Message m) { Sent.Add((c, m)); return Task.FromResult(new SendResult(SmsChannel.Is(c) ? "simulated" : WhatsAppResult, null)); }
    }
    sealed class FakeClinic(params RecallCandidate[] candidates) : IClinicConnector
    {
        public List<RecallNotice> Notices = [];
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow, [], []));
        public Task<ClinicDecisionResult> Decide(ClinicDecision c, CancellationToken ct) => throw new InvalidOperationException();
        public Task<RecallSnapshot> Recall(CancellationToken ct) => Task.FromResult(new RecallSnapshot(DateTimeOffset.UtcNow, candidates));
        public Task<ClinicDecisionResult> RecordRecall(RecallNotice n, CancellationToken ct) { Notices.Add(n); return Task.FromResult(new ClinicDecisionResult("recorded", "ok")); }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
