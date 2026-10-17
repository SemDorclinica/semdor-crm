using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

// The SMS channel. WhatsApp is the main channel, but it depends on an approved sender,
// approved templates and a 24h window. SMS reaches any mobile phone, so the CRM uses it to
// answer, invite a patient back, return a callback request and recover a failed WhatsApp
// recall. The conversation, queue, owner, audit and opt-out are the same: only the wire
// changes. Conversations of this channel use the reserved sender "sms".
public static class SmsChannel
{
    public const string Sender = "sms";
    public const string Name = "SMS";
    public static bool Is(Conversation c) => c.Sender == Sender;
    public static bool Is(string sender) => sender == Sender;

    // A text bigger than this is a letter: it costs four times and many carriers deliver it
    // split. The composer shows the count before sending.
    public const int MaxSegments = 3;
    const string Gsm = "@£$¥\n\r !\"#%&'()*+,-./0123456789:;<=>?ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";

    // A single accent forces UCS-2 and drops the segment from 160 to 70 characters, tripling
    // the price of every message. The text that leaves (and is stored) is always GSM-7.
    // Same rule as Clinica.Domain.TextoSms, so both systems charge the same way.
    public static string ToGsm(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var decomposed = text.Replace('“', '"').Replace('”', '"').Replace('‘', '\'').Replace('’', '\'')
            .Replace('—', '-').Replace('–', '-').Replace('…', '.').Replace('·', '-').Replace('º', 'o').Replace('ª', 'a')
            .Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(Gsm.Contains(c) ? c : ' ');
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
    public static int Segments(string? text)
    {
        var t = ToGsm(text);
        return t.Length == 0 ? 0 : t.Length <= 160 ? 1 : (int)Math.Ceiling(t.Length / 153.0);
    }
    // Landlines do not receive SMS; paying for a message that disappears is the first waste
    // to avoid. Brazilian numbers must be mobile (55 + DDD + 9 + 8 digits).
    public static bool Mobile(string? phone) =>
        phone is not null && phone.All(char.IsAsciiDigit) && (phone.StartsWith("55")
            ? phone.Length == 13 && phone[4] == '9' && phone[2] != '0'
            : phone.Length is >= 10 and <= 15);
    public static string Digits(string? phone) => new((phone ?? "").Where(char.IsAsciiDigit).ToArray());

    // SMS has no buttons, lists or templates: everything leaves as the rendered text. A menu
    // becomes numbered lines, and the reception flow already accepts the number as the answer.
    public static string Render(Message m)
    {
        if (m.Interactive is not { } menu) return m.Text;
        var lines = new List<string> { menu.Body.Trim() };
        foreach (var choice in menu.Choices)
        {
            if (choice.Id.StartsWith("HUMAN:", StringComparison.Ordinal)) { lines.Add("Responda ATENDENTE para falar com a equipe."); continue; }
            var key = choice.Id.StartsWith("MENU:", StringComparison.Ordinal) ? choice.Id[(choice.Id.LastIndexOf(':') + 1)..] : "";
            lines.Add(key.Length > 0 ? $"{key} - {choice.Title}" : choice.Title);
        }
        return string.Join("\n", lines.Where(l => l.Length > 0));
    }
    public static string Prepare(string text)
    {
        var gsm = ToGsm(text).Trim();
        if (gsm.Length == 0) throw new CrmException(400, "Escreva a mensagem do SMS.");
        if (Segments(gsm) > MaxSegments) throw new CrmException(400, $"O SMS ficou com {Segments(gsm)} partes. Encurte para até {MaxSegments} (459 caracteres sem acento).");
        return gsm;
    }
}

// Provider settings. "infobip" reuses the WhatsApp account (same key, same reports format):
// one vendor, one contract. Zenvia, Twilio and the generic JSON API are the same choices the
// Clinica SMS reminders offer, so the clinic can use one provider for both systems.
public sealed record SmsOptions(string Provider, string From = "", string Token = "", string Account = "", string Endpoint = "",
    string AuthHeader = "Authorization", string BodyTemplate = SmsOptions.DefaultBody)
{
    public const string DefaultBody = "{\"to\":\"{telefone}\",\"message\":\"{mensagem}\",\"from\":\"{remetente}\"}";
    public static readonly SmsOptions Off = new("off");
    public static readonly string[] Providers = ["off", "infobip", "zenvia", "twilio", "generic"];
    public bool Enabled => Provider != "off";
    public static SmsOptions Read(Func<string, string> get, bool demo, string infobipKey)
    {
        var provider = (get("CRM_SMS_PROVIDER") is { Length: > 0 } p ? p.Trim().ToLowerInvariant() : demo ? "demo" : "off");
        if (demo) return provider == "off" ? Off : new("demo", "SemDor");
        if (!Providers.Contains(provider)) throw new InvalidOperationException("CRM_SMS_PROVIDER deve ser off, infobip, zenvia, twilio ou generic.");
        if (provider == "off") return Off;
        var from = get("CRM_SMS_FROM").Trim(); var token = get("CRM_SMS_TOKEN").Trim();
        switch (provider)
        {
            case "infobip":
                if (from.Length is 0 or > 15) throw new InvalidOperationException("Configure CRM_SMS_FROM com o remetente de SMS liberado na Infobip.");
                return new("infobip", from, token.Length > 0 ? token : infobipKey);
            case "zenvia":
                if (token.Length < 10 || from.Length == 0) throw new InvalidOperationException("A Zenvia exige CRM_SMS_TOKEN e CRM_SMS_FROM.");
                return new("zenvia", from, token, Endpoint: "https://api.zenvia.com/v2/channels/sms/messages");
            case "twilio":
                var account = get("CRM_SMS_ACCOUNT").Trim();
                if (token.Length < 10 || from.Length == 0 || !Regex.IsMatch(account, "^AC[0-9a-fA-F]{32}$")) throw new InvalidOperationException("A Twilio exige CRM_SMS_ACCOUNT, CRM_SMS_TOKEN e CRM_SMS_FROM.");
                return new("twilio", from, token, account, $"https://api.twilio.com/2010-04-01/Accounts/{account}/Messages.json");
            default:
                var endpoint = get("CRM_SMS_ENDPOINT").Trim();
                if (token.Length < 10 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new InvalidOperationException("O provedor genérico exige CRM_SMS_ENDPOINT em HTTPS e CRM_SMS_TOKEN.");
                var body = get("CRM_SMS_BODY") is { Length: > 0 } b ? b : DefaultBody;
                if (!body.Contains("{telefone") || !body.Contains("{mensagem}")) throw new InvalidOperationException("CRM_SMS_BODY precisa conter {telefone} e {mensagem}.");
                return new("generic", from, token, Endpoint: endpoint, AuthHeader: get("CRM_SMS_AUTH_HEADER") is { Length: > 0 } h ? h.Trim() : "Authorization", BodyTemplate: body);
        }
    }
    public string Label => Provider switch { "infobip" => "Infobip", "zenvia" => "Zenvia", "twilio" => "Twilio", "generic" => "API própria", "demo" => "Demonstração", _ => "Desligado" };
}

public sealed class SmsSender(Settings settings, HttpClient client)
{
    public async Task<SendResult> Send(Conversation c, Message m, CancellationToken ct = default)
    {
        var o = settings.Sms;
        if (!o.Enabled) return new("failed", "Canal de SMS não configurado nesta instalação.");
        if (m.AttachmentId is not null) return new("failed", "SMS não envia anexos. Use o WhatsApp ou envie um link.");
        if (!SmsChannel.Mobile(c.Contact)) return new("failed", "O número não é de celular; SMS não chega a telefone fixo.");
        if (o.Provider == "demo") return new("simulated");
        if (settings.SendRestriction(c.Contact, c.Sender) is { } restriction) return new("failed", restriction);
        using var request = Build(o, settings.BaseUrl, c.Contact, SmsChannel.ToGsm(SmsChannel.Render(m)), m.Id);
        try
        {
            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return (int)response.StatusCode >= 500 || response.StatusCode == System.Net.HttpStatusCode.RequestTimeout
                    ? new("uncertain", "Resposta inconclusiva do provedor de SMS. Confira antes de reenviar.")
                    : new("failed", $"O provedor de SMS recusou o envio (HTTP {(int)response.StatusCode}). {Cut(body)}".Trim());
            if (o.Provider != "infobip") return new("accepted");
            using var json = JsonDocument.Parse(body);
            var result = json.RootElement.GetProperty("messages")[0];
            var group = result.GetProperty("status").GetProperty("groupName").GetString();
            return group switch { "REJECTED" or "UNDELIVERABLE" or "EXPIRED" => new("failed", "A Infobip recusou o SMS."),
                "DELIVERED" => new("delivered"), "PENDING" => new("accepted"), _ => new("uncertain", "Status do SMS ainda não confirmado.") };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        { return new("uncertain", "Não foi possível confirmar o envio do SMS. Confira no provedor antes de tentar novamente."); }
    }
    // Public so tests check the wire format without network.
    public static HttpRequestMessage Build(SmsOptions o, string infobipBase, string contact, string text, string messageId)
    {
        switch (o.Provider)
        {
            case "infobip":
            {
                var r = new HttpRequestMessage(HttpMethod.Post, infobipBase.TrimEnd('/') + "/sms/2/text/advanced");
                r.Headers.Authorization = new AuthenticationHeaderValue("App", o.Token);
                // Our id goes as the provider message id, so delivery reports find the message.
                r.Content = JsonContent.Create(new { messages = new[] { new { from = o.From, destinations = new[] { new { to = contact, messageId } }, text } } });
                return r;
            }
            case "zenvia":
            {
                var r = new HttpRequestMessage(HttpMethod.Post, o.Endpoint);
                r.Headers.Add("X-API-TOKEN", o.Token);
                r.Content = JsonContent.Create(new { from = o.From, to = contact, contents = new[] { new { type = "text", text } } });
                return r;
            }
            case "twilio":
            {
                var r = new HttpRequestMessage(HttpMethod.Post, o.Endpoint);
                r.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{o.Account}:{o.Token}")));
                r.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["To"] = "+" + contact, ["From"] = o.From, ["Body"] = text });
                return r;
            }
            default:
            {
                var r = new HttpRequestMessage(HttpMethod.Post, o.Endpoint);
                if (string.Equals(o.AuthHeader, "Authorization", StringComparison.OrdinalIgnoreCase)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.Token);
                else r.Headers.TryAddWithoutValidation(o.AuthHeader, o.Token);
                r.Content = new StringContent(Fill(o.BodyTemplate, contact, text, o.From, messageId), Encoding.UTF8, "application/json");
                return r;
            }
        }
    }
    public static string Fill(string template, string contact, string text, string from, string id) => template
        .Replace("{telefone_sem_mais}", Esc(contact)).Replace("{telefone}", Esc("+" + contact)).Replace("{mensagem}", Esc(text))
        .Replace("{remetente}", Esc(from)).Replace("{id}", Esc(id));
    static string Esc(string v) => JsonSerializer.Serialize(v)[1..^1];
    static string Cut(string s) => s.Length <= 200 ? s : s[..200] + "…";
}

// Sends by the conversation's channel. Everything that already sends (replies, menus,
// acknowledgements, recall, AI) keeps one IMessageSender and gains SMS for free.
public sealed class ChannelSender(InfobipSender whatsapp, SmsSender sms) : IMessageSender
{
    public Task<SendResult> Send(Conversation c, Message m) => Send(c, m, default);
    public Task<SendResult> Send(Conversation c, Message m, CancellationToken ct) => SmsChannel.Is(c) ? sms.Send(c, m, ct) : whatsapp.Send(c, m, ct);
}

public static class SmsWebhooks
{
    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ValueKind == JsonValueKind.Number ? v.ToString() : "" : "";
    static Incoming Item(string id, string from, string name, string text, DateTimeOffset at)
    {
        var contact = SmsChannel.Digits(from);
        if (id.Length is 0 or > 300 || contact.Length is < 10 or > 15 || text.Length > 2000 || at > DateTimeOffset.UtcNow.AddMinutes(5))
            throw new CrmException(400, "SMS recebido com campos inválidos.");
        return new Incoming("sms:" + id, SmsChannel.Sender, contact, name.Length is > 0 and <= 200 ? name : contact, text.Trim(), "TEXT", at);
    }
    static DateTimeOffset When(string raw)
    {
        raw = Regex.Replace(raw, @"([+-]\d{2})(\d{2})$", "$1:$2");
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.UtcNow;
    }
    // Infobip SMS MO: {"results":[{"messageId","from","to","text","receivedAt"}]}.
    // Zenvia: {"type":"MESSAGE","message":{"id","from","contents":[{"type":"text","text"}]}}.
    // Generic: {"id","from","text","receivedAt"?} or a list of those.
    public static List<Incoming> Parse(JsonElement root)
    {
        var batch = new List<Incoming>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            if (results.GetArrayLength() is 0 or > 100) throw new CrmException(400, "Esperado lote de 1 a 100 SMS.");
            foreach (var r in results.EnumerateArray())
                batch.Add(Item(Str(r, "messageId"), Str(r, "from"), "", Str(r, "cleanText") is { Length: > 0 } clean ? clean : Str(r, "text"), When(Str(r, "receivedAt"))));
            return batch;
        }
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var zm) && zm.ValueKind == JsonValueKind.Object)
        {
            if (Str(zm, "direction") is { Length: > 0 } d && d != "IN") return batch;
            var text = zm.TryGetProperty("contents", out var contents) && contents.ValueKind == JsonValueKind.Array
                ? string.Join(" ", contents.EnumerateArray().Where(x => Str(x, "type") == "text").Select(x => Str(x, "text"))) : "";
            batch.Add(Item(Str(zm, "id"), Str(zm, "from"), "", text, When(Str(root, "timestamp")))); return batch;
        }
        var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
        if (items.Length is 0 or > 100 || items.Any(i => i.ValueKind != JsonValueKind.Object)) throw new CrmException(400, "SMS recebido em formato desconhecido.");
        foreach (var i in items) batch.Add(Item(Str(i, "id"), Str(i, "from"), Str(i, "name"), Str(i, "text"), When(Str(i, "receivedAt"))));
        return batch;
    }
    // Twilio posts a form: From, Body, MessageSid.
    public static List<Incoming> ParseForm(IFormCollection form) =>
        [Item(form["MessageSid"].ToString(), form["From"].ToString(), "", form["Body"].ToString(), DateTimeOffset.UtcNow)];
    // Generic delivery report: {"id":"<our message id>","status":"delivered|failed"} (Infobip uses Webhooks.ParseReceipts).
    public static List<Receipt> ParseReports(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out _)) return Webhooks.ParseReceipts(root);
        var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root];
        return items.Where(i => i.ValueKind == JsonValueKind.Object).Select(i => (id: Str(i, "id"), status: Str(i, "status").ToLowerInvariant()))
            .Where(x => x.id.Length > 0 && x.status is "delivered" or "failed").Select(x => new Receipt(x.id, x.status)).ToList();
    }
}
