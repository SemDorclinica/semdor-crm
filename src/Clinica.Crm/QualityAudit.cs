using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public sealed record QualityCriterion(string Id, string Title, string Guide);
public sealed record QualityFinding(string Code, string Level, string Title, string Description, string[] MessageIds);
public sealed record QualityAnswer(string Criterion, int? Score, string Reason, string[] MessageIds);
public sealed class QualityReview
{
    public string ConversationId { get; set; } = "";
    public string SubjectId { get; set; } = "";
    public int Version { get; set; }
    public string Fingerprint { get; set; } = "";
    public string State { get; set; } = "draft";
    public QualityAnswer[] Answers { get; set; } = [];
    public string Outcome { get; set; } = "inconclusive";
    public string Feedback { get; set; } = "";
    public string Action { get; set; } = "";
    public DateTimeOffset? DueAt { get; set; }
    public bool ActionDone { get; set; }
    public string ReviewerId { get; set; } = "";
    public DateTimeOffset ReviewedAt { get; set; }
    public decimal? Score { get; set; }
    public Message[] Snapshot { get; set; } = [];
}

public sealed class QualityAudit(Settings settings, WorkspaceStore workspace)
{
    public static readonly QualityCriterion[] Criteria = [
        new("courtesy", "Cordialidade e respeito", "A comunicação foi respeitosa, acolhedora e adequada ao contexto? Avalie as palavras utilizadas; não presuma emoções ou intenções."),
        new("understanding", "Entendimento da necessidade", "A atendente identificou o pedido e esclareceu informações necessárias, sem ignorar dúvidas do paciente?"),
        new("clarity", "Clareza da orientação", "A resposta foi compreensível, específica e coerente com a pergunta? Não avalie a correção de uma conduta médica por este formulário."),
        new("resolution", "Encaminhamento e resolução", "O pedido foi resolvido ou encaminhado com responsável e próximo passo claros? Encerrar a conversa não comprova resolução."),
        new("followup", "Confirmação e continuidade", "Quando necessário, houve confirmação do entendimento, combinação do retorno e verificação de dúvidas restantes?")
    ];
    public static bool Sent(Message m) => m.Direction == "out" && m.AgentId != "automation" && m.Status is "accepted" or "delivered" or "seen" or "simulated";
    public static string[] Subjects(Conversation c) => c.Messages.Where(Sent).Select(m => m.AgentId).Append(c.AgentId).Where(a => !string.IsNullOrWhiteSpace(a)).Cast<string>().Distinct().ToArray();
    public static string Fingerprint(Conversation c) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
        c.Closed, c.Queue, c.AgentId, messages = c.Messages.Select(m => new { m.Id, m.Direction, m.Text, m.Type, m.AgentId, m.At, m.AttachmentId, m.MediaUrl, m.FileName, sent = Sent(m) })
    })))).ToLowerInvariant();
    public static List<QualityFinding> Findings(Conversation c, DateTimeOffset now)
    {
        var result = new List<QualityFinding>();
        var ordered = c.Messages.OrderBy(m => m.At).ToArray();
        var lastReply = ordered.LastOrDefault(Sent);
        var waiting = ordered.Where(m => m.Direction == "in" && (lastReply is null || m.At > lastReply.At)).ToArray();
        if (waiting.Length > 0)
        {
            var minutes = Math.Max(0, (int)(now - waiting[0].At).TotalMinutes);
            result.Add(new("awaiting", c.Closed || minutes >= 15 ? "attention" : "info", c.Closed ? "Encerrada com mensagem sem resposta posterior" : "Mensagem aguardando resposta",
                $"{minutes} min corridos desde a primeira mensagem pendente. Esse tempo inclui períodos fora do expediente e não é uma avaliação da atendente.", waiting.Select(m => m.Id).ToArray()));
        }
        var requests = ordered.Where(m => m.Direction == "in" && Regex.IsMatch(m.Text, @"não entendi|nao entendi|não resolveu|nao resolveu|não responderam|nao responderam|quero reclamar|preciso falar com", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).TakeLast(5).ToArray();
        if (requests.Length > 0) result.Add(new("clarification", "attention", "Pedido de esclarecimento ou reclamação a conferir", "Expressão localizada no texto do paciente. Leia as respostas seguintes antes de concluir se o problema permanece.", requests.Select(m => m.Id).ToArray()));
        var media = ordered.Where(m => m.Type is "AUDIO" or "VIDEO" or "IMAGE" or "DOCUMENT").ToArray();
        if (media.Length > 0) result.Add(new("media", "info", "Há anexos para revisão humana", "Esta triagem não transcreve nem interpreta áudios, imagens, vídeos ou documentos. Abra o conteúdo antes de avaliar.", media.Select(m => m.Id).ToArray()));
        var failed = ordered.Where(m => m.Direction == "out" && m.AgentId != "automation" && m.Status is "failed" or "uncertain" or "sending").ToArray();
        if (failed.Length > 0) result.Add(new("delivery", "attention", "Envio com falha ou sem confirmação", "As mensagens indicadas não contam como resposta confirmada nesta triagem. Confira o status antes de atribuir uma falha de atendimento.", failed.Select(m => m.Id).ToArray()));
        if (!ordered.Any(Sent)) result.Add(new("no_reply", "info", "Sem resposta confirmada no histórico", "Pode ser um atendimento recente ou ainda não assumido. Não há base para avaliar a cordialidade de uma resposta inexistente.", []));
        return result;
    }
    SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = settings.Database, DefaultTimeout = 10 }.ToString()); db.Open();
        using var cmd = db.CreateCommand(); cmd.CommandText = "CREATE TABLE IF NOT EXISTS quality_reviews(conversation_id TEXT NOT NULL,subject_id TEXT NOT NULL,version INTEGER NOT NULL,data TEXT NOT NULL,PRIMARY KEY(conversation_id,subject_id,version))"; cmd.ExecuteNonQuery(); return db;
    }
    public List<QualityReview> History(string actor, string? conversationId = null)
    {
        workspace.RequireManager(actor);
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM quality_reviews" + (conversationId is null ? "" : " WHERE conversation_id=$id") + " ORDER BY version DESC";
        if (conversationId is not null) cmd.Parameters.AddWithValue("$id", conversationId);
        using var rows = cmd.ExecuteReader(); var result = new List<QualityReview>(); while (rows.Read()) result.Add(JsonSerializer.Deserialize<QualityReview>(rows.GetString(0))!); return result;
    }
    public object Overview(string actor, Store store)
    {
        workspace.RequireManager(actor);
        var reviews = History(actor).GroupBy(r => (r.ConversationId, r.SubjectId)).Select(g => g.MaxBy(r => r.Version)!).ToArray();
        return new { criteria = Criteria, conversations = store.List().Select(c => new {
            c.Id, c.Name, c.Queue, c.Closed, c.AgentId, c.UpdatedAt, fingerprint = Fingerprint(c), subjects = Subjects(c),
            firstAt = c.Messages.OrderBy(m => m.At).FirstOrDefault()?.At ?? c.Audit.FirstOrDefault()?.At ?? c.UpdatedAt,
            findings = Findings(c, DateTimeOffset.UtcNow), sentCount = c.Messages.Count(Sent),
            reviews = reviews.Where(r => r.ConversationId == c.Id).Select(r => new { r.SubjectId, r.Version, r.State, r.Score, r.Outcome, r.ReviewerId, r.ReviewedAt, r.Action, r.DueAt, r.ActionDone,
                criteriaScores = r.Answers.Select(a => new { a.Criterion, a.Score }), stale = r.Fingerprint != Fingerprint(c) })
        }) };
    }
    public object Detail(string id, string actor, Store store)
    {
        workspace.RequireManager(actor); var c = store.Get(id);
        return new { conversation = c, fingerprint = Fingerprint(c), findings = Findings(c, DateTimeOffset.UtcNow), subjects = Subjects(c), criteria = Criteria, history = History(actor, id) };
    }
    public QualityReview Save(QualityReview input, string actor)
    {
        workspace.RequireManager(actor);
        using var db = Open(); using var tx = db.BeginTransaction(deferred: false); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM conversations WHERE id=$id"; cmd.Parameters.AddWithValue("$id", input.ConversationId);
        var c = cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<Conversation>(json)! : throw new CrmException(404, "Conversa não encontrada.");
        if (input.Fingerprint != Fingerprint(c)) throw new CrmException(409, "A conversa mudou durante a avaliação. Atualize a auditoria e confira as novas mensagens antes de salvar.");
        if (!Subjects(c).Contains(input.SubjectId) || !settings.Agents.Any(a => a.Id == input.SubjectId)) throw new CrmException(400, "Selecione uma atendente participante desta conversa.");
        cmd.CommandText = "SELECT MAX(version) FROM quality_reviews WHERE conversation_id=$id AND subject_id=$subject"; cmd.Parameters.AddWithValue("$subject", input.SubjectId);
        var previous = cmd.ExecuteScalar(); var version = previous is long n ? (int)n : 0;
        if (input.Version != version) throw new CrmException(409, "Outra revisão foi salva. Atualize antes de continuar.");
        if (input.State is not ("draft" or "final") || input.Outcome is not ("resolved" or "followup" or "inconclusive")) throw new CrmException(400, "Situação da revisão inválida.");
        if (input.Answers is null || input.Answers.Length != Criteria.Length || input.Answers.Select(a => a.Criterion).Distinct().Count() != Criteria.Length) throw new CrmException(400, "Preencha os cinco critérios de auditoria.");
        var hasResponse = c.Messages.Any(m => Sent(m) && m.AgentId == input.SubjectId);
        foreach (var answer in input.Answers)
        {
            if (!Criteria.Any(k => k.Id == answer.Criterion) || answer.Score is < -1 or > 2 || answer.Reason is null || answer.Reason.Length > 2000 || answer.MessageIds is null || answer.MessageIds.Length > 30
                || answer.MessageIds.Any(id => !c.Messages.Any(m => m.Id == id))) throw new CrmException(400, "Critério ou evidência inválidos.");
            if (input.State == "final" && (answer.Score is null || answer.Reason.Trim().Length < 10 || answer.Score >= 0 && answer.MessageIds.Length == 0))
                throw new CrmException(400, "Para concluir, avalie os cinco critérios e justifique cada um. Critérios avaliáveis exigem pelo menos uma mensagem como evidência.");
            if (answer.Score >= 0 && answer.Criterion is "courtesy" or "clarity" && (!hasResponse || !answer.MessageIds.Any(id => c.Messages.Any(m => m.Id == id && Sent(m) && m.AgentId == input.SubjectId))))
                throw new CrmException(400, "Cordialidade e clareza precisam de uma resposta confirmada da própria atendente como evidência. Caso contrário, use Não avaliável.");
        }
        if (input.Feedback is null || input.Feedback.Length > 4000 || input.Action is null || input.Action.Length > 2000) throw new CrmException(400, "Limite de texto excedido.");
        if (input.Action.Trim().Length > 0 && (input.DueAt is null || input.DueAt.Value.Year < 2020 || input.DueAt > DateTimeOffset.UtcNow.AddYears(2))) throw new CrmException(400, "Defina um prazo válido para o plano de ação.");
        if (input.ActionDone && string.IsNullOrWhiteSpace(input.Action)) throw new CrmException(400, "Informe a ação antes de marcá-la como concluída.");
        if (input.State == "final" && input.Outcome == "followup" && string.IsNullOrWhiteSpace(input.Action)) throw new CrmException(400, "Registre o próximo passo e o prazo para um atendimento que precisa de retorno.");
        var scores = input.Answers.Where(a => a.Score >= 0).Select(a => a.Score!.Value).ToArray();
        input.Score = input.State == "final" && scores.Length > 0 ? Math.Round((decimal)scores.Average() * 50m, 0) : null;
        input.Version = version + 1; input.ReviewerId = actor; input.ReviewedAt = DateTimeOffset.UtcNow;
        input.Snapshot = c.Messages.ToArray();
        if (string.IsNullOrWhiteSpace(input.Action)) { input.DueAt = null; input.ActionDone = false; }
        cmd.CommandText = "INSERT INTO quality_reviews VALUES($id,$subject,$version,$data)";
        cmd.Parameters.AddWithValue("$version", input.Version); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(input)); cmd.ExecuteNonQuery(); tx.Commit(); return input;
    }
}
