using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

// "Pedido de retorno": someone who wants a call back. It is the bridge between the channels
// that bring people (WhatsApp, SMS, the clinic site, a phone call, a campaign) and the moment
// the reception calls and books. Every request has an owner, a deadline, the attempts made
// and an outcome; the clinic agenda tells whether the person actually got an appointment.
public sealed class CallbackAttempt
{
    public DateTimeOffset At { get; set; }
    public string AgentId { get; set; } = "";
    public string Result { get; set; } = "";
    public string Note { get; set; } = "";
}
public sealed class CallbackRequest : WorkspaceItem
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Origin { get; set; } = "manual";
    public string Campaign { get; set; } = "";
    public string Queue { get; set; } = "Recepção";
    public string Preferred { get; set; } = "any";
    public string? ConversationId { get; set; }
    public string? AgentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public string State { get; set; } = "open";
    public string Outcome { get; set; } = "";
    public string OutcomeNote { get; set; } = "";
    public DateTimeOffset? ClosedAt { get; set; }
    public bool MarketingConsent { get; set; }
    public int Requests { get; set; } = 1;
    public List<CallbackAttempt> Attempts { get; set; } = [];
}
public sealed record CallbackInput(string Name, string Phone, string? Reason, string? Origin, string? Campaign, string? Queue, string? Preferred, DateTimeOffset? DueAt, string? ConversationId);
public sealed record CallbackAttemptInput(int Version, string Result, string? Note);
public sealed record CallbackClose(int Version, string Outcome, string? Note);
public sealed record CallbackChange(int Version, string? AgentId);
public sealed record LeadInput(string? Name, string? Phone, string? Reason, string? Campaign, string? Source, bool? Consent, string? Preferred);
public sealed record CallbackView(CallbackRequest Item, string Situation, bool Overdue, int UnansweredAttempts, string? NextAppointment, bool Mobile);
public sealed record CallbackOriginStats(string Key, int Created, int Reached, int Scheduled, int OnAgenda, double? ConversionRate, double? MedianMinutesToFirstAttempt);
public sealed record CallbackSummary(DateTimeOffset From, DateTimeOffset To, int Open, int Overdue, int Created, int Reached, int Scheduled, int OnAgenda,
    double? MedianMinutesToFirstAttempt, CallbackOriginStats[] ByOrigin, CallbackOriginStats[] ByCampaign);

public sealed partial class Store
{
    public static readonly string[] CallbackOrigins = ["confirmacao", "whatsapp", "sms", "site", "telefone", "campanha", "recall", "indicacao", "relacionamento", "manual"];
    public static readonly string[] CallbackResults = ["answered", "no-answer", "voicemail", "busy", "wrong-number"];
    public static readonly string[] CallbackOutcomes = ["scheduled", "resolved", "no-interest", "unreachable", "wrong-number", "duplicate"];
    public const int CallbackMaxAttempts = 3;
    static readonly TimeZoneInfo CallbackZone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    static List<CallbackRequest> CallbackList(SqliteConnection db)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM workspace WHERE kind='callback'";
        var result = new List<CallbackRequest>();
        using (var rows = cmd.ExecuteReader()) while (rows.Read()) result.Add(JsonSerializer.Deserialize<CallbackRequest>(rows.GetString(0))!);
        return result;
    }
    public List<CallbackRequest> Callbacks() { using var db = Open(); return CallbackList(db).OrderBy(c => c.State != "open").ThenBy(c => c.DueAt).ToList(); }
    public CallbackRequest Callback(string id) { using var db = Open(); return FlowRead<CallbackRequest>(db, "callback", id) ?? throw new CrmException(404, "Pedido de retorno não encontrado."); }

    // The next useful time to call: inside the reception hours of a working day, never at night.
    public static DateTimeOffset NextCallWindow(DateTimeOffset from, string preferred = "any")
    {
        var local = TimeZoneInfo.ConvertTime(from, CallbackZone);
        var (start, end) = preferred switch { "morning" => (8, 12), "afternoon" => (13, 18), _ => (8, 18) };
        var t = local.DateTime;
        for (var i = 0; i < 10; i++)
        {
            var working = t.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            if (working && t.Hour >= start && t.Hour < end) break;
            t = working && t.Hour < start ? t.Date.AddHours(start) : t.Date.AddDays(1).AddHours(start);
        }
        return new DateTimeOffset(t, CallbackZone.GetUtcOffset(t));
    }
    static string NormalizeOrigin(string? origin) => CallbackOrigins.Contains(origin ?? "") ? origin! : "manual";
    static string PhoneOf(string? phone)
    {
        var d = SmsChannel.Digits(phone);
        if (d.Length is 10 or 11) d = "55" + d;
        if (d.Length is < 10 or > 15) throw new CrmException(400, "Informe o telefone com DDD (e DDI para outros países).");
        return d;
    }

    // One open request per phone: asking twice (or a lead form submitted again) adds to the
    // same request instead of making two people call the same patient.
    CallbackRequest OpenCallback(SqliteConnection db, string actorName, string phone, string name, string reason, string origin, string campaign,
        string queue, string preferred, string? conversationId, bool consent, DateTimeOffset now, DateTimeOffset? dueAt = null)
    {
        var open = CallbackList(db).FirstOrDefault(c => c.State == "open" && c.Phone == phone);
        if (open is not null)
        {
            open.Requests++; open.Version++; open.UpdatedAt = now;
            if (reason.Length > 0 && !open.Reason.Contains(reason, StringComparison.OrdinalIgnoreCase)) { var joined = open.Reason.Length > 0 ? open.Reason + " · " + reason : reason; open.Reason = joined.Length <= 1000 ? joined : joined[..1000]; }
            open.ConversationId ??= conversationId; open.MarketingConsent |= consent;
            if (open.Campaign.Length == 0) open.Campaign = campaign;
            open.Audit.Add(new(now, actorName, $"Novo pedido de retorno pelo canal {origin} (pedido nº {open.Requests})"));
            FlowPut(db, "callback", open.Id, open); return open;
        }
        var item = new CallbackRequest { Id = Guid.NewGuid().ToString(), Name = name, Phone = phone, Reason = reason, Origin = origin, Campaign = campaign,
            Queue = queue, Preferred = preferred, ConversationId = conversationId, CreatedAt = now, DueAt = dueAt ?? NextCallWindow(now, preferred),
            MarketingConsent = consent, Version = 1, UpdatedAt = now };
        item.Audit.Add(new(now, actorName, $"Pedido de retorno criado ({origin})"));
        FlowPut(db, "callback", item.Id, item); return item;
    }

    // ===== QUEM NÃO RESPONDEU AO LEMBRETE VIRA LIGAÇÃO =====
    // O lembrete (WhatsApp pelo CRM ou SMS pelo Clinica) pergunta se o paciente vem. Quem
    // respondeu já está resolvido na agenda; quem NÃO respondeu é exatamente quem a equipe
    // precisa ligar — e até aqui esse caso só existia como um selo "Não confirmou" na agenda
    // do balcão, sem dono e sem prazo. Faltando ConfirmationCallHours para o horário, o
    // silêncio abre um pedido de retorno na fila da recepção (um por horário). Se o paciente
    // responde antes de alguém ligar, o pedido se fecha sozinho: ligar para quem já
    // confirmou é trabalho jogado fora e incomoda o paciente.
    public const int ConfirmationCallHours = 12;
    sealed record NoReplyMark(int AppointmentId, string Revision, string CallbackId);
    public int PlanUnansweredConfirmations(DateTimeOffset now) => Write(db =>
    {
        var snapshot = FlowRead<ClinicSnapshot>(db, "clinic", "snapshot");
        if (snapshot is null || now - snapshot.SyncedAt > TimeSpan.FromMinutes(10)) return 0;
        var opened = 0;
        foreach (var ap in snapshot.Appointments)
        {
            var key = "noreply-" + ap.Id;
            var mark = FlowRead<NoReplyMark>(db, "callback-mark", key);
            if (mark is not null)
            {
                if (ap.Confirmation == "responded" || ap.Status != "scheduled") CloseAnswered(db, mark.CallbackId, now, ap.Status != "scheduled" ? "o horário saiu da agenda" : "o paciente respondeu ao lembrete");
                continue;
            }
            if (ap.Status != "scheduled" || ap.Confirmation != "notified" || ap.StartsAt <= now || ap.StartsAt > now.AddHours(ConfirmationCallHours)) continue;
            string phone; try { phone = PhoneOf(ap.Phone); } catch (CrmException) { continue; }
            var when = TimeZoneInfo.ConvertTime(ap.StartsAt, CallbackZone);
            var due = NextCallWindow(now); if (due > ap.StartsAt) due = now;
            var item = OpenCallback(db, "Agenda", phone, ap.Name, $"Não respondeu à confirmação de {when:dd/MM 'às' HH:mm}" + (ap.Professional.Length > 0 ? " (" + ap.Professional + ")" : ""),
                "confirmacao", "", "Recepção", "any", null, false, now, due);
            FlowPut(db, "callback-mark", key, new NoReplyMark(ap.Id, ap.Revision, item.Id)); opened++;
        }
        return opened;
    });
    void CloseAnswered(SqliteConnection db, string id, DateTimeOffset now, string why)
    {
        var item = FlowRead<CallbackRequest>(db, "callback", id);
        // Só fecha o que nasceu SÓ do silêncio e ninguém tocou: pedido somado a outro motivo
        // ("me liga", formulário) ou já com tentativa é trabalho de uma pessoa, não da agenda.
        if (item is null || item.State != "open" || item.Origin != "confirmacao" || item.Requests > 1 || item.Attempts.Count > 0) return;
        item.State = "closed"; item.Outcome = "resolved"; item.OutcomeNote = "Fechado sozinho: " + why + "."; item.ClosedAt = now;
        item.Version++; item.UpdatedAt = now; item.Audit.Add(new(now, "Agenda", "Pedido fechado: " + why));
        FlowPut(db, "callback", item.Id, item);
    }

    public CallbackRequest CreateCallback(string actor, CallbackInput input) => Write(db =>
    {
        var name = (input.Name ?? "").Trim(); var reason = (input.Reason ?? "").Trim(); var campaign = (input.Campaign ?? "").Trim();
        if (name.Length is 0 or > 120 || reason.Length > 500 || campaign.Length > 150) throw new CrmException(400, "Preencha o nome (até 120), motivo (até 500) e campanha (até 150).");
        var queue = input.Queue is { Length: > 0 } q ? q : "Recepção";
        if (!Settings.Queues.Contains(queue)) throw new CrmException(400, "Fila inválida.");
        var preferred = input.Preferred is "morning" or "afternoon" ? input.Preferred : "any";
        if (input.DueAt is { } due && (due < DateTimeOffset.UtcNow.AddDays(-1) || due > DateTimeOffset.UtcNow.AddDays(90))) throw new CrmException(400, "Escolha um prazo nos próximos 90 dias.");
        if (input.ConversationId is not null) _ = Read(db, input.ConversationId);
        var item = OpenCallback(db, AgentName(actor), PhoneOf(input.Phone), name, reason, NormalizeOrigin(input.Origin), campaign, queue, preferred, input.ConversationId, false, DateTimeOffset.UtcNow, input.DueAt);
        item.AgentId ??= actor; FlowPut(db, "callback", item.Id, item); return item;
    });
    string AgentName(string actor) => settings.Agents.FirstOrDefault(a => a.Id == actor)?.Name ?? throw new CrmException(403, "Atendente inválido.");
    CallbackRequest EditCallback(string id, int version, Func<CallbackRequest, SqliteConnection, string> change) => Write(db =>
    {
        var item = FlowRead<CallbackRequest>(db, "callback", id) ?? throw new CrmException(404, "Pedido de retorno não encontrado.");
        if (item.Version != version) throw new CrmException(409, "Outra pessoa atualizou este pedido. Atualize antes de continuar.");
        var note = change(item, db); item.Version++; item.UpdatedAt = DateTimeOffset.UtcNow;
        FlowPut(db, "callback", id, item); return item;
    });
    public CallbackRequest AssignCallback(string id, string actor, CallbackChange input, bool manager) => EditCallback(id, input.Version, (item, db) =>
    {
        if (item.State != "open") throw new CrmException(409, "Reabra o pedido antes de atribuir.");
        var target = input.AgentId ?? actor;
        if (target != actor && !manager) throw new CrmException(403, "Somente a gestão atribui pedidos a outra pessoa.");
        if (!settings.Agents.Any(a => a.Id == target)) throw new CrmException(400, "Atendente inválido.");
        if (item.AgentId is not null && item.AgentId != actor && !manager) throw new CrmException(409, "Este pedido já tem responsável.");
        item.AgentId = target; item.Audit.Add(new(DateTimeOffset.UtcNow, AgentName(actor), "Responsável: " + AgentName(target))); return "";
    });
    public CallbackRequest RecordAttempt(string id, string actor, CallbackAttemptInput input) => EditCallback(id, input.Version, (item, db) =>
    {
        if (item.State != "open") throw new CrmException(409, "Este pedido já foi concluído.");
        if (!CallbackResults.Contains(input.Result)) throw new CrmException(400, "Resultado da ligação inválido.");
        var note = (input.Note ?? "").Trim(); if (note.Length > 500) throw new CrmException(400, "Observação: até 500 caracteres.");
        var now = DateTimeOffset.UtcNow;
        item.Attempts.Add(new() { At = now, AgentId = actor, Result = input.Result, Note = note });
        item.AgentId ??= actor;
        // An unanswered call is tried again in the next window, at least two hours later.
        if (input.Result is "no-answer" or "voicemail" or "busy") item.DueAt = NextCallWindow(now.AddHours(2), item.Preferred);
        item.Audit.Add(new(now, AgentName(actor), "Ligação: " + AttemptLabel(input.Result) + (note.Length > 0 ? " · " + note : ""))); return "";
    });
    public CallbackRequest CloseCallback(string id, string actor, CallbackClose input) => EditCallback(id, input.Version, (item, db) =>
    {
        if (item.State != "open") throw new CrmException(409, "Este pedido já foi concluído.");
        if (!CallbackOutcomes.Contains(input.Outcome)) throw new CrmException(400, "Escolha o resultado do pedido.");
        var note = (input.Note ?? "").Trim(); if (note.Length > 500) throw new CrmException(400, "Observação: até 500 caracteres.");
        if (input.Outcome == "unreachable" && item.Attempts.Count == 0) throw new CrmException(409, "Registre ao menos uma tentativa de ligação antes de concluir como sem contato.");
        item.State = "done"; item.Outcome = input.Outcome; item.OutcomeNote = note; item.ClosedAt = DateTimeOffset.UtcNow;
        item.Audit.Add(new(item.ClosedAt.Value, AgentName(actor), "Concluiu: " + OutcomeLabel(input.Outcome) + (note.Length > 0 ? " · " + note : ""))); return "";
    });
    public CallbackRequest ReopenCallback(string id, string actor, int version) => EditCallback(id, version, (item, db) =>
    {
        if (item.State == "open") throw new CrmException(409, "O pedido já está aberto.");
        if (CallbackList(db).Any(c => c.State == "open" && c.Phone == item.Phone)) throw new CrmException(409, "Já existe outro pedido aberto para este telefone.");
        item.State = "open"; item.Outcome = ""; item.ClosedAt = null; item.DueAt = NextCallWindow(DateTimeOffset.UtcNow, item.Preferred);
        item.Audit.Add(new(DateTimeOffset.UtcNow, AgentName(actor), "Reabriu o pedido de retorno")); return "";
    });
    public static string AttemptLabel(string r) => r switch { "answered" => "atendeu", "no-answer" => "não atendeu", "voicemail" => "caixa postal", "busy" => "ocupado", "wrong-number" => "número errado", _ => r };
    public static string OutcomeLabel(string o) => o switch { "scheduled" => "agendou", "resolved" => "resolvido sem agendar", "no-interest" => "sem interesse", "unreachable" => "sem contato", "wrong-number" => "número errado", "duplicate" => "duplicado", _ => o };

    // The agenda is the proof: an appointment for the same phone after the request was made.
    // It is shown, never assumed as the cause (another person may have booked it).
    public string? AppointmentAfter(CallbackRequest item, ClinicSnapshot? clinic) =>
        clinic?.Appointments.Where(a => a.Phone == item.Phone && a.StartsAt >= item.CreatedAt && a.Status == "scheduled").OrderBy(a => a.StartsAt)
            .Select(a => TimeZoneInfo.ConvertTime(a.StartsAt, CallbackZone).ToString("dd/MM 'às' HH:mm", CultureInfo.InvariantCulture) + (a.Professional.Length > 0 ? " · " + a.Professional : "")).FirstOrDefault();

    public CallbackView View(CallbackRequest item, DateTimeOffset now, ClinicSnapshot? clinic)
    {
        var unanswered = item.Attempts.Count(a => a.Result != "answered");
        // Once someone talked to the person, the call is done; what is pending is the outcome, not lateness.
        var overdue = item.State == "open" && item.DueAt < now && item.Attempts.LastOrDefault()?.Result != "answered";
        var situation = item.State != "open" ? "Concluído: " + OutcomeLabel(item.Outcome)
            : unanswered >= CallbackMaxAttempts ? $"{unanswered} tentativas sem contato: envie uma mensagem ou conclua como sem contato"
            : item.Attempts.Count == 0 ? (overdue ? "Atrasado: ainda não houve ligação" : "Aguardando a primeira ligação")
            : item.Attempts[^1].Result == "answered" ? "Conversou com a pessoa: registre o resultado" : $"Tentar de novo ({unanswered} sem contato)";
        return new(item, situation, overdue, unanswered, AppointmentAfter(item, clinic), SmsChannel.Mobile(item.Phone));
    }

    public CallbackSummary CallbackSummary(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        using var db = Open(); var all = CallbackList(db); var clinic = FlowRead<ClinicSnapshot>(db, "clinic", "snapshot");
        var period = all.Where(c => c.CreatedAt >= from && c.CreatedAt < to).ToList();
        static double? Median(IEnumerable<double> values) { var v = values.Order().ToArray(); return v.Length == 0 ? null : v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2; }
        CallbackOriginStats Stats(string key, List<CallbackRequest> items)
        {
            var reached = items.Count(c => c.Attempts.Any(a => a.Result == "answered") || c.Outcome is "scheduled" or "resolved" or "no-interest");
            var scheduled = items.Count(c => c.Outcome == "scheduled");
            return new(key, items.Count, reached, scheduled, items.Count(c => AppointmentAfter(c, clinic) is not null),
                items.Count == 0 ? null : Math.Round(100.0 * scheduled / items.Count, 1),
                Median(items.Where(c => c.Attempts.Count > 0).Select(c => (c.Attempts[0].At - c.CreatedAt).TotalMinutes)) is { } m ? Math.Round(m, 1) : null);
        }
        var total = Stats("total", period);
        return new(from, to, all.Count(c => c.State == "open"), all.Count(c => c.State == "open" && c.DueAt < now), total.Created, total.Reached, total.Scheduled, total.OnAgenda,
            total.MedianMinutesToFirstAttempt,
            period.GroupBy(c => c.Origin).Select(g => Stats(g.Key, g.ToList())).OrderByDescending(s => s.Created).ToArray(),
            period.Where(c => c.Campaign.Length > 0).GroupBy(c => c.Campaign, StringComparer.OrdinalIgnoreCase).Select(g => Stats(g.Key, g.ToList())).OrderByDescending(s => s.Created).ToArray());
    }

    // A patient writing "me liga" / "LIGAR" in any channel asks for a call. It becomes a
    // request with a deadline; the conversation still reaches the reception as usual.
    static readonly Regex CallbackWords = new(@"^(ligar|ligue|liguem|me liga|me ligue|me ligar|retorno|retornar|ligacao|quero uma ligacao|pode me ligar|podem me ligar|poderiam me ligar)( por favor| pf| pfv)?$|\b(pode|podem|poderiam|consegue|conseguem|favor) me (liga|ligue|ligar|retornar)\b|\bme (liga|ligue|ligar) (por favor|quando puder)\b", RegexOptions.Compiled);
    public static bool RequestsCallback(string text)
    {
        var v = new string(text.Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        v = Regex.Replace(Regex.Replace(v, @"[.!?,;]+", " "), @"\s+", " ").Trim();
        return v.Length <= 120 && CallbackWords.IsMatch(v);
    }
    bool ApplyCallbackRequest(SqliteConnection db, Conversation c, Incoming input)
    {
        if (input.Type != "TEXT" || DateTimeOffset.UtcNow - input.At > TimeSpan.FromHours(24) || !RequestsCallback(input.Text)) return false;
        // A menu option with the same words ("Retorno") is an answer to the menu, not a call request.
        if (c.Menu is { } menu && menu.Options.Any(o => o.Key == input.Text.Trim() || NormalizeReceptionText(o.Label) == NormalizeReceptionText(input.Text))) return false;
        if (c.Name == c.Contact && KnownName(db, c.Contact) is { } known) c.Name = known;
        var item = OpenCallback(db, "Paciente", c.Contact, c.Name, "Pediu retorno por " + (SmsChannel.Is(c) ? "SMS" : "WhatsApp"),
            SmsChannel.Is(c) ? "sms" : "whatsapp", "", c.Queue, "any", c.Id, false, input.At);
        c.Menu = null; CancelReceptionAutomation(db, c);
        if (c.AttendanceMode == "ai") HandoffAi(db, c, "Paciente pediu retorno por ligação", false);
        c.HumanRequestedAt ??= DateTimeOffset.UtcNow; if (c.AttendanceMode != "human") c.AttendanceMode = c.HumanTakenAt is null ? "waiting-human" : "human";
        c.HandoffReason = "Paciente pediu retorno por ligação";
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Paciente", "Pediu que a clínica ligue de volta; pedido de retorno aberto"));
        // Asking again does not cost another SMS: the same request is already open and the patient was told.
        if (item.Requests > 1) return true;
        var when = TimeZoneInfo.ConvertTime(item.DueAt, CallbackZone);
        EnqueueText(db, c, "ack", $"Recebemos seu pedido. Nossa equipe vai ligar para este numero {(when.Date == TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, CallbackZone).Date ? "ainda hoje" : "no proximo horario de atendimento")}. Se preferir, continue por aqui.");
        return true;
    }

    // SMS carries no name. The contact card, the agenda and the recall base of the clinic
    // already know who uses this phone; a shared phone (more than one name) stays unnamed.
    string? KnownName(SqliteConnection db, string phone)
    {
        if (FlowRead<ContactCard>(db, "contact", WorkspaceStore.ContactId(phone)) is { Name.Length: > 0 } card && card.Name != phone) return card.Name;
        var names = (FlowRead<ClinicSnapshot>(db, "clinic", "snapshot")?.Appointments.Where(a => a.Phone == phone).Select(a => a.Name) ?? [])
            .Concat(FlowRead<RecallSnapshot>(db, "recall", "snapshot")?.Candidates.Where(a => a.Phone == phone).Select(a => a.Name) ?? [])
            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return names.Length == 1 ? names[0] : null;
    }
    // Lead from the clinic site, landing page or ad form. It never sends anything: it creates
    // the contact card (origin and campaign, for the "where do patients come from" view) and
    // a callback request for the reception.
    public CallbackRequest CaptureLead(LeadInput input) => Write(db =>
    {
        var name = (input.Name ?? "").Trim(); var reason = (input.Reason ?? "").Trim(); var campaign = (input.Campaign ?? "").Trim(); var source = (input.Source ?? "").Trim();
        if (name.Length is 0 or > 120 || reason.Length > 500 || campaign.Length > 150 || source.Length > 60) throw new CrmException(400, "Envie nome (até 120), telefone, motivo (até 500), campanha (até 150) e origem (até 60).");
        var phone = PhoneOf(input.Phone); var now = DateTimeOffset.UtcNow;
        var recent = CallbackList(db).Count(c => c.Origin == "site" && c.CreatedAt > now.AddHours(-1));
        if (recent >= 200) throw new CrmException(429, "Muitos cadastros na última hora. Tente novamente mais tarde.");
        var id = WorkspaceStore.ContactId(phone);
        var card = FlowRead<ContactCard>(db, "contact", id) ?? new ContactCard { Id = id, Name = name, Phone = phone, Source = source.Length > 0 ? source : "Site" };
        if (card.Campaign.Length == 0) card.Campaign = campaign;
        if (!card.Tags.Contains("lead", StringComparer.OrdinalIgnoreCase) && card.Tags.Length < 10) card.Tags = [.. card.Tags, "lead"];
        card.Version++; card.UpdatedAt = now; card.Audit.Add(new(now, "Formulário", $"Cadastro recebido ({card.Source}{(campaign.Length > 0 ? " · " + campaign : "")})"));
        FlowPut(db, "contact", id, card);
        return OpenCallback(db, "Formulário", phone, name, reason.Length > 0 ? reason : "Cadastro pelo site", "site", campaign, "Recepção",
            input.Preferred is "morning" or "afternoon" ? input.Preferred : "any", null, input.Consent == true, now);
    });
}
