namespace Clinica.Crm;

public static class RecoveryGuard {
    public const string Marker = "recovery-required.json";
    public static void ValidateStartup(Settings settings, IConfiguration? configuration = null) {
        if (!File.Exists(Path.Combine(Path.GetDirectoryName(settings.Database)!, Marker))) return;
        if (!settings.Demo || !string.IsNullOrEmpty(configuration?["CRM_CLINIC_URL"]) || !string.IsNullOrEmpty(configuration?["CRM_OLLAMA_URL"]) || !string.IsNullOrEmpty(configuration?["OPENAI_API_KEY"]))
            throw new InvalidOperationException("Dados restaurados aguardam conciliação. Valide a cópia isolada e libere a recuperação antes de iniciar o piloto real.");
    }
}
