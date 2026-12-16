namespace Clinica.Crm;

// Admin: com o login do sistema, quem gerencia usuários no Clinica nasce administrador do CRM.
public sealed record Agent(string Id, string Name, string PasswordHash = "", bool Admin = false);
public sealed record Inbox(string Sender, string Name);
/// <summary>Sticker: a figurinha do WhatsApp — entra como IMAGE (o arquivo é uma imagem WEBP) e com a marca, para as telas a desenharem pequena e sem moldura.</summary>
public sealed record Incoming(string Id, string Sender, string Contact, string Name,
    string Text, string Type, DateTimeOffset At, string? MediaUrl = null, string? FileName = null, string? DisplayText = null, bool Sticker = false)
{
    /// <summary>O BSUID do paciente, quando a Meta manda (nov/2026). Junta a conversa do BSUID com a do telefone.</summary>
    public string? UserId { get; init; }
    /// <summary>A mensagem citada (o <c>context.id</c> da Meta, um wamid): o paciente respondeu a ela. Vira <see cref="Message.ReplyToId"/>.</summary>
    public string? ReplyTo { get; init; }
    /// <summary>Animada: a figurinha animada ou o GIF (quando a Meta manda a marca <c>animated</c>). A tela toca em laço, mudo, sem controles.</summary>
    public bool Animated { get; init; }
    /// <summary>Reação do paciente (Meta, type "reaction"): o id da mensagem reagida (wamid) e o emoji; emoji vazio = tirou a reação.</summary>
    public string? ReactionTo { get; init; }
    public string ReactionEmoji { get; init; } = "";
    /// <summary>A primeira mensagem vinda de um anúncio da Meta (Click-to-WhatsApp): o <c>referral</c> lido (<see cref="OrigemDoAnuncio"/>).</summary>
    public OrigemDoAnuncio? Anuncio { get; init; }
}
/// <summary>Edição ou apagar de uma mensagem no WhatsApp (coexistência, nov/2026). <paramref name="PeloCelular"/>: veio do eco (a clínica editou/apagou no app).</summary>
public sealed record AlteracaoNoWhatsApp(string Sender, string Contact, string MensagemId, string? NovoTexto, bool Apagada, DateTimeOffset At, bool PeloCelular);
/// <summary>Relatório de entrega do provedor. Reason: o motivo da falha, em português, quando o provedor diz (out/2026).</summary>
/// <para>ProviderId: o id da Meta (wamid) da mensagem, que a reação e a citação de mensagem da clínica precisam (nov/2026).</para>
public sealed record Receipt(string Id, string Status, string? Reason = null, string? ProviderId = null);
public sealed record Change(int Version, string? AgentId, string? Queue, string? Note = null);
public sealed record Reply(int Version, string Id, string Text, string? AttachmentId = null, TemplateSelection? Template = null, string? ReplyToId = null, bool HumanChoice = false, bool ContactRecordedByApp = false);
public sealed record TemplateSelection(string Name, string Language, string[] Parameters, string[]? ButtonPayloads = null);
public sealed record NewConversation(string Sender, string Contact, string Name);
public sealed record ReadMarker(int IncomingCount);
public sealed record Login(string AgentId, string Password);
/// <summary>ProviderId: o id que o provedor deu à mensagem (wamid na Meta), quando ele devolve.</summary>
public sealed record SendResult(string Status, string? Error = null, string? ProviderId = null);
public sealed record ConversationDetails(int Version, string Stage, string Priority);
public sealed record InternalNote(int Version, string Id, string Text);
public sealed record Note(string Id, string Text, string AgentId, DateTimeOffset At);
public sealed class Conversation
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ServiceClock ServiceClock { get; set; } = new();
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Sender { get; set; } = "";
    public string Contact { get; set; } = "";
    /// <summary>O BSUID do paciente (Meta, nov/2026), quando já veio. A conversa sem telefone tem o BSUID no <see cref="Contact"/>.</summary>
    public string? UserId { get; set; }
    // Derived from the sender, never stored apart: "sms" for the SMS channel, "whatsapp" otherwise.
    public string Channel => SmsChannel.Is(this) ? "sms" : "whatsapp";
    public string Name { get; set; } = "";
    public string Queue { get; set; } = "Recepção";
    /// <summary>Quem atendeu no ciclo anterior (gravado ao reabrir), para a regra de retorno.</summary>
    public string? ReturnAgentId { get; set; }
    public string? AgentId { get; set; }
    public bool Closed { get; set; }
    public int Version { get; set; }
    /// <summary>A <see cref="Version"/> da última ação da equipe (nov/2026): o 409 de "alguém mexeu" compara com ela, não com a
    /// versão de cada mensagem ou recibo. Zero nas conversas antigas: vale a versão inteira até a próxima ação.</summary>
    public int TeamVersion { get; set; }
    public DateTimeOffset LastIncoming { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<Message> Messages { get; set; } = [];
    public List<Audit> Audit { get; set; } = [];
    public string Stage { get; set; } = "Novo contato";
    public string Priority { get; set; } = "Normal";
    public List<Note> Notes { get; set; } = [];
    /// <summary>
    /// A LINHA DO TEMPO da conversa (24/11/2026, pedido do dono: "ordem cronológica certinha de cada mensagem, tanto
    /// mensagens, notas, bugs e afins"): mensagens, notas e eventos numa ordem só, calculada por
    /// <see cref="OrdemDaConversa.LinhaDoTempo"/>. Sai na API; NÃO é gravada no banco (<see cref="Store.ArmazenamentoJson"/>).
    /// </summary>
    public IReadOnlyList<ItemDaLinhaDoTempo> Timeline => OrdemDaConversa.LinhaDoTempo(this);
    public List<ConversationTransfer> Transfers { get; set; } = [];
    /// <summary>O pedido de transferência que espera o aceite, para os apps (AppConversation.PendingTransfer). Calculado: lido do Transfers.</summary>
    public Clinica.Crm.Contracts.AppPendingTransfer? PendingTransfer => Store.PendingTransferOf(this);
    public string FollowupState { get; set; } = "needs-reply";
    public DateTimeOffset? ResumeAt { get; set; }
    public DateTimeOffset? FollowupChangedAt { get; set; }
    public List<string> PinnedNoteIds { get; set; } = [];
    public DateTimeOffset? ClosedAt { get; set; }
    public string SpecialtyCode { get; set; } = "";
    public string ServiceGroup { get; set; } = "";
    public string ReceptionTopic { get; set; } = "";
    // A ficha do Clinica que a recepção conferiu para esta conversa (out/2026). Nulo = não conferida.
    public int? PatientId { get; set; }
    public string PatientName { get; set; } = "";
    public List<ServiceResolution> Resolutions { get; set; } = [];
    /// <summary>Quem cuida da retenção deste paciente (o convite saiu pelo modo Retenção do app, nov/2026). Nulo = sem caso.</summary>
    public string? RetentionAgentId { get; set; }
    /// <summary>Até quando o caso de retenção vale para a distribuição; cada mensagem de quem cuida renova (<see cref="Store.RetentionCaseDays"/>).</summary>
    public DateTimeOffset? RetentionUntil { get; set; }
    public PendingMenu? Menu { get; set; }
    /// <summary>As etiquetas da conversa (ids de <see cref="EtiquetaDaConversa"/>, nov/2026): ficam no CRM, não usam as do celular.</summary>
    public List<string> Labels { get; set; } = [];
    /// <summary>A conversa veio de um anúncio da Meta (Click-to-WhatsApp, nov/2026): a origem, gravada uma vez. Nulo = não veio.</summary>
    public OrigemDoAnuncio? Anuncio { get; set; }
    /// <summary>"Enviar mais tarde" (§16): as mensagens agendadas desta conversa, de todas as pessoas, com a situação de cada uma.</summary>
    public List<EnvioAgendado> Scheduled { get; set; } = [];
    /// <summary>Quem da equipe está escrevendo nesta conversa agora (ids de agente; <see cref="QuemEscreve"/>). Calculado: não se grava.</summary>
    public string[] Typing => QuemEscreve.Agora(Id);
    /// <summary>A trava de OUTRA pessoa para quem pediu (AppConversation.Lock, TravaDaConversa.cs): preenchida na resposta da
    /// API pelo filtro do grupo /api, conforme quem pede. Não se grava (<see cref="Store.ArmazenamentoJson"/>).</summary>
    public Clinica.Crm.Contracts.AppConversationLock? Lock { get; set; }
    public string AttendanceMode { get; set; } = "assisted";
    public DateTimeOffset? HumanRequestedAt { get; set; }
    public DateTimeOffset? HumanTakenAt { get; set; }
    public DateTimeOffset? AiSessionStartedAt { get; set; }
    public DateTimeOffset? AiHandoffAt { get; set; }
    public int AiTurnCount { get; set; }
    public string HandoffReason { get; set; } = "";
    /// <summary>"Resolvido" (dez/2026, SituacaoDaConversa): quando, por quem e o motivo (null ou "scheduled" = Agendado).
    /// Mensagem nova do paciente limpa os três.</summary>
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
    public string? ResolvedReason { get; set; }
    /// <summary>A situação na lista: "resolved" | "window-closed" | "attend" (<see cref="SituacaoDaConversa.Estado"/>).</summary>
    public string InboxState => SituacaoDaConversa.Estado(this, DateTimeOffset.UtcNow);
}
public sealed class Message
{
    public string Id { get; set; } = "";
    public string Direction { get; set; } = "in";
    public string Text { get; set; } = "";
    public string Type { get; set; } = "TEXT";
    public string? AgentId { get; set; }
    public DateTimeOffset At { get; set; }
    public string Status { get; set; } = "received";
    public string? Error { get; set; }
    public string? AttachmentId { get; set; }
    public string? MediaUrl { get; set; }
    public string? FileName { get; set; }
    public TemplateSelection? Template { get; set; }
    public string? TemplateCategory { get; set; }
    public bool TemplateDocument { get; set; }
    public string? ReplyToId { get; set; }
    public InteractiveMenu? Interactive { get; set; }
    public string? ActionId { get; set; }
    /// <summary>O app já gravou o contato no Acompanhamento (AppReply.ContactRecordedByApp): sem aviso à ponte.</summary>
    public bool ContactRecordedByApp { get; set; }
    /// <summary>Figurinha do WhatsApp (Type IMAGE): a tela a desenha pequena, sem moldura, e a lista diz "Figurinha".</summary>
    public bool Sticker { get; set; }
    /// <summary>Figurinha animada ou GIF (24/11/2026): a tela toca em laço, mudo e sem controles. Só vem quando a Meta marca.</summary>
    public bool Animated { get; set; }
    /// <summary>Coexistência (nov/2026): a mensagem foi editada no WhatsApp; o texto anterior fica em <see cref="TextoAntesDaEdicao"/>.</summary>
    public DateTimeOffset? EditadaEm { get; set; }
    public string? TextoAntesDaEdicao { get; set; }
    /// <summary>Coexistência: apagada no WhatsApp. O texto continua no registro do CRM; a tela mostra o selo.</summary>
    public DateTimeOffset? ApagadaEm { get; set; }
    /// <summary>O id que a Meta deu à mensagem (wamid). Na recebida é o próprio <see cref="Id"/>; na enviada chega na resposta do
    /// envio ou no recibo. É o que a reação e a citação precisam para apontar a mensagem certa no WhatsApp do paciente.</summary>
    public string? ProviderId { get; set; }
    /// <summary>As reações a esta mensagem: no máximo uma do paciente e uma da clínica (a regra do WhatsApp).</summary>
    public List<MessageReaction> Reactions { get; set; } = [];
    /// <summary>Esta mensagem É uma reação (do paciente, recebida): aponta a mensagem reagida (o nosso Id). A tela nova a esconde e
    /// mostra o emoji no balão; a antiga continua mostrando o texto "Reagiu com 👍".</summary>
    public string? ReactionTo { get; set; }
    /// <summary>Mensagem de LOCALIZAÇÃO enviada (Type "LOCATION"): o endereço da clínica (§16).</summary>
    public LocalizacaoEnviada? Location { get; set; }
    /// <summary>Cartão de CONTATO enviado (Type "CONTACTS"): o profissional (§16).</summary>
    public ContatoEnviado? SharedContact { get; set; }
    /// <summary>A transcrição do áudio (§17), quando alguém pediu e o provedor respondeu.</summary>
    public string? Transcript { get; set; }
    /// <summary>Esta mensagem é o "Tentar de novo" de outra (o Id da original, que falhou).</summary>
    public string? RetryOf { get; set; }
    /// <summary>★ Mensagem importante (marcada pela equipe; vale para todos da conversa).</summary>
    public bool Starred { get; set; }
    public string? StarredBy { get; set; }
    /// <summary>Uma cópia rasa: o que sai ao provedor muda sem mexer no que a conversa guarda (<see cref="AssinaturaDaEquipe"/>).</summary>
    public Message Copia() => (Message)MemberwiseClone();
}
public sealed record Audit(DateTimeOffset At, string Actor, string Action);
public sealed class CrmException(int status, string message) : Exception(message)
{
    /// <summary>O erro com corpo próprio (a trava da conversa responde <see cref="Contracts.AppLockedError"/>).</summary>
    public CrmException(int status, string message, object corpo) : this(status, message) => Corpo = corpo;
    public int Status { get; } = status;
    /// <summary>O JSON do erro quando não é só <c>{ error }</c>; nulo nos demais.</summary>
    public object? Corpo { get; }
}

/// <summary>Uma reação a uma mensagem. FromPatient: do paciente; senão, da clínica, com quem reagiu (AgentId).</summary>
public sealed record MessageReaction(string Emoji, string? AgentId, bool FromPatient, DateTimeOffset At);
