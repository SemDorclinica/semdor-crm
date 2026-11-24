using Clinica.Crm.Contracts;

namespace Clinica.Crm;

public sealed record BookingSearchRequest(int Version, BookingQuery Query);
public sealed record BookingHoldRequest(string OfferId, DateTimeOffset StartsAt);
public sealed record BookingOperationRequest(string OfferId, bool PatientConfirmed = false);
public sealed class BookingOffer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ConversationId { get; set; } = "";
    public string Actor { get; set; } = "";
    public BookingQuery Query { get; set; } = null!;
    public BookingSlots Slots { get; set; } = null!;
    public BookingHold? Command { get; set; }
    public BookingReservation? Reservation { get; set; }
    public string State { get; set; } = "ready";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public BookingOfferView View() => new(Id, Query.PatientId, Query.ProfessionalId, Query.RoomId, Query.Duration,
        State, Slots, Reservation, Command?.StartsAt);
}
public sealed record BookingOfferView(string Id, int PatientId, int ProfessionalId, int? RoomId, int Duration,
    string State, BookingSlots Slots, BookingReservation? Reservation, DateTimeOffset? Selected);

public sealed partial class Store
{
    internal BookingOffer BookingOffer(string id) { using var db = Open(); return FlowRead<BookingOffer>(db, "booking", id)
        ?? throw new CrmException(404, "Pedido de agendamento não encontrado."); }
    public BookingOfferView[] BookingHistory(string id) { using var db = Open(); return AiItems<BookingOffer>(db, "booking")
        .Where(o => o.ConversationId == id && o.Command is not null).OrderByDescending(o => o.CreatedAt).Take(40).Select(o => o.View()).ToArray(); }
    internal void SaveBookingOffer(BookingOffer offer, int version) => Write(db => {
        var c = Read(db, offer.ConversationId); CheckTeam(c, version); Owner(c, offer.Actor);
        FlowPut(db, "booking", offer.Id, offer); return true;
    });
    internal BookingOffer ReserveBooking(string id, string actor, BookingHoldRequest input) => Write(db => {
        var c = Read(db, id); Owner(c, actor);
        if (c.Closed || c.AttendanceMode == "waiting-human") throw new CrmException(409, "Assuma o atendimento humano antes de reservar.");
        var offer = FlowRead<BookingOffer>(db, "booking", input.OfferId) ?? throw new CrmException(404, "Consulta de vagas não encontrada.");
        if (offer.ConversationId != id || offer.Query.Phone != c.Contact || offer.Actor != actor) throw new CrmException(403, "Consulta pertence a outro atendimento ou responsável.");
        if (offer.Command is not null) {
            if (offer.Command.StartsAt != input.StartsAt) throw new CrmException(409, "Este pedido já usa outro horário.");
            return offer;
        }
        if (offer.CreatedAt < DateTimeOffset.UtcNow.AddMinutes(-5) || !offer.Slots.Slots.Contains(input.StartsAt))
            throw new CrmException(409, "Consulta vencida. Busque vagas novamente.");
        if (AiItems<BookingOffer>(db, "booking").Any(o => o.Query.PatientId == offer.Query.PatientId && o.State is "reserving" or "confirming" or "uncertain" or "releasing"))
            throw new CrmException(409, "Confira o resultado do pedido pendente deste paciente antes de reservar outra vaga.");
        offer.Command = new(offer.Id, offer.Query, input.StartsAt, actor); offer.State = "reserving";
        FlowPut(db, "booking", offer.Id, offer); return offer;
    });
    internal BookingOfferView UpdateBooking(string id, string state, BookingReservation? reservation = null) => Write(db => {
        var offer = FlowRead<BookingOffer>(db, "booking", id)!;
        if (offer.Reservation?.Receipt is not null) return offer.View();
        offer.State = state; if (reservation is not null) offer.Reservation = reservation;
        FlowPut(db, "booking", offer.Id, offer);
        if (reservation?.Receipt is { } receipt) {
            var c = Read(db, offer.ConversationId);
            c.Audit.Add(new(DateTimeOffset.UtcNow, offer.Actor, "Clínica confirmou novo agendamento #" + receipt.AppointmentId + ". Nenhuma mensagem enviada ao paciente."));
            Save(db, c);
        }
        return offer.View();
    });
}

public sealed class ClinicBooking(Store store, AccessPolicy access, IClinicConnector clinic, IConfiguration environment)
{
    readonly SemaphoreSlim gate = new(1, 1);
    public bool Enabled => environment["CRM_BOOKING_ENABLED"] == "true" && clinic.Configured;
    Conversation Require(string id, string actor) {
        if (!Enabled) throw new CrmException(409, "Agenda e novo agendamento ainda não habilitados nesta instalação.");
        var c = access.Require(actor, id);
        if (c.AgentId != actor || c.Closed || c.AttendanceMode == "waiting-human") throw new CrmException(409, "Assuma o atendimento humano antes de usar a agenda.");
        return c;
    }
    public object History(string id, string actor) { access.Require(actor, id); return new { enabled = Enabled, items = store.BookingHistory(id) }; }
    public async Task<BookingCatalog> Catalog(string id, string actor, CancellationToken ct) {
        var c = Require(id, actor); var result = await clinic.BookingCatalog(new(c.Contact), ct); Require(id, actor); return result;
    }
    public async Task<BookingCalendar> Calendar(string id, string actor, BookingCalendarQuery q, CancellationToken ct) {
        var c = Require(id, actor); var result = await clinic.BookingCalendar(q with { Phone = c.Contact }, ct); Require(id, actor); return result;
    }
    public async Task<BookingOfferView> Search(string id, string actor, BookingSearchRequest input, CancellationToken ct) {
        var c = Require(id, actor);
        if (c.Version != input.Version || input.Query is null) throw new CrmException(409, "Atualize a conversa antes de buscar horários.");
        var q = input.Query with { Phone = c.Contact };
        var slots = await clinic.BookingSlots(q, ct);
        var offer = new BookingOffer { ConversationId = id, Actor = actor, Query = q, Slots = slots };
        Require(id, actor); store.SaveBookingOffer(offer, input.Version); return offer.View();
    }
    public async Task<BookingOfferView> Hold(string id, string actor, BookingHoldRequest input, CancellationToken ct) {
        Require(id, actor); await gate.WaitAsync(ct);
        try {
            Require(id, actor); var offer = store.ReserveBooking(id, actor, input);
            if (offer.Reservation is not null) return offer.View();
            return await Execute(offer, () => clinic.BookingHold(offer.Command!, ct));
        } finally { gate.Release(); }
    }
    public async Task<BookingOfferView> Operate(string id, string actor, BookingOperationRequest input, string operation, CancellationToken ct) {
        Require(id, actor); await gate.WaitAsync(ct);
        try {
            var c = Require(id, actor); var offer = store.BookingOffer(input.OfferId);
            if (offer.ConversationId != id || offer.Query.Phone != c.Contact || offer.Command is null) throw new CrmException(403, "Reserva pertence a outro atendimento.");
            // A new owner can recover a durable result but must obtain a fresh hold before changing a reservation.
            if (operation != "status" && offer.Actor != actor) throw new CrmException(409, "Reserva feita por outra atendente. Confira o resultado; aguarde a expiração para reservar novamente.");
            if (offer.Reservation?.Receipt is not null) return offer.View();
            var action = new BookingAction(offer.Id, c.Contact, offer.Actor);
            if (operation == "confirm") {
                if (!input.PatientConfirmed || offer.Reservation?.State != "held" || offer.State == "uncertain")
                    throw new CrmException(409, "Confira o resultado da reserva e confirme o paciente e o horário combinado.");
                store.UpdateBooking(offer.Id, "confirming");
                return await Execute(offer, () => clinic.BookingConfirm(action, ct));
            }
            if (operation == "release") {
                store.UpdateBooking(offer.Id, "releasing");
                return await Execute(offer, () => clinic.BookingRelease(action, ct));
            }
            if (operation != "status") throw new CrmException(400, "Operação inválida.");
            // If acquisition timed out, replay its exact command. This never extends its original expiration.
            return await Execute(offer, () => offer.Reservation is null ? clinic.BookingHold(offer.Command, ct) : clinic.BookingStatus(action, ct));
        } finally { gate.Release(); }
    }
    async Task<BookingOfferView> Execute(BookingOffer offer, Func<Task<BookingReservation>> run) {
        try {
            var r = await run();
            if (r.Id != offer.Id || r.StartsAt != offer.Command!.StartsAt || r.Receipt is { } receipt
                && (receipt.PatientId != offer.Query.PatientId || receipt.StartsAt != r.StartsAt)) throw new CrmException(502, "Resposta inesperada da clínica.");
            return store.UpdateBooking(offer.Id, r.State, r);
        } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or CrmException or System.Text.Json.JsonException) {
            // A conflict may follow a previously successful but unacknowledged operation: keep recovery available.
            store.UpdateBooking(offer.Id, ex is CrmException { Status: 409 } ? "conflict" : "uncertain");
            throw new CrmException(ex is CrmException { Status: 409 } ? 409 : 502, ex is CrmException { Status: 409 }
                ? "A clínica recusou este pedido. Confira a reserva e consulte vagas atualizadas."
                : "Resposta não confirmada. Use Conferir resultado neste pedido antes de tentar outro agendamento.");
        }
    }
}
