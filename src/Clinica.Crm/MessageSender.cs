namespace Clinica.Crm;

/// <summary>
/// Quem manda a mensagem ao paciente. O WhatsApp é a API oficial da Meta (<see cref="MetaCloudSender"/>) e o SMS
/// é o provedor configurado (<see cref="SmsSender"/>, Brevo pela API própria em produção); o <see cref="ChannelSender"/>
/// escolhe pelo canal da conversa. (nov/2026: a Infobip saiu por inteiro — a clínica não a usa para nada.)
/// </summary>
public interface IMessageSender {
    Task<SendResult> Send(Conversation c, Message m);
    Task<SendResult> Send(Conversation c, Message m, CancellationToken ct) => Send(c, m);
}
