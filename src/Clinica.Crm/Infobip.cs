using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public static class Webhooks
{
    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    public static List<Incoming> ParseIncoming(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() is 0 or > 100)
            throw new CrmException(400, "Esperado lote de 1 a 100 mensagens no formato MO_OTT_CONTACT.");
        var batch = new List<Incoming>();
        foreach (var r in results.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) throw new CrmException(400, "Mensagem inválida.");
            var sender = Str(r, "to"); var contact = Str(r, "from"); var id = Str(r, "messageId");
            var rawDate = Regex.Replace(Str(r, "receivedAt"), @"([+-]\d{2})(\d{2})$", "$1:$2");
            if (Str(r, "integrationType") != "WHATSAPP" || id.Length is 0 or > 300 || sender.Length is 0 or > 30
                || contact.Length is 0 or > 150 || !DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                || at > DateTimeOffset.UtcNow.AddMinutes(5) || !r.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
                throw new CrmException(400, "Mensagem recebida com campos inválidos.");
            var type = Str(message, "type");
            var display=type is "INTERACTIVE_BUTTON_REPLY" or "INTERACTIVE_LIST_REPLY" ? Str(message,"title") : type=="BUTTON" ? Str(message,"text") : "";
            if(display.Length>100)display="";
            var text = type == "TEXT" ? Str(message, "text") : Str(message, "caption");
            if(type=="BUTTON") {text=Str(message,"payload");type="TEXT";}
            else if(type is "INTERACTIVE_BUTTON_REPLY" or "INTERACTIVE_LIST_REPLY") {text=Str(message,"id");type="TEXT";}
            if (text.Length == 0 && type is not ("IMAGE" or "DOCUMENT" or "VIDEO" or "AUDIO" or "TEXT")) text = $"[{type}: mensagem recebida]";
            if (text.Length > 16000 || type.Length is 0 or > 80) throw new CrmException(400, "Conteúdo recebido inválido.");
            var name = r.TryGetProperty("contact", out var details) && details.ValueKind == JsonValueKind.Object ? Str(details, "name") : "";
            batch.Add(new(id, sender, contact, name.Length is > 0 and <= 200 ? name : contact, text, type, at,
                type is "IMAGE" or "DOCUMENT" or "VIDEO" or "AUDIO" ? Str(message, "url") : null, Str(message, "filename"),display.Length>0?display:null));
        }
        return batch;
    }
    public static List<Receipt> ParseReceipts(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() > 100)
            throw new CrmException(400, "Relatório inválido.");
        var batch = new List<Receipt>();
        foreach (var r in results.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) throw new CrmException(400, "Relatório inválido.");
            var id = Str(r, "messageId");
            if (id.Length == 0) throw new CrmException(400, "Relatório sem identificador.");
            var group = r.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object ? Str(status, "groupName") : "";
            var state = r.TryGetProperty("seenAt", out var seen) && seen.ValueKind == JsonValueKind.String ? "seen" : group switch
            { "DELIVERED" => "delivered", "UNDELIVERABLE" or "EXPIRED" or "REJECTED" => "failed", _ => "" };
            if (state != "") batch.Add(new(id, state));
        }
        return batch;
    }
}

public interface IMessageSender {
    Task<SendResult> Send(Conversation c, Message m);
    Task<SendResult> Send(Conversation c, Message m, CancellationToken ct) => Send(c, m);
}
public sealed class InfobipSender(Settings settings, HttpClient client) : IMessageSender
{
    public Task<SendResult> Send(Conversation c, Message m) => Send(c, m, default);
    public async Task<SendResult> Send(Conversation c, Message m, CancellationToken ct)
    {
        if (settings.Demo) return new("simulated");
        if (!settings.SendEnabled) return new("failed", "Envio real desabilitado neste piloto.");
        if (c.Contact != settings.TestRecipient) return new("failed", "O piloto permite responder somente ao destinatário de teste configurado.");
        var kind = m.Interactive is {} menu ? (menu.UsesList?"interactive/list":"interactive/buttons") : m.Type == "TEMPLATE" ? "template" : m.Type.ToLowerInvariant();
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.BaseUrl.TrimEnd('/') + "/whatsapp/1/message/" + kind);
        request.Headers.Authorization = new AuthenticationHeaderValue("App", settings.ApiKey);
        var payload = new Dictionary<string, object?> { ["from"] = c.Sender, ["to"] = c.Contact, ["messageId"] = m.Id };
        if (m.Template is { } template)
        {
            var data=new Dictionary<string,object>{["body"]=new{placeholders=template.Parameters}};
            if(template.ButtonPayloads is {Length:>0})data["buttons"]=template.ButtonPayloads.Select(p=>new{type="QUICK_REPLY",parameter=p}).ToArray();
            payload["content"] = new { templateName = template.Name, language = template.Language, templateData = data };
        }
        else if (m.Interactive is {} interactive) payload["content"] = interactive.Content();
        else if (m.AttachmentId is not null)
        {
            var content = new Dictionary<string, object?> { ["mediaUrl"] = m.MediaUrl };
            if (m.Type != "AUDIO") content["caption"] = m.Text;
            if (m.Type == "DOCUMENT") content["filename"] = m.FileName;
            payload["content"] = content;
        }
        else payload["content"] = new { text = m.Text };
        if (m.ReplyToId is not null) payload["context"] = new { replyToMessageId = m.ReplyToId };
        request.Content = m.Template is null ? JsonContent.Create(payload) : JsonContent.Create(new { messages = new[] { payload } });
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.RequestTimeout
                    ? new("uncertain", "Resposta inconclusiva da Infobip. Confira o identificador antes de reenviar.")
                    : new("failed", $"Infobip recusou o envio (HTTP {(int)response.StatusCode}).");
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var result = body.RootElement;
            if (m.Template is not null) result = result.GetProperty("messages")[0];
            if (!result.TryGetProperty("messageId", out var mid) || mid.GetString() != m.Id)
                return new("uncertain", "A Infobip retornou um identificador inesperado. Confira antes de reenviar.");
            var group = result.GetProperty("status").GetProperty("groupName").GetString();
            return group switch { "REJECTED" or "UNDELIVERABLE" or "EXPIRED" => new("failed", "A Infobip recusou a mensagem."),
                "DELIVERED" => new("delivered"), "PENDING" => new("accepted"), _ => new("uncertain", "Status ainda não confirmado.") };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        { return new("uncertain", "Não foi possível confirmar o envio. Confira na Infobip antes de tentar novamente."); }
    }
}
