using System.Text.RegularExpressions;

namespace Clinica.Crm;

/// <summary>
/// O nome de quem escreveu na mensagem que o paciente recebe (out/2026, pedido da direção): a
/// primeira linha sai "*Flávia:*" (negrito no WhatsApp), como nos atendimentos grandes por WhatsApp.
/// Só no envio: a conversa guarda o texto como a secretária escreveu, e a tela já mostra o autor.
/// Fica de fora o que não é de uma pessoa da equipe (menu, lembrete, aviso automático), o modelo
/// aprovado pela Meta (o texto é fixo) e o SMS (cada caractere custa). Liga com
/// <c>CRM_AGENT_SIGNATURE_ENABLED=true</c>.
/// </summary>
public static class AssinaturaDaEquipe
{
    public static Message Assinar(Settings settings, Conversation c, Message m)
    {
        if (!settings.AgentSignature || SmsChannel.Is(c) || m.Direction != "out" || m.Template is not null
            || m.Interactive is not null || m.Type is "AUDIO" or MetaWebhooks.TipoReacao || string.IsNullOrWhiteSpace(m.Text)) return m;
        var nome = settings.Agents.FirstOrDefault(a => a.Id == m.AgentId)?.Name is { } completo ? PrimeiroNome(completo) : "";
        if (nome.Length == 0) return m;
        var assinada = m.Copia();
        assinada.Text = "*" + nome + ":*\n" + m.Text;
        return assinada;
    }

    /// <summary>"Flávia Souza" → "Flávia"; "Ana • Recepção" → "Ana". O paciente conhece a secretária pelo nome.</summary>
    public static string PrimeiroNome(string nome) => Regex.Match(nome, @"\p{L}[\p{L}'\-]*").Value;
}
