using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// O CONTATO DA EQUIPE QUE VOLTA AO ACOMPANHAMENTO (out/2026, fase 2 da unificação Recepção × CRM —
// docs/modo-recepcao.md). Antes, quem escrevia ao paciente pelo CRM tinha de ir ao Acompanhamento do
// Clinica registrar "falei pelo WhatsApp" à mão — e quem esquecia deixava o caso parecendo intocado,
// para a colega chamar de novo. Agora a mensagem que alguém da equipe MANDOU (aceita pelo provedor) a
// um paciente IDENTIFICADO na conversa vira um registro na fila da clínica, e a ponte o põe no
// histórico do caso aberto dele. O desfecho ("quer marcar", "não respondeu") continua sendo da
// pessoa, no "Como foi?" do Acompanhamento: o CRM sabe que escreveu, não sabe o que o paciente quis.
//
// Um registro por conversa por dia (o histórico não vira uma linha por mensagem). Mensagem
// automática (lembrete, recall, menu) não conta: AgentId vazio — o recall já tem o registro dele.
// Nem o convite que a Recepção mandou pelo app (out/2026, decisão da direção): o app já gravou o
// contato no caso, e o aviso daqui faria o mesmo envio contar duas tentativas.
public sealed partial class Store
{
    void PlanContactNotice(SqliteConnection db, Conversation c, Message m)
    {
        if (c.PatientId is not int paciente || paciente <= 0 || string.IsNullOrEmpty(m.AgentId) || m.Direction != "out" || m.ContactRecordedByApp) return;
        var dia = TimeZoneInfo.ConvertTime(m.At, CallbackZone).ToString("yyyyMMdd");
        var id = "contact-notice-" + c.Id + "-" + dia;
        if (FlowRead<ClinicFlowJob>(db, "flowjob", id) is not null) return;
        var agente = settings.Agents.FirstOrDefault(a => a.Id == m.AgentId)?.Name ?? m.AgentId;
        FlowPut(db, "flowjob", id, new ClinicFlowJob
        {
            Id = id, Kind = "contact-notice", ConversationId = c.Id, At = DateTimeOffset.UtcNow,
            ContactNotice = new ClinicContactNotice(Guid.NewGuid().ToString("N"), paciente, m.At, SmsChannel.Is(c) ? "sms" : "whatsapp", agente),
            Description = "Registrando o contato no acompanhamento da clínica"
        });
    }
}
