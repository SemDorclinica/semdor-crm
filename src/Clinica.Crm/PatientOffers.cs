using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// A remarcação pedida pelo PACIENTE (@SemDor, out/2026 — docs/remarcacao-pelo-paciente.md). O
/// "Remarcar" do lembrete vira pedido no # Recepção do Clinica; a recepção escolhe até 3 horários lá, e
/// a clínica põe a mensagem numa fila. Aqui o CRM:
/// <list type="number">
/// <item>busca a fila (<see cref="IClinicConnector.PatientMessages"/>) e planeja um envio na conversa
///   do paciente — a oferta com BOTÕES, ou a confirmação de remarcado em texto;</item>
/// <item>manda pelo mesmo caminho dos outros envios automáticos (<see cref="ClinicFlowWorker"/>), que
///   recusa fora da janela de 24 h, e conta o resultado à clínica (<see cref="IClinicConnector.PatientMessageAck"/>);</item>
/// <item>quando o paciente toca um horário, leva o toque à clínica (<see cref="IClinicConnector.PatientChoice"/>)
///   e responde o que ela devolver ("recebemos a sua escolha").</item>
/// </list>
/// A agenda NÃO muda aqui nem na escolha: quem remarca é a recepção, no Clinica, com um clique. Liga
/// com <c>CRM_PATIENT_OFFERS_ENABLED=true</c>; sem a variável, nada é buscado nem enviado.
/// </summary>
public static class PatientOffers
{
    public const string ChaveDeLigar = "CRM_PATIENT_OFFERS_ENABLED";
    public const string PrefixoDoBotao = "OFERTA ";

    /// <summary>Os envios que esta função cria (o worker manda) e o toque que ela leva à clínica.</summary>
    public static bool Envio(string kind) => kind is "offer" or "offer-reply";

    /// <summary>O resultado do envio já é final: a clínica pode ser avisada.</summary>
    public static bool Final(string state) => state is "accepted" or "delivered" or "seen" or "simulated" or "failed" or "blocked" or "uncertain" or "skipped";

    public static bool Entregue(string state) => state is "accepted" or "delivered" or "seen" or "simulated";
}

public sealed partial class Store
{
    /// <summary>
    /// Planeja o envio de uma mensagem da fila da clínica na conversa de WhatsApp do paciente. Devolve
    /// nulo quando planejou (ou já tinha planejado) e o MOTIVO quando não dá para mandar — sem conversa
    /// com o número, ou com a janela de 24 h fechada —, para a clínica mostrar no cartão do pedido.
    /// </summary>
    public string? PlanPatientMessage(PatientMessage m) => Write(db =>
    {
        var id = "patient-" + m.Id;
        if (FlowRead<ClinicFlowJob>(db, "flowjob", id) is not null) return (string?)null;
        if (m.Text.Length is 0 or > 1024 || m.Options.Length > 3 || m.Options.Any(o => o.Title.Length is 0 or > 20 || o.Id.Length is 0 or > 200))
            return "Mensagem inválida para o WhatsApp.";
        var chave = StaffPhone.Key(m.Phone);
        var c = chave is null ? null : All(db).Where(x => !SmsChannel.Is(x) && StaffPhone.Key(x.Contact) == chave)
            .OrderByDescending(x => x.LastIncoming).FirstOrDefault();
        if (c is null) return "Sem conversa de WhatsApp com este número no CRM.";
        if (DateTimeOffset.UtcNow - c.LastIncoming >= TimeSpan.FromHours(24))
            return "Janela de 24 h do WhatsApp fechada: o paciente não escreve há mais de um dia.";
        var job = new ClinicFlowJob
        {
            Id = id, Kind = m.Options.Length > 0 ? "offer" : "offer-reply", ConversationId = c.Id, Text = m.Text, PatientMessageId = m.Id,
            Interactive = m.Options.Length > 0 ? new InteractiveMenu(m.Text, m.Options.Select(o => new InteractiveChoice(o.Id, o.Title)).ToArray()) : null,
            Description = m.Options.Length > 0 ? "Horários oferecidos pela recepção; envio pendente" : "Confirmação da remarcação; envio pendente",
        };
        FlowPut(db, "flowjob", job.Id, job);
        return null;
    });

    /// <summary>A clínica soube o resultado do envio: não avisa de novo.</summary>
    public void PatientMessageAcked(string jobId) => Write(db =>
    {
        var j = FlowRead<ClinicFlowJob>(db, "flowjob", jobId);
        if (j is not null) { j.ClinicAcked = true; FlowPut(db, "flowjob", jobId, j); }
        return true;
    });

    /// <summary>O paciente tocou um horário: a clínica registrou e devolveu a frase a responder.</summary>
    public void PatientChoiceApplied(ClinicFlowJob job, PatientChoiceAnswer answer) => Write(db =>
    {
        var latest = FlowRead<ClinicFlowJob>(db, "flowjob", job.Id)!;
        if (latest.State == "done") return true;
        latest.State = "done";
        latest.Description = answer.Offer ? "Escolha do paciente registrada no pedido da clínica" : "Toque não reconhecido pela clínica";
        FlowPut(db, "flowjob", job.Id, latest);
        var c = Read(db, job.ConversationId);
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Agenda da clínica", latest.Description));
        if (answer.Offer && !string.IsNullOrWhiteSpace(answer.Reply)) EnqueueText(db, c, "ack", answer.Reply);
        Save(db, c);
        return true;
    });

    /// <summary>
    /// O toque num botão de oferta ("OFERTA 1A2B3C4D 2") vira um pedido à clínica — na mesma transação
    /// da entrada (sem HTTP aqui). A conversa sai do menu automático: o assunto é a remarcação.
    /// </summary>
    static bool ApplyOfferChoice(SqliteConnection db, Conversation c, Incoming input, string text)
    {
        if (!text.StartsWith(PatientOffers.PrefixoDoBotao, StringComparison.Ordinal) || text.Length > 40) return false;
        var j = new ClinicFlowJob { Kind = "offer-choice", ConversationId = c.Id, Text = text, PatientMessageId = input.Id,
            Description = "Paciente escolheu um horário; registro na clínica pendente" };
        FlowPut(db, "flowjob", j.Id, j);
        c.Menu = null;
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Paciente", j.Description));
        return true;
    }
}
