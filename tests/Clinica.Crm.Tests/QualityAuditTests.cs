using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class QualityAuditTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-quality-" + Guid.NewGuid());
    readonly Store store;
    readonly QualityAudit audit;
    public QualityAuditTests()
    {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "Clínica")] };
        store = new(settings); audit = new(settings, new WorkspaceStore(settings));
    }
    Conversation Conversation(bool reply = true)
    {
        store.Receive([new("in1", "sender", "contact", "Contato fictício", "Poderia informar os horários?", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-20))]);
        var c = store.List().Single(); c = store.Change(c.Id, "ana", "claim", new(c.Version, null, null));
        if (reply) { var r = store.Reserve(c.Id, "ana", new(c.Version, Guid.NewGuid().ToString(), "Bom dia! Temos às 10h ou 14h. Qual horário prefere?")); store.Complete(c.Id, r.Message.Id, new("simulated")); }
        return store.Get(c.Id);
    }
    QualityReview Review(Conversation c) => new() { ConversationId = c.Id, SubjectId = "ana", Fingerprint = QualityAudit.Fingerprint(c), State = "final", Outcome = "inconclusive",
        Answers = QualityAudit.Criteria.Select(k => new QualityAnswer(k.Id, 2, "Resposta objetiva e contextualizada para este exemplo.", [c.Messages.Last().Id])).ToArray() };
    [Fact] public void ManagementOnlyForListingReadingAndSaving()
    {
        var c = Conversation();
        Assert.Equal(403, Assert.Throws<CrmException>(() => audit.Overview("bia", store)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => audit.Detail(c.Id, "bia", store)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => audit.Save(Review(c), "bia")).Status);
    }
    [Fact] public void ReviewIsAttributedByServerAndVersionsPreserveEvidence()
    {
        var c = Conversation(); var input = Review(c); input.ReviewerId = "forged"; input.Score = 0;
        var first = audit.Save(input, "ana"); Assert.Equal("ana", first.ReviewerId); Assert.Equal(100m, first.Score); Assert.Equal(1, first.Version);
        var second = Review(c); second.Version = 1; second.Feedback = "Orientação complementar da gestora."; audit.Save(second, "ana");
        var history = audit.History("ana", c.Id); Assert.Equal(2, history.Count); Assert.Empty(history.Single(r => r.Version == 1).Feedback);
        Assert.Equal(c.Messages.Last().Text, history.Single(r => r.Version == 1).Snapshot.Last().Text);
        Assert.Equal(409, Assert.Throws<CrmException>(() => audit.Save(Review(c), "ana")).Status);
    }
    [Fact] public void NewMessagesInvalidateAnOpenReviewButDeliveryAcknowledgementsDoNot()
    {
        var c = Conversation(); var old = Review(c); var fp = QualityAudit.Fingerprint(c);
        store.Receipts([new(c.Messages.Last().Id, "seen")]); Assert.Equal(fp, QualityAudit.Fingerprint(store.Get(c.Id)));
        store.Receive([new("in2", "sender", "contact", "Contato fictício", "Também preciso confirmar o endereço.", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal(409, Assert.Throws<CrmException>(() => audit.Save(old, "ana")).Status);
    }
    [Fact] public void CannotRateCourtesyUsingAnotherAgentsReplyOrInventedEvidence()
    {
        var c = Conversation(); c = store.Change(c.Id, "ana", "transfer", new(c.Version, "bia", "Agendamento"));
        var input = Review(c); input.SubjectId = "bia";
        Assert.Equal(400, Assert.Throws<CrmException>(() => audit.Save(input, "ana")).Status);
        input = Review(c); input.Answers[0] = input.Answers[0] with { MessageIds = ["invented"] };
        Assert.Equal(400, Assert.Throws<CrmException>(() => audit.Save(input, "ana")).Status);
    }
    [Fact] public void FinalReviewRequiresReasonsAndEvidenceAndFollowupNeedsAction()
    {
        var c = Conversation(); var input = Review(c); input.Answers[0] = input.Answers[0] with { Reason = "", MessageIds = [] };
        Assert.Throws<CrmException>(() => audit.Save(input, "ana"));
        input = Review(c); input.Outcome = "followup"; Assert.Throws<CrmException>(() => audit.Save(input, "ana"));
        input.Action = "Confirmar a preferência de horário com o contato."; input.DueAt = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Equal(1, audit.Save(input, "ana").Version);
    }
    [Fact] public void UnassessableCriteriaDoNotBecomeZeroAndDraftHasNoScore()
    {
        var c = Conversation(); var input = Review(c); input.Answers[4] = input.Answers[4] with { Score = -1, MessageIds = [], Reason = "Ainda não há confirmação no histórico." };
        input.Answers[3] = input.Answers[3] with { Score = 0 };
        Assert.Equal(75m, audit.Save(input, "ana").Score);
        input = Review(c); input.Version = 1; input.State = "draft"; Assert.Null(audit.Save(input, "ana").Score);
    }
    [Fact] public void ClosedDoesNotMeanResolvedAndFailedSendDoesNotCountAsReply()
    {
        var c = Conversation(false); var reserve = store.Reserve(c.Id, "ana", new(c.Version, Guid.NewGuid().ToString(), "Resposta não entregue")); store.Complete(c.Id, reserve.Message.Id, new("failed"));
        c = store.Get(c.Id); c = store.Change(c.Id, "ana", "close", new(c.Version, null, null));
        var findings = QualityAudit.Findings(c, DateTimeOffset.UtcNow);
        Assert.Contains(findings, f => f.Code == "awaiting" && f.Level == "attention"); Assert.Contains(findings, f => f.Code == "delivery");
        Assert.Contains(findings, f => f.Code == "no_reply");
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
