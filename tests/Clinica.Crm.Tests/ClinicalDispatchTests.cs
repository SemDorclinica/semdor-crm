using System.Net;
using System.Text;
using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
namespace Clinica.Crm.Tests;
public sealed class ClinicalDispatchTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "clinical-dispatch-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly FakeClinic clinic = new();
    readonly FakeSender sender = new();
    readonly ConfigurationManager config = new();
    readonly MediaStore media;
    readonly RichMessaging rich;
    public ClinicalDispatchTests() {
        Directory.CreateDirectory(dir);
        settings = new() { BaseUrl="https://test.api.infobip.com",ApiKey="fake",Database = Path.Combine(dir,"crm.db"), SendEnabled = true, AiSuspended = true, TestRecipient = "5511999990001",
            Inboxes = [new("5511000000001","Teste")], Agents = [new("ana","Ana")] };
        store = new(settings); config["CRM_CLINICAL_DISPATCH_ENABLED"] = "true"; config["CRM_PUBLIC_URL"] = "https://crm.example.test";
        media = new(settings, config, new EphemeralDataProtectionProvider(), new NoHttp()); rich = new(settings, new HttpClient(new Templates()));
    }
    ClinicalDispatchWorker Worker() => new(store, settings, clinic, sender, rich, media, config, NullLogger<ClinicalDispatchWorker>.Instance);
    ClinicDispatch Row(byte[]? pdf = null) => new(Guid.NewGuid().ToString("N"),1,"Paciente fictício","5511999990001","EntregaAoPaciente","operador","queued","Na fila",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1),"Segue documento fictício",pdf is null?null:"atestado.pdf",pdf);
    void Incoming() => store.Receive([new("inbound",settings.Inboxes[0].Sender,settings.TestRecipient,"Paciente fictício","Olá","TEXT",DateTimeOffset.UtcNow)]);
    [Fact] public async Task DirectPdfPreservesBytesSendsOnceAndReconcilesDeliveryReceipt() {
        Incoming(); var pdf = Encoding.UTF8.GetBytes("%PDF-1.7\noriginal fictício\n%%EOF"); clinic.Rows.Add(Row(pdf)); var worker = Worker();
        await worker.Tick(default); await worker.Tick(default);
        Assert.Equal(1,sender.Calls); Assert.Equal("DOCUMENT",sender.Last!.Type); Assert.Equal(pdf,File.ReadAllBytes(media.FilePath(sender.Last.AttachmentId!)));
        Assert.Equal("accepted",clinic.Reports.Last().Status); Assert.Empty(store.AiRuns());
        store.Receipts([new(sender.Last.Id,"delivered")]); await worker.Tick(default);
        Assert.Equal("delivered",clinic.Reports.Last().Status); Assert.Equal(1,sender.Calls);
    }
    [Fact] public async Task ClosedWindowWithoutTemplateDoesNotCallProvider() {
        clinic.Rows.Add(Row(Encoding.UTF8.GetBytes("%PDF-1.7\n%%EOF"))); var worker=Worker(); await worker.Tick(default); await worker.Tick(default);
        Assert.Equal(0,sender.Calls); Assert.Empty(clinic.Reports); Assert.Equal("waiting", Assert.Single(store.ClinicalDispatches()).State);
    }
    [Fact] public async Task ApprovedDocumentTemplateAllowsPdfOutsideWindow() {
        config["CRM_CLINICAL_DOCUMENT_TEMPLATE"]="clinical_document"; clinic.Rows.Add(Row(Encoding.UTF8.GetBytes("%PDF-1.7\n%%EOF")));
        await Worker().Tick(default); Assert.Equal(1,sender.Calls); Assert.True(sender.Last!.TemplateDocument);
        Assert.Equal("TEMPLATE",sender.Last.Type); Assert.Equal("clinical_document",sender.Last.Template!.Name); Assert.NotNull(sender.Last.AttachmentId);
    }
    [Fact] public async Task ApprovedTextTemplateSendsTheExactRequestedContentOutsideTheWindow() {
        config["CRM_CLINICAL_TEMPLATES:AgendaViewModel_TEMPLATE"]="other,session_confirm";
        clinic.Rows.Add(Row() with { Source="AgendaViewModel", Text="Olá Paciente, confirme sua consulta em amanhã." });
        await Worker().Tick(default);Assert.Equal(1,sender.Calls);Assert.Equal("session_confirm",sender.Last!.Template!.Name);
        Assert.Equal(new[]{"Paciente","amanhã"},sender.Last.Template.Parameters);Assert.False(sender.Last.TemplateDocument);
    }
    [Fact] public async Task ConfigurationCanBeFixedWithoutRequeuingOrDuplicatingTheAttachment() {
        clinic.Rows.Add(Row(Encoding.UTF8.GetBytes("%PDF-1.7\n%%EOF"))); var worker=Worker();
        await worker.Tick(default); var saved=store.ClinicalAttachment(clinic.Rows[0].Id);
        config["CRM_CLINICAL_DOCUMENT_TEMPLATE"]="clinical_document"; await worker.Tick(default); await worker.Tick(default);
        Assert.Equal(1,sender.Calls); Assert.Equal(saved,sender.Last!.AttachmentId); Assert.Equal("accepted",clinic.Reports.Last().Status);
    }
    [Theory]
    [InlineData("Olá {{1}}, confirme sua consulta em {{2}}.","Olá Ana, confirme sua consulta em amanhã.",true)]
    [InlineData("Olá {{1}}, confirme sua consulta em {{2}}.","Envie dinheiro agora",false)]
    [InlineData("{{1}}","Mensagem arbitrária",false)]
    public void OnlyMatchingSpecificApprovedTextIsParameterized(string approved,string requested,bool allowed) {
        var t=new WhatsAppTemplate("test","pt_BR","APPROVED",approved,approved.Contains("{{2}}")?2:1,true,"");
        if(allowed) Assert.Equal(new[]{"Ana","amanhã"},ClinicalDispatchWorker.MatchParameters(t,requested));
        else Assert.Throws<CrmException>(()=>ClinicalDispatchWorker.MatchParameters(t,requested));
    }
    [Fact] public void PollingIsSpacedByStateAndBacksOffOnFailure() {
        Assert.Equal(TimeSpan.FromMinutes(1), ClinicalDispatchWorker.ProximaEspera(true, 0));
        Assert.Equal(TimeSpan.FromMinutes(10), ClinicalDispatchWorker.ProximaEspera(false, 0));
        Assert.Equal(TimeSpan.FromMinutes(2), ClinicalDispatchWorker.ProximaEspera(true, 1));
        Assert.Equal(TimeSpan.FromMinutes(8), ClinicalDispatchWorker.ProximaEspera(true, 3));
        Assert.Equal(TimeSpan.FromMinutes(15), ClinicalDispatchWorker.ProximaEspera(true, 50));
        Assert.Equal(TimeSpan.FromMinutes(15), ClinicalDispatchWorker.ProximaEspera(false, 1));
    }
    [Fact] public async Task PausedProcessingStillListsRequestsWithoutClaimingOrSending() {
        config["CRM_CLINICAL_DISPATCH_ENABLED"]="false";clinic.Rows.Add(Row());await Worker().Tick(default);
        Assert.Equal("queued",Assert.Single(store.ClinicalDispatches()).State);Assert.Equal(0,clinic.Claims);Assert.Equal(0,sender.Calls);
    }
    [Fact] public async Task UncertainSubmissionIsNeverAutomaticallyRepeatedEvenAfterRestart() {
        Incoming(); sender.Result=new("uncertain","Falha após submissão"); clinic.Rows.Add(Row());
        await Worker().Tick(default); var restarted = new Store(settings);
        var worker=new ClinicalDispatchWorker(restarted,settings,clinic,sender,rich,media,config,NullLogger<ClinicalDispatchWorker>.Instance);
        await worker.Tick(default); await worker.Tick(default); Assert.Equal(1,sender.Calls); Assert.Equal("uncertain",clinic.Reports.Last().Status);
    }
    [Fact] public async Task LostClinicalAcknowledgementDoesNotRepeatProviderSubmission() {
        Incoming(); clinic.Rows.Add(Row()); await Worker().Tick(default); clinic.FailReport=true;
        await Assert.ThrowsAsync<HttpRequestException>(()=>Worker().Tick(default)); clinic.FailReport=false;
        await Worker().Tick(default); Assert.Equal(1,sender.Calls);
    }
    [Fact] public async Task FeatureOffNeverClaimsOrSends() { config["CRM_CLINICAL_DISPATCH_ENABLED"]="false";clinic.Rows.Add(Row());await Worker().Tick(default);Assert.Equal(0,clinic.Claims);Assert.Equal(0,sender.Calls); }
    [Fact] public async Task PilotRecipientRestrictionBlocksOtherPatient() { clinic.Rows.Add(Row() with { Phone="5511999990002" });await Worker().Tick(default);Assert.Equal(0,sender.Calls);Assert.Empty(store.List()); }
    [Fact] public void InterruptedEmailReservationBecomesUncertainWithoutAutomaticResend() {
        var row=Row() with { Channel="email",Email="person@example.test",Subject="Teste" };
        Assert.True(store.ReserveClinicalEmail(row)); Assert.False(store.ReserveClinicalEmail(row));
        var restart=new Store(settings); Assert.Equal("uncertain",Assert.Single(restart.ClinicalDispatches()).State); Assert.False(restart.ReserveClinicalEmail(row));
    }
    [Fact] public async Task DocumentTemplatePayloadContainsOriginalFileUrlAndFilename() {
        var capture=new Capture();var provider=new InfobipSender(new() { SendEnabled=true,Production=true,BaseUrl="https://test.api.infobip.com",ApiKey="fake",Inboxes=settings.Inboxes },new HttpClient(capture));
        var id=Guid.NewGuid().ToString("D"); var response=await provider.Send(new(){Sender=settings.Inboxes[0].Sender,Contact=settings.TestRecipient}, new(){Id=id,Type="TEMPLATE",Template=new("clinical_document","pt_BR",["Paciente"]),TemplateDocument=true,AttachmentId="file",MediaUrl="https://crm.example.test/file-token",FileName="atestado.pdf"});
        Assert.Equal("accepted",response.Status); var header=capture.Body.GetProperty("messages")[0].GetProperty("content").GetProperty("templateData").GetProperty("header");
        Assert.Equal("DOCUMENT",header.GetProperty("type").GetString());Assert.Equal("atestado.pdf",header.GetProperty("filename").GetString());Assert.Equal("https://crm.example.test/file-token",header.GetProperty("mediaUrl").GetString());
    }
    [Fact] public async Task LostFinalPermissionNeverCallsProviderOrRetriesAfterRestart() {
        Incoming();clinic.Rows.Add(Row());clinic.LosePermit=true;await Worker().Tick(default);
        clinic.LosePermit=false;var restart=new Store(settings);var worker=new ClinicalDispatchWorker(restart,settings,clinic,sender,rich,media,config,NullLogger<ClinicalDispatchWorker>.Instance);
        await worker.Tick(default);await worker.Tick(default);Assert.Equal(0,sender.Calls);Assert.Equal(1,clinic.Permits);Assert.Equal("uncertain",clinic.Reports.Last().Status);
    }
    [Fact] public async Task ChangedSourceAtFinalPermissionNeverCallsProvider() {
        Incoming();clinic.Rows.Add(Row());clinic.DenyPermit=true;await Worker().Tick(default);await Worker().Tick(default);
        Assert.Equal(0,sender.Calls);Assert.Equal("blocked",clinic.Reports.Last().Status);
    }
    // Documento da clínica fora da janela de 24 h pela API OFICIAL da Meta (out/2026): o modelo
    // aprovado semdor_documento (UTILITY, cabeçalho DOCUMENT, 1 parâmetro = primeiro nome) é
    // achado na lista da Meta e o envelope leva o PDF no cabeçalho e o nome no corpo.
    [Fact] public async Task MetaDocumentTemplateSemdorDocumentoCarriesPdfAndFirstName() {
        config["CRM_CLINICAL_DOCUMENT_TEMPLATE"]="semdor_documento";
        var meta=new Settings{Inboxes=settings.Inboxes,Meta=new MetaCloudOptions(true,"token-de-teste","1098765432101",settings.Inboxes[0].Sender,"verificacao-com-24-ou-mais-chars","segredo","v21.0"){WabaId="123456"}};
        var richMeta=new RichMessaging(meta,new HttpClient(new MetaTemplates()));
        var pdf=Encoding.UTF8.GetBytes("%PDF-1.7\nfictício\n%%EOF");clinic.Rows.Add(Row(pdf) with { Source="DocumentoClinico" });
        await new ClinicalDispatchWorker(store,settings,clinic,sender,richMeta,media,config,NullLogger<ClinicalDispatchWorker>.Instance).Tick(default);
        Assert.Equal(1,sender.Calls);var m=sender.Last!;
        Assert.Equal("TEMPLATE",m.Type);Assert.True(m.TemplateDocument);Assert.Equal("semdor_documento",m.Template!.Name);
        Assert.Equal(new[]{"Paciente"},m.Template.Parameters);Assert.Equal(pdf,File.ReadAllBytes(media.FilePath(m.AttachmentId!)));
        var corpo=JsonSerializer.SerializeToElement(MetaWebhooks.Corpo(new Conversation{Contact=settings.TestRecipient},m));
        var componentes=corpo.GetProperty("template").GetProperty("components");
        var doc=componentes[0].GetProperty("parameters")[0].GetProperty("document");
        Assert.Equal(m.MediaUrl,doc.GetProperty("link").GetString());Assert.Equal("atestado.pdf",doc.GetProperty("filename").GetString());
        Assert.Equal("Paciente",componentes[1].GetProperty("parameters")[0].GetProperty("text").GetString());
    }
    sealed class MetaTemplates:HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"data":[{"name":"semdor_documento","language":"pt_BR","status":"APPROVED","category":"UTILITY","components":[{"type":"HEADER","format":"DOCUMENT"},{"type":"BODY","text":"Olá, {{1}}! Segue o documento que a Clínica SemDor preparou para você. Se tiver qualquer dúvida, é só responder esta mensagem."}]}]}""")}); }
    sealed class NoHttp:IHttpClientFactory { public HttpClient CreateClient(string n)=>throw new Exception("No network"); }
    sealed class FakeSender:IMessageSender { public int Calls;public Message? Last;public SendResult Result=new("accepted");public Task<SendResult> Send(Conversation c,Message m){Calls++;Last=m;return Task.FromResult(Result);} }
    sealed class FakeClinic:IClinicConnector {
        public bool Configured=>true; public int Claims;public bool FailReport;public bool LosePermit;public bool DenyPermit;public int Permits;public List<ClinicDispatch> Rows=[];public List<ClinicDispatchReport> Reports=[];
        public Task<ClinicDispatch[]> Dispatches(string consumer,CancellationToken ct)=>Task.FromResult(Rows.ToArray());
        public Task<ClinicDispatch> ClaimDispatch(string id,string consumer,CancellationToken ct){Claims++;return Task.FromResult(Rows.Single(x=>x.Id==id) with {State="processing"});}
        public Task<ClinicDispatchPermit> SubmitDispatch(string id,string consumer,CancellationToken ct){Permits++;if(LosePermit)throw new HttpRequestException();return Task.FromResult(new ClinicDispatchPermit(!DenyPermit,DenyPermit?"blocked":"sending",DenyPermit?"Origem alterada":"Autorizado"));}
        public Task<ClinicDecisionResult> ReportDispatch(string id,ClinicDispatchReport report,CancellationToken ct){if(FailReport)throw new HttpRequestException();Reports.Add(report);Rows.RemoveAll(x=>x.Id==id);return Task.FromResult(new ClinicDecisionResult(report.Status,report.Detail));}
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>throw new NotImplementedException();public Task<ClinicDecisionResult> Decide(ClinicDecision d,CancellationToken ct)=>throw new NotImplementedException();
    }
    sealed class Templates:HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"templates":[{"name":"clinical_document","language":"pt_BR","status":"APPROVED","category":"UTILITY","structure":{"body":{"text":"Olá {{1}}, segue seu documento."},"header":{"format":"DOCUMENT"}}},{"name":"session_confirm","language":"pt_BR","status":"APPROVED","category":"UTILITY","structure":{"body":{"text":"Olá {{1}}, confirme sua consulta em {{2}}."}}}]}""")}); }
    sealed class Capture:HttpMessageHandler { public JsonElement Body;protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){Body=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct)).RootElement;return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{messages=new[]{new{messageId=Body.GetProperty("messages")[0].GetProperty("messageId").GetString(),status=new{groupName="PENDING"}}}}))};} }
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
}
