using System.Net;
using System.Text;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ProfessionalTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-pro-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    readonly MediaStore media;
    readonly IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
    public ProfessionalTests()
    {
        Directory.CreateDirectory(dir);
        settings = new Settings { Demo = true, Database = Path.Combine(dir, "crm.db"), BaseUrl = "https://example.api.infobip.com",
            Inboxes = [new("5511000000001", "Clínica")], Agents = [new("ana", "Ana"), new("bia", "Bia")] };
        store = new(settings); workspace = new(settings);
        media = new(settings, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CRM_PUBLIC_URL"] = "https://clinic.example" }).Build(), protection, new NoClients());
    }
    Conversation Owned(DateTimeOffset? at = null)
    {
        store.Receive([new("in1", settings.Inboxes[0].Sender, "5511999990001", "Exemplo", "Olá", "TEXT", at ?? DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); return store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
    }
    [Fact] public void ReadMarkersArePerAgentMonotonicAndDoNotChangeConversationVersion()
    {
        var c = Owned(); store.MarkRead(c.Id, "ana", 1); store.MarkRead(c.Id, "ana", 0);
        Assert.Equal(1, store.ReadMarkers("ana")[c.Id]); Assert.Empty(store.ReadMarkers("bia"));
        Assert.Equal(c.Version, store.Get(c.Id).Version);
        Assert.Throws<CrmException>(() => store.MarkRead(c.Id, "ana", 2));
    }
    [Fact] public void MarkUnreadLowersOnlyTheCallersMarkerToTheLastIncomingAndReadMovesItUpAgain()
    {
        var c = Owned();
        store.Receive([new("in2", c.Sender, c.Contact, "Exemplo", "Tudo bem?", "TEXT", DateTimeOffset.UtcNow)]);
        c = store.Get(c.Id); var auditoria = c.Audit.Count;
        store.MarkRead(c.Id, "ana", 2); store.MarkRead(c.Id, "bia", 2);
        store.MarkUnread(c.Id, "ana");
        Assert.Equal(1, store.ReadMarkers("ana")[c.Id]); Assert.Equal(2, store.ReadMarkers("bia")[c.Id]);
        store.MarkUnread(c.Id, "ana"); // repetir é inofensivo: continua só a última
        Assert.Equal(1, store.ReadMarkers("ana")[c.Id]);
        // Sem versão nova e sem linha no histórico: é estado da tela de quem pediu.
        Assert.Equal((c.Version, auditoria), (store.Get(c.Id).Version, store.Get(c.Id).Audit.Count));
        Assert.Contains(c.Id, store.ReadMarkerChanges("ana").Keys);
        // Abrir a conversa (/read com a contagem de recebidas) sobe a marca de novo.
        store.MarkRead(c.Id, "ana", 2);
        Assert.Equal(2, store.ReadMarkers("ana")[c.Id]);
    }
    [Fact] public void MarkUnreadWithoutIncomingMessageIsRejected()
    {
        var c = store.Start("ana", new(settings.Inboxes[0].Sender, "5511999990001", "Exemplo"));
        var e = Assert.Throws<CrmException>(() => store.MarkUnread(c.Id, "ana"));
        Assert.Equal((400, "Não há mensagem recebida para marcar como não lida."), (e.Status, e.Message));
        Assert.Empty(store.ReadMarkers("ana")); Assert.Empty(store.ReadMarkerChanges("ana"));
    }
    [Fact] public async Task NewConversationRequiresApprovedTemplateUntilContactReplies()
    {
        var c = store.Start("ana", new(settings.Inboxes[0].Sender, "5511999990001", "Exemplo"));
        Assert.Equal(c.Id, store.Start("ana", new(c.Sender, c.Contact, c.Name)).Id);
        Assert.Throws<CrmException>(() => store.Reserve(c.Id, "ana", new(c.Version, Guid.NewGuid().ToString(), "Olá")));
        var input = new Reply(c.Version, Guid.NewGuid().ToString(), "", Template: new("confirmacao_exemplo", "pt_BR", ["Exemplo", "amanhã às 10h"]));
        var rich = new RichMessaging(settings, new HttpClient());
        var prepared = await rich.Prepare(c, "ana", input, media);
        var result = store.Reserve(c.Id, "ana", input, prepared); Assert.True(result.Created); Assert.Contains("amanhã às 10h", result.Message.Text);
        Assert.False(store.Reserve(c.Id, "ana", input, result.Message).Created);
        Assert.Throws<CrmException>(() => store.Reserve(c.Id, "ana", input with { Template = input.Template! with { Parameters = ["Outra", "amanhã"] } }, result.Message));
        await Assert.ThrowsAsync<CrmException>(() => rich.Prepare(c, "ana", input with { Template = new("inventado", "pt_BR", []) }, media));
    }
    [Fact] public async Task AttachmentIsBoundToUploaderAndConversationAndQuoteMustBeInbound()
    {
        var c = Owned(); using var bytes = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\nexample"));
        var a = await media.Save(c.Id, "ana", "../../arquivo.pdf", bytes, default);
        var rich = new RichMessaging(settings, new HttpClient());
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "Exame", a.Id, ReplyToId: "in1");
        var prepared = await rich.Prepare(c, "ana", reply, media); Assert.Equal("DOCUMENT", prepared!.Type); Assert.Equal("arquivo.pdf", a.Name);
        await Assert.ThrowsAsync<CrmException>(() => rich.Prepare(c, "bia", reply, media));
        await Assert.ThrowsAsync<CrmException>(() => rich.Prepare(c, "ana", reply with { ReplyToId = "other" }, media));
        store.Reserve(c.Id, "ana", reply, prepared);
        Assert.Throws<CrmException>(() => store.Reserve(c.Id, "ana", reply with { Text = "Alterado" }, prepared));
    }
    [Fact] public async Task MediaDeliveryCapabilityRejectsOtherFilesAndExpiredTokens()
    {
        using var data = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\nexample"));
        var a = await media.Save("conversation", "ana", "arquivo.pdf", data, default);
        var token = media.DeliveryUrl(a.Id).Split('/').Last(); Assert.Equal(a.Id, media.VerifyDelivery(a.Id, token).Id);
        Assert.Throws<CrmException>(() => media.VerifyDelivery(Guid.NewGuid().ToString("N"), token));
        var expired = protection.CreateProtector("Crm.MediaDelivery.v1").ToTimeLimitedDataProtector().Protect(a.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Throws<CrmException>(() => media.VerifyDelivery(a.Id, expired));
        Assert.Throws<CrmException>(() => media.Get("../../secrets"));
    }
    [Theory]
    [InlineData("https://attacker.example/whatsapp/1/senders/123/media/1")]
    [InlineData("http://example.api.infobip.com/whatsapp/1/senders/123/media/1")]
    [InlineData("https://example.api.infobip.com:444/whatsapp/1/senders/123/media/1")]
    [InlineData("https://example.api.infobip.com/account")]
    public void RemoteMediaCannotSendCredentialsToAnotherOrigin(string url) => Assert.False(media.TrustedIncomingUrl(url));
    [Fact] public void ActiveHtmlIsRejectedEvenWhenClaimedToBeAnImage()
    { Assert.Throws<CrmException>(() => MediaStore.Identify(Encoding.UTF8.GetBytes("<html><script>alert(1)</script>"))); }
    [Fact] public void OnlyAdministratorCanChangeRolesAndLastAdministratorIsPreserved()
    {
        var ana = workspace.Team().Single(t => t.Id == "ana"); var bia = workspace.Team().Single(t => t.Id == "bia");
        bia.Role = "admin"; Assert.Throws<CrmException>(() => workspace.SaveTeam(bia, "bia"));
        ana.Role = "attendant"; Assert.Throws<CrmException>(() => workspace.SaveTeam(ana, "ana"));
        workspace.SaveTeam(bia, "ana"); Assert.True(workspace.Manager("bia"));
        workspace.SetAvailability("bia", false); Assert.Equal("admin", workspace.Team().Single(t => t.Id == "bia").Role);
    }
    [Fact] public void AutomaticDistributionSkipsPausedAndOtherQueueAgents()
    {
        var sessions = new ReceptionSessions(settings); foreach (var actor in settings.Agents) { var id = sessions.Start(actor.Id); sessions.Touch(id, actor.Id); }
        workspace.SetAvailability("ana", false);
        var bia = workspace.Team().Single(t => t.Id == "bia"); bia.Queues = ["Financeiro"]; workspace.SaveTeam(bia, "ana");
        workspace.SaveRule(new RoutingRule { Id = Guid.NewGuid().ToString(), Name = "Triagem", Enabled = true, Assignment = "balanced", Queue = "Agendamento" }, "ana");
        store.Receive([new("in1", settings.Inboxes[0].Sender, "5511999990001", "Exemplo", "Olá", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Null(store.List().Single().AgentId); Assert.Equal("Agendamento", store.List().Single().Queue);
    }
    [Fact] public async Task ProviderUsesDocumentContextAndTemplateEnvelope()
    {
        var handler = new CaptureHandler(); var sender = new InfobipSender(new Settings { SendEnabled = true, TestRecipient = "contact", BaseUrl = "https://example.api.infobip.com", ApiKey = "fake" }, new HttpClient(handler));
        var c = new Conversation { Sender = "sender", Contact = "contact" };
        Assert.Equal("accepted", (await sender.Send(c, new Message { Id = "id", Type = "DOCUMENT", Text = "Legenda", AttachmentId = "a", MediaUrl = "https://clinic.example/file", FileName = "arquivo.pdf", ReplyToId = "incoming" })).Status);
        Assert.EndsWith("/document", handler.Path); using var document = JsonDocument.Parse(handler.Body!);
        Assert.Equal("incoming", document.RootElement.GetProperty("context").GetProperty("replyToMessageId").GetString());
        Assert.Equal("arquivo.pdf", document.RootElement.GetProperty("content").GetProperty("filename").GetString());
        Assert.Equal("accepted", (await sender.Send(c, new Message { Id = "id", Type = "TEMPLATE", Template = new("modelo", "pt_BR", ["Exemplo"]) })).Status);
        Assert.EndsWith("/template", handler.Path); using var template = JsonDocument.Parse(handler.Body!);
        Assert.Equal("Exemplo", template.RootElement.GetProperty("messages")[0].GetProperty("content").GetProperty("templateData").GetProperty("body").GetProperty("placeholders")[0].GetString());
    }
    [Fact] public async Task ProviderCancellationReachesTheRequestAndKeepsAnAmbiguousOutcome()
    {
        var handler = new CancellationHandler(); using var client = new HttpClient(handler);
        var sender = new InfobipSender(new Settings { SendEnabled = true, TestRecipient = "contact", BaseUrl = "https://example.api.infobip.com", ApiKey = "fake" }, client);
        using var cancel = new CancellationTokenSource();
        var pending = sender.Send(new Conversation { Sender = "sender", Contact = "contact" }, new Message { Id = "id", Text = "Mensagem fictícia" }, cancel.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)); cancel.Cancel();
        Assert.Equal("uncertain", (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.True(handler.ObservedCancellation); Assert.Equal(1, handler.Calls);
    }
    sealed class CancellationHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ObservedCancellation; public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { ObservedCancellation = true; throw; }
            throw new InvalidOperationException("Ensaio deveria ser cancelado");
        }
    }
    sealed class CaptureHandler : HttpMessageHandler
    {
        public string? Path, Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsolutePath; Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var item = "{\"messageId\":\"id\",\"status\":{\"groupName\":\"PENDING\"}}";
            return new(HttpStatusCode.OK) { Content = new StringContent(Path.EndsWith("template") ? "{\"messages\":[" + item + "]}" : item) };
        }
    }
    sealed class NoClients : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new InvalidOperationException("Unexpected external request"); }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
