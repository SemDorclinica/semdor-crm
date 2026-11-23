using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class RecallTests:IDisposable
{
    readonly string dir=Path.Combine(Path.GetTempPath(),"crm-recall-"+Guid.NewGuid());
    readonly Settings settings;readonly Store store;readonly WorkspaceStore workspace;
    public RecallTests(){Directory.CreateDirectory(dir);settings=new(){Demo=true,Database=Path.Combine(dir,"test.db"),Agents=[new("ana","Ana"),new("bia","Bia")],Inboxes=[new("sender","WhatsApp")]};store=new(settings);workspace=new(settings);}
    RecallConfig Configure(){var c=store.RecallConfig();c.Enabled=true;c.TemplateName="recall_semdor";c.StartHour=0;c.EndHour=24;c.WeekdaysOnly=false;return store.SaveRecall(c,"ana",workspace);}
    static RecallCandidate Candidate(int id=1,string kind="existing")=>new(kind+":"+id,id,"Pessoa fictícia","551199999000"+id,kind,"BSV",DateOnly.FromDateTime(DateTime.Today.AddDays(-90)),90,id,"revision1",true,"",null,null);
    void Snapshot(params RecallCandidate[] c)=>store.SyncRecall(new(DateTimeOffset.UtcNow,c));
    Message Prepared()=>new(){Type="TEMPLATE",Template=new("recall_semdor","pt_BR",["Pessoa"]),Text="Olá, Pessoa! Responda PARAR para suspender."};
    [Fact] public void GroupsDeduplicateAcrossRulesAndRestarts(){Configure();var c=Candidate();Snapshot(c,c with{Key="existing:2",CaseId=2,Modality="Acupuntura"});store.PlanRecall(DateTimeOffset.UtcNow);store.PlanRecall(DateTimeOffset.UtcNow);Assert.Single(store.Jobs());var restarted=new Store(settings);restarted.PlanRecall(DateTimeOffset.UtcNow);Assert.Single(restarted.Jobs());}
    // Fase 3 Recepção×CRM (out/2026): a trava de consentimento VOLTOU (o modelo do recall é de
    // marketing na Meta) e só a fila de recall da clínica é convidada; o bloqueio da clínica continua valendo.
    [Fact] public void SemConsentimentoOuForaDaFilaNaoPlaneja(){Configure();Snapshot(Candidate() with{Consent=false},Candidate(2,"return"),Candidate(3) with{BlockReason="Retorno já agendado"},Candidate(4));store.PlanRecall(DateTimeOffset.UtcNow);Assert.Equal(4,Assert.Single(store.Jobs()).Recall!.PatientId);var preview=store.RecallPreview(DateTimeOffset.UtcNow);Assert.Contains(preview,r=>r.Candidate.PatientId==1&&r.Reason=="Sem autorização de mensagem");Assert.Contains(preview,r=>r.Candidate.PatientId==2&&r.Reason=="Fora da fila de recall da clínica");Assert.Contains(preview,r=>r.Candidate.PatientId==3&&r.Status=="blocked");}
    // Um PARAR só: o PARAR do CRM vira um registro na clínica (revoga a autorização lá), uma vez, sem mensagem.
    [Fact] public void TemplateParserAllowsOnlySupportedQuickReplies(){using var j=JsonDocument.Parse("""{"name":"confirmacao","language":"pt_BR","status":"APPROVED","structure":{"body":{"text":"Olá {{1}} {{2}} {{3}}"},"buttons":[{"type":"QUICK_REPLY","text":"Confirmar"},{"type":"QUICK_REPLY","text":"Remarcar"},{"type":"QUICK_REPLY","text":"Cancelar"}]}}""");var t=RichMessaging.ParseTemplate(j.RootElement);Assert.True(t.Supported);Assert.Equal(3,t.Buttons.Length);}
    [Fact] public void AutomationDoesNotClearWaitingAlertAndSimulatedMessagesAreNotBilled(){store.Receive([new("in","sender","5511999990001","Pessoa","Olá","TEXT",DateTimeOffset.UtcNow.AddMinutes(-20))]);using var data=JsonDocument.Parse(JsonSerializer.Serialize(store.Operations(DateTimeOffset.UtcNow)));Assert.Single(data.RootElement.GetProperty("waiting").EnumerateArray());Assert.Equal(JsonValueKind.Null,data.RootElement.GetProperty("estimate").ValueKind);}
    [Fact] public async Task WorkerSendsApprovedRecallOnceAndRecordsWithoutResending(){Configure();var clinic=new FakeClinic(Candidate());var sender=new FakeSender();var worker=new ClinicFlowWorker(store,clinic,sender,new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);await worker.Tick(default);Assert.Equal(1,sender.Count);Assert.Equal(1,clinic.Recorded);Assert.Equal("simulated",store.Jobs().Single(j=>j.Kind=="recall").State);Assert.Equal("done",store.Jobs().Single(j=>j.Kind=="recall-notice").State);Assert.Contains("PARAR",store.List().Single().Messages.Single().Text);}
    [Fact] public async Task WorkerRechecksClinicBlockBeforeProviderCall(){Configure();var clinic=new FakeClinic(Candidate()){BlockOnSecondRead=true};var sender=new FakeSender();var worker=new ClinicFlowWorker(store,clinic,sender,new RichMessaging(settings,new HttpClient()),NullLogger<ClinicFlowWorker>.Instance);await worker.Tick(default);Assert.Equal(0,sender.Count);Assert.Equal("blocked",store.Jobs().Single().State);}
    [Fact] public void DeliveryReceiptUpdatesAutomationAndCannotBeDowngraded(){Configure();Snapshot(Candidate());store.PlanRecall(DateTimeOffset.UtcNow);var job=store.TakeFlowJob(store.Jobs().Single().Id)!;store.ReserveFlowMessage(job,Prepared());store.FinishJob(job.Id,"uncertain","Timeout");store.Receipts([new(job.MessageId,"delivered")]);store.FinishJob(job.Id,"accepted","Aceito");Assert.Equal("delivered",store.Jobs().Single().State);store.Receipts([new(job.MessageId,"seen"),new(job.MessageId,"failed")]);Assert.Equal("seen",store.Jobs().Single().State);}
    sealed class FakeSender:IMessageSender{public int Count;public Task<SendResult> Send(Conversation c,Message m){Count++;return Task.FromResult(new SendResult("simulated"));}}
    sealed class FakeClinic(RecallCandidate candidate):IClinicConnector {
        public bool Configured=>true;public bool BlockOnSecondRead;int reads;public int Recorded;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>Task.FromResult(new ClinicSnapshot(DateTimeOffset.UtcNow,[],[]));
        public Task<ClinicDecisionResult> Decide(ClinicDecision c,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<RecallSnapshot> Recall(CancellationToken ct){reads++;return Task.FromResult(new RecallSnapshot(DateTimeOffset.UtcNow,[BlockOnSecondRead&&reads>=2?candidate with{BlockReason="Retorno já agendado"}:candidate]));}
        public Task<ClinicDecisionResult> RecordRecall(RecallNotice n,CancellationToken ct){Recorded++;return Task.FromResult(new ClinicDecisionResult("recorded","Registrado"));}
        public int OptOuts;public Task<ClinicDecisionResult> ConsentOptOut(ConsentOptOut n,CancellationToken ct){OptOuts++;return Task.FromResult(new ClinicDecisionResult("recorded","Autorização de mensagens revogada na clínica"));}
    }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
