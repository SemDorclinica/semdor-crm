using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Text;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class ClinicFlowTests : IDisposable
{
    readonly string dir=Path.Combine(Path.GetTempPath(),"crm-flow-"+Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public ClinicFlowTests(){Directory.CreateDirectory(dir);settings=new(){Demo=true,Database=Path.Combine(dir,"test.db"),Agents=[new("ana","Ana"),new("bia","Bia")],Inboxes=[new("sender","WhatsApp")]};store=new(settings);workspace=new(settings);var sessions=new ReceptionSessions(settings);foreach(var actor in settings.Agents){var id=sessions.Start(actor.Id);sessions.Touch(id,actor.Id);}}
    ClinicFlowConfig Configure(bool menu=true,bool reminders=false){var config=store.FlowConfig();config.MenuEnabled=menu;config.RemindersEnabled=reminders;config.ReminderHour=0;config.TemplateName="confirmacao_exemplo";config.Options=[new("1","Clínica da Dor","Agendamento","bia","ClinicaDaDor"),new("2","Recepção","Recepção",null,"")];return store.SaveFlow(config,"ana",workspace);}
    Incoming Input(string text,string? id=null)=>new(id??Guid.NewGuid().ToString(),"sender","5511999990001","Pessoa fictícia",text,"TEXT",DateTimeOffset.UtcNow);
    void SendJob(ClinicFlowJob job){Assert.NotNull(store.TakeFlowJob(job.Id));var r=store.ReserveFlowMessage(job,new(){Text=job.Text});store.Complete(r.Conversation.Id,r.Message.Id,new("simulated"));store.FinishJob(job.Id,"simulated","Teste");}
    // 06:00 de Brasília = 09:00 UTC. As horas de teste são FIXAS: regra de "que horas são" não pode virar loteria.
    static DateTimeOffset Brasilia(int dia,int hora,int minuto=0)=>new(2026,10,dia,hora,minuto,0,TimeSpan.FromHours(-3));
    static ClinicAppointment Sessao(DateTimeOffset inicio,string confirmacao="pending",DateTimeOffset? marcadoEm=null,int id=1)=>new(id,1,"Maria Silva","5511999990001",inicio,"","","Equipe","scheduled","revision1",confirmacao,CreatedAt:marcadoEm);
    [Fact] public void PedidoDeConfirmacaoSaiNoDiaASessaoAPartirDaHora(){
        var sessao=Sessao(Brasilia(21,14));
        Assert.False(Store.PedeConfirmacaoAgora(sessao,Brasilia(20,14),6));  // véspera: não
        Assert.False(Store.PedeConfirmacaoAgora(sessao,Brasilia(21,5,59),6)); // antes das 06:00: não
        Assert.True(Store.PedeConfirmacaoAgora(sessao,Brasilia(21,6),6));
        Assert.True(Store.PedeConfirmacaoAgora(sessao with{Confirmation="notified"},Brasilia(21,6),6)); // o SMS da véspera não é resposta
        Assert.False(Store.PedeConfirmacaoAgora(sessao with{Confirmation="responded"},Brasilia(21,6),6));
        Assert.False(Store.PedeConfirmacaoAgora(sessao,Brasilia(21,13,30),6)); // começa em menos de 1 h
        Assert.True(Store.PedeConfirmacaoAgora(sessao,Brasilia(20,15),0));    // modo 24 h antes continua valendo
        // Na véspera às 16:30 (pedido da clínica, 26/10/2026): só no dia anterior, só a partir das 16:30.
        Assert.False(Store.PedeConfirmacaoAgora(sessao,Brasilia(20,16,29),16,30,vespera:true));
        Assert.True(Store.PedeConfirmacaoAgora(sessao,Brasilia(20,16,30),16,30,vespera:true));
        Assert.True(Store.PedeConfirmacaoAgora(sessao,Brasilia(20,22),16,30,vespera:true));    // marcado à noite para amanhã ainda recebe
        Assert.False(Store.PedeConfirmacaoAgora(sessao,Brasilia(21,6),16,30,vespera:true));    // no dia não repete
        Assert.False(Store.PedeConfirmacaoAgora(sessao,Brasilia(19,17),16,30,vespera:true));   // dois dias antes: não
    }
    [Fact] public void PedidoDeConfirmacaoSaiMesmoParaQuemRecebeuOSmsDaVespera(){
        var agora=Brasilia(21,6);var planejado=Sessao(Brasilia(21,14));
        Assert.True(Store.LembreteAindaVale(planejado,planejado,agora));
        Assert.True(Store.LembreteAindaVale(planejado with{Confirmation="notified"},planejado,agora)); // o SMS não é resposta
        Assert.False(Store.LembreteAindaVale(planejado with{Confirmation="responded"},planejado,agora));
        Assert.False(Store.LembreteAindaVale(planejado with{Revision="revision2"},planejado,agora));   // remarcado no caminho
        Assert.False(Store.LembreteAindaVale(planejado with{Status="Cancelado"},planejado,agora));
        Assert.False(Store.LembreteAindaVale(null,planejado,agora));
        Assert.False(Store.LembreteAindaVale(planejado,planejado,Brasilia(21,15)));                   // já passou
    }
    [Fact] public async Task ModeloComBotoesDaAgendaNaoSaiAMaoMasSaudacaoSai(){
        var rich=new RichMessaging(settings,new HttpClient());var c=new Conversation{Sender="sender",Contact="5511999990001",Name="Maria"};
        // Confirmar/Remarcar/Cancelar ficam presos ao código do horário: só a automação manda.
        var agenda=new Reply(0,Guid.NewGuid().ToString(),"",Template:new("semdor_confirmacao_24h","pt_BR",["Maria","amanhã às 10:00"]));
        var erro=await Assert.ThrowsAsync<CrmException>(()=>rich.Prepare(c,"ana",agenda,null!));Assert.Contains("automação da agenda",erro.Message);
        // Modelo de texto sem botões continua saindo à mão, sem botões inventados.
        var texto=await rich.Prepare(c,"ana",new Reply(0,Guid.NewGuid().ToString(),"",Template:new("recall_semdor","pt_BR",["Maria"])),null!);
        Assert.True(texto!.Template!.ButtonPayloads is null or {Length:0});
    }
    [Fact] public void MensagemAoMarcarSoParaOQueAcabouDeSerMarcado(){
        var agora=Brasilia(19,15);
        Assert.True(Store.AvisaMarcacaoAgora(Sessao(Brasilia(25,9),marcadoEm:agora.AddMinutes(-3)),agora));
        Assert.False(Store.AvisaMarcacaoAgora(Sessao(Brasilia(25,9),marcadoEm:agora.AddHours(-3)),agora)); // marcado antes de ligar: não
        Assert.False(Store.AvisaMarcacaoAgora(Sessao(Brasilia(25,9)),agora));                            // ponte antiga, sem a hora: não
        Assert.False(Store.AvisaMarcacaoAgora(Sessao(agora.AddMinutes(30),marcadoEm:agora),agora));       // começa já: não
    }
    [Fact] public void MarcadoHojeRecebeSoAMensagemDeAgendamentoUmaVez(){
        var c=store.FlowConfig();c.RemindersEnabled=true;c.ReminderHour=6;c.TemplateName="confirmacao_exemplo";c.BookingEnabled=true;c.BookingTemplateName="semdor_agendamento_confirmado";store.SaveFlow(c,"ana",workspace);
        var agora=Brasilia(21,9);var hoje=Sessao(Brasilia(21,16),marcadoEm:agora.AddMinutes(-1));var amanha=Sessao(Brasilia(22,10),id:2);
        store.SyncClinic(new(agora,[],[hoje,amanha]));store.PlanReminders(agora);store.PlanReminders(agora);
        var job=Assert.Single(store.Jobs());Assert.Equal(("booked",1),(job.Kind,job.Appointment!.Id));
        // Remarcar não repete a mensagem de agendamento — mas o aviso disse o horário VELHO (nov/2026): o pedido de
        // confirmação do horário novo é planejado normalmente.
        store.SyncClinic(new(agora,[],[hoje with{Revision="revision2",StartsAt=Brasilia(21,17)}]));store.PlanReminders(agora);
        Assert.Single(store.Jobs(),j=>j.Kind=="booked");Assert.Single(store.Jobs(),j=>j.Kind=="reminder");
    }

    // Nov/2026, caso real: aviso de agendamento "blocked" (número de origem antigo) + remarcado para amanhã → o paciente
    // ficou sem mensagem nenhuma, porque o pulo do "marcado hoje e já avisado" olhava só se EXISTIA o aviso.
    static ClinicFlowJob Aviso(ClinicAppointment ap,string estado)=>new(){Kind="booked",State=estado,Appointment=ap};
    [Fact] public void Aviso_que_nao_saiu_nao_conta_como_avisado(){
        var sessao=Sessao(Brasilia(25,16,30),marcadoEm:Brasilia(24,12,13));
        foreach(var estado in new[]{"blocked","failed","skipped","uncertain","attention"})
            Assert.False(Store.AvisoDeMarcacaoDizOHorario(sessao,[Aviso(sessao,estado)]),estado);
    }
    [Fact] public void Aviso_que_saiu_com_o_mesmo_horario_continua_pulando_o_lembrete(){
        var sessao=Sessao(Brasilia(25,16,30),marcadoEm:Brasilia(24,12,13));
        foreach(var estado in new[]{"accepted","delivered","seen","simulated","queued","processing"})
            Assert.True(Store.AvisoDeMarcacaoDizOHorario(sessao,[Aviso(sessao,estado)]),estado);
        Assert.False(Store.AvisoDeMarcacaoDizOHorario(sessao,[Aviso(sessao with{Id=9},"delivered")]),"aviso de outro horário");
    }
    [Fact] public void Aviso_entregue_mas_remarcado_depois_nao_pula_o_lembrete(){
        var avisado=Sessao(Brasilia(24,16,30),marcadoEm:Brasilia(24,12,13));
        var atual=avisado with{Revision="revision2",StartsAt=Brasilia(25,16,30)};
        Assert.False(Store.AvisoDeMarcacaoDizOHorario(atual,[Aviso(avisado,"delivered")]));
    }
    [Fact] public void Marcado_hoje_para_amanha_com_aviso_bloqueado_recebe_o_lembrete_da_vespera(){
        var c=store.FlowConfig();c.RemindersEnabled=true;c.ReminderDayBefore=true;c.ReminderHour=16;c.ReminderMinute=30;c.TemplateName="confirmacao_exemplo";
        c.BookingEnabled=true;c.BookingTemplateName="semdor_agendamento_confirmado";store.SaveFlow(c,"ana",workspace);
        var marcado=Brasilia(24,12,13);var sessao=Sessao(Brasilia(24,16,30),marcadoEm:marcado);
        store.SyncClinic(new(marcado.AddMinutes(1),[],[sessao]));store.PlanReminders(marcado.AddMinutes(1));
        var aviso=Assert.Single(store.Jobs());Assert.Equal("booked",aviso.Kind);
        store.FinishJob(aviso.Id,"blocked","O número de origem não está configurado.");
        // Remarcado para amanhã no mesmo horário; às 16:30 da véspera o pedido de confirmação é planejado.
        var agora=Brasilia(24,16,30);var remarcada=sessao with{Revision="revision2",StartsAt=Brasilia(25,16,30)};
        store.SyncClinic(new(agora,[],[remarcada]));store.PlanReminders(agora);
        var lembrete=Assert.Single(store.Jobs(),j=>j.Kind=="reminder");Assert.Equal("revision2",lembrete.Appointment!.Revision);
    }
    [Fact] public void MenuRoutesExactChoiceOnceAndKeepsAuthorship(){Configure();var input=Input("Olá");store.Receive([input,input]);Assert.Single(store.Jobs());SendJob(store.Jobs().Single());store.Receive([Input("1")]);var c=store.List().Single();Assert.Equal("bia",c.AgentId);Assert.Equal("Agendamento",c.Queue);Assert.Equal("ClinicaDaDor",c.SpecialtyCode);Assert.Null(c.Menu);Assert.DoesNotContain("automation",QualityAudit.Subjects(c));Assert.Contains("bia",QualityAudit.Subjects(c));Assert.Single(c.Messages.Where(m=>m.AgentId=="automation"));store.Receive([Input("2")]);Assert.Equal("bia",store.Get(c.Id).AgentId);}
    [Fact] public void UnavailableAgentLeavesSelectedQueueUnassigned(){Configure();workspace.SetAvailability("bia",false);store.Receive([Input("Oi")]);SendJob(store.Jobs().Single());store.Receive([Input("1")]);var c=store.List().Single();Assert.Null(c.AgentId);Assert.Equal("Agendamento",c.Queue);}
    [Fact] public void HumanClaimSuppressesPendingMenu(){Configure();store.Receive([Input("Oi")]);var c=store.List().Single();store.Change(c.Id,"ana","claim",new(c.Version,null,null));Assert.Null(store.TakeFlowJob(store.Jobs().Single().Id));Assert.Equal("skipped",store.Jobs().Single().State);}
    [Fact] public void ClaimAfterJobSelectionAlsoPreventsSend(){Configure();store.Receive([Input("Oi")]);var job=store.TakeFlowJob(store.Jobs().Single().Id)!;var c=store.List().Single();store.Change(c.Id,"ana","claim",new(c.Version,null,null));Assert.Throws<CrmException>(()=>store.ReserveFlowMessage(job,new(){Text=job.Text}));}
    [Fact] public void AttendantCannotConfigureAndVersionsAreChecked(){var c=Configure();Assert.Equal(403,Assert.Throws<CrmException>(()=>store.SaveFlow(c,"bia",workspace)).Status);c.Version=0;Assert.Equal(409,Assert.Throws<CrmException>(()=>store.SaveFlow(c,"ana",workspace)).Status);}
    [Fact] public void NumericAnswerCannotCancelAndReminderBoundToConversation(){Configure(false,true);var ap=Appointment();store.SyncClinic(new(DateTimeOffset.UtcNow,[],[ap]));store.PlanReminders(DateTimeOffset.UtcNow);store.PlanReminders(DateTimeOffset.UtcNow);var job=Assert.Single(store.Jobs());Assert.NotNull(store.TakeFlowJob(job.Id));store.FinishJob(job.Id,"simulated","Teste");store.Receive([Input("2"),Input("cancelar")]);Assert.Single(store.Jobs());var wrong=Input("CANCELAR "+job.Token) with {Contact="5511999999999"};store.Receive([wrong]);Assert.Single(store.Jobs());var response=Input("CANCELAR "+job.Token);store.Receive([response,response,Input("CONFIRMAR "+job.Token)]);Assert.Single(store.Jobs().Where(j=>j.Kind=="decision"));Assert.Equal("cancel",store.Jobs().Single(j=>j.Kind=="decision").Decision!.Decision);}
    [Fact] public void ReminderTimingAndChangesAreIdempotent(){Configure(false,true);var now=DateTimeOffset.UtcNow;var ap=Appointment();store.SyncClinic(new(now,[],[ap with{StartsAt=now.AddHours(25)}]));store.PlanReminders(now);Assert.Empty(store.Jobs());store.SyncClinic(new(now,[],[ap,ap with{Id=2,StartsAt=now.AddMinutes(-1)},ap with{Id=3,Status="Cancelado"}]));store.PlanReminders(now);Assert.Single(store.Jobs());store.SyncClinic(new(now,[],[ap with{Revision="revision2",StartsAt=now.AddHours(20)}]));store.PlanReminders(now);Assert.Equal(2,store.Jobs().Count);}
    // Pedir a guia ao confirmar (dez/2026): só com a função ligada E com guia devendo na conta da clínica.
    [Theory]
    [InlineData(false,2,false)]
    [InlineData(true,0,false)]
    [InlineData(true,2,true)]
    public void ConfirmacaoPedeAGuiaSoQuandoLigadoEDevendo(bool ligado,int guias,bool pede)
    {
        var config=Configure(false,true);config.GuideRequestEnabled=ligado;store.SaveFlow(config,"ana",workspace);
        var ap=Appointment() with{PendingGuides=guias};store.SyncClinic(new(DateTimeOffset.UtcNow,[],[ap]));store.PlanReminders(DateTimeOffset.UtcNow);
        var lembrete=Assert.Single(store.Jobs());Assert.NotNull(store.TakeFlowJob(lembrete.Id));store.FinishJob(lembrete.Id,"simulated","Teste");
        store.Receive([Input("CONFIRMAR "+lembrete.Token)]);
        store.DecisionApplied(Assert.Single(store.Jobs(),j=>j.Kind=="decision"),new("confirmed","Presença confirmada"));
        var ack=Assert.Single(store.Jobs(),j=>j.Kind=="ack").Text;
        Assert.StartsWith("Sua intenção de comparecer foi registrada.",ack);
        Assert.Equal(pede,ack.Contains("foto da guia autorizada"));
    }
    [Fact] public void SoAConfirmacaoPedeAGuia()
    {
        Assert.DoesNotContain("guia",Store.RespostaDaDecisao("cancelled",true)!);
        Assert.DoesNotContain("guia",Store.RespostaDaDecisao("cancel-requested",true)!);
        Assert.Null(Store.RespostaDaDecisao("reschedule-requested",true));
    }
    [Fact] public void StaleSnapshotDoesNotSchedule(){Configure(false,true);store.SyncClinic(new(DateTimeOffset.UtcNow.AddMinutes(-10),[],[Appointment()]));store.PlanReminders(DateTimeOffset.UtcNow);Assert.Empty(store.Jobs());}
    [Fact] public void BotMessageDoesNotCountAsHumanQualityResponse(){var c=new Conversation{Messages=[new(){Direction="in",Text="Oi",At=DateTimeOffset.UtcNow},new(){Direction="out",AgentId="automation",Status="simulated",At=DateTimeOffset.UtcNow,Text="Menu"}]};Assert.Empty(QualityAudit.Subjects(c));Assert.Contains(QualityAudit.Findings(c,DateTimeOffset.UtcNow),f=>f.Code=="no_reply");}
    [Fact] public async Task WorkerRequiresApprovedTemplateThenRecordsMessage(){Configure(false,true);var clinic=new FakeClinic(Appointment());var sender=new FakeSender();var rich=new RichMessaging(settings,new HttpClient());var worker=new ClinicFlowWorker(store,clinic,sender,rich,NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);Assert.Equal("blocked",Assert.Single(store.Jobs()).State);Assert.Equal(0,sender.Count);}
    [Fact] public async Task WorkerSendsMenuExactlyOnce(){Configure();store.Receive([Input("Oi")]);var sender=new FakeSender();var worker=new ClinicFlowWorker(store,new FakeClinic(null),sender,new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);await worker.Tick(default);Assert.Equal(1,sender.Count);Assert.Equal("simulated",store.Jobs().Single().State);}
    [Fact] public void InterruptedSendsAreNotRetried(){Configure();store.Receive([Input("Olá")]);store.TakeFlowJob(store.Jobs().Single().Id);store.RecoverFlowJobs();Assert.Equal("uncertain",store.Jobs().Single().State);Assert.Null(store.TakeFlowJob(store.Jobs().Single().Id));}
    [Fact] public void SpecialtyChangeRequiresOwnerOrManagerAndCatalog(){store.Receive([Input("Oi")]);var c=store.List().Single();Assert.Equal(403,Assert.Throws<CrmException>(()=>store.SetSpecialty(c.Id,"bia",c.Version,"ClinicaDaDor",workspace)).Status);c=store.SetSpecialty(c.Id,"ana",c.Version,"ClinicaDaDor",workspace);Assert.Equal("Normal",c.Priority);Assert.Equal(400,Assert.Throws<CrmException>(()=>store.SetSpecialty(c.Id,"ana",c.Version,"unknown",workspace)).Status);}
    [Fact] public async Task CompatibleReminderIsSentOnceAndSourceIsNotified(){var config=Configure(false,true);config.TemplateName="confirmacao_consulta";store.SaveFlow(config,"ana",workspace);var sender=new FakeSender();var clinic=new FakeClinic(Appointment());var worker=new ClinicFlowWorker(store,clinic,sender,new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);await worker.Tick(default);Assert.Equal(1,sender.Count);Assert.Equal("simulated",store.Jobs().Single(j=>j.Kind=="reminder").State);Assert.Equal("done",store.Jobs().Single(j=>j.Kind=="notice").State);var msg=store.List().Single().Messages.Single();Assert.Equal("TEMPLATE",msg.Type);Assert.Contains("CANCELAR ",msg.Text);Assert.Contains("CONFIRMAR ",msg.Text);}
    [Fact] public async Task TwoParameterReminderUsesButtonsWithoutExposingCommandCodes(){var config=Configure(false,true);config.TemplateName="semdor_confirmacao_24h";store.SaveFlow(config,"ana",workspace);var worker=new ClinicFlowWorker(store,new FakeClinic(Appointment()),new FakeSender(),new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);var m=store.List().Single().Messages.Single();Assert.Equal(2,m.Template!.Parameters.Length);Assert.Equal(3,m.Template.ButtonPayloads!.Length);Assert.StartsWith("CONFIRMAR ",m.Template.ButtonPayloads[0]);Assert.DoesNotContain(m.Template.ButtonPayloads[0],m.Text);Assert.Equal("simulated",m.Status);}
    // A centralização é OPT-IN e separada da fila de envios (out/2026): só ela cala o lembrete e o recall do CRM.
    [Fact] public async Task CentralizedDispatchDoesNotRunCompetingReminderOrRecallSenders() {
        Configure(false,true);store.SyncClinic(new(DateTimeOffset.UtcNow,[],[Appointment()]));store.PlanReminders(DateTimeOffset.UtcNow);
        var configuration=new Microsoft.Extensions.Configuration.ConfigurationManager();configuration["CRM_CLINICAL_DISPATCH_ENABLED"]="true";configuration["CRM_CLINICAL_CENTRALIZED_CONTACTS"]="true";
        var sender=new FakeSender();var worker=new ClinicFlowWorker(store,new FakeClinic(Appointment()),sender,new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance,configuration:configuration);
        await worker.Tick(default);Assert.Equal(0,sender.Count);var job=Assert.Single(store.Jobs());Assert.Equal("blocked",job.State);Assert.Contains("centralizados",job.Description);
    }
    // Ligar a fila de envios (documentos) NÃO desliga o lembrete do CRM: sem a centralização, o lembrete sai.
    [Fact] public async Task DocumentDispatchAloneKeepsTheCrmReminder() {
        Configure(false,true);store.SyncClinic(new(DateTimeOffset.UtcNow,[],[Appointment()]));store.PlanReminders(DateTimeOffset.UtcNow);
        var configuration=new Microsoft.Extensions.Configuration.ConfigurationManager();configuration["CRM_CLINICAL_DISPATCH_ENABLED"]="true";
        var sender=new FakeSender();var worker=new ClinicFlowWorker(store,new FakeClinic(Appointment()),sender,new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance,configuration:configuration);
        await worker.Tick(default);var job=Assert.Single(store.Jobs(),j=>j.Kind=="reminder");
        // O lembrete foi TENTADO (aqui, sem modelo aprovado no teste) — não barrado pela centralização.
        Assert.DoesNotContain("centralizados",job.Description);Assert.NotEqual("queued",job.State);
    }
    // O número é conferido ANTES do WhatsApp: fixo nem entra na fila; o que a Meta já recusou
    // como "sem WhatsApp" fica bloqueado com o motivo, até o paciente escrever por ali.
    [Fact] public void FixoNaoRecebePedidoDeConfirmacaoPeloWhatsApp(){Configure(false,true);store.SyncClinic(new(DateTimeOffset.UtcNow,[],[Appointment() with{Phone="552227721234"}]));store.PlanReminders(DateTimeOffset.UtcNow);Assert.Empty(store.Jobs());Assert.Empty(store.List());}
    [Fact] public void NumeroQueAMetaRecusouFicaBloqueadoAteOPacienteEscrever(){
        Configure(false,true);var now=DateTimeOffset.UtcNow;var ap=Appointment();
        store.SyncClinic(new(now,[],[ap]));store.PlanReminders(now);var first=Assert.Single(store.Jobs());
        Assert.NotNull(store.TakeFlowJob(first.Id));var r=store.ReserveFlowMessage(first,new(){Type="TEMPLATE",Template=new("confirmacao_exemplo","pt_BR",["Pessoa","amanhã"]),Text="Lembrete"});
        store.Complete(r.Conversation.Id,r.Message.Id,new("failed",NumeroWhatsApp.SemWhatsApp+" (código 131026)"));store.FinishJob(first.Id,"failed","Recusado");
        store.SyncClinic(new(now,[],[ap with{Id=2}]));store.PlanReminders(now);
        var blocked=store.Jobs().Single(j=>j.Appointment?.Id==2);Assert.Equal("blocked",blocked.State);Assert.Contains("não tem WhatsApp",blocked.Description);
        store.Receive([Input("Oi, troquei o celular")]);
        store.SyncClinic(new(now,[],[ap with{Id=3}]));store.PlanReminders(now);
        Assert.Equal("queued",store.Jobs().Single(j=>j.Appointment?.Id==3).State);}
    [Theory]
    [InlineData("5522999422253",true)]
    [InlineData("552299422253",true)]
    [InlineData("552227721234",false)]
    [InlineData("5522927721234",true)]
    [InlineData("5522827721234",false)]
    [InlineData("55229942225",false)]
    [InlineData("5502999422253",false)]
    public void CelularBrasileiroAceitaONonoDigitoEOFormatoAntigo(string phone,bool celular)=>Assert.Equal(celular,NumeroWhatsApp.CelularBrasileiro(phone));
    static ClinicAppointment Appointment()=>new(1,1,"Pessoa fictícia","5511999990001",DateTimeOffset.UtcNow.AddHours(23),"ClinicaDaDor","Clínica da Dor","Equipe","scheduled","revision1","pending");
    sealed class FakeSender:IMessageSender{public int Count;public Task<SendResult> Send(Conversation c,Message m){Count++;return Task.FromResult(new SendResult("simulated"));}}
    sealed class FakeClinic(ClinicAppointment? ap):IClinicConnector{public bool Configured=>ap is not null;public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow,[],ap is null?[]:[ap]));public Task<ClinicDecisionResult> Decide(ClinicDecision c,CancellationToken ct)=>Task.FromResult(new ClinicDecisionResult("confirmed","Confirmado"));}
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
