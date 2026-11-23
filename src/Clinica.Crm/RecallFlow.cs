using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

// Fase 3 Recepção×CRM (out/2026): o recall do CRM convida SÓ quem está na fila de recall da
// clínica e só quem tem autorização de mensagem vigente lá; os DIAS sem vir são os do Gerente
// (RecallSnapshot.InactivityDays). Aqui ficam o canal, o modelo, a janela de horário, o limite
// diário e o intervalo — as "regras por tipo" com dias próprios (RecallRule) saíram.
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
    // "whatsapp", "sms" or "whatsapp-sms" (WhatsApp first; SMS when the WhatsApp template is
    // unavailable or the provider refuses the message). The opt-out PARAR is shared.
    public string Channel {get;set;}="whatsapp";
    public string SmsText {get;set;}=DefaultSmsText;
    public const string DefaultSmsText="Ola {nome}, sentimos sua falta na Clinica SemDor! Quer agendar seu retorno? Responda aqui ou envie LIGAR. Para nao receber mais, responda PARAR.";
}
public sealed record RecallPreview(RecallCandidate Candidate,string Status,string Reason,string? ConversationId);
public sealed record RecallOptOut(DateTimeOffset At,string MessageId);

public sealed partial class Store
{
    static readonly TimeZoneInfo RecallZone=TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    public RecallConfig RecallConfig(){using var db=Open();return RecallConfig(db);}
    static string RecallSender(RecallConfig c)=>c.Channel=="sms"?SmsChannel.Sender:c.Sender;
    RecallConfig RecallConfig(SqliteConnection db)=>FlowRead<RecallConfig>(db,"recall","config")??new(){Id="main",Sender=settings.Inboxes.FirstOrDefault()?.Sender??""};
    public RecallSnapshot? RecallData(){using var db=Open();return FlowRead<RecallSnapshot>(db,"recall","snapshot");}
    public void SyncRecall(RecallSnapshot snapshot)=>Write(db=>{FlowPut(db,"recall","snapshot",snapshot);return true;});
    public RecallConfig SaveRecall(RecallConfig input,string actor,WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        if(input.CooldownDays is <1 or >365||input.DailyLimit is <1 or >500||input.StartHour is <0 or >23||input.EndHour<=input.StartHour||input.EndHour>24
            ||input.Channel is not ("whatsapp" or "sms" or "whatsapp-sms")
            ||input.Channel!="sms"&&!settings.Inboxes.Any(i=>i.Sender==input.Sender)||!Regex.IsMatch(input.TemplateLanguage??"","^[a-z]{2}(_[A-Z]{2})?$")
            ||input.TemplateName is null||input.TemplateName.Length>100||input.Enabled&&input.Channel!="sms"&&!Regex.IsMatch(input.TemplateName,"^[a-z0-9_]+$"))
            throw new CrmException(400,"Confira canal, modelo, número, intervalo, limite diário e horário de envio.");
        if(input.Channel=="sms")input.Sender=settings.Inboxes.FirstOrDefault()?.Sender??input.Sender;
        input.SmsText=(input.SmsText??"").Trim();
        if(input.Channel!="whatsapp") {
            if(!settings.Sms.Enabled)throw new CrmException(409,"Configure o canal de SMS antes de usar o recall por SMS.");
            if(!input.SmsText.Contains("{nome}")||!input.SmsText.Contains("PARAR",StringComparison.OrdinalIgnoreCase))throw new CrmException(400,"O texto do SMS precisa ter {nome} e informar a opção PARAR.");
            var sample=SmsChannel.ToGsm(input.SmsText.Replace("{nome}","Maria Eduarda"));
            if(SmsChannel.Segments(sample)>2)throw new CrmException(400,$"O SMS de recall ficou com {SmsChannel.Segments(sample)} partes. Encurte para no máximo 2 (306 caracteres sem acento); o ideal é 1 (160).");
            // "{" and "}" are not basic GSM: convert around the placeholder, never through it.
            input.SmsText=string.Join("{nome}",input.SmsText.Split("{nome}").Select(SmsChannel.ToGsm));
        }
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
        foreach(var candidate in snapshot.Candidates.Where(c=>phone is null||c.Phone==phone).OrderByDescending(c=>c.Days))
        {
            var prior=jobs.Where(j=>j.Kind=="recall"&&j.Recall?.PatientId==candidate.PatientId).OrderByDescending(j=>j.At).FirstOrDefault();
            var reason=candidate.BlockReason;
            var c=conversations.FirstOrDefault(c=>c.Contact==candidate.Phone&&c.Sender==RecallSender(config));
            // Fase 3 Recepção×CRM (out/2026): a trava de consentimento VOLTOU. O recall usa um modelo
            // de MARKETING da Meta, que exige o aceite do paciente; a autorização mora no Clinica (termo
            // do BSV ou termo LGPD) e a ponte já devolve o bloqueio — conferir aqui também segura a
            // ponte antiga. E só a fila de recall da clínica: as listas que a ponte montava fora dela saíram.
            if(reason==""&&candidate.Kind!="existing")reason="Fora da fila de recall da clínica";
            if(reason==""&&!candidate.Consent)reason="Sem autorização de mensagem";
            if(reason==""&&!Regex.IsMatch(candidate.Phone,"^[0-9]{10,15}$"))reason="Telefone inválido";
            if(reason==""&&config.Channel=="sms"&&!SmsChannel.Mobile(candidate.Phone))reason="Sem celular para SMS";
            if(reason==""&&FlowRead<RecallOptOut>(db,"recall-optout",candidate.Phone) is not null)reason="Paciente pediu para parar";
            if(reason==""&&candidate.NextContact>today)reason="Próximo contato ainda não venceu";
            if(reason==""&&candidate.LastContact>now.AddDays(-config.CooldownDays))reason="Contato recente no sistema da clínica";
            if(reason==""&&jobs.Any(j=>j.Kind=="recall"&&j.State=="uncertain"&&(j.Recall?.PatientId==candidate.PatientId||j.Recall?.Phone==candidate.Phone)))reason="Envio incerto: conferir no provedor";
            if(reason==""&&prior is not null&&(prior.State is "queued" or "processing" or "uncertain"||prior.At>now.AddDays(-config.CooldownDays)))reason=prior.State=="uncertain"?"Envio incerto: conferir no provedor":"Recall já planejado ou contatado recentemente";
            if(reason==""&&prior?.RespondedAt is {} answered&&DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(answered,RecallZone).DateTime)>=candidate.Reference)reason="Paciente respondeu neste ciclo; equipe acompanha";
            if(reason==""&&c is {Closed:false}&&c.LastIncoming>now.AddHours(-24))reason="Paciente em conversa recente com a equipe";
            if(reason==""&&now-snapshot.SyncedAt>TimeSpan.FromMinutes(5))reason="Aguardando sincronização atualizada";
            if(reason==""&&!settings.AllowsRecipient(candidate.Phone))reason="Destinatário não liberado para esta instalação";
            result.Add(new(candidate,reason.Length==0?"eligible":"blocked",reason.Length==0?"Pronto para a próxima janela de envio":reason,c?.Id));
        }
        return result;
    }
    public static bool RecallHours(RecallConfig c,DateTimeOffset now)
    {var local=TimeZoneInfo.ConvertTime(now,RecallZone);return local.Hour>=c.StartHour&&local.Hour<c.EndHour&&(!c.WeekdaysOnly||local.DayOfWeek is not(DayOfWeek.Saturday or DayOfWeek.Sunday));}
    public void PlanRecall(DateTimeOffset now)=>Write(db=>{
        var config=RecallConfig(db);if(!config.Enabled||!RecallHours(config,now))return false;
        var jobs=FlowJobs(db);var day=TimeZoneInfo.ConvertTime(now,RecallZone).Date;
        var remaining=config.DailyLimit-jobs.Count(j=>j.Kind=="recall"&&j.Channel!="sms-fallback"&&TimeZoneInfo.ConvertTime(j.At,RecallZone).Date==day);
        var phones=new HashSet<string>();
        foreach(var item in RecallPreview(db,now).Where(p=>p.Status=="eligible")) {
            if(remaining<=0)break;var a=item.Candidate;if(!phones.Add(a.Phone))continue;
            var sender=RecallSender(config);
            var c=All(db).FirstOrDefault(c=>c.Contact==a.Phone&&c.Sender==sender)??new Conversation{Contact=a.Phone,Sender=sender,Name=a.Name,Queue="Agendamento"};
            var job=new ClinicFlowJob{Kind="recall",ConversationId=c.Id,Recall=a,ConfigVersion=config.Version,At=now,Channel=config.Channel=="sms"?"sms":"whatsapp",Description=(config.Channel=="sms"?"Recall por SMS programado · ":"Recall programado · ")+a.Modality};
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
        if(snapshot is null||now-snapshot.SyncedAt>TimeSpan.FromMinutes(5)||latest is null||latest.Revision!=a.Revision||latest.BlockReason!=""||!latest.Consent||latest.Kind!="existing"
            ||latest.LastContact>now.AddDays(-config.CooldownDays))throw new CrmException(409,"O recall mudou na clínica. Confira a prévia atualizada.");
        var c=Read(db,job.ConversationId);
        if(c.LastIncoming>job.At)throw new CrmException(409,"Paciente enviou mensagem após o planejamento; equipe deve acompanhar.");
    }
    public void PlanRecallNotice(ClinicFlowJob job)=>Write(db=>{
        var notice=new ClinicFlowJob{Id="recall-notice-"+job.Id,Kind="recall-notice",ConversationId=job.ConversationId,Recall=job.Recall,
            RecallNotice=new(job.Id,job.Recall!.PatientId,job.Recall.CaseId,job.MessageId,Read(db,job.ConversationId).Messages.FirstOrDefault(m=>m.Id==job.MessageId)?.At??job.At,SmsChannel.Is(Read(db,job.ConversationId))?"sms":"whatsapp"),Description="Registrando envio no histórico da clínica"};
        if(FlowRead<ClinicFlowJob>(db,"flowjob",notice.Id) is null)FlowPut(db,"flowjob",notice.Id,notice);return true;
    });
    // WhatsApp unavailable or refused: the same invitation goes once by SMS. Never after an
    // uncertain send (the patient may have received it) and never for a landline.
    public bool PlanRecallSmsFallback(ClinicFlowJob job,string reason)=>Write(db=>RecallSmsFallback(db,job,reason));
    bool RecallSmsFallback(SqliteConnection db,ClinicFlowJob job,string reason){
        var config=RecallConfig(db);var a=job.Recall;
        if(config.Channel!="whatsapp-sms"||!settings.Sms.Enabled||a is null||job.Channel=="sms-fallback"||!SmsChannel.Mobile(a.Phone))return false;
        var id="recall-sms-"+job.Id;if(FlowRead<ClinicFlowJob>(db,"flowjob",id) is not null)return false;
        if(FlowRead<RecallOptOut>(db,"recall-optout",a.Phone) is not null)return false;
        var c=All(db).FirstOrDefault(c=>c.Contact==a.Phone&&c.Sender==SmsChannel.Sender)??new Conversation{Contact=a.Phone,Sender=SmsChannel.Sender,Name=a.Name,Queue="Agendamento"};
        c.Audit.Add(new(DateTimeOffset.UtcNow,"Recall","WhatsApp indisponível ("+reason+"); convite segue por SMS"));Save(db,c);
        FlowPut(db,"flowjob",id,new ClinicFlowJob{Id=id,Kind="recall",ConversationId=c.Id,Recall=a,ConfigVersion=config.Version,At=DateTimeOffset.UtcNow,Channel="sms-fallback",Description="Recall por SMS (WhatsApp: "+reason+") · "+a.Modality});
        return true;
    }
    bool ApplyRecallResponse(SqliteConnection db,Conversation c,Incoming input)
    {
        if(input.Text.Trim().ToUpperInvariant() is "PARAR" or "SAIR" or "CANCELAR RECALL" or "STOP") {
            FlowPut(db,"recall-optout",c.Contact,new RecallOptOut(DateTimeOffset.UtcNow,input.Id));
            // UM PARAR SÓ (fase 3 Recepção×CRM): a autorização de mensagens do Clinica também cai,
            // pela ponte (/crm/v1/consent/optout), para as duas pontas concordarem. É um registro
            // na clínica, como o "recall-notice": não manda mensagem e repete até a ponte responder.
            var optout=new ClinicFlowJob{Id="consent-optout-"+input.Id,Kind="consent-optout",ConversationId=c.Id,
                ConsentOptOut=new(Guid.NewGuid().ToString("N"),c.Contact,input.Id,input.At,SmsChannel.Is(c)?"sms":"whatsapp"),Description="Revogando a autorização de mensagens na clínica"};
            if(FlowRead<ClinicFlowJob>(db,"flowjob",optout.Id) is null)FlowPut(db,"flowjob",optout.Id,optout);
            c.Audit.Add(new(DateTimeOffset.UtcNow,"Paciente",SmsChannel.Is(c)?"Pediu por SMS para suspender marketing e convites de retorno (vale para WhatsApp e SMS)":"Pediu para suspender marketing e convites de retorno (vale para WhatsApp e SMS)"));
            EnqueueText(db,c,"ack","Os convites de retorno e as mensagens de marketing foram suspensos para este numero, no WhatsApp e no SMS. Nossa equipe continua disponivel para atender voce.");return true;
        }
        var job=FlowJobs(db).Where(j=>j.Kind=="recall"&&j.ConversationId==c.Id&&j.RespondedAt is null&&j.At<input.At&&j.At>DateTimeOffset.UtcNow.AddDays(-30)
            &&j.State is "accepted" or "delivered" or "seen" or "simulated" or "uncertain").OrderByDescending(j=>j.At).FirstOrDefault();
        if(job is null)return false;
        job.RespondedAt=input.At;FlowPut(db,"flowjob",job.Id,job);
        c.Closed=false;c.ClosedAt=null;c.Menu=null;if(c.AgentId is null)c.Queue="Agendamento";
        c.Audit.Add(new(DateTimeOffset.UtcNow,"Recall","Paciente respondeu ao recall; equipe deve acompanhar o retorno"));return true;
    }
}
