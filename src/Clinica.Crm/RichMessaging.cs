using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed record WhatsAppTemplate(string Name, string Language, string Status, string Text, int Parameters, bool Supported, string Reason)
{
    public string[] Buttons {get;init;}=[];
    public string Category {get;init;}="";
    public bool DocumentSupported {get;init;}
}

public sealed class RichMessaging(Settings settings, HttpClient client)
{
    public async Task<WhatsAppTemplate[]> Templates(string sender)
    {
        if (SmsChannel.Is(sender)) return [];
        if (!settings.Inboxes.Any(i => i.Sender == sender)) throw new CrmException(400, "Número não configurado.");
        if (settings.Demo) return [new("semdor_confirmacao_24h", "pt_BR", "APPROVED", "Olá, {{1}}! Sua consulta na Clínica SemDor está agendada para {{2}}. Confirme sua presença ou escolha uma das opções abaixo.", 2, true, ""){Buttons=["Confirmar","Remarcar","Cancelar"]},new("recall_semdor", "pt_BR", "APPROVED", "Olá, {{1}}! Aqui é da Clínica SemDor. Quer conversar sobre um novo agendamento? Para suspender os convites, responda PARAR.", 1, true, ""),new("confirmacao_botoes", "pt_BR", "APPROVED", "Olá, {{1}}! Seu horário é {{2}}. {{3}}", 3, true, ""){Buttons=["Confirmar","Remarcar","Cancelar"]},new("confirmacao_exemplo", "pt_BR", "APPROVED", "Olá, {{1}}! Sua consulta está agendada para {{2}}. Podemos confirmar?", 2, true, ""), new("confirmacao_consulta", "pt_BR", "APPROVED", "Olá, {{1}}! Seu horário na Clínica SemDor está agendado para {{2}}. {{3}}", 3, true, "")];
        using var request = new HttpRequestMessage(HttpMethod.Get, settings.BaseUrl.TrimEnd('/') + "/whatsapp/2/senders/" + sender + "/templates");
        request.Headers.Authorization = new AuthenticationHeaderValue("App", settings.ApiKey);
        try
        {
            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode) throw new CrmException(502, $"Não foi possível consultar os modelos na Infobip (HTTP {(int)response.StatusCode}).");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("templates").EnumerateArray().Select(ParseTemplate).ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new CrmException(502, "Não foi possível carregar os modelos da Infobip. Tente novamente."); }
    }
    static string Text(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    public static WhatsAppTemplate ParseTemplate(JsonElement t)
    {
        var structure = t.GetProperty("structure");
        var body = structure.TryGetProperty("body", out var b) ? Text(b, "text") : "";
        var indexes = Regex.Matches(body, @"\{\{(\d+)\}\}").Select(m => int.TryParse(m.Groups[1].Value, out var n) ? n : 1000).Distinct().Order().ToArray();
        var valid = indexes.Length <= 20 && indexes.SequenceEqual(Enumerable.Range(1, indexes.Length));
        // This composer handles body placeholders. Templates requiring media,
        // dynamic buttons, authentication or carousel data need another editor.
        var buttonItems=structure.TryGetProperty("buttons",out var buttons)&&buttons.ValueKind==JsonValueKind.Array?buttons.EnumerateArray().ToArray():[];
        var extra = structure.TryGetProperty("header", out var h) && h.ValueKind != JsonValueKind.Null
            || buttonItems.Length>3 || buttonItems.Any(b=>Text(b,"type")!="QUICK_REPLY")
            || structure.TryGetProperty("carousel", out _)
            || Text(t, "category") == "AUTHENTICATION";
        var approved = Text(t, "status") == "APPROVED";
        var supported = approved && valid && body.Length > 0 && !extra;
        return new(Text(t, "name"), Text(t, "language"), Text(t, "status"), body, indexes.Length, supported,
            !approved ? "Aguardando aprovação ou indisponível" : extra ? "Use texto simples ou até três botões de resposta rápida" : !valid ? "Parâmetros não suportados" : "") {DocumentSupported=approved && valid && indexes.Length<=1 && body.Length>0 && h.ValueKind==JsonValueKind.Object && Text(h,"format")=="DOCUMENT" && buttonItems.Length==0 && !structure.TryGetProperty("carousel",out _) && Text(t,"category")=="UTILITY",Category=Text(t,"category"),Buttons=buttonItems.Select(b=>Text(b,"text")).ToArray()};
    }
    public async Task<Message?> Prepare(Conversation c, string actor, Reply input, MediaStore media)
    {
        // SMS carries plain text only; the store converts it to GSM-7 and counts the parts.
        if (SmsChannel.Is(c))
            return input.Template is null && input.AttachmentId is null && !input.HumanChoice && input.ReplyToId is null ? null
                : throw new CrmException(400, "SMS envia somente texto: sem modelos, anexos, botões ou citações.");
        if (input.HumanChoice)
        {
            if (input.Template is not null || input.AttachmentId is not null || input.ReplyToId is not null || string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 700)
                throw new CrmException(400, "Envie a escolha de atendimento humano separadamente, com texto de até 700 caracteres.");
            return new Message { Type = "INTERACTIVE", Text = input.Text,
                Interactive = new(input.Text, [new("HUMAN:" + c.Id, "Falar com atendente")]) };
        }
        if (input.Template is { } selection)
        {
            if (input.AttachmentId is not null || input.ReplyToId is not null) throw new CrmException(400, "Envie o modelo separadamente de anexos ou citações.");
            var template = (await Templates(c.Sender)).FirstOrDefault(t => t.Name == selection.Name && t.Language == selection.Language);
            if (template is null || !template.Supported) throw new CrmException(400, "Selecione um modelo de texto aprovado e disponível.");
            // Appointment commands must be issued by the reminder flow with its bound token.
            if(template.Buttons.Length>0)throw new CrmException(400,"Modelos com botões são enviados pela automação da agenda. Selecione texto simples para envio manual.");
            if(selection.ButtonPayloads is {Length:>0})throw new CrmException(400,"Este modelo não possui botões.");
            if (selection.Parameters is null || selection.Parameters.Length != template.Parameters || selection.Parameters.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 500 || p.Contains('\n') || p.Contains('\r')))
                throw new CrmException(400, "Preencha todos os campos do modelo, com até 500 caracteres e sem quebras de linha.");
            var text = Regex.Replace(template.Text, @"\{\{(\d+)\}\}", m => selection.Parameters[int.Parse(m.Groups[1].Value) - 1]);
            if (text.Length > 4096) throw new CrmException(400, "O modelo preenchido excede 4.096 caracteres.");
            return new Message { Type = "TEMPLATE", Text = text, Template = selection, TemplateCategory=template.Category };
        }
        if (input.ReplyToId is not null && !c.Messages.Any(m => m.Id == input.ReplyToId && m.Direction == "in"))
            throw new CrmException(400, "A mensagem citada não pertence a esta conversa.");
        if (input.AttachmentId is { } attachmentId)
        {
            var attachment = media.Get(attachmentId);
            if (attachment.ConversationId != c.Id || attachment.Actor != actor) throw new CrmException(403, "Anexo não disponível para este envio.");
            if (input.Text is null || input.Text.Length > 3000) throw new CrmException(400, "Use uma legenda de até 3.000 caracteres.");
            if (attachment.Type == "AUDIO" && !string.IsNullOrWhiteSpace(input.Text)) throw new CrmException(400, "Áudios não aceitam legenda. Envie o texto em uma mensagem separada.");
            return new Message { Type = attachment.Type, Text = input.Text, AttachmentId = attachment.Id, FileName = attachment.Name,
                MediaUrl = settings.Demo ? null : media.DeliveryUrl(attachment.Id), ReplyToId = input.ReplyToId };
        }
        return input.ReplyToId is null ? null : new Message { Text = input.Text, ReplyToId = input.ReplyToId };
    }
}
