using Clinica.Crm.Contracts;

namespace Clinica.Crm;

// O que a tela da conversa manda. O telefone NÃO vem da tela: é sempre o da conversa.
public sealed record ReservationCreateRequest(string Name, int ProfessionalId, int? RoomId, string ServiceCode, string? SpecialtyCode,
    int Duration, DateTimeOffset StartsAt, bool Private, string? Insurance);
public sealed record ReservationCancelRequest(string Revision, string Reason);
public sealed record ReservationRescheduleRequest(string Revision, DateTimeOffset StartsAt);

public sealed partial class Store
{
    // A trilha da conversa diz o QUE aconteceu, sem o nome da pessoa (ele mora na reserva, no Clinica).
    internal void RecordReservation(string conversationId, string actor, string action) => Write(db => {
        var c = Read(db, conversationId);
        c.Audit.Add(new(DateTimeOffset.UtcNow, actor, action + " Nenhuma mensagem enviada."));
        Save(db, c); return true;
    });
}

/// <summary>
/// RESERVA DE HORÁRIO SEM FICHA pela conversa (nov/2026, pedido do dono). Quem decide é o Clinica, pela ponte
/// (<c>ClinicReservationBridge</c>): ocupa o horário, não cria paciente e guarda só o mínimo. Aqui só se garante que
/// quem pede é a atendente DONA da conversa, que a agenda está ligada e que o telefone é o da conversa. Nada sai
/// para o paciente: a mensagem pronta fica com a recepção.
/// </summary>
public sealed class ClinicReservations(Store store, AccessPolicy access, IClinicConnector clinic, IConfiguration environment)
{
    static readonly TimeZoneInfo Sp = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    public bool Enabled => environment["CRM_BOOKING_ENABLED"] == "true" && clinic.Configured;

    Conversation Require(string id, string actor) {
        if (!Enabled) throw new CrmException(409, "Agenda e novo agendamento ainda não habilitados nesta instalação.");
        var c = access.Require(actor, id);
        if (c.AgentId != actor || c.Closed || c.AttendanceMode == "waiting-human") throw new CrmException(409, "Assuma o atendimento humano antes de usar a agenda.");
        return c;
    }
    static string Quando(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Sp).ToString("dd/MM/yyyy 'às' HH:mm");

    // Ler é de quem pode ver a conversa (o histórico fica visível); gravar é de quem a assumiu.
    public async Task<object> List(string id, string actor, CancellationToken ct) {
        var c = access.Require(actor, id);
        if (!Enabled) return new { enabled = false, items = Array.Empty<ClinicReservation>() };
        return new { enabled = true, items = await clinic.Reservations(new(c.Contact), ct) };
    }

    public async Task<ClinicReservation> Create(string id, string actor, ReservationCreateRequest input, CancellationToken ct) {
        var c = Require(id, actor);
        if (input is null || string.IsNullOrWhiteSpace(input.Name)) throw new CrmException(400, "Informe o nome que a pessoa deu na conversa.");
        var r = await clinic.Reserve(new(c.Contact, input.Name, input.ProfessionalId, input.RoomId, input.ServiceCode, input.SpecialtyCode,
            input.Duration, input.StartsAt, input.Private, input.Insurance, actor, id), ct);
        if (r.Phone != c.Contact) throw new CrmException(502, "Resposta inesperada da clínica.");
        store.RecordReservation(id, actor, $"Reservou horário sem ficha nº {r.Id} para {Quando(r.StartsAt)}.");
        return r;
    }

    public async Task<ClinicReservation> Cancel(string id, string actor, int reservationId, ReservationCancelRequest input, CancellationToken ct) {
        var c = Require(id, actor);
        var r = await clinic.CancelReservation(new(reservationId, c.Contact, input.Revision, input.Reason, actor), ct);
        store.RecordReservation(id, actor, $"Desmarcou a reserva sem ficha nº {r.Id} ({input.Reason}).");
        return r;
    }

    public async Task<ClinicReservation> Reschedule(string id, string actor, int reservationId, ReservationRescheduleRequest input, CancellationToken ct) {
        var c = Require(id, actor);
        var r = await clinic.RescheduleReservation(new(reservationId, c.Contact, input.Revision, input.StartsAt, actor), ct);
        store.RecordReservation(id, actor, $"Remarcou a reserva sem ficha nº {r.Id} para {Quando(r.StartsAt)}.");
        return r;
    }
}
