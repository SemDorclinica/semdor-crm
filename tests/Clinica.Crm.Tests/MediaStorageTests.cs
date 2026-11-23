using System.Net;
using System.Text;
using Clinica.Crm;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class MediaStorageTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-media-" + Guid.NewGuid());
    readonly Settings settings;
    public MediaStorageTests() { Directory.CreateDirectory(dir); settings = new() { Demo = true, Database = Path.Combine(dir, "crm.db"), Meta = new(true, "token-sintetico-da-meta-0000", "1098765432101", "5511000000001", "verificacao-sintetica-24-caracteres", "segredo-sintetico-do-app", "v21.0") }; }
    MediaStore Media(IAudioConverter? converter = null, IHttpClientFactory? clients = null) => new(settings, new ConfigurationBuilder().Build(), new EphemeralDataProtectionProvider(), clients ?? new NoClients(), converter);
    string[] Files() => Directory.Exists(Path.Combine(dir, "media")) ? Directory.GetFiles(Path.Combine(dir, "media")) : [];
    static MemoryStream Webm() => new(new byte[] { 26, 69, 223, 163, 1, 2, 3 });
    [Fact] public async Task ConversionOnlyPublishesACompletePairAndNormalizesRecordingToOpus() {
        var converter = new Converter(); var media = Media(converter); using var bytes = Webm();
        var task = media.Save("conversation", "ana", "Gravação.webm", bytes, default, true);
        await converter.Started.Task; var part = Assert.Single(Files()); Assert.EndsWith(".bin.part", part);
        var id = Path.GetFileName(part).Replace(".bin.part", ""); Assert.Equal(404, Assert.Throws<CrmException>(() => media.Get(id)).Status);
        converter.Release.TrySetResult(); var a = await task;
        Assert.Equal("AUDIO", a.Type); Assert.Equal("audio/ogg", a.Mime); Assert.EndsWith(".ogg", a.Name); Assert.Equal(a, media.Get(a.Id));
        Assert.Equal(2, Files().Length); Assert.DoesNotContain(Files(), f => f.EndsWith(".part"));
    }
    [Fact] public async Task CancellationAndConversionFailureDoNotLeavePrivatePartialFiles() {
        foreach (var failure in new[] { false, true }) {
            var converter = new Converter { Fail = failure }; var media = Media(converter); using var bytes = Webm(); using var cancel = new CancellationTokenSource();
            var task = media.Save("conversation", "ana", "Gravação.webm", bytes, cancel.Token, true); await converter.Started.Task;
            if (failure) { converter.Release.TrySetResult(); Assert.Equal(400, (await Assert.ThrowsAsync<CrmException>(() => task)).Status); }
            else { cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task); }
            Assert.Empty(Files());
        }
    }
    [Fact] public async Task InvalidConvertedBytesAreRejectedAndRemoved() {
        var converter = new Converter { Invalid = true }; converter.Release.TrySetResult(); using var bytes = Webm();
        Assert.Equal(400, (await Assert.ThrowsAsync<CrmException>(() => Media(converter).Save("conversation", "ana", "Gravação.webm", bytes, default, true))).Status);
        Assert.Empty(Files());
    }
    [Fact] public async Task RecordingFlagCannotTurnADocumentIntoAudio() {
        var converter = new Converter(); using var bytes = new MemoryStream("%PDF-1.4\nexample"u8.ToArray());
        Assert.Equal(400, (await Assert.ThrowsAsync<CrmException>(() => Media(converter).Save("conversation", "ana", "x.pdf", bytes, default, true))).Status);
        Assert.False(converter.Started.Task.IsCompleted); Assert.Empty(Files());
    }
    [Fact] public async Task Mp4RecorderIsNormalizedWhileRegularVideoKeepsItsType() {
        var mp4 = new byte[] { 0, 0, 0, 20 }.Concat("ftypisommore"u8.ToArray()).ToArray(); var converter = new Converter(); converter.Release.TrySetResult(); var media = Media(converter);
        using var recording = new MemoryStream(mp4); var a = await media.Save("conversation", "ana", "Gravação.m4a", recording, default, true);
        Assert.Equal("AUDIO", a.Type); Assert.EndsWith(".ogg", a.Name);
        using var video = new MemoryStream(mp4); var v = await media.Save("conversation", "ana", "Vídeo.mp4", video, default);
        Assert.Equal("VIDEO", v.Type); Assert.EndsWith(".mp4", v.Name);
    }
    [Theory][InlineData("m4a", "audio/mp4")][InlineData("aac", "audio/aac")][InlineData("amr", "audio/amr")][InlineData("mp3", "audio/mpeg")]
    public void AudioSignatureDoesNotBecomeAVideoOrADifferentCodec(string type, string mime) {
        var bytes = type switch { "m4a" => new byte[] { 0, 0, 0, 24 }.Concat("ftypM4A more"u8.ToArray()).ToArray(), "aac" => new byte[] { 255, 241, 1, 2 }, "amr" => "#!AMR\nexample"u8.ToArray(), _ => new byte[] { 255, 251, 1, 2 } };
        var result = MediaStore.Identify(bytes); Assert.Equal(mime, result.Mime); Assert.Equal("AUDIO", result.Type); Assert.Equal("." + type, result.Extension);
    }
    [Fact] public async Task CorruptedMetadataOrBinaryCannotBePresentedAsACompleteFile() {
        var media = Media(); using var bytes = new MemoryStream("%PDF-1.4\nexample"u8.ToArray()); var a = await media.Save("conversation", "ana", "arquivo.pdf", bytes, default);
        File.AppendAllText(media.FilePath(a.Id), "changed"); Assert.Equal(409, Assert.Throws<CrmException>(() => media.Get(a.Id)).Status);
        File.WriteAllText(Path.ChangeExtension(media.FilePath(a.Id), ".json"), "broken"); Assert.Equal(409, Assert.Throws<CrmException>(() => media.Get(a.Id)).Status);
    }
    [Fact] public async Task ConcurrentIncomingReadsDownloadOnceAndCallerCancellationDoesNotBreakAnotherReader() {
        var handler = new GatedHandler(); using var clients = new Clients(handler); var media = Media(clients: clients);
        var c = new Conversation { Id = Guid.NewGuid().ToString("N") }; var m = new Message { Id = "incoming", MediaUrl = "meta-media:123456", FileName = "arquivo.pdf" };
        using var cancel = new CancellationTokenSource(); var one = media.Incoming(c, m, cancel.Token); await handler.Started.Task;
        var two = media.Incoming(c, m, default); cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        handler.Release.TrySetResult(); var a = await two; var cached = await media.Incoming(c, m, default);
        Assert.Equal(a.Id, cached.Id); Assert.Equal(1, handler.Calls); Assert.Equal(3, Files().Length); Assert.DoesNotContain(Files(), f => f.EndsWith(".part"));
    }
    [Fact] public async Task InvalidIncomingOriginAndAlreadyCancelledRequestDoNotCallProvider() {
        var handler = new GatedHandler(); using var clients = new Clients(handler); var media = Media(clients: clients); var c = new Conversation();
        Assert.Equal(409, (await Assert.ThrowsAsync<CrmException>(() => media.Incoming(c, new() { MediaUrl = "https://attacker.example/whatsapp/1/senders/123/media/file" }, default))).Status);
        using var cancel = new CancellationTokenSource(); cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => media.Incoming(c, new(), cancel.Token));
        Assert.Equal(0, handler.Calls);
    }
    [Fact] public async Task CacheCannotReturnAnAttachmentFromAnotherConversation() {
        var media = Media(); using var bytes = new MemoryStream("%PDF-1.4\nexample"u8.ToArray()); var a = await media.Save("other", "incoming", "arquivo.pdf", bytes, default);
        var c = new Conversation { Id = "conversation" }; var m = new Message { Id = "incoming", MediaUrl = "meta-media:123456" };
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(c.Id + ":" + m.Id))).ToLowerInvariant();
        File.WriteAllText(Path.Combine(dir, "media", key + ".cache"), a.Id);
        Assert.Equal(409, (await Assert.ThrowsAsync<CrmException>(() => media.Incoming(c, m, default))).Status);
    }
    sealed class Converter : IAudioConverter {
        public bool Available => true; public bool Fail, Invalid;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task Convert(byte[] input, string destination, CancellationToken ct) {
            await File.WriteAllBytesAsync(destination, Invalid ? "invalid"u8.ToArray() : "OggS fictional OpusHead audio"u8.ToArray(), ct);
            Started.TrySetResult(); await Release.Task.WaitAsync(ct); if (Fail) throw new CrmException(400, "Conversão fictícia recusada");
        }
    }
    sealed class GatedHandler : HttpMessageHandler {
        public int Calls; public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            if (request.RequestUri!.Host == "graph.facebook.com") return new(HttpStatusCode.OK) { Content = new StringContent("{\"url\":\"https://lookaside.fbsbx.com/midia-ficticia\"}") };
            Interlocked.Increment(ref Calls); Started.TrySetResult(); await Release.Task.WaitAsync(ct);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent("%PDF-1.4\nfictional incoming"u8.ToArray()) };
        }
    }
    sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory, IDisposable {
        readonly HttpClient client = new(handler); public HttpClient CreateClient(string name) => client; public void Dispose() => client.Dispose();
    }
    sealed class NoClients : IHttpClientFactory { public HttpClient CreateClient(string name) => throw new InvalidOperationException("Unexpected external request"); }
    public void Dispose() { Directory.Delete(dir, true); }
}
