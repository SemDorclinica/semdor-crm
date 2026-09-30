using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// These are attributed patient statements, never clinic policy or inferred medical facts.
public sealed record AiMemoryItem(string Topic, string Statement, string MessageId, DateTimeOffset At, string? Value = null);
public sealed class AiSimulation {
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public AiChat[] History { get; set; } = [];
    public AiMemoryItem[] Memory { get; set; } = [];
    public bool Handoff { get; set; }
}

public static class ReceptionMemory {
    public static string? PeriodValue(string text) {
        var periods = new List<string>();
        foreach (var clause in Regex.Split(Store.NormalizeReceptionText(text), @"[,;.!?]|\b(mas|porem)\b")) {
            if (Regex.IsMatch(clause, @"\b(nao|nunca|nem)\b")) continue;
            periods.AddRange(Regex.Matches(clause, @"\b(manha|tarde|noite|qualquer horario)\b").Select(m => m.Value));
        }
        var distinct = periods.Distinct().ToArray();
        return distinct.Length == 1 ? distinct[0] switch { "manha" => "pela manhã", "tarde" => "à tarde", "noite" => "à noite", _ => "qualquer horário" } : null;
    }
    public static string? Recall(string question, AiMemoryItem[] memory) {
        var q = Store.NormalizeReceptionText(question);
        if (!Regex.IsMatch(q, @"\b(qual|que|lembra)\b") || !Regex.IsMatch(q, @"\b(eu|meu|minha|prefiro|preferencia)\b")) return null;
        var topic = Regex.IsMatch(q, @"\b(periodo|horario|preferencia|prefiro)\b") ? "Preferência de horário"
            : Regex.IsMatch(q, @"\b(plano|convenio)\b") ? "Convênio informado" : null;
        var item = memory.FirstOrDefault(m => m.Topic == topic);
        if (item is null) return null;
        return topic == "Preferência de horário" && item.Value is {} value
            ? "Você informou que prefere " + value + "."
            : "Você informou nesta conversa: “" + item.Statement + "”.";
    }
    public static bool RequestsForget(string text) => Regex.IsMatch(Store.NormalizeReceptionText(text).Trim(),
        @"^(por favor[, ]+)?(esqueca (minhas preferencias|meu historico|o que eu disse)|apague (minha memoria|minhas preferencias)|nao use meu historico)[.! ]*$");

    public static AiMemoryItem[] Remember(IEnumerable<AiMemoryItem> previous, string text, string messageId, DateTimeOffset at, DateTimeOffset now) {
        if (RequestsForget(text)) return [];
        var items = previous.Where(m => m.At >= now.AddDays(-30) && m.At <= now).ToDictionary(m => m.Topic);
        // Preserve the full statement (including negation, corrections and family context), never infer a value.
        if (text.Length is > 0 and <= 500) {
            var value = Store.NormalizeReceptionText(text);
            var topics = new Dictionary<string, string> {
                ["Preferência de horário"] = @"\b(prefiro|preferencia e|melhor para mim e|so posso|somente posso|pode ser|agora|mudei para|na verdade|gostaria|quero)\s+.{0,100}\b(manha|tarde|noite|segunda|terca|quarta|quinta|sexta|sabado|domingo|almoco|horario|\d{1,2}h)\b|^(de |pela |a |na |no )?(manha|tarde|noite|qualquer horario)\b",
                ["Convênio informado"] = @"\b(meu plano (e|eh)|tenho|uso|sou|nao tenho (mais )?|mudei (de plano )?para|pelo (plano|convenio))\s*.{0,40}\b(unimed|amil|petrobras|ams|plano|convenio|particular)\b|^(unimed|amil|petrobras|ams|particular)\b|\b(vai ser|sera|quero|prefiro|atendimento)\s+particular\b",
                ["Serviço procurado"] = @"\b(psiquiatra|psiquiatria|geriatria|geriatra|endocrinologia|endocrinologista|ginecologia|ginecologista|acupuntura|fisioterapia|psicologia|psicologo|clinica da dor|terapia infusional|reabilitacao cardiopulmonar)\b",
                ["Pedido do paciente"] = @"\b(quero|gostaria|preciso|desejo|vamos|pode)\s+.{0,35}\b(agendar|marcar|remarcar|reagendar|cancelar|desmarcar)\b|^(agendar|marcar|remarcar|reagendar|cancelar|desmarcar)\b"
            };
            foreach (var (topic, pattern) in topics)
                if (Regex.IsMatch(value, pattern)) items[topic] = new(topic, text.Trim(), messageId, at, topic == "Preferência de horário" ? PeriodValue(text) : null);
        }
        return items.Values.OrderBy(m => m.Topic).ToArray();
    }

    public static AiMemoryItem[] FromConversation(Conversation c, DateTimeOffset now) {
        AiMemoryItem[] memory = [];
        foreach (var message in c.Messages.Where(m => m.Direction == "in" && m.Type == "TEXT" && m.At >= now.AddDays(-30) && m.At <= now).OrderBy(m => m.At))
            memory = Remember(memory, message.Text, message.Id, message.At, now);
        return memory;
    }
}

public sealed partial class Store {
    public AiSimulation Simulation(string actor) {
        new WorkspaceStore(settings).RequireManager(actor);
        using var db = Open(); return Simulation(db, actor);
    }
    static AiSimulation Simulation(SqliteConnection db, string actor) {
        var state = FlowRead<AiSimulation>(db, "ai-simulation", actor) ?? new();
        if (state.UpdatedAt < DateTimeOffset.UtcNow.AddDays(-30)) {
            state.History = []; state.Memory = []; state.Handoff = false;
        }
        return state;
    }
    public AiSimulation ResetSimulation(string actor, int version) {
        new WorkspaceStore(settings).RequireManager(actor);
        return Write(db => {
            var old = Simulation(db, actor);
            if (old.Version != version) throw new CrmException(409, "A simulação mudou em outra janela. Atualize a página.");
            var state = new AiSimulation { Version = old.Version + 1, UpdatedAt = DateTimeOffset.UtcNow };
            FlowPut(db, "ai-simulation", actor, state); return state;
        });
    }
    static void SaveSimulation(SqliteConnection db, AiRun run) {
        if (run.SimulationVersion is not {} version) return;
        var state = Simulation(db, run.ActorId);
        if (state.Version != version) throw new CrmException(409, "A simulação mudou durante a resposta. Atualize a página.");
        if (ReceptionMemory.RequestsForget(run.Question)) { state.History = []; state.Memory = []; }
        state.Memory = ReceptionMemory.Remember(state.Memory, run.Question, run.Id, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        state.History = state.History.Concat([new AiChat("user", run.Question[..Math.Min(1500, run.Question.Length)]), new AiChat("assistant", run.Answer[..Math.Min(1500, run.Answer.Length)])]).TakeLast(8).ToArray();
        state.Handoff = run.Handoff; state.Version++; state.UpdatedAt = DateTimeOffset.UtcNow;
        run.SimulationVersion = state.Version;
        FlowPut(db, "ai-simulation", run.ActorId, state);
    }
}

public sealed partial class ReceptionAi {
    public async Task<AiRun> Simulate(string actor, AiQuestion input, CancellationToken ct) {
        // Calls without a version retain the stateless API used by training/integration clients.
        if (input.SimulationVersion is not {} version) return await Generate(actor, input.Question, null, null, ct, input.History);
        var state = store.Simulation(actor);
        if (state.Version != version) throw new CrmException(409, "A simulação mudou em outra janela. Atualize a página.");
        if (state.Handoff) throw new CrmException(409, "Inicie uma nova simulação depois do encaminhamento.");
        var config = store.AiConfiguration();
        var prepared = await Prepare(config, input.Question, state.History, false, ct, state.Memory);
        prepared.Run.ActorId = actor; prepared.Run.SimulationVersion = version;
        return store.SaveAiRun(prepared.Run, config, prepared.Sources, null);
    }
}
