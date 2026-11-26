using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

// Reserva de horário SEM FICHA pela conversa (nov/2026): o telefone é o da conversa, só a dona grava e nada sai ao paciente.
public sealed class ClinicReservationsTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-reserva-" + Guid.NewGuid());
    readonly Store store; readonly AccessPolicy access; readonly Connector connector = new(); readonly string id;
    public ClinicReservationsTests() {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); access = new(new WorkspaceStore(settings), store);
        store.Receive([new("incoming", "sender", "5511977770000", "Visitante fictícia", "Vi o anúncio, tem horário?", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); id = c.Id; store.TakeHuman(id, "ana", c.Version);
    }
    ClinicReservations Service(bool enabled = true) => new(store, access, connector,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CRM_BOOKING_ENABLED"] = enabled ? "true" : "false" }).Build());
    static readonly DateTimeOffset Amanha = DateTimeOffset.UtcNow.Date.AddDays(1).AddHours(13);
    static ReservationCreateRequest Pedido() => new("Visitante Fictícia", 20, null, "AcupunturaSimples", null, 30, Amanha, true, null);

    [Fact] public async Task Reservar_usa_o_telefone_da_conversa_e_nao_manda_mensagem() {
        var r = await Service().Create(id, "ana", Pedido(), default);
        Assert.Equal("5511977770000", connector.LastRequest!.Phone);
        Assert.Equal(id, connector.LastRequest.ConversationId);
        Assert.Equal("ana", connector.LastRequest.Actor);
        Assert.Equal("reserved", r.Status);
        Assert.Single(store.Get(id).Messages); // só a mensagem que chegou
        var trilha = Assert.Single(store.Get(id).Audit, a => a.Action.Contains("sem ficha"));
        Assert.DoesNotContain("Visitante", trilha.Action); // o nome mora na reserva, não na trilha da conversa
    }

    [Fact] public async Task So_a_dona_da_conversa_grava_e_desligado_nao_grava() {
        await Assert.ThrowsAsync<CrmException>(() => Service().Create(id, "bia", Pedido(), default));
        await Assert.ThrowsAsync<CrmException>(() => Service(false).Create(id, "ana", Pedido(), default));
        await Assert.ThrowsAsync<CrmException>(() => Service().Create(id, "ana", Pedido() with { Name = "  " }, default));
        Assert.Null(connector.LastRequest);
        var lista = await Service(false).List(id, "ana", default);
        Assert.Contains("enabled = False", lista.ToString());
    }

    [Fact] public async Task Desmarcar_e_remarcar_vao_com_o_telefone_da_conversa_e_a_revisao() {
        var r = await Service().Create(id, "ana", Pedido(), default);
        var outra = Amanha.AddHours(1);
        var remarcada = await Service().Reschedule(id, "ana", r.Id, new(r.Revision, outra), default);
        Assert.Equal(("5511977770000", r.Revision, outra), (connector.LastReschedule!.Phone, connector.LastReschedule.Revision, connector.LastReschedule.StartsAt));
        var desmarcada = await Service().Cancel(id, "ana", r.Id, new(remarcada.Revision, "A pessoa pediu"), default);
        Assert.Equal("cancelled", desmarcada.Status);
        Assert.Equal(("5511977770000", "A pessoa pediu"), (connector.LastCancel!.Phone, connector.LastCancel.Reason));
        Assert.Equal(3, store.Get(id).Audit.Count(a => a.Action.Contains("sem ficha")));
    }

    [Fact] public async Task A_recusa_da_clinica_chega_com_a_frase_dela() {
        connector.Refuse = "Horário reservado para outra pessoa.";
        var ex = await Assert.ThrowsAsync<CrmException>(() => Service().Create(id, "ana", Pedido(), default));
        Assert.Equal(409, ex.Status); Assert.Equal(connector.Refuse, ex.Message);
        Assert.DoesNotContain(store.Get(id).Audit, a => a.Action.Contains("sem ficha"));
    }

    sealed class Connector : IClinicConnector {
        public bool Configured => true; public string? Refuse;
        public ClinicReservationRequest? LastRequest; public ClinicReservationCancel? LastCancel; public ClinicReservationReschedule? LastReschedule;
        ClinicReservation? atual; int versao;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => throw new NotImplementedException();
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotImplementedException();
        ClinicReservation Nova(ClinicReservation r) => atual = r with { Revision = "rev" + ++versao };
        public Task<ClinicReservation> Reserve(ClinicReservationRequest input, CancellationToken ct) {
            if (Refuse is not null) throw new CrmException(409, Refuse);
            LastRequest = input;
            return Task.FromResult(Nova(new(7, input.Name, input.Phone, input.StartsAt, input.Duration, input.ProfessionalId, "Profissional fictício",
                input.ServiceCode, input.SpecialtyCode, input.Private, input.Insurance, "reserved", null, "")));
        }
        public Task<ClinicReservation[]> Reservations(ClinicReservationQuery input, CancellationToken ct) => Task.FromResult(atual is null ? [] : new[] { atual });
        public Task<ClinicReservation> CancelReservation(ClinicReservationCancel input, CancellationToken ct) {
            LastCancel = input; return Task.FromResult(Nova(atual! with { Status = "cancelled" }));
        }
        public Task<ClinicReservation> RescheduleReservation(ClinicReservationReschedule input, CancellationToken ct) {
            LastReschedule = input; return Task.FromResult(Nova(atual! with { StartsAt = input.StartsAt }));
        }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
