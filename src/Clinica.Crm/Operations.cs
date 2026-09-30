namespace Clinica.Crm;

public sealed class UsageRates:WorkspaceItem
{
    public decimal FreeFormRate {get;set;}
    public decimal TemplateRate {get;set;}
    public decimal FixedCost {get;set;}
    public string Currency {get;set;}="BRL";
    public string Basis {get;set;}="";
}
public sealed record ResolveRequest(string Note);
public sealed partial class Store
{
    public UsageRates Rates(){using var db=Open();return FlowRead<UsageRates>(db,"usage","rates")??new(){Id="main"};}
    public UsageRates SaveRates(UsageRates input,string actor,WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        if(input.FreeFormRate is <0 or >100||input.TemplateRate is <0 or >100||input.FixedCost is <0 or >100000||input.Currency is not("BRL" or "USD" or "EUR")||string.IsNullOrWhiteSpace(input.Basis)||input.Basis.Length>300)
            throw new CrmException(400,"Confira as tarifas e informe a origem dos valores contratados.");
        return Write(db=>{var old=FlowRead<UsageRates>(db,"usage","rates")??new();if(input.Version!=old.Version)throw new CrmException(409,"As tarifas mudaram. Atualize antes de salvar.");input.Id="main";input.Version++;input.UpdatedAt=DateTimeOffset.UtcNow;input.Audit=old.Audit;input.Audit.Add(new(input.UpdatedAt,actor,"Atualizou tarifas de simulação"));FlowPut(db,"usage","rates",input);return input;});
    }
    public object Operations(DateTimeOffset now, OperationalReport? health = null)
    {
        using var db=Open();using var tx=db.BeginTransaction(deferred:true);
        var local=TimeZoneInfo.ConvertTime(now,RecallZone);var conversations=All(db);
        var messages=conversations.SelectMany(c=>c.Messages.Select(m=>new{c.Sender,Message=m})).Where(x=>{var at=TimeZoneInfo.ConvertTime(x.Message.At,RecallZone);return at.Year==local.Year&&at.Month==local.Month;}).ToArray();
        bool Billable(Message m)=>m.Direction=="out"&&m.Status is "accepted" or "delivered" or "seen";
        var free=messages.Count(x=>Billable(x.Message)&&x.Message.Template is null);var templates=messages.Count(x=>Billable(x.Message)&&x.Message.Template is not null);var rates=FlowRead<UsageRates>(db,"usage","rates")??new(){Id="main"};
        var waiting=conversations.Where(c=>!c.Closed).Select(c=>{
            var firstPending=WaitingSince(c);
            return new{c.Id,c.Name,c.AgentId,c.Queue,Minutes=firstPending is null?0:Math.Max(0,(int)(now-firstPending.Value).TotalMinutes)};
        }).Where(c=>c.Minutes>=15).OrderByDescending(c=>c.Minutes).ToArray();
        return new{health,month=local.ToString("MM/yyyy"),incoming=messages.Count(x=>x.Message.Direction=="in"),freeForm=free,templates,
            failed=messages.Count(x=>x.Message.Direction=="out"&&x.Message.Status=="failed"),uncertain=messages.Count(x=>x.Message.Direction=="out"&&x.Message.Status is "uncertain" or "sending"),
            simulated=messages.Count(x=>x.Message.Direction=="out"&&x.Message.Status=="simulated"),
            estimate=rates.Version>0?(decimal?)Math.Round(free*rates.FreeFormRate+templates*rates.TemplateRate+rates.FixedCost,2):null,rates,waiting,
            handoffs=Handoffs(db,conversations),
            reschedules=FlowJobs(db).Where(j=>j.Kind=="reschedule").Select(j=>new{j.Id,j.State,j.Description,j.ConversationId,j.At,appointmentId=j.Appointment?.Id}).ToArray()};
    }
    public void ResolveReschedule(string id,string note,string actor,WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        if(string.IsNullOrWhiteSpace(note)||note.Trim().Length is <5 or >1000)throw new CrmException(400,"Registre como o pedido foi resolvido.");
        Write(db=>{var j=FlowRead<ClinicFlowJob>(db,"flowjob",id)??throw new CrmException(404,"Pedido não encontrado.");if(j.Kind!="reschedule"||j.State!="attention")throw new CrmException(409,"Pedido já concluído.");
            j.State="done";j.Description="Tratado pela equipe: "+note.Trim();FlowPut(db,"flowjob",id,j);var c=Read(db,j.ConversationId);c.Audit.Add(new(DateTimeOffset.UtcNow,actor,j.Description));Save(db,c);return true;});
    }
}
