using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ConversationWorkflowTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-conversation-workflow-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace; readonly PresenceClock clock = new();
    int number;
    public ConversationWorkflowTests() {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir,"crm.db"), Agents = [new("ana","Ana"),new("bia","Bia"),new("carla","Carla")], Inboxes = [new("sender","Teste")] };
        store = new(settings, clock); workspace = new(settings);
    }
    Conversation Owned(string actor="ana") {
        number++; store.Receive([new("in-"+number,"sender","55119999"+number.ToString("00000"),"Paciente fictício","Olá","TEXT",clock.GetUtcNow().AddMinutes(-1))]);
        var c = store.List().Single(c=>c.Contact.EndsWith(number.ToString("00000")));
        return store.Change(c.Id,actor,"claim",new(c.Version,null,null));
    }
    Conversation Request(Conversation c,string? note=null) => store.RequestTransfer(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"bia","Agendamento",note));
    static string Pending(Conversation c) => c.Transfers.Single(t=>t.Status=="pending").Id;
    void Error(int status,Action action) => Assert.Equal(status,Assert.Throws<CrmException>(action).Status);

    [Fact] public void OptionalContextAndExplicitAcceptanceKeepCurrentOwnerUntilCommit() {
        var c=Owned();var request=new TransferRequest(c.Version,Guid.NewGuid().ToString(),"bia","Agendamento");
        c=store.RequestTransfer(c.Id,"ana",request); Assert.Equal("ana",c.AgentId);Assert.Equal("Recepção",c.Queue);Assert.Empty(c.Notes);
        Assert.Single(store.ConversationAttention("bia").Transfers); Assert.Empty(store.ConversationAttention("carla").Transfers);
        Assert.Equal(c.Version,store.RequestTransfer(c.Id,"ana",request).Version);
        // A patient reply changes the conversation version, but not the invitation.
        store.Receive([new("new-in",c.Sender,c.Contact,c.Name,"Obrigada","TEXT",clock.GetUtcNow())]);
        var id=Pending(c);store.DecideTransfer(id,"bia","accept",new()); var accepted=store.Get(c.Id);
        Assert.Equal("bia",accepted.AgentId);Assert.Equal("Agendamento",accepted.Queue);Assert.Equal("accepted",accepted.Transfers.Single().Status);
        Assert.Empty(store.ConversationAttention("bia").Transfers);Assert.Empty(accepted.Notes);Assert.Equal(2,accepted.Messages.Count);
        store.DecideTransfer(id,"bia","accept",new());Assert.Equal(accepted.Version,store.Get(c.Id).Version);
        Assert.Equal("bia",new Store(settings,clock).Get(c.Id).AgentId);
    }
    [Fact] public void ContextBecomesInternalNoteOnceAndIsNeverSent() {
        var c=Request(Owned(),"Prefere horário à tarde");var id=Pending(c);
        store.DecideTransfer(id,"bia","accept",new());store.DecideTransfer(id,"bia","accept",new());c=store.Get(c.Id);
        Assert.Contains("à tarde",Assert.Single(c.Notes).Text);Assert.Single(c.Messages);Assert.Equal("in",c.Messages[0].Direction);
    }
    [Fact] public void QueueReleaseIsImmediateAuditedAndIdempotentButRequestIdsCannotBeSharedByConversations() {
        var c=Owned();var input=new TransferRequest(c.Version,Guid.NewGuid().ToString(),null,"Recepção");
        c=store.RequestTransfer(c.Id,"ana",input);Assert.Null(c.AgentId);Assert.Equal("released",Assert.Single(c.Transfers).Status);
        Assert.Equal(c.Version,store.RequestTransfer(c.Id,"ana",input).Version);
        var other=Owned();Error(409,()=>store.RequestTransfer(other.Id,"ana",input with{Version=other.Version,AgentId="bia"}));
    }
    [Fact] public void RejectionAndCancellationNeverOrphanConversation() {
        var c=Request(Owned());var id=Pending(c);
        Error(403,()=>store.DecideTransfer(id,"carla","accept",new()));
        Error(403,()=>store.DecideTransfer(id,"bia","cancel",new()));
        Error(400,()=>store.DecideTransfer(id,"bia","reject",new()));
        store.DecideTransfer(id,"bia","reject",new("Estou em atendimento"));c=store.Get(c.Id);
        Assert.Equal("ana",c.AgentId);Assert.Equal("rejected",c.Transfers[0].Status);
        Error(409,()=>store.DecideTransfer(id,"bia","accept",new()));
        c=Request(c);store.DecideTransfer(Pending(c),"ana","cancel",new());Assert.Equal("ana",store.Get(c.Id).AgentId);
    }
    [Fact] public void OnlyOnePendingRequestAndTargetCapacityIsRecheckedOnAcceptance() {
        var c=Request(Owned());Error(409,()=>Request(store.Get(c.Id)));
        var other=Owned("bia");var p=workspace.Team().Single(t=>t.Id=="bia");p.MaxOpenConversations=1;workspace.SaveTeam(p,"ana");
        Error(409,()=>store.DecideTransfer(Pending(c),"bia","accept",new()));Assert.Equal("ana",store.Get(c.Id).AgentId);
        store.CloseService(other.Id,"bia",new(other.Version,"resolved","Concluído com sucesso"));
        store.DecideTransfer(Pending(c),"bia","accept",new());Assert.Equal("bia",store.Get(c.Id).AgentId);
    }
    [Fact] public void DestinationQueueAccessIsRecheckedAndNoTranscriptIsGrantedBeforeAcceptance() {
        var c=Request(Owned());var p=workspace.Team().Single(t=>t.Id=="bia");p.Queues=["Agendamento"];workspace.SaveTeam(p,"ana");
        var access=new AccessPolicy(workspace,store);Assert.False(access.CanRead("bia",store.Get(c.Id)));
        var preview=Assert.Single(store.ConversationAttention("bia").Transfers);Assert.Equal(c.Name,preview.Name);
        p=workspace.Team().Single(t=>t.Id=="bia");p.Queues=["Recepção"];workspace.SaveTeam(p,"ana");
        Assert.Empty(store.ConversationAttention("bia").Transfers);Error(403,()=>store.DecideTransfer(Pending(c),"bia","accept",new()));
        store.DecideTransfer(Pending(c),"ana","cancel",new());
    }
    [Fact] public void ClosureAndManagementReassignmentInvalidatePendingRequest() {
        var c=Request(Owned());store.CloseService(c.Id,"ana",new(c.Version,"resolved","Atendimento resolvido"));
        Assert.Equal("invalidated",store.Get(c.Id).Transfers.Single().Status);Error(409,()=>store.DecideTransfer(Pending(c),"bia","accept",new()));
        c=Request(Owned());store.Reassign(c.Id,"ana",new(c.Version,"carla","Recepção","Reorganização manual pela gestão"));
        Assert.Equal("invalidated",store.Get(c.Id).Transfers.Single().Status);Assert.Equal("carla",store.Get(c.Id).AgentId);
    }
    // Todos escrevem (nov/2026): depois do aceite, quem passou a conversa ainda responde, e ela segue com quem aceitou.
    [Fact] public void InFlightSendBlocksAcceptanceAndOldOwnerStillWritesAfterAcceptance() {
        var c=Request(Owned());var pending=Pending(c);var message=store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Olá"));
        Error(409,()=>store.DecideTransfer(pending,"bia","accept",new()));store.Complete(c.Id,message.Message.Id,new("simulated"));
        store.DecideTransfer(pending,"bia","accept",new());c=store.Get(c.Id);
        Assert.True(store.Reserve(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Outro envio")).Created);Assert.Equal("bia",store.Get(c.Id).AgentId);
    }
    [Fact] public async Task ConcurrentAcceptAndCancelProduceOnlyOneTerminalDecision() {
        var c=Request(Owned());var request=Pending(c);var other=new Store(settings,clock);
        using var start=new ManualResetEventSlim();
        Task Decide(Store s,string actor,string action)=>Task.Run(()=>{start.Wait();try{s.DecideTransfer(request,actor,action,new());}catch(CrmException e){Assert.Equal(409,e.Status);}});
        var a=Decide(store,"bia","accept");var b=Decide(other,"ana","cancel");start.Set();await Task.WhenAll(a,b);
        c=store.Get(c.Id);var transfer=Assert.Single(c.Transfers);Assert.Contains(transfer.Status,new[]{"accepted","cancelled"});Assert.Equal(transfer.Status=="accepted"?"bia":"ana",c.AgentId);
    }
    [Fact] public void ReminderSurvivesRestartBecomesDueAndPatientReplyWakesEarlyWithoutDuplicateWake() {
        var c=Owned();var due=clock.GetUtcNow().AddHours(1);c=store.Followup(c.Id,"ana",new(c.Version,"later",due));
        Assert.Empty(store.ConversationAttention("ana").Items);Assert.Equal(due,new Store(settings,clock).Get(c.Id).ResumeAt);
        clock.Advance(TimeSpan.FromHours(1));Assert.Equal("reminder",Assert.Single(store.ConversationAttention("ana").Items).Kind);
        c=store.Followup(c.Id,"ana",new(c.Version,"later",clock.GetUtcNow().AddHours(2)));
        var inbound=new Incoming("wake",c.Sender,c.Contact,c.Name,"Voltei","TEXT",clock.GetUtcNow().AddSeconds(1));store.Receive([inbound]);c=store.Get(c.Id);
        Assert.Equal("needs-reply",c.FollowupState);Assert.Null(c.ResumeAt);Assert.Equal("reply",Assert.Single(store.ConversationAttention("ana").Items).Kind);
        store.Receive([inbound]);Assert.Equal(c.Version,store.Get(c.Id).Version);
    }
    [Fact] public void DelayedHistoricalWebhookDoesNotWakeANewReminderAndStatesDoNotAlterStageOrMetrics() {
        var c=Owned();var waiting=Store.WaitingSince(c);c=store.Followup(c.Id,"ana",new(c.Version,"waiting-team"));
        Assert.Equal(waiting,Store.WaitingSince(c));Assert.Equal("Novo contato",c.Stage);
        store.Receive([new("old",c.Sender,c.Contact,c.Name,"Mensagem atrasada","TEXT",clock.GetUtcNow().AddHours(-1))]);
        Assert.Equal("waiting-team",store.Get(c.Id).FollowupState);
    }
    [Fact] public void FollowupRequiresOwnerVersionAndValidFutureTimeAndClosureClearsReminder() {
        var c=Owned();Error(409,()=>store.Followup(c.Id,"bia",new(c.Version,"waiting-patient")));
        Error(409,()=>store.Followup(c.Id,"ana",new(c.Version-1,"waiting-team")));
        foreach(var input in new[]{new FollowupChange(c.Version,"later"),new(c.Version,"later",clock.GetUtcNow()),new(c.Version,"later",clock.GetUtcNow().AddYears(2)),new(c.Version,"invalid"),new(c.Version,"waiting-team",clock.GetUtcNow().AddHours(1))})Error(400,()=>store.Followup(c.Id,"ana",input));
        c=store.Followup(c.Id,"ana",new(c.Version,"later",clock.GetUtcNow().AddHours(1)));
        c=store.CloseService(c.Id,"ana",new(c.Version,"resolved","Solicitação concluída"));Assert.Null(c.ResumeAt);Assert.Empty(store.ConversationAttention("ana").Items);
    }
    [Fact] public void PinsArePrivateDurableLimitedAndDoNotChangeNotes() {
        var c=Owned();for(var i=0;i<6;i++)c=store.AddNote(c.Id,"ana",new(c.Version,Guid.NewGuid().ToString(),"Nota "+i));
        Error(409,()=>store.PinNote(c.Id,"bia",new(c.Version,c.Notes[0].Id,true)));
        for(var i=0;i<5;i++)c=store.PinNote(c.Id,"ana",new(c.Version,c.Notes[i].Id,true));
        Error(409,()=>store.PinNote(c.Id,"ana",new(c.Version,c.Notes[5].Id,true)));
        Assert.Equal(5,new Store(settings,clock).Get(c.Id).PinnedNoteIds.Count);
        c=store.PinNote(c.Id,"ana",new(c.Version,c.Notes[0].Id,false));Assert.Equal(4,c.PinnedNoteIds.Count);Assert.Equal(6,c.Notes.Count);Assert.Single(c.Messages);
    }
    [Fact] public void ViewsAreSessionBoundExpireAndNeverBumpConversationVersion() {
        var c=Owned();var sessions=new ReceptionSessions(settings,clock);var a=sessions.Start("ana");var b=sessions.Start("bia");
        var tabA=Guid.NewGuid().ToString();var tabB=Guid.NewGuid().ToString();
        store.TouchConversationView("bia",b,new(tabB,c.Id));Assert.Equal("bia",Assert.Single(store.TouchConversationView("ana",a,new(tabA,c.Id))).Id);
        Assert.Equal(c.Version,store.Get(c.Id).Version);Assert.Equal(c.UpdatedAt,store.Get(c.Id).UpdatedAt);
        Error(401,()=>store.TouchConversationView("ana",b,new(tabA,c.Id)));
        clock.Advance(TimeSpan.FromSeconds(45));Assert.Empty(store.TouchConversationView("ana",a,new(tabA,c.Id)));
        store.TouchConversationView("bia",b,new(tabB,c.Id));sessions.End(b,"bia");Assert.Empty(store.TouchConversationView("ana",a,new(tabA,c.Id)));
        Error(401,()=>store.TouchConversationView("bia",b,new(tabB,c.Id)));
        b=sessions.Start("bia");store.TouchConversationView("bia",b,new(tabB,c.Id));sessions.ResetPresence();
        Assert.Empty(store.TouchConversationView("ana",a,new(tabA,c.Id)));
    }
    [Fact] public void ViewsRespectQueueRevocationTabSwitchingAndSeparateTabs() {
        var c=Owned();var other=Owned();var sessions=new ReceptionSessions(settings,clock);var a=sessions.Start("ana");var b=sessions.Start("bia");var ta=Guid.NewGuid().ToString();var tb=Guid.NewGuid().ToString();var tb2=Guid.NewGuid().ToString();
        store.TouchConversationView("bia",b,new(tb,c.Id));store.TouchConversationView("bia",b,new(tb2,c.Id));
        Assert.Single(store.TouchConversationView("ana",a,new(ta,c.Id)));
        store.TouchConversationView("bia",b,new(tb,other.Id));store.TouchConversationView("bia",b,new(tb2,null));Assert.Empty(store.TouchConversationView("ana",a,new(ta,c.Id)));
        store.TouchConversationView("bia",b,new(tb,c.Id));var p=workspace.Team().Single(t=>t.Id=="bia");p.Queues=["Financeiro"];workspace.SaveTeam(p,"ana");
        Assert.Empty(store.TouchConversationView("ana",a,new(ta,c.Id)));Error(403,()=>store.TouchConversationView("bia",b,new(tb,c.Id)));
    }
    // Out/2026: a falha antiga não mantém a conversa vermelha para sempre. Vale a falha mais
    // recente, até uma mensagem entregue/lida ou o paciente escrever.
    static Message Saida(string status, int minutos) => new() { Direction = "out", Status = status, At = DateTimeOffset.UtcNow.AddMinutes(minutos) };
    static Message Entrada(int minutos) => new() { Direction = "in", Status = "received", At = DateTimeOffset.UtcNow.AddMinutes(minutos) };
    [Fact] public void Falha_antiga_com_entrega_depois_nao_acende_o_aviso() =>
        Assert.False(Store.FalhaDeEnvioPendente(new Conversation { Messages = [Saida("failed", -60), Saida("delivered", -5)] }));
    [Fact] public void Falha_antiga_com_resposta_do_paciente_depois_nao_acende_o_aviso() =>
        Assert.False(Store.FalhaDeEnvioPendente(new Conversation { Messages = [Saida("uncertain", -60), Entrada(-10)] }));
    [Fact] public void Falha_que_e_a_ultima_noticia_acende_o_aviso() =>
        Assert.True(Store.FalhaDeEnvioPendente(new Conversation { Messages = [Saida("delivered", -60), Saida("failed", -5)] }));
    [Fact] public void Envio_aceito_mas_ainda_nao_entregue_nao_prova_que_o_canal_voltou() =>
        Assert.True(Store.FalhaDeEnvioPendente(new Conversation { Messages = [Saida("failed", -60), Saida("accepted", -5)] }));
    [Fact] public void Sem_falha_nao_ha_aviso() =>
        Assert.False(Store.FalhaDeEnvioPendente(new Conversation { Messages = [Saida("seen", -5), Entrada(-1)] }));
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
