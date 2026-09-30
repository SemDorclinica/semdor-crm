using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed record DemoAiResult(Conversation Conversation, string State, string Notice);

public sealed partial class Store {
    internal const string DemoAiContact = "5511999990888";
    internal void RequireDemoInbox(Conversation c, string actor) {
        if (!settings.Demo || settings.Production || c.Contact != DemoAiContact || c.Sender != settings.Inboxes.FirstOrDefault()?.Sender)
            throw new CrmException(404, "Conversa de demonstração não encontrada.");
        new WorkspaceStore(settings).RequireManager(actor);
    }
    public Conversation RecordDemoAiFailure(string id, int version, string actor, string notice) => Write(db => {
        var c = Read(db, id); RequireDemoInbox(c, actor); Check(c, version);
        var incoming = LatestPatient(c);
        var noteId = "demo-ai-error-" + incoming?.Id;
        if (!c.Notes.Any(n => n.Id == noteId)) {
            c.Notes.Add(new(noteId, "Teste da Jade: a mensagem do paciente foi recebida, mas a resposta não foi gerada.\n" + notice, actor, DateTimeOffset.UtcNow));
            c.Audit.Add(new(DateTimeOffset.UtcNow, actor, "Registrou impedimento na simulação da Jade")); Save(db, c);
        }
        return c;
    });
}

public sealed partial class ReceptionAi {
    public async Task<DemoAiResult> DemoInboxReply(string actor, string id, CancellationToken ct) {
        var c = store.Get(id); store.RequireDemoInbox(c, actor);
        var config = store.AiConfiguration();
        if (c.Closed || c.AgentId is not null || c.AttendanceMode is "human" or "waiting-human")
            return new(c, "human", "Esta conversa está com a recepção ou encerrada. A Jade não responde enquanto houver controle humano.");
        if (!config.Enabled || config.Mode == "observer") return new(c, "paused", "Jade está pausada ou em observação. Habilite sugestões para testar a resposta.");
        if (config.Mode == "automatic") return new(c, c.AttendanceMode == "ai" ? "queued" : "blocked", c.AttendanceMode == "ai"
            ? "Mensagem fictícia recebida. A resposta automática está na fila de processamento."
            : "Mensagem recebida, mas o atendimento automático não iniciou. Confira a configuração e os testes da Jade.");
        var incoming = Store.LatestPatient(c);
        if (incoming is null || incoming.Type != "TEXT") return new(c, "blocked", "O teste precisa de uma mensagem de texto do paciente.");
        if (c.Messages.Any(m => m.Direction == "out" && m.ReplyToId == incoming.Id && m.AgentId == "automation"))
            return new(c, "answered", "Esta mensagem fictícia já recebeu resposta. Nenhuma mensagem foi duplicada.");
        try {
            var prepared = await Prepare(config, incoming.Text, AiContext(c), false, ct, ReceptionMemory.FromConversation(c, DateTimeOffset.UtcNow));
            prepared.Run.ActorId = actor; prepared.Run.ConversationId = c.Id;
            store.SaveAiRun(prepared.Run, config, prepared.Sources, c.Version, inboxSimulation: true);
            return new(store.Get(id), "answered", prepared.Run.ModelCalled
                ? "Jade respondeu na conversa fictícia usando o Luna. Nenhum envio ao telefone."
                : "Resposta registrada a partir da base publicada ou da memória, sem chamada ao Luna. Nenhum envio ao telefone.");
        } catch (CrmException e) when (e.Status is 429 or 502 or 503) {
            try { c = store.RecordDemoAiFailure(c.Id, c.Version, actor, e.Message); }
            catch (CrmException conflict) when (conflict.Status == 409) { c = store.Get(c.Id); }
            return new(c, "blocked", "A mensagem foi recebida, mas a Jade não respondeu: " + e.Message);
        }
    }

    // A narrow, audited FAQ route, not a similarity fallback. Compound/individual requests go to the agent.
    private static AiKnowledge? DirectHours(string question, IEnumerable<AiKnowledge> knowledge) {
        var text = Regex.Replace(Store.NormalizeReceptionText(question), @"[^a-z0-9 ]", " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        text = Regex.Replace(text, @"^(bom dia|boa tarde|boa noite|oi|ola)\s+", "");
        if (!Regex.IsMatch(text, @"^(que horas (abre|abrem|fecha|fecham)( a clinica| voces)?|qual (e )?o horario (de funcionamento|de atendimento)( da clinica)?|qual (e )?o horario da clinica)( por favor)?$")) return null;
        var matches = knowledge.Where(k => k.Status == "published" && k.Title == "Horários de funcionamento"
            && k.SourceUrl == "https://clinicasemdormacae.com.br/contato/").ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
