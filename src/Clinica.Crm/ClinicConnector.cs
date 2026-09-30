using Clinica.Crm.Contracts;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public interface IClinicConnector
{
    bool Configured { get; }
    Task<ClinicSnapshot> Snapshot(CancellationToken ct);
    Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct);
    Task<RecallSnapshot> Recall(CancellationToken ct)=>Task.FromException<RecallSnapshot>(new CrmException(409,"Atualize a integração para consultar recall."));
    Task<ClinicDecisionResult> RecordRecall(RecallNotice notice,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a integração para registrar recall."));
}
public sealed class ClinicConnector(IConfiguration configuration,HttpClient http) : IClinicConnector
{
    public bool Configured => HasConfiguration(configuration);
    public static bool HasConfiguration(IConfiguration configuration) => Uri.TryCreate(configuration["CRM_CLINIC_URL"],UriKind.Absolute,out var u)
        && (u.Scheme=="https" || u.Scheme=="http" && u.IsLoopback) && u.UserInfo=="" && u.Query=="" && u.Fragment==""
        && (configuration["CRM_CLINIC_KEY"]?.Length??0)>=32;
    async Task<T> Send<T>(string path,object? body,CancellationToken ct)
    {
        if(!Configured)throw new CrmException(409,"A conexão com a agenda ainda não foi configurada.");
        using var req=new HttpRequestMessage(body is null?HttpMethod.Get:HttpMethod.Post,configuration["CRM_CLINIC_URL"]!.TrimEnd('/')+path);
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",configuration["CRM_CLINIC_KEY"]);
        if(body is not null)req.Content=JsonContent.Create(body);
        using var res=await http.SendAsync(req,ct);
        if(!res.IsSuccessStatusCode)throw new CrmException((int)res.StatusCode==409?409:502,(int)res.StatusCode==409?"A agenda mudou. A recepção precisa conferir este pedido.":"Não foi possível consultar ou atualizar a agenda da clínica.");
        return await res.Content.ReadFromJsonAsync<T>(cancellationToken:ct)??throw new CrmException(502,"Resposta inválida da agenda.");
    }
    public Task<RecallSnapshot> Recall(CancellationToken ct)=>Send<RecallSnapshot>("/crm/recall",null,ct);
    public Task<ClinicDecisionResult> RecordRecall(RecallNotice notice,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/recall/notice",notice,ct);
    public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>Send<ClinicSnapshot>("/crm/snapshot",null,ct);
    public Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/decision",command,ct);
}

public sealed class ClinicFlowWorker(Store store,IClinicConnector clinic,IMessageSender sender,RichMessaging rich,ILogger<ClinicFlowWorker> logger, OperationPulse? pulse = null) : BackgroundService
{
    public DateTimeOffset? LastSync {get;private set;}
    public string ConnectionStatus {get;private set;}="Aguardando conexão com a agenda";
    DateTimeOffset? lastRecallAttempt;
    public DateTimeOffset? LastRecallSync {get;private set;}
    public string RecallStatus {get;private set;}="Aguardando sincronização do recall";
    public async Task SyncRecall(CancellationToken ct) { lastRecallAttempt=DateTimeOffset.UtcNow;var snapshot=await clinic.Recall(ct);store.SyncRecall(snapshot);LastRecallSync=DateTimeOffset.UtcNow;RecallStatus="Recall sincronizado com a clínica"; }
    readonly SemaphoreSlim gate=new(1,1);
    public async Task Sync(CancellationToken ct)
    {
        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);LastSync=DateTimeOffset.UtcNow;ConnectionStatus="Agenda sincronizada";
    }
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try {
            store.RecoverFlowJobs();
            while(!ct.IsCancellationRequested) {
                try {await (pulse is null ? Tick(ct, false) : pulse.Observe(WorkerRoutine.Clinic, () => Tick(ct, false), ct));}
                catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                catch(Exception){ConnectionStatus="Falha na conexão; verifique a agenda antes de agir";logger.LogWarning("Rotina da agenda interrompida; dados e credenciais omitidos.");}
                try {await Task.Delay(TimeSpan.FromSeconds(15),ct);}catch(OperationCanceledException){break;}
            }
        } finally { pulse?.Stop(WorkerRoutine.Clinic); }
    }
    public async Task Tick(CancellationToken ct, bool includeReception = true)
    {
        if(!await gate.WaitAsync(0,ct))return;
        try
        {
            if(clinic.Configured && (LastSync is null||DateTimeOffset.UtcNow-LastSync>TimeSpan.FromMinutes(1)))
                try {await Sync(ct);} catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){ConnectionStatus="Agenda indisponível; lembretes aguardam sincronização";}
            if(clinic.Configured && (lastRecallAttempt is null||DateTimeOffset.UtcNow-lastRecallAttempt>TimeSpan.FromMinutes(2)))
                try {await SyncRecall(ct);}catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){RecallStatus="Recall indisponível; envios aguardam sincronização";}
            // Recover missing clinic acknowledgements from persisted successful sends or delivery receipts.
            // This only registers history; it never re-submits a WhatsApp message.
            foreach(var sent in store.Jobs().Where(j=>j.Kind is "recall" or "reminder" && j.State is "accepted" or "delivered" or "seen" or "simulated"))
                if(sent.Kind=="recall")store.PlanRecallNotice(sent);else store.PlanSentNotice(sent);
            store.PlanReminders(DateTimeOffset.UtcNow);
            store.PlanRecall(DateTimeOffset.UtcNow);
            foreach(var pending in store.Jobs().Where(j=>j.State=="queued" && (includeReception || !ReceptionFlowWorker.Handles(j.Kind))).OrderBy(j=>j.At).Take(50))
            {
                var job=store.TakeFlowJob(pending.Id);if(job is null)continue;
                try
                {
                    if(job.Kind=="recall-notice") {
                        await clinic.RecordRecall(job.RecallNotice!,ct);store.FinishJob(job.Id,"done","Envio de recall registrado no sistema da clínica");LastRecallSync=null;continue;
                    }
                    if(job.Kind is "decision" or "notice")
                    {
                        if(!clinic.Configured)throw new CrmException(409,"Conecte a agenda para processar a resposta do paciente.");
                        var result=await clinic.Decide(job.Decision!,ct);
                        if(job.Kind=="decision")store.DecisionApplied(job,result);else store.FinishJob(job.Id,"done","Envio registrado na confirmação da clínica");
                        LastSync=null;continue;
                    }
                    Message message=new(){Text=job.Text,Interactive=job.Interactive,Type=job.Interactive is null?"TEXT":"INTERACTIVE"};
                    if(job.Kind=="recall") {
                        await SyncRecall(ct);
                        var config=store.RecallConfig();var c=store.Get(job.ConversationId);
                        var template=(await rich.Templates(c.Sender)).FirstOrDefault(t=>t.Name==config.TemplateName&&t.Language==config.TemplateLanguage&&t.Supported&&t.Parameters==1&&t.Buttons.Length==0);
                        if(template is null)throw new CrmException(409,"Recall exige modelo aprovado com um parâmetro: primeiro nome. Inclua a opção PARAR no texto aprovado.");
                        if(!template.Text.Contains("PARAR",StringComparison.OrdinalIgnoreCase))throw new CrmException(409,"O modelo de recall precisa informar a opção PARAR.");
                        var name=job.Recall!.Name.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"Olá";
                        if(name.Length>100||name.Contains('\n')||name.Contains('\r'))throw new CrmException(409,"Nome inválido para o modelo.");
                        message=new(){Type="TEMPLATE",Template=new(template.Name,template.Language,[name]),Text=template.Text.Replace("{{1}}",name)};
                    }
                    if(job.Kind=="reminder")
                    {
                        // Re-read the source before sending: moved/cancelled appointments invalidate the old reminder.
                        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);
                        var ap=snapshot.Appointments.FirstOrDefault(a=>a.Id==job.Appointment!.Id);
                        if(ap is null||ap.Status!="scheduled"||ap.Revision!=job.Appointment!.Revision||ap.StartsAt<=DateTimeOffset.UtcNow||ap.Confirmation!="pending")
                        {store.FinishJob(job.Id,"skipped","Horário alterado, já respondido ou cancelado na clínica");continue;}
                        var config=store.FlowConfig();var c=store.Get(job.ConversationId);
                        var template=(await rich.Templates(c.Sender)).FirstOrDefault(t=>t.Name==config.TemplateName&&t.Language==config.TemplateLanguage&&t.Supported&&(t.Parameters==3||t.Parameters==2&&t.Buttons.SequenceEqual(new[]{"Confirmar","Remarcar","Cancelar"},StringComparer.OrdinalIgnoreCase)));
                        if(template is null)throw new CrmException(409,"Use um modelo aprovado: nome e horário com os três botões; ou nome, horário e instruções no modelo por texto.");
                        if(template.Buttons.Length>0&&!template.Buttons.SequenceEqual(new[]{"Confirmar","Remarcar","Cancelar"},StringComparer.OrdinalIgnoreCase))throw new CrmException(409,"Use os botões Confirmar, Remarcar e Cancelar, nessa ordem.");
                        // The full instructions occupy the last placeholder; numeric menu choices never cancel appointments.
                        var local=TimeZoneInfo.ConvertTime(ap.StartsAt,TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
                        string[] values=[ap.Name.Split(' ')[0],local.ToString("dd/MM/yyyy 'às' HH:mm"),$"Responda CONFIRMAR {job.Token}, REMARCAR {job.Token} ou CANCELAR {job.Token}. Remarcações serão atendidas pela equipe."];
                        if(template.Parameters==2)values=values[..2];
                        if(values.Any(v=>v.Length>500||v.Contains('\n')||v.Contains('\r')))throw new CrmException(409,"Confira os dados do agendamento antes de enviar o lembrete.");
                        message=new(){Type="TEMPLATE",Template=new(template.Name,template.Language,values,template.Buttons.Length==0?null:[$"CONFIRMAR {job.Token}",$"REMARCAR {job.Token}",$"CANCELAR {job.Token}"]),Text=Regex.Replace(template.Text,@"\{\{(\d+)\}\}",m=>values[int.Parse(m.Groups[1].Value)-1])};
                    }
                    var reservation=store.ReserveFlowMessage(job,message);var resultSend=await sender.Send(reservation.Conversation,reservation.Message);
                    store.Complete(job.ConversationId,job.MessageId,resultSend);store.FinishJob(job.Id,resultSend.Status,resultSend.Error??"Mensagem "+resultSend.Status);
                    if(job.Kind=="ai-reply"&&resultSend.Status is "failed" or "uncertain")store.AiDeliveryFailed(job);
                    if(job.Kind=="reminder"&&resultSend.Status is "accepted" or "delivered" or "seen" or "simulated")store.PlanSentNotice(job);
                    if(job.Kind=="recall"&&resultSend.Status is "accepted" or "delivered" or "seen" or "simulated")store.PlanRecallNotice(job);
                }
                catch(CrmException ex){store.FinishJob(job.Id,"blocked",ex.Message);if(job.Kind=="ai-reply")store.AiDeliveryFailed(job);}
                catch(Exception)
                {store.FinishJob(job.Id,"uncertain","Resultado não confirmado. Confira a agenda ou a Infobip antes de reenviar.");if(job.Kind=="ai-reply")store.AiDeliveryFailed(job);}
            }
        }
        finally{gate.Release();}
    }
}
