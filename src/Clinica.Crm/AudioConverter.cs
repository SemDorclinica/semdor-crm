using System.ComponentModel;
using System.Diagnostics;

namespace Clinica.Crm;

public interface IAudioConverter {
    bool Available { get; }
    Task Convert(byte[] input, string destination, CancellationToken ct);
}

public sealed class FfmpegAudioConverter(IConfiguration configuration) : IAudioConverter {
    public bool Available => File.Exists(configuration["CRM_FFMPEG"]);
    public async Task Convert(byte[] input, string destination, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (!Available) throw new CrmException(409, "O conversor de gravações ainda não está configurado.");
        var info = new ProcessStartInfo(configuration["CRM_FFMPEG"]!) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        // Only the submitted bytes reach the demuxer; nested file/network references are refused.
        foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-protocol_whitelist", "pipe", "-i", "pipe:0", "-map", "0:a:0",
            "-t", "120", "-vn", "-ac", "1", "-ar", "48000", "-c:a", "libopus", "-b:a", "32k", "-f", "ogg", destination }) info.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        Process process;
        try { process = Process.Start(info) ?? throw new Win32Exception(); }
        catch (Win32Exception) { throw new CrmException(503, "O conversor de áudio está indisponível. Confira a configuração."); }
        using (process) {
            var errors = process.StandardError.ReadToEndAsync();
            async Task Input() {
                try { await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token); }
                finally { process.StandardInput.Close(); }
            }
            var feed = Input();
            try { await Task.WhenAll(feed, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) {
                try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                try { await feed; } catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
                await errors;
                ct.ThrowIfCancellationRequested();
                if (timeout.IsCancellationRequested) throw new CrmException(408, "A conversão do áudio demorou demais. Tente uma gravação menor.");
                throw new CrmException(400, "Não foi possível processar este áudio. Grave novamente ou anexe um arquivo compatível.");
            }
            await errors; // Never expose converter paths, input contents or diagnostics to the user.
            if (process.ExitCode != 0) throw new CrmException(400, "Não foi possível processar este áudio. Grave novamente ou anexe um arquivo compatível.");
        }
    }
}
