using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>A ficha que a recepção ligou à conversa. Nulo = ainda não conferida.</summary>
public sealed record PatientLink(int? PatientId, string Name = "", int? Version = null);

/// <summary>
/// "Quem é o paciente desta conversa?" (out/2026). O telefone não é identidade — a mãe e o
/// filho dividem o celular, e o paciente escreve do número do marido. O CRM pergunta à ponte
/// as FICHAS candidatas (pelo telefone e, se a recepção digitar, pelo nome ou documento) e a
/// recepção escolhe uma; a escolha fica gravada na conversa e passa a valer para a agenda e
/// para os avisos. A conferência é da pessoa, nunca do sistema.
/// </summary>
public sealed class PatientIdentity(Store store, AccessPolicy access, IClinicConnector clinic)
{
    public async Task<ClinicPatientCard[]> Candidates(string actor, string conversationId, string? query, CancellationToken ct)
    {
        var c = access.Require(actor, conversationId);
        if (!clinic.Configured) throw new CrmException(409, "Conecte a agenda da clínica para identificar o paciente.");
        return await clinic.Patients(new(c.Contact, string.IsNullOrWhiteSpace(query) ? null : query.Trim()), ct);
    }

    public Conversation Link(string actor, string conversationId, PatientLink input)
    {
        access.Require(actor, conversationId);
        if (input.PatientId is <= 0) throw new CrmException(400, "Escolha uma ficha válida.");
        var name = (input.Name ?? "").Trim();
        if (input.PatientId is not null && (name.Length == 0 || name.Length > 160)) throw new CrmException(400, "Informe o nome da ficha escolhida.");
        return store.LinkPatient(conversationId, actor, input.PatientId, name);
    }
}

public sealed partial class Store
{
    public Conversation LinkPatient(string id, string actor, int? patientId, string name) => Write(db =>
    {
        var c = Read(db, id);
        if (c.PatientId == patientId) return c;
        var who = settings.Agents.SingleOrDefault(a => a.Id == actor)?.Name ?? actor;
        c.Audit.Add(new(DateTimeOffset.UtcNow, who, patientId is null
            ? $"Desligou a ficha {c.PatientName} desta conversa."
            : $"Identificou o paciente: ficha {name} (nº {patientId})."));
        c.PatientId = patientId; c.PatientName = patientId is null ? "" : name;
        Save(db, c); return c;
    });
}
