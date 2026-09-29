using Microsoft.AspNetCore.DataProtection;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Clinica.Crm;

public sealed record Attachment(string Id, string ConversationId, string Actor, string Name, string Mime, string Type, long Size);

public sealed class MediaStore(Settings settings, IConfiguration configuration, IDataProtectionProvider protection, IHttpClientFactory clients)
{
    public const int Limit = 16 * 1024 * 1024;
    readonly ITimeLimitedDataProtector tokens = protection.CreateProtector("Crm.MediaDelivery.v1").ToTimeLimitedDataProtector();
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
        return JsonSerializer.Deserialize<Attachment>(File.ReadAllText(path))!;
    }
    public bool Available => settings.Demo || Uri.TryCreate(configuration["CRM_PUBLIC_URL"], UriKind.Absolute, out var u) && u.Scheme == "https" && u.UserInfo == "" && u.Query == "" && u.Fragment == "";
    public bool RecordingAvailable => File.Exists(configuration["CRM_FFMPEG"]);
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
        if (b.StartsWith("%PDF-"u8)) return ("application/pdf", "DOCUMENT", ".pdf");
        if (b.StartsWith("OggS"u8)) return ("audio/ogg", "AUDIO", ".ogg");
        if (b.StartsWith("ID3"u8) || b.Length > 2 && b[0] == 255 && (b[1] & 0xe0) == 0xe0) return ("audio/mpeg", "AUDIO", ".mp3");
        if (b.Length > 12 && b.Slice(4, 4).SequenceEqual("ftyp"u8)) return ("video/mp4", "VIDEO", ".mp4");
        if (b.StartsWith(new byte[] { 26, 69, 223, 163 })) return ("audio/webm", "AUDIO", ".webm");
        throw new CrmException(400, "Formato não aceito. Use JPG, PNG, PDF, MP3, OGG ou MP4.");
    }
    public async Task<Attachment> Save(string conversation, string actor, string name, Stream stream, CancellationToken ct)
    {
        using var memory = new MemoryStream(); var buffer = new byte[81920]; int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        { if (memory.Length + n > Limit) throw new CrmException(400, "O limite por arquivo é 16 MB."); await memory.WriteAsync(buffer.AsMemory(0, n), ct); }
        var bytes = memory.ToArray(); var kind = Identify(bytes);
        if (kind.Type == "IMAGE" && bytes.Length > 5 * 1024 * 1024) throw new CrmException(400, "O limite de imagens é 5 MB.");
        var id = Guid.NewGuid().ToString("N"); var file = FilePath(id);
        if (kind.Extension == ".webm")
        {
            if (!RecordingAvailable) throw new CrmException(409, "O conversor de gravações ainda não está configurado.");
            var source = PathFor(id, ".webm"); await File.WriteAllBytesAsync(source, bytes, ct);
            try
            {
                var psi = new ProcessStartInfo(configuration["CRM_FFMPEG"]!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                foreach (var a in new[] { "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file,pipe", "-i", source, "-t", "120", "-vn", "-c:a", "libopus", "-f", "ogg", file }) psi.ArgumentList.Add(a);
                using var process = Process.Start(psi)!;
                var errors = process.StandardError.ReadToEndAsync(ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try { await process.WaitForExitAsync(timeout.Token); await errors; }
                catch (OperationCanceledException) { process.Kill(true); throw new CrmException(408, "A conversão do áudio demorou demais. Tente uma gravação menor."); }
                if (process.ExitCode != 0) throw new CrmException(400, "Não foi possível processar este áudio.");
                kind = ("audio/ogg", "AUDIO", ".ogg");
            }
            finally { File.Delete(source); }
        }
        else await File.WriteAllBytesAsync(file, bytes, ct);
        var clean = Path.GetFileNameWithoutExtension(name);
        clean = new string(clean.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').Take(90).ToArray());
        var attachment = new Attachment(id, conversation, actor, (clean.Length > 0 ? clean : "arquivo") + kind.Extension, kind.Mime, kind.Type, new FileInfo(file).Length);
        await File.WriteAllTextAsync(PathFor(id, ".json"), JsonSerializer.Serialize(attachment), ct); return attachment;
    }
    public bool TrustedIncomingUrl(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var origin)
            && uri.Scheme == "https" && uri.Host == origin.Host && uri.IsDefaultPort && uri.UserInfo == "" && uri.Fragment == ""
            && uri.AbsolutePath.StartsWith("/whatsapp/1/senders/", StringComparison.Ordinal) && uri.AbsolutePath.Contains("/media/", StringComparison.Ordinal);
    }
    public async Task<Attachment> Incoming(Conversation c, Message message, CancellationToken ct)
    {
        if (!TrustedIncomingUrl(message.MediaUrl)) throw new CrmException(409, "Este anexo não possui um endereço de mídia compatível da Infobip.");
        // The cache key never becomes a filesystem path supplied by a webhook.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.Id + ":" + message.Id))).ToLowerInvariant();
        var mapping = Path.Combine(DirectoryPath, key + ".cache");
        if (File.Exists(mapping)) return Get(await File.ReadAllTextAsync(mapping, ct));
        using var request = new HttpRequestMessage(HttpMethod.Get, message.MediaUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("App", settings.ApiKey);
        using var response = await clients.CreateClient("media").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new CrmException(502, "Não foi possível recuperar o arquivo. A mídia pode ter expirado na Infobip.");
        if (response.Content.Headers.ContentLength > Limit) throw new CrmException(400, "Este arquivo excede 16 MB.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var saved = await Save(c.Id, "incoming", message.FileName ?? "arquivo", stream, ct);
        await File.WriteAllTextAsync(mapping, saved.Id, ct); return saved;
    }
}
