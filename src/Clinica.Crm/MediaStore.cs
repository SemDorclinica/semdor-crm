using Microsoft.AspNetCore.DataProtection;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Clinica.Crm;

public sealed record Attachment(string Id, string ConversationId, string Actor, string Name, string Mime, string Type, long Size);

public sealed class MediaStore(Settings settings, IConfiguration configuration, IDataProtectionProvider protection, IHttpClientFactory clients, IAudioConverter? converter = null)
{
    public const int Limit = 16 * 1024 * 1024;
    readonly ITimeLimitedDataProtector tokens = protection.CreateProtector("Crm.MediaDelivery.v1").ToTimeLimitedDataProtector();
    readonly IAudioConverter audio = converter ?? new FfmpegAudioConverter(configuration);
    readonly ConcurrentDictionary<string, Lazy<Task<Attachment>>> downloads = new();
    readonly SemaphoreSlim downloadSlots = new(8, 8);
    string DirectoryPath { get { var p = Path.Combine(Path.GetDirectoryName(settings.Database)!, "media"); Directory.CreateDirectory(p); return p; } }
    string PathFor(string id, string suffix)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new CrmException(404, "Arquivo não encontrado.");
        return Path.Combine(DirectoryPath, id + suffix);
    }
    public string FilePath(string id) => PathFor(id, ".bin");
    public Attachment Get(string id)
    {
        var path = PathFor(id, ".json");
        if (!File.Exists(path) || !File.Exists(FilePath(id))) throw new CrmException(404, "Arquivo não encontrado.");
        try {
            var a = JsonSerializer.Deserialize<Attachment>(File.ReadAllText(path));
            if (a is null || a.Id != id || a.Size is <= 0 or > Limit || new FileInfo(FilePath(id)).Length != a.Size)
                throw new CrmException(409, "O arquivo precisa de conferência. Peça uma nova cópia se necessário.");
            return a;
        } catch (JsonException) { throw new CrmException(409, "O arquivo precisa de conferência. Peça uma nova cópia se necessário."); }
    }
    public bool Available => settings.Demo || Uri.TryCreate(configuration["CRM_PUBLIC_URL"], UriKind.Absolute, out var u) && u.Scheme == "https" && u.UserInfo == "" && u.Query == "" && u.Fragment == "";
    public bool RecordingAvailable => audio.Available;
    public string DeliveryUrl(string id)
    {
        _ = Get(id);
        if (!Available) throw new CrmException(409, "Configure o endereço público de entrega de arquivos antes de enviar anexos.");
        return configuration["CRM_PUBLIC_URL"]!.TrimEnd('/') + "/media-delivery/" + id + "/" + tokens.Protect(id, TimeSpan.FromHours(1));
    }
    public Attachment VerifyDelivery(string id, string token)
    {
        try { if (tokens.Unprotect(token) != id) throw new CryptographicException(); }
        catch (Exception e) when (e is CryptographicException or FormatException) { throw new CrmException(404, "Arquivo indisponível."); }
        return Get(id);
    }
    public static (string Mime, string Type, string Extension) Identify(byte[] bytes)
    {
        var b = bytes.AsSpan();
        if (b.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return ("image/png", "IMAGE", ".png");
        if (b.StartsWith(new byte[] { 255, 216, 255 })) return ("image/jpeg", "IMAGE", ".jpg");
        // Figurinha do WhatsApp é WEBP; GIF chega de alguns aparelhos. Só para RECEBER: o envio
        // pela Meta aceita JPG e PNG como imagem, e o upload de anexo (Program.cs) recusa os dois.
        if (b.Length > 12 && b.StartsWith("RIFF"u8) && b.Slice(8, 4).SequenceEqual("WEBP"u8)) return ("image/webp", "IMAGE", ".webp");
        if (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)) return ("image/gif", "IMAGE", ".gif");
        if (b.StartsWith("%PDF-"u8)) return ("application/pdf", "DOCUMENT", ".pdf");
        if (b.StartsWith("OggS"u8)) return ("audio/ogg", "AUDIO", ".ogg");
        if (b.StartsWith("#!AMR\n"u8) || b.StartsWith("#!AMR-WB\n"u8)) return ("audio/amr", "AUDIO", ".amr");
        if (b.Length > 2 && b[0] == 255 && (b[1] & 0xf6) == 0xf0) return ("audio/aac", "AUDIO", ".aac");
        if (b.StartsWith("ID3"u8) || b.Length > 2 && b[0] == 255 && (b[1] & 0xe0) == 0xe0) return ("audio/mpeg", "AUDIO", ".mp3");
        if (b.Length > 12 && b.Slice(4, 4).SequenceEqual("ftyp"u8) && (b.Slice(8, 4).SequenceEqual("M4A "u8) || b.Slice(8, 4).SequenceEqual("M4B "u8))) return ("audio/mp4", "AUDIO", ".m4a");
        if (b.Length > 12 && b.Slice(4, 4).SequenceEqual("ftyp"u8)) return ("video/mp4", "VIDEO", ".mp4");
        if (b.StartsWith(new byte[] { 26, 69, 223, 163 })) return ("audio/webm", "AUDIO", ".webm");
        throw new CrmException(400, "Formato não aceito. Use JPG, PNG, PDF, MP3, OGG, M4A, AAC, AMR ou MP4.");
    }
    public async Task<Attachment> Save(string conversation, string actor, string name, Stream stream, CancellationToken ct, bool recording = false)
    {
        using var memory = new MemoryStream(); var buffer = new byte[81920]; int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        { if (memory.Length + n > Limit) throw new CrmException(400, "O limite por arquivo é 16 MB."); await memory.WriteAsync(buffer.AsMemory(0, n), ct); }
        var bytes = memory.ToArray(); var kind = Identify(bytes);
        if (kind.Type == "IMAGE" && bytes.Length > 5 * 1024 * 1024) throw new CrmException(400, "O limite de imagens é 5 MB.");
        if (recording && kind.Type != "AUDIO" && kind.Extension != ".mp4") throw new CrmException(400, "A gravação precisa conter áudio.");
        var id = Guid.NewGuid().ToString("N"); var file = FilePath(id); var metadata = PathFor(id, ".json");
        var temporary = PathFor(id, ".bin.part"); var temporaryMetadata = PathFor(id, ".json.part"); var published = false;
        try {
            if (recording || kind.Extension == ".webm") {
                await audio.Convert(bytes, temporary, ct);
                var size = new FileInfo(temporary).Length;
                if (size is <= 0 or > Limit) throw new CrmException(400, "A gravação não gerou um arquivo válido.");
                var header = new byte[256]; await using (var input = File.OpenRead(temporary)) {
                    var length = await input.ReadAsync(header, ct);
                    if (!header.AsSpan(0, length).StartsWith("OggS"u8) || header.AsSpan(0, length).IndexOf("OpusHead"u8) < 0)
                        throw new CrmException(400, "A gravação não gerou áudio compatível.");
                }
                kind = ("audio/ogg", "AUDIO", ".ogg");
            } else await File.WriteAllBytesAsync(temporary, bytes, ct);
            var clean = Path.GetFileNameWithoutExtension(name);
            clean = new string(clean.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').Take(90).ToArray());
            var attachment = new Attachment(id, conversation, actor, (clean.Length > 0 ? clean : "arquivo") + kind.Extension, kind.Mime, kind.Type, new FileInfo(temporary).Length);
            await File.WriteAllTextAsync(temporaryMetadata, JsonSerializer.Serialize(attachment), ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, file); File.Move(temporaryMetadata, metadata); published = true;
            return attachment;
        } finally {
            File.Delete(temporary); File.Delete(temporaryMetadata);
            if (!published) { File.Delete(file); File.Delete(metadata); }
        }
    }
    public bool TrustedIncomingUrl(string? url)
    {
        // Mídia da Meta: o webhook traz só o ID; o endereço temporário é pedido à Graph API na hora.
        if (settings.Meta.Enabled && url is not null && url.StartsWith(MetaMidia, StringComparison.Ordinal))
            return url.Length is > 11 and <= 111 && url[MetaMidia.Length..].All(char.IsAsciiDigit);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var origin)
            && uri.Scheme == "https" && uri.Host == origin.Host && uri.IsDefaultPort && uri.UserInfo == "" && uri.Fragment == ""
            && uri.AbsolutePath.StartsWith("/whatsapp/1/senders/", StringComparison.Ordinal) && uri.AbsolutePath.Contains("/media/", StringComparison.Ordinal);
    }
    public async Task<Attachment> Incoming(Conversation c, Message message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TrustedIncomingUrl(message.MediaUrl)) throw new CrmException(409, "Este anexo não possui um endereço de mídia compatível com o provedor do WhatsApp.");
        // The cache key never becomes a filesystem path supplied by a webhook.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.Id + ":" + message.Id))).ToLowerInvariant();
        var mapping = Path.Combine(DirectoryPath, key + ".cache");
        if (File.Exists(mapping)) return Cached();
        var flight = downloads.GetOrAdd(key, _ => new Lazy<Task<Attachment>>(Load, LazyThreadSafetyMode.ExecutionAndPublication));
        var task = flight.Value; _ = RemoveFlight();
        return await task.WaitAsync(ct);
        Attachment Cached() {
            var a = Get(File.ReadAllText(mapping));
            if (a.ConversationId != c.Id) throw new CrmException(409, "Este arquivo não pertence ao atendimento.");
            return a;
        }
        async Task RemoveFlight() {
            try { await task; } catch { }
            ((ICollection<KeyValuePair<string, Lazy<Task<Attachment>>>>)downloads).Remove(new(key, flight));
        }
        async Task<Attachment> Load() {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await downloadSlots.WaitAsync(timeout.Token);
            try {
                if (File.Exists(mapping)) return Cached();
                return await Download(c, message, mapping, timeout.Token);
            } finally { downloadSlots.Release(); }
        }
    }
    const string MetaMidia = "meta-media:";

    /// <summary>
    /// A Meta entrega a mídia em dois passos: GET /{id} devolve um endereço temporário, e esse
    /// endereço exige o MESMO token. O host do endereço é conferido (só a CDN da Meta) — o token
    /// nunca vai para um endereço que outra pessoa escolheu.
    /// </summary>
    async Task<string> EnderecoMeta(string mediaId, CancellationToken ct) {
        using var pedido = new HttpRequestMessage(HttpMethod.Get, settings.Meta.GraphBase + mediaId);
        pedido.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Meta.Token);
        using var resposta = await clients.CreateClient("media").SendAsync(pedido, ct);
        if (!resposta.IsSuccessStatusCode) throw new CrmException(502, "Não foi possível recuperar o arquivo. A mídia pode ter expirado na Meta.");
        using var doc = System.Text.Json.JsonDocument.Parse(await resposta.Content.ReadAsStringAsync(ct));
        var url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || !(uri.Host.EndsWith(".fbsbx.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".facebook.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".whatsapp.net", StringComparison.OrdinalIgnoreCase)))
            throw new CrmException(502, "A Meta devolveu um endereço de mídia inesperado.");
        return url!;
    }

    async Task<Attachment> Download(Conversation c, Message message, string mapping, CancellationToken ct) {
        var meta = message.MediaUrl!.StartsWith(MetaMidia, StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Get, meta ? await EnderecoMeta(message.MediaUrl[MetaMidia.Length..], ct) : message.MediaUrl);
        request.Headers.Authorization = meta ? new AuthenticationHeaderValue("Bearer", settings.Meta.Token) : new AuthenticationHeaderValue("App", settings.ApiKey);
        using var response = await clients.CreateClient("media").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new CrmException(502, "Não foi possível recuperar o arquivo. A mídia pode ter expirado na Infobip.");
        if (response.Content.Headers.ContentLength > Limit) throw new CrmException(400, "Este arquivo excede 16 MB.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var saved = await Save(c.Id, "incoming", message.FileName ?? "arquivo", stream, ct);
        var temporary = mapping + "." + Guid.NewGuid().ToString("N") + ".part";
        try { await File.WriteAllTextAsync(temporary, saved.Id, ct); File.Move(temporary, mapping, true); }
        finally { File.Delete(temporary); }
        return saved;
    }
}
