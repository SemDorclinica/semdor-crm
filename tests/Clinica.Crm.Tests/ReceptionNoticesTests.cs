using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

// Os avisos da recepção: quem confirmou, quem não vem e quem não respondeu ao lembrete.
public sealed class ReceptionNoticesTests
{
    static readonly DateTimeOffset Agora = new(2026, 10, 20, 12, 0, 0, TimeSpan.FromHours(-3));

    static ClinicAppointment Horario(int id, double horasAteHorario, string confirmation = "pending", string answer = "",
        double? respondeuHaHoras = null, double? enviadoHaHoras = null, string status = "scheduled") =>
        new(id, id, "Paciente " + id, "55229999900" + id % 10, Agora.AddHours(horasAteHorario), "", "", "Dra. Ana", status, "rev", confirmation,
            answer, respondeuHaHoras is { } r ? Agora.AddHours(-r) : null, enviadoHaHoras is { } e ? Agora.AddHours(-e) : null);

    static ReceptionNotice[] Avisos(params ClinicAppointment[] horarios) =>
        ReceptionNotices.From(new(Agora, [], horarios), [], Agora);

    [Fact] public void Nao_vem_aparece_ate_o_horario_passar_e_vem_primeiro()
    {
        var a = Avisos(Horario(1, 20, "responded", "confirmed", respondeuHaHoras: 1), Horario(2, 30, "responded", "not-coming", respondeuHaHoras: 50));
        Assert.Equal(["not-coming", "confirmed"], a.Select(n => n.Kind));
        Assert.Empty(Avisos(Horario(3, -1, "responded", "not-coming", respondeuHaHoras: 5)));
    }

    [Fact] public void Confirmacao_antiga_sai_dos_avisos()
    {
        Assert.Empty(Avisos(Horario(1, 60, "responded", "confirmed", respondeuHaHoras: 49)));
        Assert.Single(Avisos(Horario(1, 60, "responded", "confirmed", respondeuHaHoras: 47)));
    }

    [Fact] public void Sem_resposta_so_depois_de_3h_do_envio_e_para_as_proximas_36h()
    {
        Assert.Equal("no-answer", Assert.Single(Avisos(Horario(1, 20, "notified", enviadoHaHoras: 4))).Kind);
        Assert.Empty(Avisos(Horario(2, 20, "notified", enviadoHaHoras: 2)));   // ainda dá tempo de responder
        Assert.Empty(Avisos(Horario(3, 40, "notified", enviadoHaHoras: 10)));  // longe demais para ligar já
        Assert.Empty(Avisos(Horario(4, 20, "pending")));                       // nunca foi avisado: não é "sem resposta"
        Assert.Empty(Avisos(Horario(5, 20, "notified", enviadoHaHoras: 4, status: "Cancelado")));
    }

    [Fact] public void Na_sexta_quem_nao_respondeu_para_segunda_ja_aparece()
    {
        // O lembrete da segunda sai na sexta; com só 36 h, a falta de resposta só apareceria no
        // domingo à noite, com ninguém na clínica — a mesma regra do sino do Clinica.
        var sexta = new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.FromHours(-3));
        var segunda = new ClinicAppointment(9, 9, "Paciente 9", "5522999990009", new(2026, 10, 26, 9, 0, 0, TimeSpan.FromHours(-3)),
            "", "", "Dra. Ana", "scheduled", "rev", "notified", "", null, sexta.AddHours(-4));
        Assert.Equal("no-answer", Assert.Single(ReceptionNotices.From(new(sexta, [], [segunda]), [], sexta)).Kind);
        Assert.Equal(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.FromHours(-3)), ReceptionNotices.HorizonEnd(sexta));
    }

    [Fact] public void Aviso_aponta_a_conversa_aberta_do_paciente()
    {
        var h = Horario(1, 20, "responded", "not-coming", respondeuHaHoras: 1);
        var fechada = new Conversation { Contact = h.Phone, Sender = SmsChannel.Sender, Closed = true };
        var aberta = new Conversation { Contact = h.Phone, Sender = SmsChannel.Sender };
        var n = Assert.Single(ReceptionNotices.From(new(Agora, [], [h]), [fechada, aberta], Agora));
        Assert.Equal(aberta.Id, n.ConversationId);
    }
}
