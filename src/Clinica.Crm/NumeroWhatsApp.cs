namespace Clinica.Crm;

/// <summary>
/// CONFERIR O NÚMERO ANTES DE MANDAR PELO WHATSAPP (out/2026 — no primeiro pedido de
/// confirmação das 06:00, parte das mensagens voltou com erro). A Cloud API da Meta não tem
/// consulta "este número tem WhatsApp?": a única resposta é a falha depois do envio. Então o
/// CRM confere o que dá para saber antes:
/// <list type="bullet">
/// <item><b>Telefone fixo</b> no cadastro (55 + DDD + 8 dígitos começando em 2 a 5) não tem
/// WhatsApp de paciente: nem tenta.</item>
/// <item><b>Número com 0 na frente</b> (prefixo de discagem que sobrou no cadastro) não é
/// entregue por ninguém: nem tenta (<see cref="Store.ZeroNaFrente"/>).</item>
/// <item><b>Número que a Meta já recusou</b> como "sem WhatsApp" (código 131026) não recebe
/// o modelo de novo — até o paciente escrever por ali, o que prova que agora tem.</item>
/// </list>
/// Vale só para a mensagem que o CRM INICIA (pedido de confirmação e aviso de marcação).
/// Responder a quem escreveu nunca passa por aqui: quem escreveu tem WhatsApp, mesmo num fixo.
/// </summary>
public static class NumeroWhatsApp
{
    /// <summary>O motivo que <see cref="MetaWebhooks.MotivoDaFalha"/> grava no código 131026.</summary>
    public const string SemWhatsApp = "O número não recebe mensagens do WhatsApp (sem WhatsApp, versão antiga ou não aceitou os termos). Fale por SMS.";

    /// <summary>
    /// Por que este número NÃO deve receber a mensagem iniciada pelo CRM, ou null quando pode.
    /// Celular gravado antes do nono dígito (55 + DDD + 8 dígitos começando em 6 a 9) passa:
    /// a Meta ainda reconhece as contas antigas por esse formato.
    /// </summary>
    public static string? Problema(string phone, Conversation? conversa)
    {
        if (Store.ComZeroNaFrente(phone)) return Store.ZeroNaFrente;
        if (phone.StartsWith("55", StringComparison.Ordinal) && !CelularBrasileiro(phone))
            return "Telefone fixo ou incompleto no cadastro: não tem WhatsApp. Ligue para o paciente ou atualize o celular no Clinica.";
        if (conversa is not null && JaRecusado(conversa))
            return "A Meta já informou que este número não tem WhatsApp. Ligue para o paciente ou atualize o celular no Clinica.";
        return null;
    }

    public static bool CelularBrasileiro(string phone) =>
        phone.All(char.IsAsciiDigit) && phone.StartsWith("55", StringComparison.Ordinal) && phone[2] != '0' && phone[3] != '0'
        && (phone.Length == 13 && phone[4] == '9' || phone.Length == 12 && phone[4] is >= '6' and <= '9');

    /// <summary>A última recusa "sem WhatsApp" é mais nova que a última mensagem do paciente.</summary>
    static bool JaRecusado(Conversation c)
    {
        var recusa = c.Messages.Where(m => m.Direction == "out" && m.Status == "failed" && m.Error?.StartsWith(SemWhatsApp, StringComparison.Ordinal) == true)
            .Select(m => (DateTimeOffset?)m.At).Max();
        return recusa is { } quando && !c.Messages.Any(m => m.Direction == "in" && m.At > quando);
    }
}
