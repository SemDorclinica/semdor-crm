using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed class RecallRule
{
    public string Kind {get;set;}="return";
    public bool Enabled {get;set;}
    public int Days {get;set;}=60;
}
public sealed class RecallConfig:WorkspaceItem
{
    public bool Enabled {get;set;}
    public string Sender {get;set;}="";
    public string TemplateName {get;set;}="";
    public string TemplateLanguage {get;set;}="pt_BR";
    public int CooldownDays {get;set;}=30;
    public int DailyLimit {get;set;}=20;
    public int StartHour {get;set;}=9;
    public int EndHour {get;set;}=18;
    public bool WeekdaysOnly {get;set;}=true;
    public RecallRule[] Rules {get;set;}=[new(){Kind="existing"},new(){Kind="return"},new(){Kind="bsv"},new(){Kind="acupuncture"}];
}
public sealed record RecallPreview(RecallCandidate Candidate,string Status,string Reason,string? ConversationId);
public sealed record RecallOptOut(DateTimeOffset At,string MessageId);

public sealed partial class Store
{
    public static readonly string[] RecallKinds=["existing","return","bsv","acupuncture"];
    static readonly TimeZoneInfo RecallZone=TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    public RecallConfig RecallConfig(){using var db=Open();return RecallConfig(db);}
    RecallConfig RecallConfig(SqliteConnection db)=>FlowRead<RecallConfig>(db,"recall","config")??new(){Id="main",Sender=settings.Inboxes.FirstOrDefault()?.Sender??""};
    public RecallSnapshot? RecallData(){using var db=Open();return FlowRead<RecallSnapshot>(db,"recall","snapshot");}
    public void SyncRecall(RecallSnapshot snapshot)=>Write(db=>{FlowPut(db,"recall","snapshot",snapshot);return true;});
    public RecallConfig SaveRecall(RecallConfig input,string actor,WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        if(input.Rules is null||input.Rules.Length!=4||!input.Rules.All(r=>r is not null&&RecallKinds.Contains(r.Kind)&&r.Days is >=1 and <=3650)||input.Rules.Select(r=>r.Kind).Distinct().Count()!=4
            ||input.CooldownDays is <1 or >365||input.DailyLimit is <1 or >500||input.StartHour is <0 or >23||input.EndHour<=input.StartHour||input.EndHour>24
            ||!settings.Inboxes.Any(i=>i.Sender==input.Sender)||!Regex.IsMatch(input.TemplateLanguage??"","^[a-z]{2}(_[A-Z]{2})?$")
            ||input.TemplateName is null||input.TemplateName.Length>100||input.Enabled&&(!input.Rules.Any(r=>r.Enabled)||!Regex.IsMatch(input.TemplateName,"^[a-z0-9_]+$")))
            throw new CrmException(400,"Confira as regras, modelo, número, intervalo, limite diário e horário de envio.");
        return Write(db=>{var old=RecallConfig(db);if(input.Version!=old.Version)throw new CrmException(409,"Outra pessoa alterou o recall. Atualize antes de salvar.");
            input.Id="main";input.Version++;input.UpdatedAt=DateTimeOffset.UtcNow;input.Audit=old.Audit;input.Audit.Add(new(input.UpdatedAt,actor,"Atualizou as regras de recall"));FlowPut(db,"recall","config",input);return input;});
    }
    public List<RecallPreview> RecallPreview(DateTimeOffset now){using var db=Open();return RecallPreview(db,now);}
    public List<RecallPreview> RecallForPhone(DateTimeOffset now,string phone){using var db=Open();return RecallPreview(db,now,phone);}
    List<RecallPreview> RecallPreview(SqliteConnection db,DateTimeOffset now,string? phone=null)
    {
        var config=RecallConfig(db);var snapshot=FlowRead<RecallSnapshot>(db,"recall","snapshot");
        if(snapshot is null)return [];
        var jobs=FlowJobs(db);var conversations=All(db);var result=new List<RecallPreview>();
        var today=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,RecallZone).DateTime);
        foreach(var candidate in snapshot.Candidates.Where(c=>phone is null||c.Phone==phone).OrderBy(c=>Array.IndexOf(RecallKinds,c.Kind)).ThenByDescending(c=>c.Days))
        {
            var rule=config.Rules.Single(r=>r.Kind==candidate.Kind);
            var prior=jobs.Where(j=>j.Kind=="recall"&&j.Recall?.PatientId==candidate.PatientId).OrderByDescending(j=>j.At).FirstOrDefault();
            var reason=candidate.BlockReason;
            var c=conversations.FirstOrDefault(c=>c.Contact==candidate.Phone&&c.Sender==config.Sender);
            if(reason==""&&!candidate.Consent)reason="Contato não autorizado";
            if(reason==""&&!Regex.IsMatch(candidate.Phone,"^[0-9]{10,15}$"))reason="Telefone inválido";
            if(reason==""&&FlowRead<RecallOptOut>(db,"recall-optout",candidate.Phone) is not null)reason="Paciente pediu para parar";
            if(reason==""&&!rule.Enabled)reason="Regra pausada";
            if(reason==""&&candidate.Days<rule.Days)reason="Ainda não atingiu o período";
            if(reason==""&&candidate.NextContact>today)reason="Próximo contato ainda não venceu";
            if(reason==""&&candidate.LastContact>now.AddDays(-config.CooldownDays))reason="Contato recente no sistema da clínica";
            if(reason==""&&jobs.Any(j=>j.Kind=="recall"&&j.State=="uncertain"&&(j.Recall?.PatientId==candidate.PatientId||j.Recall?.Phone==candidate.Phone)))reason="Envio incerto: conferir na Infobip";
            if(reason==""&&prior is not null&&(prior.State is "queued" or "processing" or "uncertain"||prior.At>now.AddDays(-config.CooldownDays)))reason=prior.State=="uncertain"?"Envio incerto: conferir na Infobip":"Recall já planejado ou contatado recentemente";
            if(reason==""&&prior?.RespondedAt is {} answered&&DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(answered,RecallZone).DateTime)>=candidate.Reference)reason="Paciente respondeu neste ciclo; equipe acompanha";
            if(reason==""&&c is {Closed:false}&&c.LastIncoming>now.AddHours(-24))reason="Paciente em conversa recente com a equipe";
            if(reason==""&&now-snapshot.SyncedAt>TimeSpan.FromMinutes(5))reason="Aguardando sincronização atualizada";
            if(reason==""&&!settings.Demo&&candidate.Phone!=settings.TestRecipient)reason="Piloto: destinatário não liberado";
            result.Add(new(candidate,reason.Length==0?"eligible":"blocked",reason.Length==0?"Pronto para a próxima janela de envio":reason,c?.Id));
        }
        return result;
    }
    public static bool RecallHours(RecallConfig c,DateTimeOffset now)
    {var local=TimeZoneInfo.ConvertTime(now,RecallZone);return local.Hour>=c.StartHour&&local.Hour<c.EndHour&&(!c.WeekdaysOnly||local.DayOfWeek is not(DayOfWeek.Saturday or DayOfWeek.Sunday));}
    public void PlanRecall(DateTimeOffset now)=>Write(db=>{
        var config=RecallConfig(db);if(!config.Enabled||!RecallHours(config,now))return false;
        var jobs=FlowJobs(db);var day=TimeZoneInfo.ConvertTime(now,RecallZone).Date;
        var remaining=config.DailyLimit-jobs.Count(j=>j.Kind=="recall"&&TimeZoneInfo.ConvertTime(j.At,RecallZone).Date==day);
        var phones=new HashSet<string>();
        foreach(var item in RecallPreview(db,now).Where(p=>p.Status=="eligible")) {
            if(remaining<=0)break;var a=item.Candidate;if(!phones.Add(a.Phone))continue;
            var c=All(db).FirstOrDefault(c=>c.Contact==a.Phone&&c.Sender==config.Sender)??new Conversation{Contact=a.Phone,Sender=config.Sender,Name=a.Name,Queue="Agendamento"};
            var job=new ClinicFlowJob{Kind="recall",ConversationId=c.Id,Recall=a,ConfigVersion=config.Version,At=now,Description="Recall programado · "+a.Modality};
            Save(db,c);FlowPut(db,"flowjob",job.Id,job);remaining--;
        }
        return true;
    });
    void ValidateRecallSend(SqliteConnection db,ClinicFlowJob job)
    {
        var config=RecallConfig(db);var now=DateTimeOffset.UtcNow;var a=job.Recall!;
        if(!config.Enabled||config.Version!=job.ConfigVersion||!RecallHours(config,now))throw new CrmException(409,"Recall pausado, alterado ou fora do horário permitido.");
        if(FlowRead<RecallOptOut>(db,"recall-optout",a.Phone) is not null)throw new CrmException(409,"Paciente pediu para parar as mensagens de recall.");
        var snapshot=FlowRead<RecallSnapshot>(db,"recall","snapshot");var latest=snapshot?.Candidates.FirstOrDefault(c=>c.Key==a.Key);
        if(snapshot is null||now-snapshot.SyncedAt>TimeSpan.FromMinutes(5)||latest is null||latest.Revision!=a.Revision||!latest.Consent||latest.BlockReason!=""
            ||latest.LastContact>now.AddDays(-config.CooldownDays))throw new CrmException(409,"O recall mudou na clínica. Confira a prévia atualizada.");
        var c=Read(db,job.ConversationId);
        if(c.LastIncoming>job.At)throw new CrmException(409,"Paciente enviou mensagem após o planejamento; equipe deve acompanhar.");
    }
    public void PlanRecallNotice(ClinicFlowJob job)=>Write(db=>{
        var notice=new ClinicFlowJob{Id="recall-notice-"+job.Id,Kind="recall-notice",ConversationId=job.ConversationId,Recall=job.Recall,
            RecallNotice=new(job.Id,job.Recall!.PatientId,job.Recall.CaseId,job.MessageId,Read(db,job.ConversationId).Messages.FirstOrDefault(m=>m.Id==job.MessageId)?.At??job.At),Description="Registrando envio no histórico da clínica"};
        if(FlowRead<ClinicFlowJob>(db,"flowjob",notice.Id) is null)FlowPut(db,"flowjob",notice.Id,notice);return true;
    });
    bool ApplyRecallResponse(SqliteConnection db,Conversation c,Incoming input)
    {
        if(input.Text.Trim().ToUpperInvariant() is "PARAR" or "SAIR" or "CANCELAR RECALL") {
            FlowPut(db,"recall-optout",c.Contact,new RecallOptOut(DateTimeOffset.UtcNow,input.Id));
            c.Audit.Add(new(DateTimeOffset.UtcNow,"Paciente","Pediu para suspender marketing e convites de retorno"));
            EnqueueText(db,c,"ack","Os convites de retorno e as mensagens de marketing foram suspensos neste canal. Nossa equipe continua disponível para atender você.");return true;
        }
        var job=FlowJobs(db).Where(j=>j.Kind=="recall"&&j.ConversationId==c.Id&&j.RespondedAt is null&&j.At<input.At&&j.At>DateTimeOffset.UtcNow.AddDays(-30)
            &&j.State is "accepted" or "delivered" or "seen" or "simulated" or "uncertain").OrderByDescending(j=>j.At).FirstOrDefault();
        if(job is null)return false;
        job.RespondedAt=input.At;FlowPut(db,"flowjob",job.Id,job);
        c.Closed=false;c.ClosedAt=null;c.Menu=null;if(c.AgentId is null)c.Queue="Agendamento";
        c.Audit.Add(new(DateTimeOffset.UtcNow,"Recall","Paciente respondeu ao recall; equipe deve acompanhar o retorno"));return true;
    }
}
