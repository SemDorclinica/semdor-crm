using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class AuditoriaDoAtendimentoTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "crm-auditoria-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    readonly WorkspaceStore workspace;
    readonly QualityAudit auditoria;

    public AuditoriaDoAtendimentoTests()
    {
        Directory.CreateDirectory(directory);
        // O primeiro da lista é da gestão (TeamProfiles sem login da clínica); Ana e Bia são secretárias.
        settings = new() { Demo = true, Database = Path.Combine(directory, "crm.db"),
            Agents = [new("gil", "Gil Gestor"), new("ana", "Ana Lima"), new("bia", "Bia Reis")], Inboxes = [new("5511000000001", "Teste")] };
        store = new(settings); workspace = new(settings); auditoria = new(settings, workspace);
    }
    public void Dispose() { try { Directory.Delete(directory, true); } catch (IOException) { } }

    Conversation Atendida(string contato, string pergunta, string resposta = "Bom dia! Tenho quinta às 14h, pode ser?", string quem = "ana")
    {
        store.Receive([new(Guid.NewGuid().ToString(), settings.Inboxes[0].Sender, contato, "Maria Souza", pergunta, "TEXT", DateTimeOffset.UtcNow.AddMinutes(-20))]);
        var c = store.List().Single(x => x.Contact == contato);
        c = store.TakeHuman(c.Id, quem, c.Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), resposta);
        store.Reserve(c.Id, quem, reply); store.Complete(c.Id, reply.Id, new("accepted"));
        c = store.Get(c.Id);
        return store.CloseService(c.Id, quem, new ServiceClose(c.Version, "resolved", "Horário combinado com a paciente"));
    }

    [Fact] public async Task Amostra_rascunho_do_SemDor_e_avaliacao_da_gerente()
    {
        var c = Atendida("5511999990001", "Queria marcar uma sessão");
        Assert.Equal(1, auditoria.SelecionarAmostra(store, DateTimeOffset.UtcNow, 5, new Random(1)));
        Assert.Equal(0, auditoria.SelecionarAmostra(store, DateTimeOffset.UtcNow, 5, new Random(1))); // não entra duas vezes
        Assert.Equal(1, await auditoria.PreAvaliarAsync(store, new SemDorAuditoriaDemo(), 10, CancellationToken.None));

        var item = Assert.Single(auditoria.Fila("gil", store));
        Assert.Equal(("ana", "para-conferir", QualityAudit.MotivoSorteio), (item.SubjectId, item.State, item.Reason));
        Assert.Equal(90m, item.SuggestedScore); // 2,2,2,2,1 → média 1,8 × 50
        var painel = auditoria.Painel("gil", store, 7, true);
        var ana = painel.Agents.Single(a => a.AgentId == "ana");
        Assert.Equal((1, 1, 0), (ana.Conversations, ana.Resolved, ana.Reviewed));
        Assert.Equal(1, ana.ToReview);
        Assert.DoesNotContain(painel.Agents, a => a.AgentId == "gil"); // a gestão não se audita

        var rascunho = Assert.Single(auditoria.History("gil", c.Id));
        Assert.Equal((QualityAudit.RevisorSemDor, "draft"), (rascunho.ReviewerId, rascunho.State));
        var final = auditoria.Save(new QualityReview { ConversationId = c.Id, SubjectId = "ana", Version = 1, Fingerprint = QualityAudit.Fingerprint(store.Get(c.Id)),
            State = "final", Outcome = "resolved", Feedback = "Ótimo atendimento.", Action = "",
            Answers = rascunho.Answers.Select(a => a with { Score = 2, Reason = "Conferido pela gerente." }).ToArray() }, "gil");
        Assert.Equal((2, 100m), (final.Version, final.Score));
        Assert.Equal("avaliada", Assert.Single(auditoria.Fila("gil", store)).State);
        Assert.Equal((1, 100m, 0), auditoria.Painel("gil", store, 7, true).Agents.Single(a => a.AgentId == "ana") is var x ? (x.Reviewed, x.AverageScore, x.ToReview) : default);

        var evolucao = auditoria.Evolucao("gil", store, 8);
        Assert.Equal(8, evolucao.Weeks.Length);
        Assert.Equal(DayOfWeek.Monday, evolucao.Weeks[0].DayOfWeek);
        var semana = evolucao.Agents.Single(a => a.AgentId == "ana").Weeks[^1];
        Assert.Equal((1, 100m, 1, 1), (semana.Conversations, semana.AverageScore, semana.Reviewed, semana.RepliesMeasured));
        Assert.All(evolucao.Agents.Single(a => a.AgentId == "ana").Weeks[..^1], w => Assert.Equal((0, (decimal?)null), (w.Conversations, w.AverageScore)));
    }

    [Fact] public void Reclamacao_vem_antes_do_sorteio_e_a_cota_vale_por_secretaria()
    {
        Atendida("5511999990001", "Queria marcar uma sessão");
        Atendida("5511999990002", "Não entendi o horário, quero reclamar");
        Assert.Equal(1, auditoria.SelecionarAmostra(store, DateTimeOffset.UtcNow, 1, new Random(1)));
        Assert.Equal(QualityAudit.MotivoReclamacao, Assert.Single(auditoria.Fila("gil", store)).Reason);
    }

    [Fact] public void So_a_gestao_ve_o_painel_e_a_fila()
    {
        Assert.Equal(403, Assert.Throws<CrmException>(() => auditoria.Painel("ana", store, 7, false)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => auditoria.Fila("ana", store)).Status);
        Assert.Equal(403, Assert.Throws<CrmException>(() => auditoria.Evolucao("ana", store, 8)).Status);
    }

    [Fact] public async Task Nota_sem_prova_da_propria_secretaria_vira_nao_avaliavel()
    {
        var c = Atendida("5511999990001", "Queria marcar uma sessão");
        auditoria.SelecionarAmostra(store, DateTimeOffset.UtcNow, 5, new Random(1));
        await auditoria.PreAvaliarAsync(store, new CitaSoOPaciente(), 10, CancellationToken.None);
        var r = Assert.Single(auditoria.History("gil", c.Id));
        Assert.Equal(-1, r.Answers.Single(a => a.Criterion == "courtesy").Score);   // citou só a fala do paciente
        Assert.Equal(2, r.Answers.Single(a => a.Criterion == "understanding").Score); // aqui a fala do paciente prova
        Assert.All(r.Answers, a => Assert.All(a.MessageIds, id => Assert.Contains(c.Messages, m => m.Id == id)));
    }

    [Fact] public void Transcricao_numera_e_diz_quem_falou_mascarando_numeros()
    {
        var c = Atendida("5511999990001", "Meu CPF é 123.456.789-00, queria marcar");
        var (texto, ids) = QualityAudit.Transcrever(c, "ana");
        Assert.Contains("[1] Paciente: Meu CPF é [número], queria marcar", texto);
        Assert.Contains("[2] Secretária avaliada: Bom dia!", texto);
        Assert.Equal(c.Messages.First(m => m.Direction == "in").Id, ids[1]);
    }

    sealed class CitaSoOPaciente : ISemDorAuditoria
    {
        public bool Ligada => true;
        public Task<IReadOnlyList<NotaDoSemDor>?> AvaliarAsync(string transcricao, IReadOnlyList<QualityCriterion> criterios, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<NotaDoSemDor>?>(criterios.Select(k => new NotaDoSemDor(k.Id, 2, "Citou a fala do paciente.", [1, 99])).ToList());
    }
}
