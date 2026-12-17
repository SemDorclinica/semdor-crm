namespace Clinica.Crm;

/// <summary>
/// A mensagem que a linha da lista mostra (dez/2026, caixa única: "mensagem automática não conta como
/// resposta"). O paciente escreve, a saudação e o "Certo! Seu atendimento foi encaminhado…" saem
/// sozinhos — e a linha continua mostrando a fala do paciente, que ainda espera a recepção. Só a
/// automática do FIM é pulada: depois de uma resposta da equipe, o lembrete que sai sozinho aparece
/// como a última mensagem, porque ninguém está esperando.
/// </summary>
public static class VitrineDaLista
{
    /// <summary>Saiu sozinha: o menu, os avisos do fluxo e a IA (AgentId "automation" ou vazio).
    /// O que a clínica manda pela ponte ("clinic") é de gente, como em <see cref="ServiceMetrics.HumanSent"/>.</summary>
    public static bool Automatica(Message m) => m.Direction == "out" && (string.IsNullOrWhiteSpace(m.AgentId) || m.AgentId == "automation");

    public static Message? Mensagem(Conversation c)
    {
        for (var i = c.Messages.Count - 1; i >= 0; i--)
        {
            var m = c.Messages[i];
            if (Automatica(m)) continue;
            return m.Direction == "in" ? m : c.Messages[^1];
        }
        return c.Messages.LastOrDefault();
    }
}
