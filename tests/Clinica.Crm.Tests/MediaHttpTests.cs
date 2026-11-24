using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Clinica.Crm;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class MediaHttpTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-media-http-" + Guid.NewGuid().ToString("N"));
    readonly WebApplicationFactory<Program> factory;
    readonly Store store; readonly WorkspaceStore workspace; readonly MediaStore media;
    readonly GatedHandler handler = new(); readonly Converter converter = new();
    readonly Conversation conversation;
    public MediaHttpTests() {
        Directory.CreateDirectory(dir);
        var agents = new[] { new Agent("admin", "Gestão"), new Agent("ana", "Recepção"), new Agent("bia", "Financeiro") };
        File.WriteAllText(Path.Combine(dir, "agents.json"), JsonSerializer.Serialize(agents.Select(a => a with {
            PasswordHash = new PasswordHasher<Agent>().HashPassword(a, "test-password") })));
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => {
            b.UseEnvironment("Development");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> {
                ["CRM_DEMO"] = "false", ["CRM_SEND_ENABLED"] = "false", ["CRM_DATA_DIR"] = dir,
                ["CRM_AGENTS_FILE"] = Path.Combine(dir, "agents.json"), ["CRM_PUBLIC_URL"] = "https://crm.example",
                ["META_WA_TOKEN"] = "token-sintetico-da-meta-0000", ["META_WA_PHONE_NUMBER_ID"] = "1098765432101", ["META_WA_VERIFY_TOKEN"] = "verificacao-sintetica-24-caracteres", ["META_WA_APP_SECRET"] = "segredo-sintetico-do-app",
                ["META_WA_SENDER"] = "5511000000001", ["META_WA_TEST_RECIPIENT"] = "5511999990001",
                ["CRM_WEBHOOK_PASSWORD"] = "synthetic-webhook-password-32-characters"
            }));
            b.ConfigureServices(s => {
                s.RemoveAll<IHttpClientFactory>(); s.AddSingleton<IHttpClientFactory>(new Clients(handler));
                s.RemoveAll<IAudioConverter>(); s.AddSingleton<IAudioConverter>(converter);
            });
        });
        using var client = factory.CreateClient();
        store = factory.Services.GetRequiredService<Store>(); workspace = factory.Services.GetRequiredService<WorkspaceStore>();
        media = factory.Services.GetRequiredService<MediaStore>();
        foreach (var (id, queue) in new[] { ("ana", "Recepção"), ("bia", "Financeiro") }) {
            var profile = workspace.Team().Single(p => p.Id == id); profile.Queues = [queue]; workspace.SaveTeam(profile, "admin");
        }
        store.Receive([new("synthetic-question", "5511000000001", "5511999990001", "Paciente fictício", "Documento fictício", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); conversation = store.TakeHuman(c.Id, "ana", c.Version);
    }
    async Task<HttpClient> Client(string actor) {
        var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        async Task Token() {
            var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        }
        await Token(); (await client.PostAsJsonAsync("/api/login", new Login(actor, "test-password"))).EnsureSuccessStatusCode(); await Token(); return client;
    }
    async Task<Attachment> Save(string name = "Documento fictício.pdf") {
        using var bytes = new MemoryStream("%PDF-1.4\nsynthetic contents"u8.ToArray());
        return await media.Save(conversation.Id, "ana", name, bytes, default);
    }
    [Fact] public async Task SentFileAndHistoryFollowTransferButUnsentDraftRemainsPrivate() {
        var sent = await Save(); var draft = await Save("Rascunho.pdf");
        var reply = new Reply(conversation.Version, Guid.NewGuid().ToString(), "Documento", sent.Id);
        var prepared = await factory.Services.GetRequiredService<RichMessaging>().Prepare(conversation, "ana", reply, media);
        store.Reserve(conversation.Id, "ana", reply, prepared); store.Complete(conversation.Id, reply.Id, new("accepted"));
        var c = store.Get(conversation.Id); store.Change(c.Id, "ana", "transfer", new(c.Version, "bia", "Financeiro"));
        using var old = await Client("ana"); using var next = await Client("bia");
        Assert.Equal(HttpStatusCode.Forbidden, (await old.GetAsync("/api/attachments/" + sent.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await next.GetAsync("/api/attachments/" + sent.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await next.GetAsync("/api/attachments/" + draft.Id)).StatusCode);
        var transferred = await next.GetFromJsonAsync<Conversation>("/api/conversations/" + c.Id);
        Assert.Equal(conversation.Sender, transferred!.Sender); Assert.Equal(2, transferred.Messages.Count);
    }
    [Fact] public async Task ProtectedDownloadHasFilenameAndSupportsPartialPlayback() {
        var a = await Save("../../Arquivo fictício.pdf"); using var client = await Client("ana");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/attachments/" + a.Id + "?download=true");
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 4);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode); Assert.Equal("%PDF-", await response.Content.ReadAsStringAsync());
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("Arquivo", response.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/attachments/" + a.Id)).StatusCode);
    }
    [Fact] public async Task SlowIncomingDownloadRechecksQueueBeforeReturningBytes() {
        store.Receive([new("synthetic-pdf", conversation.Sender, conversation.Contact, conversation.Name, "", "DOCUMENT", DateTimeOffset.UtcNow,
            MediaUrl: "meta-media:123456", FileName: "ficticio.pdf")]);
        using var client = await Client("ana");
        var responseTask = client.GetAsync($"/api/conversations/{conversation.Id}/media/synthetic-pdf");
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var p = workspace.Team().Single(x => x.Id == "ana"); p.Queues = ["Agendamento"]; workspace.SaveTeam(p, "admin");
        handler.Release.TrySetResult(); using var response = await responseTask;
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); Assert.DoesNotContain("%PDF", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, handler.Calls);
    }
    // Todos escrevem (nov/2026): a conversa mudar de dono durante a conversão não recusa mais o arquivo.
    [Fact] public async Task SlowConversionStillReturnsTheFileAfterOwnershipChanges() {
        using var client = await Client("ana"); using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("OggS synthetic source"u8.ToArray()), "file", "Gravação.ogg"); form.Add(new StringContent("true"), "recording");
        var responseTask = client.PostAsync($"/api/conversations/{conversation.Id}/attachments", form);
        await converter.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var c = store.Get(conversation.Id); store.Change(c.Id, "ana", "transfer", new(c.Version, "admin", "Recepção"));
        converter.Release.TrySetResult(); using var response = await responseTask;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
    [Fact] public async Task UnassignedConversationAcceptsTheFileAndSendingTakesIt() {
        // Uma conversa nova, sem responsável: é o caso da recepção (o clipe aceso, ninguém assumiu).
        store.Receive([new("synthetic-second", "5511000000001", "5511999990002", "Outro paciente", "Mando o exame?", "TEXT", DateTimeOffset.UtcNow)]);
        var nova = store.List().Single(x => x.Contact == "5511999990002"); Assert.Null(nova.AgentId);
        using var client = await Client("ana"); using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("%PDF-1.4 synthetic"u8.ToArray()), "file", "Laudo.pdf");
        using var response = await client.PostAsync($"/api/conversations/{nova.Id}/attachments", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var a = await response.Content.ReadFromJsonAsync<Attachment>();
        var latest = store.Get(nova.Id); var reply = new Reply(latest.Version, Guid.NewGuid().ToString(), "", a!.Id);
        var prepared = await factory.Services.GetRequiredService<RichMessaging>().Prepare(latest, "ana", reply, media);
        store.Reserve(nova.Id, "ana", reply, prepared);
        Assert.Equal("ana", store.Get(nova.Id).AgentId);
    }
    // Todos escrevem (nov/2026): quem vê a fila anexa na conversa de outra pessoa.
    [Fact] public async Task ConversationOfAnotherAgentAcceptsTheFile() {
        var p = workspace.Team().Single(x => x.Id == "bia"); p.Queues = ["Recepção"]; workspace.SaveTeam(p, "admin");
        using var client = await Client("bia"); using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("%PDF-1.4 synthetic"u8.ToArray()), "file", "Laudo.pdf");
        var status = (await client.PostAsync($"/api/conversations/{conversation.Id}/attachments", form)).StatusCode;
        Assert.Equal(HttpStatusCode.OK, status);
    }
    [Fact] public async Task UploadRequiresCsrfAndRejectsAmbiguousRecordingFlag() {
        using var client = await Client("ana");
        using var invalid = new MultipartFormDataContent(); invalid.Add(new ByteArrayContent("%PDF-1.4"u8.ToArray()), "file", "ficticio.pdf");
        invalid.Add(new StringContent("true"), "recording"); invalid.Add(new StringContent("false"), "recording");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/conversations/{conversation.Id}/attachments", invalid)).StatusCode);
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var plain = new MultipartFormDataContent(); plain.Add(new ByteArrayContent("%PDF-1.4"u8.ToArray()), "file", "ficticio.pdf");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/conversations/{conversation.Id}/attachments", plain)).StatusCode);
        Assert.False(Directory.Exists(Path.Combine(dir, "media")));
    }
    sealed class GatedHandler : HttpMessageHandler {
        public int Calls; public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            // A Meta entrega a mídia em dois passos: a Graph API devolve o endereço temporário, e só ele traz o arquivo.
            if (request.RequestUri!.Host == "graph.facebook.com") return new(HttpStatusCode.OK) { Content = new StringContent("{\"url\":\"https://lookaside.fbsbx.com/midia-ficticia\"}") };
            Interlocked.Increment(ref Calls); Started.TrySetResult(); await Release.Task.WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent("%PDF-1.4\nsynthetic provider"u8.ToArray()) };
        }
    }
    sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory {
        readonly HttpClient client = new(handler); public HttpClient CreateClient(string name) => client;
    }
    sealed class Converter : IAudioConverter {
        public bool Available => true;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task Convert(byte[] input, string destination, CancellationToken ct) {
            Started.TrySetResult(); await Release.Task.WaitAsync(ct); await File.WriteAllBytesAsync(destination, "OggS synthetic OpusHead output"u8.ToArray(), ct);
        }
    }
    public void Dispose() { factory.Dispose(); Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
