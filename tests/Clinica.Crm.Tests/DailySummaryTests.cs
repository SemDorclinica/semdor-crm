using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

// O dia do CRM para a direção (caminho A): só contagens, com a mesma definição de ciclo e de
// primeira resposta da tela de indicadores — e nada do dia vizinho entra.
public sealed class DailySummaryTests {
    static readonly Agent[] Agents = [new("ana", "Ana")];
    static readonly DateOnly Dia = new(2026, 10, 15);
    // 10h da clínica (UTC-3) no dia.
    static readonly DateTimeOffset Manha = DailySummary.Inicio(Dia).AddHours(10);

    static Message In(DateTimeOffset at) => new() { Id = Guid.NewGuid().ToString(), Direction = "in", At = at };
    static Message Out(DateTimeOffset at, string status = "delivered", string? agent = "ana", string text = "Ola") =>
        new() { Id = Guid.NewGuid().ToString(), Direction = "out", At = at, AgentId = agent, Status = status, Text = text };

    [Fact] public void Conta_o_dia_pela_meia_noite_da_clinica_e_mede_a_resposta_pela_mediana() {
        var a = new Conversation { Messages = [In(Manha), Out(Manha.AddMinutes(2))], ServiceClock = new() { Starts = [new(Manha, "Recepção")] } };
        var b = new Conversation { Messages = [In(Manha.AddHours(1)), Out(Manha.AddHours(1).AddMinutes(10))], ServiceClock = new() { Starts = [new(Manha.AddHours(1), "Recepção")] } };
        var c = new Conversation { Messages = [In(Manha.AddHours(2)), Out(Manha.AddHours(2).AddMinutes(4))], ServiceClock = new() { Starts = [new(Manha.AddHours(2), "Recepção")] } };
        // Do dia seguinte: não entra.
        var amanha = new Conversation { Messages = [In(Manha.AddDays(1)), Out(Manha.AddDays(1).AddMinutes(1))], ServiceClock = new() { Starts = [new(Manha.AddDays(1), "Recepção")] } };

        var r = DailySummary.Compute(Dia, [a, b, c, amanha], Agents, [], [], Manha.AddDays(2));

        Assert.Equal(Dia, r.Day);
        Assert.Equal(3, r.ConversationsStarted);
        Assert.Equal(3, r.MessagesIn);
        Assert.Equal(3, r.MessagesOut);
        Assert.Equal(3, r.RepliesMeasured);
        Assert.Equal(240, r.MedianResponseSeconds); // 2, 4 e 10 min
        Assert.Equal(3, r.ConversationsOpen);
    }

    [Fact] public void Dia_sem_resposta_humana_nao_tem_tempo_de_resposta_e_nao_e_zero() {
        var a = new Conversation { Messages = [In(Manha)] };
        var r = DailySummary.Compute(Dia, [a], Agents, [], [], Manha.AddHours(1));
        Assert.Null(r.MedianResponseSeconds);
        Assert.Equal(0, r.RepliesMeasured);
    }

    [Fact] public void Sms_conta_segmentos_e_falhas_e_confirmacao_respondida_e_a_do_lembrete_do_dia() {
        var longo = new string('a', 200); // 2 segmentos
        var sms = new Conversation { Sender = SmsChannel.Sender, Messages = [Out(Manha, "accepted", "automation", longo), Out(Manha.AddMinutes(1), "failed", "automation")] };
        ClinicFlowJob Lembrete(string token, DateTimeOffset at) => new() { Kind = "reminder", State = "delivered", Token = token, At = at };
        var jobs = new[] {
            Lembrete("A", Manha), Lembrete("B", Manha), Lembrete("C", Manha.AddDays(-1)),
            new ClinicFlowJob { Kind = "decision", Token = "A", At = Manha.AddDays(1) },
            new ClinicFlowJob { Kind = "decision", Token = "C", At = Manha }
        };

        var r = DailySummary.Compute(Dia, [sms], Agents, [], jobs, Manha.AddDays(2));

        Assert.Equal(1, r.SmsSent);
        Assert.Equal(2, r.SmsSegments);
        Assert.Equal(1, r.SmsFailed);
        Assert.Equal(2, r.ConfirmationsAsked);
        Assert.Equal(1, r.ConfirmationsAnswered);
    }

    [Fact] public void Desfecho_do_atendimento_entra_pelo_dia_em_que_foi_registrado() {
        var c = new Conversation {
            Closed = true, ClosedAt = Manha.AddHours(1), Messages = [In(Manha)],
            Resolutions = [new("scheduled", "Marcou", "ana", Manha.AddHours(1), null)]
        };
        var r = DailySummary.Compute(Dia, [c], Agents, [], [], Manha.AddDays(1));
        Assert.Equal(1, r.Scheduled);
        Assert.Equal(1, r.ConversationsClosed);
        Assert.Equal(0, r.ConversationsOpen);
    }
}
