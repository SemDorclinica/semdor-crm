using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ClinicBookingTests : IDisposable
{
    readonly string dir=Path.Combine(Path.GetTempPath(),"crm-booking-"+Guid.NewGuid());
    readonly Store store; readonly AccessPolicy access; readonly Connector connector=new(); readonly string id;
    public ClinicBookingTests() {
        Directory.CreateDirectory(dir);
        var settings=new Settings{Demo=true,Database=Path.Combine(dir,"test.db"),Agents=[new("ana","Ana"),new("bia","Bia")],Inboxes=[new("sender","WhatsApp")]};
        store=new(settings);access=new(new WorkspaceStore(settings),store);
        store.Receive([new("incoming","sender","5511999990001","Paciente fictício","Quero agendar","TEXT",DateTimeOffset.UtcNow)]);
        var c=store.List().Single();id=c.Id;store.TakeHuman(id,"ana",c.Version);
    }
    ClinicBooking Service(bool enabled=true)=>new(store,access,connector,new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["CRM_BOOKING_ENABLED"]=enabled?"true":"false"}).Build());
    async Task<BookingOfferView> Search() => await Service().Search(id,"ana",new(store.Get(id).Version,new("forged-phone",20,30,null,"Consulta","Ortopedia",30,
        DateOnly.FromDateTime(DateTime.Today.AddDays(1)),DateOnly.FromDateTime(DateTime.Today.AddDays(2)),new(7,0),new(20,0),[1,2,3,4,5,6])),default);
    [Fact] public async Task ConversationDeterminesPhoneAndBookingDoesNotSendPatientMessages() {
        var offer=await Search();Assert.Equal("5511999990001",connector.LastQuery!.Phone);
        await Service().Hold(id,"ana",new(offer.Id,offer.Slots.Slots[0]),default);
        var result=await Service().Operate(id,"ana",new(offer.Id,true),"confirm",default);
        Assert.Equal("booked",result.State);Assert.Single(store.Get(id).Messages);
        Assert.Equal(result.Reservation,(await Service().Operate(id,"ana",new(offer.Id,true),"confirm",default)).Reservation);
        Assert.Equal(1,connector.BookCalls);Assert.Contains(store.Get(id).Audit,a=>a.Action.Contains("novo agendamento"));
    }
    [Fact] public async Task LostHoldResponseIsRecoveredAfterRestartWithSameCommand() {
        var offer=await Search();connector.LoseHold=true;
        await Assert.ThrowsAsync<CrmException>(()=>Service().Hold(id,"ana",new(offer.Id,offer.Slots.Slots[0]),default));
        Assert.Equal("uncertain",store.BookingHistory(id).Single().State);
        var second=await Search();await Assert.ThrowsAsync<CrmException>(()=>Service().Hold(id,"ana",new(second.Id,second.Slots.Slots[0]),default));
        connector.LoseHold=false;var recovered=await Service().Operate(id,"ana",new(offer.Id),"status",default);
        Assert.Equal("held",recovered.State);Assert.Single(connector.Holds.Select(h=>h.Id).Distinct());
        Assert.Equal(connector.Reservation!.ExpiresAt,recovered.Reservation!.ExpiresAt);
    }
    [Fact] public async Task LostCommitResponseIsReconciledWithoutSubmittingAnotherBooking() {
        var offer=await Search();await Service().Hold(id,"ana",new(offer.Id,offer.Slots.Slots[0]),default);connector.LoseBook=true;
        await Assert.ThrowsAsync<CrmException>(()=>Service().Operate(id,"ana",new(offer.Id,true),"confirm",default));
        await Assert.ThrowsAsync<CrmException>(()=>Service().Operate(id,"ana",new(offer.Id,true),"confirm",default));
        var recovered=await Service().Operate(id,"ana",new(offer.Id),"status",default);
        Assert.Equal("booked",recovered.State);Assert.Equal(1,connector.BookCalls);
    }
    [Fact] public async Task RequiresOwnershipConfirmationAndAnOfferedSlot() {
        var offer=await Search();
        await Assert.ThrowsAsync<CrmException>(()=>Service().Hold(id,"bia",new(offer.Id,offer.Slots.Slots[0]),default));
        await Assert.ThrowsAsync<CrmException>(()=>Service().Hold(id,"ana",new(offer.Id,offer.Slots.Slots[0].AddHours(3)),default));
        await Service().Hold(id,"ana",new(offer.Id,offer.Slots.Slots[0]),default);
        await Assert.ThrowsAsync<CrmException>(()=>Service().Operate(id,"ana",new(offer.Id),"confirm",default));
        Assert.Equal(0,connector.BookCalls);
    }
    [Fact] public async Task ClosedConversationAndDisabledInstallationCannotWrite() {
        await Assert.ThrowsAsync<CrmException>(()=>Service(false).Catalog(id,"ana",default));
        var offer=await Search();var c=store.Get(id);store.Change(id,"ana","close",new(c.Version,null,null));
        await Assert.ThrowsAsync<CrmException>(()=>Service().Hold(id,"ana",new(offer.Id,offer.Slots.Slots[0]),default));
        Assert.Empty(connector.Holds);
    }
    sealed class Connector : IClinicConnector {
        public bool Configured=>true;public BookingQuery? LastQuery;public List<BookingHold> Holds=[];public BookingReservation? Reservation;public bool LoseHold,LoseBook;public int BookCalls;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>throw new NotImplementedException();
        public Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct)=>throw new NotImplementedException();
        public Task<BookingSlots> BookingSlots(BookingQuery input,CancellationToken ct){LastQuery=input;return Task.FromResult(new BookingSlots(DateTimeOffset.UtcNow,"Vagas fictícias",false,[DateTimeOffset.UtcNow.AddDays(2)]));}
        public Task<BookingReservation> BookingHold(BookingHold input,CancellationToken ct) {
            Holds.Add(input);Reservation??=new(input.Id,"held",input.StartsAt,DateTimeOffset.UtcNow.AddMinutes(5),null);
            if(LoseHold)throw new HttpRequestException("Resposta perdida");return Task.FromResult(Reservation);
        }
        public Task<BookingReservation> BookingConfirm(BookingAction input,CancellationToken ct){BookCalls++;Reservation=Reservation! with {State="booked",Receipt=new(99,20,Reservation!.StartsAt,"revision")};if(LoseBook)throw new HttpRequestException("Resposta perdida");return Task.FromResult(Reservation);}
        public Task<BookingReservation> BookingStatus(BookingAction input,CancellationToken ct)=>Task.FromResult(Reservation!);
        public Task<BookingReservation> BookingRelease(BookingAction input,CancellationToken ct){Reservation=Reservation! with{State="released"};return Task.FromResult(Reservation);}
    }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
