using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed class AiLearningConfig : WorkspaceItem {
    public bool Enabled { get; set; }
}
public sealed class AiLearningCandidate : WorkspaceItem {
    public string ConversationId { get; set; } = "";
    public string QuestionMessageId { get; set; } = "";
    public string AnswerMessageId { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string Status { get; set; } = "pending";
    public string? KnowledgeId { get; set; }
    public string Fingerprint { get; set; } = "";
    public int Occurrences { get; set; } = 1;
    public DateTimeOffset? AddedAt { get; set; }
    public DateTimeOffset? LastObservedAt { get; set; }
}
public sealed record AiLearningCapture(string CandidateId, string ConversationId, string QuestionMessageId, string AnswerMessageId);
public sealed record AiLearningCounts(int Pending, int Queued, int Reviewed, int Dismissed, int Repeated);
public sealed record AiLearningPreview(string Id, int Version, DateTimeOffset UpdatedAt, string Status,
    string Question, string Answer, string AgentId, string? KnowledgeId, bool Available, int Occurrences = 1);
public sealed record AiLearningReview(int Version, AiKnowledge Knowledge, bool ConfirmedGeneral);

public sealed partial class Store {
    private void InitializeProductionObserver() => Write(db => {
        var config = FlowRead<AiConfig>(db, "ai-config", "main");
        if (config is null) {
            config = new() { Id = "main", Mode = "observer", Enabled = true, Version = 1, UpdatedAt = DateTimeOffset.UtcNow };
            config.Audit.Add(new(config.UpdatedAt, "system", "Instalou Jade em observação; atendimento pela recepção"));
            FlowPut(db, "ai-config", "main", config);
        }
        if (config.Mode != "observer" || AiItems<AiKnowledge>(db, "ai-knowledge").Any(k => k.Status == "published")
            || AiItems<AiTrainingCase>(db, "ai-training").Any(t => t.Status == "published"))
            throw new InvalidOperationException("O perfil de produção da recepção exige Jade em observação e base anterior retirada do uso.");
        if (FlowRead<AiLearningConfig>(db, "ai-learning-config", "main") is null) {
            var learning = new AiLearningConfig { Id = "main", Enabled = true, Version = 1, UpdatedAt = DateTimeOffset.UtcNow };
            learning.Audit.Add(new(learning.UpdatedAt, "system", "Iniciou coleta de respostas humanas para revisão"));
            FlowPut(db, "ai-learning-config", "main", learning);
        }
        return true;
    });
    public object StartObservation(int version, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        if (settings.AiSuspended) throw new CrmException(409, AiSuspensionNotice);
        return Write(db => {
            var config = AiConfiguration(db);
            if (config.Version != version) throw new CrmException(409, "A configuração mudou. Atualize a tela.");
            config.Mode = "observer"; config.Enabled = true; config.AssistantName = "Jade";
            config.Greeting = "Olá! Sou a Jade, assistente virtual da Clínica Sem Dor. Como podemos ajudar?";
            config.HandoffMessage = "Claro! A recepção vai continuar seu atendimento por aqui.";
            config.Version++; config.UpdatedAt = DateTimeOffset.UtcNow;
            config.Audit.Add(new(config.UpdatedAt, actor, "Iniciou observação da Jade e retirou toda a base anterior do uso"));
            FlowPut(db, "ai-config", "main", config);
            var knowledge = AiItems<AiKnowledge>(db, "ai-knowledge").Where(k => k.Status != "archived").ToArray();
            foreach (var k in knowledge) { k.Status = "archived"; SaveKnowledge(db, k, actor); }
            var training = AiItems<AiTrainingCase>(db, "ai-training").Where(t => t.Status != "archived").ToArray();
            foreach (var t in training) {
                t.Status = "archived"; t.Version++; t.UpdatedAt = config.UpdatedAt;
                t.Audit.Add(new(t.UpdatedAt, actor, "Retirou exemplo anterior do uso; Jade somente observa"));
                FlowPut(db, "ai-training", t.Id, t);
            }
            var learning = LearningConfig(db);
            if (!learning.Enabled) {
                learning.Enabled = true; learning.Version++; learning.UpdatedAt = config.UpdatedAt;
                learning.Audit.Add(new(learning.UpdatedAt, actor, "Iniciou coleta de respostas humanas para revisão"));
                FlowPut(db, "ai-learning-config", "main", learning);
            }
            foreach (var c in All(db)) {
                CancelAi(db, c);
                if (c.AttendanceMode != "ai" || c.Closed) continue;
                HandoffAi(db, c, "Jade em observação; atendimento pela recepção", false); Save(db, c);
            }
            return new { config, archivedKnowledge = knowledge.Length, archivedTraining = training.Length };
        });
    }
    private AiLearningConfig LearningConfig(SqliteConnection db) => FlowRead<AiLearningConfig>(db, "ai-learning-config", "main") ?? new() { Id = "main" };
    public AiLearningConfig SaveLearningConfig(AiLearningConfig input, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        if (settings.AiSuspended && input.Enabled) throw new CrmException(409, AiSuspensionNotice);
        return Write(db => {
            var old = LearningConfig(db);
            if (input.Version != old.Version) throw new CrmException(409, "A configuração de aprendizado mudou. Atualize a tela.");
            input.Id = "main"; input.Version++; input.UpdatedAt = DateTimeOffset.UtcNow; input.Audit = old.Audit;
            input.Audit.Add(new(input.UpdatedAt, actor, input.Enabled ? "Habilitou sugestões de aprendizado com respostas humanas" : "Pausou a coleta de aprendizado"));
            FlowPut(db, "ai-learning-config", "main", input); return input;
        });
    }
    private static bool LearningDelivered(Message m) => m.Status is "accepted" or "delivered" or "seen" or "simulated";
    private static bool IndividualLearningTopic(string text) => Regex.IsMatch(NormalizeReceptionText(text),
        @"\b(diagnostico|dose|dosagem|medicamento|remedio|prescricao|sintoma|sintomas|jejum|gravidez|prontuario|dor no peito|falta de ar)\b");
    private static bool LearningMenuChoice(Message m, Conversation c) => m.ActionId is not null
        || Regex.IsMatch(m.Text.Trim(), @"^(MENU:|HUMAN:|[0-9]$|(?:CONFIRMAR|CANCELAR|REMARCAR)\s+[A-F0-9]{12}$)", RegexOptions.IgnoreCase)
        || c.ReceptionTopic.Length > 0 && NormalizeReceptionText(m.Text.Trim()) == NormalizeReceptionText(c.ReceptionTopic)
        || c.ServiceGroup.Length > 0 && NormalizeReceptionText(m.Text.Trim()) == NormalizeReceptionText(c.ServiceGroup);
    private static Message? LearningQuestion(Conversation c, Message answer) {
        var position = c.Messages.IndexOf(answer);
        if (position < 0) return null;
        // Use the service cycle at send time: a late receipt may arrive after another cycle has started.
        var closures = c.Resolutions.Select(r => r.At)
            .Concat(c.Audit.Where(a => a.Action == "Encerrou o atendimento").Select(a => a.At));
        if (c.ClosedAt is {} closedAt) closures = closures.Append(closedAt);
        var boundary = closures.Where(at => at <= answer.At).Select(at => (DateTimeOffset?)at).Max();
        var incoming = c.Messages.Take(position).Where(m => m.Direction == "in" && m.At <= answer.At
            && (boundary is null || m.At > boundary));
        // An explicit reply to an old cycle is not evidence of a new general question/answer pair.
        return answer.ReplyToId is {} replyTo ? incoming.FirstOrDefault(m => m.Id == replyTo)
            : incoming.Where(m => !LearningMenuChoice(m, c)).OrderBy(m => m.At).LastOrDefault();
    }
    private void CaptureLearning(SqliteConnection db, Conversation c, Message answer) {
        var config = LearningConfig(db);
        if (!config.Enabled || answer.At < config.UpdatedAt || answer.Direction != "out" || !LearningDelivered(answer) || answer.Type != "TEXT" || answer.AttachmentId is not null
            || answer.Template is not null || answer.Interactive is not null || !settings.Agents.Any(a => a.Id == answer.AgentId)
            || answer.Text.Trim().Length is < 10 or > 3000) return;
        var question = LearningQuestion(c, answer);
        if (question is null || question.Type != "TEXT" || question.Text.Trim().Length is < 5 or > 500
            || LearningMenuChoice(question, c) || IndividualLearningTopic(question.Text + " " + answer.Text) || RequestsHuman(question.Text)) return;
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.Id + ":" + answer.Id)))[..32].ToLowerInvariant();
        if (FlowRead<AiLearningCapture>(db, "ai-learning-capture", id) is not null) return;
        // Existing databases already identify candidates by this message key.
        if (FlowRead<AiLearningCandidate>(db, "ai-learning", id) is {} legacy) {
            FlowPut(db, "ai-learning-capture", id, new AiLearningCapture(legacy.Id, c.Id, question.Id, answer.Id)); return;
        }
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            NormalizeReceptionText(LearningRedact(question.Text.Trim(), c)) + "\n" + NormalizeReceptionText(LearningRedact(answer.Text.Trim(), c)))));
        var candidate = PendingLearningWithFingerprint(db, fingerprint);
        var now = DateTimeOffset.UtcNow;
        if (candidate is null) {
            candidate = new AiLearningCandidate { Id = id, Version = 1, UpdatedAt = now, AddedAt = now, LastObservedAt = now,
                ConversationId = c.Id, QuestionMessageId = question.Id, AnswerMessageId = answer.Id, AgentId = answer.AgentId!, Fingerprint = fingerprint,
                Status = LearningCounts(db).Pending < 200 ? "pending" : "queued" };
            candidate.Audit.Add(new(now, candidate.AgentId, candidate.Status == "queued"
                ? "Guardou referências na espera de revisão; fila de 200 sugestões ocupada"
                : "Resposta humana selecionada para revisão; sem publicação automática"));
        } else {
            candidate.Occurrences++; candidate.Version++; candidate.UpdatedAt = now; candidate.LastObservedAt = now;
            candidate.ConversationId = c.Id; candidate.QuestionMessageId = question.Id; candidate.AnswerMessageId = answer.Id; candidate.AgentId = answer.AgentId!;
            candidate.Audit.Add(new(now, candidate.AgentId, "Agrupou resposta equivalente; referência atual " + c.Id + "/" + answer.Id));
        }
        // Keep references to the original messages instead of copying the patient's text into the knowledge base.
        FlowPut(db, "ai-learning", candidate.Id, candidate);
        FlowPut(db, "ai-learning-capture", id, new AiLearningCapture(candidate.Id, c.Id, question.Id, answer.Id));
    }
    private AiLearningCandidate? PendingLearningWithFingerprint(SqliteConnection db, string fingerprint) {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM workspace WHERE kind='ai-learning' AND json_extract(data,'$.Status') IN ('pending','queued') AND json_extract(data,'$.Fingerprint')=$fingerprint LIMIT 1";
        cmd.Parameters.AddWithValue("$fingerprint", fingerprint);
        return cmd.ExecuteScalar() is string data ? System.Text.Json.JsonSerializer.Deserialize<AiLearningCandidate>(data) : null;
    }
    private AiLearningCounts LearningCounts(SqliteConnection db) {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT json_extract(data,'$.Status'),COUNT(*),SUM(COALESCE(json_extract(data,'$.Occurrences'),1)-1) FROM workspace WHERE kind='ai-learning' GROUP BY json_extract(data,'$.Status')";
        using var reader = cmd.ExecuteReader(); var counts = new Dictionary<string, int>(); var repeated = 0;
        while (reader.Read()) { counts[reader.GetString(0)] = reader.GetInt32(1); repeated += reader.GetInt32(2); }
        return new(counts.GetValueOrDefault("pending"), counts.GetValueOrDefault("queued"), counts.GetValueOrDefault("reviewed"), counts.GetValueOrDefault("dismissed"), repeated);
    }
    private void PromoteLearning(SqliteConnection db) {
        var slots = 200 - LearningCounts(db).Pending; if (slots <= 0) return;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM workspace WHERE kind='ai-learning' AND json_extract(data,'$.Status')='queued' ORDER BY COALESCE(json_extract(data,'$.AddedAt'),json_extract(data,'$.UpdatedAt')) LIMIT $slots";
        cmd.Parameters.AddWithValue("$slots", slots);
        var items = new List<AiLearningCandidate>();
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) items.Add(System.Text.Json.JsonSerializer.Deserialize<AiLearningCandidate>(reader.GetString(0))!);
        foreach (var item in items) {
            item.Status = "pending"; item.Version++; item.UpdatedAt = DateTimeOffset.UtcNow;
            item.Audit.Add(new(item.UpdatedAt, "system", "Disponibilizou sugestão aguardando uma vaga para revisão"));
            FlowPut(db, "ai-learning", item.Id, item);
        }
    }
    private List<AiLearningCandidate> VisibleLearning(SqliteConnection db) {
        var items = new List<AiLearningCandidate>();
        foreach (var statuses in new[] { "('pending')", "('reviewed','dismissed')" }) {
            using var cmd = db.CreateCommand();
            // These status literals are internal constants, never user input.
            cmd.CommandText = "SELECT data FROM workspace WHERE kind='ai-learning' AND json_extract(data,'$.Status') IN " + statuses + " ORDER BY json_extract(data,'$.UpdatedAt') DESC LIMIT 200";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) items.Add(System.Text.Json.JsonSerializer.Deserialize<AiLearningCandidate>(reader.GetString(0))!);
        }
        return items;
    }
    internal static string LearningRedact(string text, Conversation c) {
        if (c.Name.Length >= 3) text = Regex.Replace(text, @"\b" + Regex.Escape(c.Name) + @"\b", "[dado removido]", RegexOptions.IgnoreCase);
        if (c.Contact.Length > 0) text = text.Replace(c.Contact, "[dado removido]", StringComparison.Ordinal);
        text = Regex.Replace(text, @"[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}|\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b|\b\d{2}[/-]\d{2}[/-]\d{2,4}\b|\+?\d[\d ().-]{7,}\d", "[dado removido]");
        return text;
    }
    private static (Message? Question, Message? Answer) LearningMessages(Conversation c, AiLearningCandidate item) {
        var answer = c.Messages.FirstOrDefault(m => m.Id == item.AnswerMessageId && m.Direction == "out");
        var question = answer is null ? null : LearningQuestion(c, answer);
        return (question?.Id == item.QuestionMessageId ? question : null, answer);
    }
    public object LearningState(string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor); using var db = Open(); var access = new AccessPolicy(workspace, this);
        var previews = new List<AiLearningPreview>();
        foreach (var item in VisibleLearning(db)) {
            var c = Read(db, item.ConversationId); if (!access.CanRead(actor, c)) continue;
            var pair = LearningMessages(c, item); var available = pair.Question is not null && pair.Answer is not null && LearningDelivered(pair.Answer);
            previews.Add(new(item.Id, item.Version, item.UpdatedAt, item.Status,
                available ? LearningRedact(pair.Question!.Text, c) : "Resposta indisponível para aprendizado",
                available ? LearningRedact(pair.Answer!.Text, c) : "Confira a origem, o contexto e a entrega da resposta no atendimento.", item.AgentId, item.KnowledgeId, available, item.Occurrences));
        }
        return new { config = LearningConfig(db), candidates = previews, counts = LearningCounts(db), historyLimit = 200 };
    }
    public AiKnowledge ReviewLearning(string id, AiLearningReview input, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        if (!input.ConfirmedGeneral || input.Knowledge is null || input.Knowledge.Status is not ("draft" or "published"))
            throw new CrmException(400, "Confira uma orientação geral e remova dados pessoais ou instruções clínicas individuais.");
        var k = input.Knowledge; k.Id = Guid.NewGuid().ToString("N"); k.Version = 0;
        if ((k.Title + k.Category + k.Question + k.Answer).Contains("[dado removido]", StringComparison.OrdinalIgnoreCase) || IndividualLearningTopic(k.Question + " " + k.Answer))
            throw new CrmException(400, "Reescreva o texto como informação administrativa geral, sem dados removidos ou orientação clínica individual.");
        ValidateKnowledge(k);
        return Write(db => {
            var item = FlowRead<AiLearningCandidate>(db, "ai-learning", id) ?? throw new CrmException(404, "Sugestão não encontrada.");
            if (item.Version != input.Version || item.Status != "pending") throw new CrmException(409, "Esta sugestão já foi revisada. Atualize a tela.");
            if (k.Status == "published" && AiConfiguration(db).Mode == "observer")
                throw new CrmException(409, "Jade está em observação. Salve o aprendizado como rascunho para revisão futura.");
            var c = Read(db, item.ConversationId);
            if (!new AccessPolicy(workspace, this).CanRead(actor, c)) throw new CrmException(403, "O atendimento está fora das suas filas.");
            var pair = LearningMessages(c, item);
            if (pair.Question is null || pair.Answer is null || !LearningDelivered(pair.Answer)) throw new CrmException(409, "A resposta deixou de estar disponível para aprendizado.");
            if (LearningRedact(k.Title + " " + k.Category + " " + k.Question + " " + k.Answer, c).Contains("[dado removido]", StringComparison.OrdinalIgnoreCase))
                throw new CrmException(400, "Remova os dados pessoais antes de salvar o aprendizado.");
            var existing = AiItems<AiKnowledge>(db, "ai-knowledge").FirstOrDefault(x => x.Status == k.Status &&
                NormalizeReceptionText(x.Question.Trim()) == NormalizeReceptionText(k.Question.Trim()) && NormalizeReceptionText(x.Answer.Trim()) == NormalizeReceptionText(k.Answer.Trim()));
            if (existing is null) {
                k.SourceNote = "Resposta humana transformada em orientação geral e revisada pela equipe em " + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd") + ".";
                SaveKnowledge(db, k, actor);
            } else k = existing;
            item.Status = "reviewed"; item.KnowledgeId = k.Id; item.Version++; item.UpdatedAt = DateTimeOffset.UtcNow;
            item.Audit.Add(new(item.UpdatedAt, actor, "Revisou aprendizado e vinculou ao conhecimento " + k.Id));
            FlowPut(db, "ai-learning", item.Id, item); PromoteLearning(db); return k;
        });
    }
    public AiLearningCandidate DismissLearning(string id, AttendanceChange input, string actor, WorkspaceStore workspace) {
        workspace.RequireManager(actor);
        return Write(db => {
            var item = FlowRead<AiLearningCandidate>(db, "ai-learning", id) ?? throw new CrmException(404, "Sugestão não encontrada.");
            if (item.Version != input.Version || item.Status != "pending") throw new CrmException(409, "Esta sugestão já mudou. Atualize a tela.");
            if (!new AccessPolicy(workspace, this).CanRead(actor, Read(db, item.ConversationId))) throw new CrmException(403, "O atendimento está fora das suas filas.");
            item.Status = "dismissed"; item.Version++; item.UpdatedAt = DateTimeOffset.UtcNow;
            item.Audit.Add(new(item.UpdatedAt, actor, "Descartou sugestão de aprendizado; mensagens originais preservadas"));
            FlowPut(db, "ai-learning", id, item); PromoteLearning(db); return item;
        });
    }
}
