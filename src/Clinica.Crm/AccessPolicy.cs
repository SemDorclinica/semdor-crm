namespace Clinica.Crm;

// Re-evaluated from persisted profiles for every request. The UI is not an access boundary.
public sealed class AccessPolicy(WorkspaceStore workspace, Store store)
{
    public bool CanRead(string actor, Conversation conversation)
    {
        var profile = workspace.Team().FirstOrDefault(t => t.Id == actor);
        return profile is not null && (profile.Role is "admin" or "supervisor"
            || conversation.AgentId == actor && store.FlowConfig().RouteBySpecialty || profile.Queues.Contains(conversation.Queue));
    }
    public Conversation Require(string actor, string id)
    {
        var conversation = store.Get(id);
        if (!CanRead(actor, conversation)) throw new CrmException(403, "Este atendimento pertence a uma fila fora do seu acesso.");
        return conversation;
    }
    public List<Conversation> Conversations(string actor, IEnumerable<Conversation>? snapshot = null)
    {
        var profile = workspace.Team().FirstOrDefault(t => t.Id == actor);
        if (profile is null) return [];
        var specialtyRouting = store.FlowConfig().RouteBySpecialty;
        return (snapshot ?? store.List()).Where(c => store.NaCaixa(c.Sender)).Where(c => profile.Role is "admin" or "supervisor"
            || c.AgentId == actor && specialtyRouting || profile.Queues.Contains(c.Queue)).ToList();
    }
    public List<ContactCard> Contacts(string actor, IEnumerable<Conversation>? snapshot = null)
    {
        var conversations = Conversations(actor, snapshot);
        var phones = conversations.Select(c => c.Contact).ToHashSet();
        return workspace.Contacts(conversations).Where(c => workspace.Manager(actor) || phones.Contains(c.Phone) || c.OwnerId == actor).ToList();
    }
    public List<CrmTask> Tasks(string actor, IEnumerable<Conversation>? snapshot = null)
    {
        var visible = Conversations(actor, snapshot).Select(c => c.Id).ToHashSet();
        return workspace.List<CrmTask>("task").Where(t => workspace.Manager(actor) || t.AgentId == actor && (t.ConversationId is null || visible.Contains(t.ConversationId))).ToList();
    }
    public void ContactWrite(string actor, ContactCard input)
    {
        // Normaliza ANTES de conferir a carteira: "022..." e "5522..." são o mesmo contato.
        var conversations = store.List();
        input.Phone = workspace.ContactPhone(input, conversations);
        if (workspace.Manager(actor)) return;
        var old = workspace.Contacts(conversations).FirstOrDefault(c => c.Phone == input.Phone);
        if (old is not null && !Contacts(actor).Any(c => c.Id == old.Id)) throw new CrmException(403, "Este contato está fora da sua carteira e das suas filas.");
        if (old is not null && input.OwnerId != old.OwnerId) throw new CrmException(403, "Somente a gestão pode alterar a carteira do contato.");
        if (old is null) input.OwnerId = actor;
    }
    public void TaskWrite(string actor, CrmTask input)
    {
        if (input.ConversationId is not null) Require(actor, input.ConversationId);
        if (workspace.Manager(actor)) return;
        var old = workspace.List<CrmTask>("task").FirstOrDefault(t => t.Id == input.Id);
        if (input.AgentId != actor || old is not null && !Tasks(actor).Any(t => t.Id == old.Id))
            throw new CrmException(403, "Você pode alterar apenas suas tarefas em atendimentos acessíveis.");
    }
    public bool CanReadCallback(string actor, CallbackRequest item)
    {
        var profile = workspace.Team().FirstOrDefault(t => t.Id == actor);
        return profile is not null && (profile.Role is "admin" or "supervisor" || item.AgentId == actor || profile.Queues.Contains(item.Queue));
    }
    public CallbackRequest RequireCallback(string actor, string id)
    {
        var item = store.Callback(id);
        if (!CanReadCallback(actor, item)) throw new CrmException(403, "Este pedido de retorno pertence a uma fila fora do seu acesso.");
        return item;
    }
}
