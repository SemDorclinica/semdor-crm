using Clinica.Crm.Contracts;

namespace Clinica.Crm;

public sealed record ClinicalDispatchState(ClinicDispatch Request, string? ConversationId, string State, string Detail, string Reported = "");
public sealed record DispatchIdentity(string Id);
public sealed record DispatchAttachment(string Id);
public sealed partial class Store {
    public string? ClinicalAttachment(string id) { using var db = Open(); return FlowRead<DispatchAttachment>(db, "clinical-attachment", id)?.Id; }
    public void ClinicalAttachment(string id, string attachment) => Write(db => { FlowPut(db, "clinical-attachment", id, new DispatchAttachment(attachment)); return true; });
    public string ClinicalConsumer() => Write(db => {
        var value = FlowRead<DispatchIdentity>(db, "clinical-consumer", "main") ?? new(Guid.NewGuid().ToString("N"));
        FlowPut(db, "clinical-consumer", "main", value); return value.Id;
    });
    public ClinicalDispatchState[] ClinicalDispatches() { using var db = Open(); return AiItems<ClinicalDispatchState>(db, "clinical-dispatch").OrderByDescending(x => x.Request.CreatedAt).ToArray(); }
    public void TrackDispatch(ClinicDispatch row, string? conversation, string state, string detail, string reported = "") => Write(db => {
        FlowPut(db, "clinical-dispatch", row.Id, new ClinicalDispatchState(row with { File = null, Text = null, Email = null, Subject = null }, conversation, state, detail, reported)); return true;
    });
    public bool ReserveClinicalEmail(ClinicDispatch row) => Write(db => {
        if (FlowRead<ClinicalDispatchState>(db, "clinical-dispatch", row.Id) is {} prior && prior.State is not ("queued" or "waiting")) return false;
        FlowPut(db, "clinical-dispatch", row.Id, new ClinicalDispatchState(row with { File = null, Text = null, Email = null, Subject = null }, null, "sending", "Aguardando servidor de e-mail")); return true;
    });
    void RecoverClinicalEmails() => Write(db => {
        foreach (var item in AiItems<ClinicalDispatchState>(db, "clinical-dispatch").Where(x => x.Request.Channel == "email" && x.State == "sending"))
            FlowPut(db, "clinical-dispatch", item.Request.Id, item with { State = "uncertain", Detail = "Envio de e-mail interrompido; confira antes de reenviar" });
        return true;
    });
    public Conversation ClinicalConversation(ClinicDispatch row, string sender) => Write(db => {
        if (!settings.KnownSender(sender) || settings.SendRestriction(row.Phone, sender) is {} restriction)
            throw new CrmException(409, "Remetente, destinatário ou envio indisponível nesta instalação.");
        var existing = All(db).SingleOrDefault(c => c.Sender == sender && c.Contact == row.Phone);
        if (existing is not null) return existing;
        var c = new Conversation { Sender = sender, Contact = row.Phone, Name = row.Name,
            Queue = row.Source.Contains("Cobranca", StringComparison.OrdinalIgnoreCase) || row.Source.Contains("Inadimplencia", StringComparison.OrdinalIgnoreCase) ? "Financeiro" : "Recepção", AttendanceMode = "human" };
        c.Audit.Add(new(DateTimeOffset.UtcNow, "clinic", "Atendimento criado por solicitação do sistema Clínico")); Save(db, c); return c;
    });
    public (Conversation Conversation, Message Message, bool Created) ReserveClinical(ClinicDispatch row, string conversationId, Message message) => Write(db => {
        var c = Read(db, conversationId); var id = Guid.ParseExact(row.Id, "N").ToString("D");
        var old = c.Messages.FirstOrDefault(m => m.Id == id && m.Direction == "out");
        if (old is not null) return (c, old, false);
        if (c.Contact != row.Phone || settings.SendRestriction(c.Contact, c.Sender) is not null) throw new CrmException(409, "Destino alterado ou envio suspenso.");
        if (row.Marketing && FlowRead<RecallOptOut>(db, "recall-optout", c.Contact) is not null) throw new CrmException(409, "Paciente pediu para parar os contatos de marketing.");
        if (SmsChannel.Is(c)) message.Text = SmsChannel.Prepare(message.Text);
        else if (message.Template is null && DateTimeOffset.UtcNow - c.LastIncoming >= TimeSpan.FromHours(24)) throw new CrmException(409, "Janela encerrada; configure um modelo aprovado compatível.");
        if (row.ExpiresAt <= DateTimeOffset.UtcNow) throw new CrmException(409, "Solicitação expirada. Confira o documento e solicite novo envio na clínica.");
        if (c.Messages.Any(m => m.Status == "sending") || FlowMessageInFlight(db, c.Id, "")) throw new CrmException(429, "Outro envio em andamento.");
        using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT OR IGNORE INTO outgoing VALUES($id,$c)";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$c", c.Id);
        if (cmd.ExecuteNonQuery() == 0) throw new CrmException(409, "Identificador de envio já utilizado.");
        message.Id = id; message.Direction = "out"; message.AgentId = "clinic"; message.ActionId = "clinic:" + row.Id;
        message.At = OrdemDaConversa.CarimboDoEnvio(c, DateTimeOffset.UtcNow); message.Status = "sending"; c.Messages.Add(message);
        c.Audit.Add(new(message.At, "clinic", "Envio solicitado por " + row.Actor + " · " + row.Source)); Save(db, c);
        FlowPut(db, "clinical-dispatch", row.Id, new ClinicalDispatchState(row with { File = null, Text = null, Email = null, Subject = null }, c.Id, "sending", "Aguardando o provedor"));
        return (c, message, true);
    });
}

public sealed class ClinicalDispatchWorker(Store store, Settings settings, IClinicConnector clinic, IMessageSender sender,
    RichMessaging rich, MediaStore media, IConfiguration config, ILogger<ClinicalDispatchWorker> logger) : BackgroundService {
    readonly SemaphoreSlim gate = new(1, 1);
    public bool Enabled => config["CRM_CLINICAL_DISPATCH_ENABLED"] == "true" && !settings.Demo && settings.SendEnabled && clinic.Configured;
    public string Status { get; private set; } = "Envios do Clínico pausados";
    // Quanto o CRM pergunta à ponte (out/2026). Eram 15 s fixos, ligada ou pausada, e com a
    // ponte sem a rota a cada falha uma linha de log: 5.760 consultas e 11.519 avisos em dois
    // dias. Ligada, o documento sai em até um minuto (quem o pediu no Clínico não está olhando
    // o relógio); pausada, a lista da tela ainda se atualiza, só que devagar; falhando, a espera
    // dobra até 15 min — bater numa ponte fora do ar a cada minuto não a traz de volta.
    public static readonly TimeSpan IntervaloLigada = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan IntervaloPausada = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan EsperaMaxima = TimeSpan.FromMinutes(15);

    /// <summary>A espera até a próxima pergunta: pelo estado da fila e pelas falhas seguidas.</summary>
    public static TimeSpan ProximaEspera(bool ligada, int falhasSeguidas) {
        var base_ = ligada ? IntervaloLigada : IntervaloPausada;
        if (falhasSeguidas <= 0) return base_;
        var multiplo = Math.Pow(2, Math.Min(falhasSeguidas, 10));
        var espera = TimeSpan.FromTicks((long)Math.Min(base_.Ticks * multiplo, EsperaMaxima.Ticks));
        return espera < base_ ? base_ : espera;
    }

    protected override async Task ExecuteAsync(CancellationToken ct) {
        var falhas = 0;
        while (!ct.IsCancellationRequested) {
            try {
                await Tick(ct);
                if (falhas > 0) logger.LogInformation("Envios clínicos: integração de volta depois de {Falhas} tentativa(s).", falhas);
                falhas = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception) {
                Status = "Integração indisponível; solicitações preservadas";
                // Um aviso por SEQUÊNCIA de falhas, não um por tentativa: o log é para achar a
                // causa, e a mesma linha repetida milhares de vezes esconde o que mais aconteceu.
                if (falhas == 0) logger.LogWarning("Envios clínicos aguardam integração; dados omitidos. Novas tentativas espaçadas até {Max} min.", EsperaMaxima.TotalMinutes);
                falhas++;
            }
            try { await Task.Delay(ProximaEspera(Enabled, falhas), ct); } catch (OperationCanceledException) { break; }
        }
    }
    public async Task Tick(CancellationToken ct) {
        if (!clinic.Configured || !await gate.WaitAsync(0, ct)) return;
        try {
            var consumer = store.ClinicalConsumer();
            // Delivery receipts are reconciled independently from new submissions.
            foreach (var item in store.ClinicalDispatches()) {
                var message = item.ConversationId is null ? null : store.Get(item.ConversationId).Messages.FirstOrDefault(m => m.Id == Guid.ParseExact(item.Request.Id, "N").ToString("D"));
                var state = message?.Status ?? item.State; var detail = message?.Error ?? (message is null ? item.Detail : Description(state));
                if (state is not ("accepted" or "delivered" or "seen" or "failed" or "uncertain" or "blocked") || state == item.Reported) continue;
                var acknowledgement = await clinic.ReportDispatch(item.Request.Id, new(consumer, state, detail), ct);
                if (message is not null && acknowledgement.Status != state) {
                    if (acknowledgement.Status == "accepted") store.Complete(item.ConversationId!, message.Id, new("accepted"));
                    if (acknowledgement.Status is "delivered" or "seen" or "failed") store.Receipts([new(message.Id, acknowledgement.Status)]);
                }
                store.TrackDispatch(item.Request, item.ConversationId, acknowledgement.Status, acknowledgement.Description, acknowledgement.Status);
            }
            foreach (var pending in await clinic.Dispatches(consumer, ct)) {
                var prior = store.ClinicalDispatches().FirstOrDefault(x => x.Request.Id == pending.Id);
                if (!Enabled) { if (prior is null) store.TrackDispatch(pending, null, "queued", "Processamento pausado no CRM"); continue; }
                if (prior is not null && (prior.Request.Channel == "email" && prior.State is not ("queued" or "waiting") || prior.ConversationId is not null && store.Get(prior.ConversationId).Messages.Any(m => m.Id == Guid.ParseExact(pending.Id, "N").ToString("D")))) continue;
                var row = await clinic.ClaimDispatch(pending.Id, consumer, ct);
                if (row.State != "processing") { store.TrackDispatch(row, null, row.State, row.Detail, row.State); continue; }
                Conversation? conversation = null;
                try {
                    if (row.Channel == "email") {
                        if (string.IsNullOrWhiteSpace(config["CRM_SMTP_HOST"]) || string.IsNullOrWhiteSpace(config["CRM_SMTP_FROM"])) throw new CrmException(412, "Configure o servidor de e-mail no CRM.");
                        var emailCurrent = await clinic.ClaimDispatch(row.Id, consumer, ct);
                        if (emailCurrent.State != "processing") { store.TrackDispatch(emailCurrent, null, emailCurrent.State, emailCurrent.Detail, emailCurrent.State); continue; }
                        if (!store.ReserveClinicalEmail(row)) continue;
                        var permission = await Submission(row, consumer, ct);
                        var result = permission.Granted ? await SendEmail(row, ct) : new SendResult(permission.State == "blocked" ? "blocked" : "uncertain", permission.Detail);
                        store.TrackDispatch(row, null, result.Status, result.Error ?? "E-mail aceito pelo servidor; entrega não comprovada");
                        continue;
                    }
                    // SMS from the Clínico: plain text only (no PDF), no 24h window, same opt-out.
                    if (row.Channel == "sms" && !settings.Sms.Enabled) throw new CrmException(412, "Configure o canal de SMS no CRM.");
                    if (row.Channel == "sms" && row.File is not null) throw new CrmException(409, "SMS não envia PDF. Escolha WhatsApp ou e-mail para documentos.");
                    var from = row.Channel == "sms" ? SmsChannel.Sender : config["CRM_CLINICAL_SENDER"] ?? (settings.Inboxes.Length == 1 ? settings.Inboxes[0].Sender : "");
                    conversation = store.ClinicalConversation(row, from);
                    var message = new Message { Text = row.Text ?? "" };
                    if (row.File is {} bytes) {
                        if (bytes.Length > MediaStore.Limit || MediaStore.Identify(bytes).Mime != "application/pdf") throw new CrmException(409, "PDF inválido para envio.");
                        if (!media.Available) throw new CrmException(412, "Configure o endereço público de entrega de arquivos no CRM.");
                        var saved = store.ClinicalAttachment(row.Id);
                        var attachment = saved is null ? await media.Save(conversation.Id, "clinic", row.FileName ?? "documento.pdf", new MemoryStream(bytes), ct) : media.Get(saved);
                        if (attachment.ConversationId != conversation.Id) throw new CrmException(409, "O destinatário do arquivo mudou; confira o envio.");
                        store.ClinicalAttachment(row.Id, attachment.Id);
                        message.AttachmentId = attachment.Id; message.FileName = attachment.Name; message.Type = "DOCUMENT";
                        message.MediaUrl = media.DeliveryUrl(attachment.Id);
                    }
                    if (!SmsChannel.Is(conversation) && DateTimeOffset.UtcNow - conversation.LastIncoming >= TimeSpan.FromHours(24)) {
                        var prefix = row.File is null ? "CRM_CLINICAL_TEMPLATES:" + row.Source : "CRM_CLINICAL_DOCUMENT";
                        var templateName = config[prefix + "_TEMPLATE"];
                        if (string.IsNullOrWhiteSpace(templateName)) throw new CrmException(412, "Fora da janela de atendimento: configure o modelo aprovado para " + row.Source + ".");
                        var language = config[prefix + "_LANGUAGE"] ?? "pt_BR";
                        var names = templateName.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        var candidates = (await rich.Templates(from)).Where(t => names.Contains(t.Name, StringComparer.Ordinal) && t.Language == language && (row.File is null ? t.Supported && t.Buttons.Length == 0 && t.Category == (row.Marketing ? "MARKETING" : "UTILITY") : t.DocumentSupported));
                        WhatsAppTemplate? template = null; string[] values = [];
                        foreach (var candidate in candidates) {
                            try { values = row.File is null ? MatchParameters(candidate, row.Text ?? "") : candidate.Parameters == 0 ? [] : [row.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]]; }
                            catch (CrmException e) when (e.Status == 412) { continue; }
                            template = candidate; break;
                        }
                        if (template is null) throw new CrmException(412, "Nenhum modelo aprovado configurado corresponde a esta solicitação. Confira o texto e os modelos.");
                        message.Type = "TEMPLATE"; message.Template = new(template.Name, template.Language, values); message.TemplateCategory = template.Category;
                        message.Text = System.Text.RegularExpressions.Regex.Replace(template.Text, @"\{\{(\d+)\}\}", m => values[int.Parse(m.Groups[1].Value)-1]); message.TemplateDocument = row.File is not null;
                    }
                    var current = await clinic.ClaimDispatch(row.Id, consumer, ct);
                    if (current.State != "processing") { store.TrackDispatch(current, conversation.Id, current.State, current.Detail, current.State); continue; }
                    var reservation = store.ReserveClinical(row, conversation.Id, message);
                    if (reservation.Created) {
                        SendResult result;
                        try {
                            var permission = await Submission(row, consumer, ct);
                            result = permission.Granted ? await sender.Send(reservation.Conversation, reservation.Message, ct)
                                : new(permission.State == "blocked" ? "blocked" : "uncertain", permission.Detail);
                        }
                        catch (Exception) { result = new("uncertain", "Resultado não confirmado; confira no provedor antes de reenviar."); }
                        store.Complete(conversation.Id, reservation.Message.Id, result);
                    }
                } catch (CrmException e) when (e.Status is 412 or 502) { store.TrackDispatch(row, conversation?.Id, "waiting", e.Message); }
                catch (CrmException e) when (e.Status != 429) { store.TrackDispatch(row, conversation?.Id, "blocked", e.Message); }
                catch (CrmException e) when (e.Status == 429) { /* Reservation has not happened; retry safely next tick. */ }
            }
            Status = Enabled ? "Fila de envios clínicos consultada" : "Fila sincronizada; processamento pausado";
        } finally { gate.Release(); }
    }
    async Task<ClinicDispatchPermit> Submission(ClinicDispatch row, string consumer, CancellationToken ct) {
        if (!Enabled) return new(false,"uncertain","Processamento pausado antes da submissão; nenhum envio iniciado nesta execução.");
        try { return await clinic.SubmitDispatch(row.Id, consumer, ct); }
        catch (Exception) { return new(false,"uncertain","Autorização não confirmada; nenhum envio iniciado nesta execução. Confira a reserva antes de reenviar."); }
    }
    async Task<SendResult> SendEmail(ClinicDispatch row, CancellationToken ct) {
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var smtp = new System.Net.Mail.SmtpClient(config["CRM_SMTP_HOST"], int.TryParse(config["CRM_SMTP_PORT"], out var port) ? port : 587) {
                EnableSsl = true, UseDefaultCredentials = false,
                Credentials = new System.Net.NetworkCredential(config["CRM_SMTP_USER"], config["CRM_SMTP_PASSWORD"])
            };
            using var message = new System.Net.Mail.MailMessage(config["CRM_SMTP_FROM"]!, row.Email!, row.Subject, row.Text);
            await smtp.SendMailAsync(message, timeout.Token); return new("accepted");
        } catch (Exception) { return new("uncertain", "Não foi possível confirmar o resultado do e-mail. Confira no servidor antes de reenviar."); }
    }
    // Only an explicitly configured approved template whose literal text matches is eligible.
    // Never put an arbitrary clinical message into a catch-all template parameter.
    public static string[] MatchParameters(WhatsAppTemplate template, string text) {
        var regex = System.Text.RegularExpressions.Regex.Matches(template.Text, @"\{\{(\d+)\}\}");
        var pattern = new System.Text.StringBuilder("\\A"); var position = 0; var used = new HashSet<int>(); var literal = new System.Text.StringBuilder();
        foreach (System.Text.RegularExpressions.Match token in regex) {
            var part = template.Text[position..token.Index]; literal.Append(part);
            pattern.Append(System.Text.RegularExpressions.Regex.Escape(part)); var index = int.Parse(token.Groups[1].Value);
            pattern.Append(used.Add(index) ? "(?<p" + index + ">[^\\r\\n]{1,500}?)" : "\\k<p" + index + ">"); position = token.Index + token.Length;
        }
        literal.Append(template.Text[position..]); pattern.Append(System.Text.RegularExpressions.Regex.Escape(template.Text[position..])).Append("\\z");
        if (literal.ToString().Count(char.IsLetter) < 10 || template.Parameters > 10) throw new CrmException(412, "O modelo precisa conter uma mensagem específica, com campos delimitados.");
        var match = System.Text.RegularExpressions.Regex.Match(text, pattern.ToString(), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success) throw new CrmException(412, "O texto solicitado não corresponde ao modelo aprovado. Ajuste o modelo ou aguarde a janela de atendimento.");
        return Enumerable.Range(1, template.Parameters).Select(i => match.Groups["p" + i].Value).ToArray();
    }
    static string Description(string state) => state switch { "accepted" => "Envio aceito pelo provedor; entrega ainda não confirmada", "delivered" => "Entrega confirmada pelo provedor", "seen" => "Leitura confirmada pelo provedor", "failed" => "Envio recusado pelo provedor", "uncertain" => "Resultado incerto; não reenviar automaticamente", _ => "Aguardando resultado" };
}
