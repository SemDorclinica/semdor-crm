using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

/// <summary>
/// A frase de uma mensagem que a Cloud API entrega como <c>type: "unsupported"</c> (nov/2026, pedido do dono: "como no
/// WhatsApp, apareça o que foi"). A Meta não manda o conteúdo; manda METADADOS (doc oficial, webhooks/reference/messages/unsupported):
/// <list type="bullet">
/// <item><c>unsupported.type</c>, um destes: button, edit, errors, gif, group_invite, hsm, image, interactive, keep_in_chat,
/// link_preview, list, location, media_placeholder, order, pin, poll_creation, poll_update, product, reaction;</item>
/// <item><c>errors[0]</c>: <c>code</c> 131051 ("Message type unknown") ou 131060 ("This message is currently unavailable" — a
/// primeira mensagem de quem escreve a um número em coexistência), <c>title</c>, <c>message</c> e <c>error_data.details</c>.</item>
/// </list>
/// A doc NÃO tem subtipo para visualização única: a foto/o vídeo de visualização única chega sem subtipo (ou como
/// image/media_placeholder) e recebe a frase que admite a hipótese, sem afirmar. Sem subtipo conhecido: <see cref="Neutra"/>.
/// Ao log vão SÓ esses metadados, limpos e curtos — nunca texto do paciente, mídia ou telefone.
/// </summary>
public static class MensagemNaoSuportada
{
    public const string Neutra = "Mensagem que só abre no celular (visualização única, enquete ou similar) — veja no celular da clínica.";

    /// <summary>Os subtipos da doc da Meta e a frase de cada um. "errors" não diz o que foi: fica com a neutra.</summary>
    public static readonly IReadOnlyDictionary<string, string> PorSubtipo = new Dictionary<string, string>
    {
        ["edit"] = "✏️ Mensagem editada — veja a versão nova no celular da clínica.",
        ["poll_creation"] = "📊 Enquete — veja e responda no celular da clínica.",
        ["poll_update"] = "📊 Voto em enquete — veja no celular da clínica.",
        ["image"] = "📷 Foto que só abre no celular (por exemplo, visualização única ⏱) — abra no celular da clínica.",
        ["media_placeholder"] = "📎 Mídia que só abre no celular (por exemplo, visualização única ⏱) — abra no celular da clínica.",
        ["gif"] = "🎞️ GIF — veja no celular da clínica.",
        ["keep_in_chat"] = "📌 Guardou uma mensagem temporária na conversa — veja no celular da clínica.",
        ["pin"] = "📌 Fixou uma mensagem na conversa — veja no celular da clínica.",
        ["group_invite"] = "👥 Convite para grupo — veja no celular da clínica.",
        ["location"] = "📍 Localização (por exemplo, em tempo real) — veja no celular da clínica.",
        ["link_preview"] = "🔗 Link com prévia — veja no celular da clínica.",
        ["reaction"] = "Reação que a API não entrega — veja no celular da clínica.",
        ["order"] = "🛒 Pedido pelo catálogo — veja no celular da clínica.",
        ["product"] = "🛒 Produto do catálogo — veja no celular da clínica.",
        ["button"] = "🔘 Resposta a botão — veja no celular da clínica.",
        ["interactive"] = "🔘 Resposta a botão ou lista — veja no celular da clínica.",
        ["list"] = "🔘 Resposta a lista — veja no celular da clínica.",
        ["hsm"] = "Mensagem de modelo — veja no celular da clínica.",
    };

    public const string Indisponivel = "Mensagem ainda indisponível para o CRM (primeira mensagem após conectar o número) — veja no celular da clínica.";

    public sealed record Leitura(string Frase, string ParaOLog);

    public static Leitura Ler(JsonElement m)
    {
        var subtipo = m.TryGetProperty("unsupported", out var u) && u.ValueKind == JsonValueKind.Object ? Texto(u, "type") : "";
        int? codigo = null; string titulo = "", detalhe = "";
        if (m.TryGetProperty("errors", out var es) && es.ValueKind == JsonValueKind.Array && es.GetArrayLength() > 0 && es[0].ValueKind == JsonValueKind.Object)
        {
            var e = es[0];
            if (e.TryGetProperty("code", out var c) && c.TryGetInt32(out var n)) codigo = n;
            titulo = Texto(e, "title");
            if (e.TryGetProperty("error_data", out var d) && d.ValueKind == JsonValueKind.Object) detalhe = Texto(d, "details");
        }
        var frase = Frase(subtipo, codigo);
        var partes = new List<string>();
        if (codigo is { } k) partes.Add("código " + k);
        partes.Add("subtipo " + (subtipo.Length > 0 ? Limpo(subtipo) : "ausente"));
        if (titulo.Length > 0) partes.Add("título '" + Limpo(titulo) + "'");
        if (detalhe.Length > 0) partes.Add("detalhe '" + Limpo(detalhe) + "'");
        partes.Add(frase == Neutra ? "caso não identificado" : "caso identificado");
        return new(frase, " (" + string.Join(", ", partes) + ")");
    }

    public static string Frase(string subtipo, int? codigo)
    {
        var s = (subtipo ?? "").Trim().ToLowerInvariant();
        if (PorSubtipo.TryGetValue(s, out var frase)) return frase;
        // Fora da doc, mas o nome não deixa dúvida (a Meta acrescenta valores sem aviso):
        if (s.Contains("view_once") || s.Contains("viewonce"))
            return s.Contains("video") ? "🎥 Vídeo · visualização única ⏱ — abra no celular da clínica."
                : s.Contains("audio") || s.Contains("voice") ? "🎤 Áudio · visualização única ⏱ — abra no celular da clínica."
                : s.Contains("image") || s.Contains("photo") ? "📷 Foto · visualização única ⏱ — abra no celular da clínica."
                : "⏱ Visualização única — abra no celular da clínica.";
        if (s.StartsWith("poll")) return PorSubtipo["poll_creation"];
        if (s is "revoke" or "delete" or "deleted") return "🗑️ Mensagem apagada.";
        if (codigo == 131060) return Indisponivel;
        return Neutra;
    }

    static string Texto(JsonElement e, string nome) => e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Metadado da Meta para o log: sem controle nem aspas, sem sequência longa de dígitos (nada de telefone), até 80.</summary>
    static string Limpo(string s)
    {
        var sem = new string((s ?? "").Where(c => !char.IsControl(c) && c is not ('"' or '\'' or '\\')).ToArray());
        sem = Regex.Replace(sem, @"\d{5,}", "…");
        return sem.Length > 80 ? sem[..80] : sem;
    }
}
