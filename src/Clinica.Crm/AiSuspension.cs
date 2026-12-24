namespace Clinica.Crm;

public sealed partial class Store {
    public const string AiSuspensionNotice = "Atendimento de IA suspenso. O foco atual é agenda e confirmações com o sistema Clínico. Histórico e base foram preservados.";
    private void SuspendAiForIntegrationPhase() => Write(db => {
        var config = AiConfiguration(db);
        if (config.Enabled || config.Mode != "observer" || config.Version == 0) {
            config.Enabled = false; config.Mode = "observer"; config.Version++; config.UpdatedAt = DateTimeOffset.UtcNow;
            config.Audit.Add(new(config.UpdatedAt, "system", AiSuspensionNotice));
            FlowPut(db, "ai-config", "main", config);
        }
        var learning = LearningConfig(db);
        if (learning.Enabled) {
            learning.Enabled = false; learning.Version++; learning.UpdatedAt = DateTimeOffset.UtcNow;
            learning.Audit.Add(new(learning.UpdatedAt, "system", "Coleta de aprendizado suspensa; registros anteriores preservados"));
            FlowPut(db, "ai-learning-config", "main", learning);
        }
        var conversas = All(db);
        CancelAi(db, conversas.Select(c => c.Id).ToHashSet());
        foreach (var c in conversas.Where(c => c.AttendanceMode == "ai" && !c.Closed)) {
            HandoffAi(db, c, "Atendimento de IA suspenso; continuidade pela recepção", false); Save(db, c);
        }
        return true;
    });
}
