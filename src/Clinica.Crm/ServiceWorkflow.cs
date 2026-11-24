using System.Text.Json;

namespace Clinica.Crm;

public sealed record ServiceClose(int Version, string Outcome, string Summary, string? NextStep = null, DateTimeOffset? DueAt = null, string? AgentId = null);
public sealed record ServiceResolution(string Outcome, string Summary, string ActorId, DateTimeOffset At, string? TaskId);

public sealed partial class Store
{
    public static readonly IReadOnlyDictionary<string,string> Outcomes = new Dictionary<string,string>
    {
        ["resolved"] = "Solicitação resolvida", ["scheduled"] = "Agendamento realizado",
        ["information"] = "Orientação prestada", ["followup"] = "Retorno necessário",
        ["no_response"] = "Sem retorno do paciente", ["duplicate"] = "Contato duplicado / engano"
    };

    public static DateTimeOffset? WaitingSince(Conversation c)
    {
        if (c.Closed || c.AttendanceMode=="ai" || c.Menu is not null && c.AgentId is null) return null;
        var lastClosure = ServiceMetrics.LastClosure(c);
        DateTimeOffset? waiting = c.ServiceClock.Starts.Where(s => lastClosure is null || s.At > lastClosure)
            .OrderBy(s => s.At).Select(s => (DateTimeOffset?)s.At).LastOrDefault();
        if (waiting is null && c.AiSessionStartedAt is not null && (c.AiHandoffAt ?? c.HumanRequestedAt) is {} legacy
            && (lastClosure is null || legacy > lastClosure)) waiting = legacy;
        var humanStart=waiting;
        foreach (var message in c.Messages.Where(m => (lastClosure is null || m.At > lastClosure) && (humanStart is null || m.At >= humanStart)).OrderBy(m => m.At))
            if (message.Direction == "in") waiting ??= message.At;
            else if (ServiceMetrics.HumanSent(message)) waiting = null;
        return waiting;
    }

    public Conversation CloseService(string id, string actor, ServiceClose input) => Write(db =>
    {
        var c = Read(db, id); CheckTeam(c, input.Version); Owner(c, actor);
        var workspace = new WorkspaceStore(settings);
        if (!new AccessPolicy(workspace, this).CanRead(actor,c)) throw new CrmException(403,"Atendimento fora do seu acesso.");
        if (c.Messages.Any(m => m.Status == "sending")) throw new CrmException(409, "Aguarde o envio em andamento.");
        if (!Outcomes.ContainsKey(input.Outcome ?? "")) throw new CrmException(400, "Selecione o resultado do atendimento.");
        var summary = input.Summary?.Trim() ?? "";
        if (summary.Length is < 5 or > 1500) throw new CrmException(400, "Descreva o resultado em 5 a 1.500 caracteres.");
        var now = DateTimeOffset.UtcNow;
        string? taskId = null;
        if (input.Outcome == "followup")
        {
            var title = input.NextStep?.Trim() ?? "";
            if (title.Length is < 5 or > 200 || input.DueAt is null || input.DueAt <= now || input.DueAt > now.AddYears(1))
                throw new CrmException(400, "Informe o próximo passo e um prazo futuro de até um ano.");
            var assignee = workspace.Team().FirstOrDefault(t => t.Id == input.AgentId);
            if (assignee is null || !assignee.Queues.Contains(c.Queue)) throw new CrmException(400, "Escolha um responsável habilitado na fila deste atendimento.");
            taskId = Guid.NewGuid().ToString();
            var task = new CrmTask { Id = taskId, Version = 1, UpdatedAt = now, Title = title, Description = summary,
                AgentId = assignee.Id, ConversationId = c.Id, DueAt = input.DueAt.Value, Priority = c.Priority,
                Audit = [new(now, settings.Agents.Single(a => a.Id == actor).Name, "Criou retorno ao concluir o atendimento")] };
            using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO workspace(kind,id,data) VALUES('task',$id,$data)";
            cmd.Parameters.AddWithValue("$id", taskId); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(task)); cmd.ExecuteNonQuery();
        }
        c.Resolutions.Add(new(input.Outcome!,summary,actor,now,taskId));
        RecordServiceClosure(db,c,now);
        c.Closed = true; c.ClosedAt = now;
        c.Audit.Add(new(now,settings.Agents.Single(a=>a.Id==actor).Name,"Concluiu: "+Outcomes[input.Outcome!]+(taskId is null?"":" · retorno registrado")));
        Save(db,c); return c;
    });
}
