using Clinica.Crm.Contracts;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public interface IClinicConnector
{
    bool Configured { get; }
    Task<ClinicSnapshot> Snapshot(CancellationToken ct);
    Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct);
}
public sealed class ClinicConnector(IConfiguration configuration,HttpClient http) : IClinicConnector
{
    public bool Configured => Uri.TryCreate(configuration["CRM_CLINIC_URL"],UriKind.Absolute,out var u)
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
    public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>Send<ClinicSnapshot>("/crm/snapshot",null,ct);
    public Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/decision",command,ct);
}

public sealed class ClinicFlowWorker(Store store,IClinicConnector clinic,IMessageSender sender,RichMessaging rich,ILogger<ClinicFlowWorker> logger) : BackgroundService
{
    public DateTimeOffset? LastSync {get;private set;}
    public string ConnectionStatus {get;private set;}="Aguardando conexão com a agenda";
    readonly SemaphoreSlim gate=new(1,1);
    public async Task Sync(CancellationToken ct)
    {
        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);LastSync=DateTimeOffset.UtcNow;ConnectionStatus="Agenda sincronizada";
    }
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        store.RecoverFlowJobs();
        while(!ct.IsCancellationRequested)
        {
            try {await Tick(ct);} catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
            catch(Exception){ConnectionStatus="Falha na conexão; verifique a agenda antes de agir";logger.LogWarning("Rotina da agenda interrompida; dados e credenciais omitidos.");}
            try {await Task.Delay(TimeSpan.FromSeconds(15),ct);}catch(OperationCanceledException){break;}
        }
    }
    public async Task Tick(CancellationToken ct)
    {
        if(!await gate.WaitAsync(0,ct))return;
        try
        {
            if(clinic.Configured && (LastSync is null||DateTimeOffset.UtcNow-LastSync>TimeSpan.FromMinutes(1)))
                try {await Sync(ct);} catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){ConnectionStatus="Agenda indisponível; lembretes aguardam sincronização";}
            store.PlanReminders(DateTimeOffset.UtcNow);
            foreach(var pending in store.Jobs().Where(j=>j.State=="queued").OrderBy(j=>j.At).Take(50))
            {
                var job=store.TakeFlowJob(pending.Id);if(job is null)continue;
                try
                {
                    if(job.Kind is "decision" or "notice")
                    {
                        if(!clinic.Configured)throw new CrmException(409,"Conecte a agenda para processar a resposta do paciente.");
                        var result=await clinic.Decide(job.Decision!,ct);
                        if(job.Kind=="decision")store.DecisionApplied(job,result);else store.FinishJob(job.Id,"done","Envio registrado na confirmação da clínica");
                        LastSync=null;continue;
                    }
                    Message message=new(){Text=job.Text};
                    if(job.Kind=="reminder")
                    {
                        // Re-read the source before sending: moved/cancelled appointments invalidate the old reminder.
                        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);
                        var ap=snapshot.Appointments.FirstOrDefault(a=>a.Id==job.Appointment!.Id);
                        if(ap is null||ap.Status!="scheduled"||ap.Revision!=job.Appointment!.Revision||ap.StartsAt<=DateTimeOffset.UtcNow||ap.Confirmation!="pending")
                        {store.FinishJob(job.Id,"skipped","Horário alterado, já respondido ou cancelado na clínica");continue;}
                        var config=store.FlowConfig();var c=store.Get(job.ConversationId);
                        var template=(await rich.Templates(c.Sender)).FirstOrDefault(t=>t.Name==config.TemplateName&&t.Language==config.TemplateLanguage&&t.Supported&&t.Parameters==3);
                        if(template is null)throw new CrmException(409,"O lembrete exige modelo aprovado de texto, com 3 parâmetros: nome, horário e instruções de resposta.");
                        // The full instructions occupy the last placeholder; numeric menu choices never cancel appointments.
                        var local=TimeZoneInfo.ConvertTime(ap.StartsAt,TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
                        string[] values=[ap.Name.Split(' ')[0],local.ToString("dd/MM/yyyy 'às' HH:mm"),$"Responda CONFIRMAR {job.Token} para confirmar ou CANCELAR {job.Token} para cancelar este horário."];
                        if(values.Any(v=>v.Length>500||v.Contains('\n')||v.Contains('\r')))throw new CrmException(409,"Confira os dados do agendamento antes de enviar o lembrete.");
                        message=new(){Type="TEMPLATE",Template=new(template.Name,template.Language,values),Text=Regex.Replace(template.Text,@"\{\{(\d+)\}\}",m=>values[int.Parse(m.Groups[1].Value)-1])};
                    }
                    var reservation=store.ReserveFlowMessage(job,message);var resultSend=await sender.Send(reservation.Conversation,reservation.Message);
                    store.Complete(job.ConversationId,job.MessageId,resultSend);store.FinishJob(job.Id,resultSend.Status,resultSend.Error??"Mensagem "+resultSend.Status);
                    if(job.Kind=="reminder"&&resultSend.Status is "accepted" or "delivered" or "seen" or "simulated")store.PlanSentNotice(job);
                }
                catch(CrmException ex){store.FinishJob(job.Id,"blocked",ex.Message);}
                catch(Exception)
                {store.FinishJob(job.Id,"uncertain","Resultado não confirmado. Confira a agenda ou a Infobip antes de reenviar.");}
            }
        }
        finally{gate.Release();}
    }
}
