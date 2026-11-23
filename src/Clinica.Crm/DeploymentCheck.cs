using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Clinica.Crm;

// Offline commands do not build a host, start workers or call providers.
public static class DeploymentCheck {
    public static bool Requested(string[] args) => args.Length == 1 && args[0] is "--crm-check-installation" or "--crm-initialize-installation" or "--crm-hold-installation";
    public static int Execute(string command, IConfiguration config, IWebHostEnvironment env) {
        try {
            var settings = Settings.Read(config, env);
            if (!settings.Production || settings.SendEnabled) throw new InvalidOperationException();
            RecoveryGuard.ValidateStartup(settings, config);
            using var lease = new FileStream(settings.Database + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (command == "--crm-initialize-installation") {
                var directory = Path.GetDirectoryName(settings.Database)!;
                if (Directory.EnumerateFileSystemEntries(directory).Any(p => p != settings.Database + ".lock")) throw new InvalidOperationException();
                _ = new Store(settings);
            }
            Validate(settings, command == "--crm-hold-installation");
            Console.WriteLine(JsonSerializer.Serialize(new { status = "ready", schema = "crm-v1", assistant = "observer" }));
            Console.Out.Flush();
            if (command == "--crm-hold-installation") {
                var read = Task.Run(Console.ReadLine);
                if (!read.Wait(TimeSpan.FromSeconds(60)) || read.Result != "release") return 1;
            }
            return 0;
        } catch {
            Console.WriteLine(JsonSerializer.Serialize(new { status = "unavailable", error = "Instalação não validada. Confira configuração privada, banco e serviço parado." }));
            return 1;
        }
    }
    public static void RequireExisting(Settings settings, IConfiguration config) {
        if (settings.Production || config["CRM_REQUIRE_EXISTING_DATABASE"] == "true") Validate(settings);
    }
    public static void Validate(Settings settings, bool requireIdle = false) {
        if (!File.Exists(settings.Database)) throw new InvalidOperationException("Banco existente obrigatório para esta instalação.");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = settings.Database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1 }.ToString());
        db.Open(); using var tx = db.BeginTransaction(deferred: true); using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA quick_check";
        using (var reader = cmd.ExecuteReader()) { if (!reader.Read() || reader.GetString(0) != "ok" || reader.Read()) throw new InvalidOperationException("Integridade do banco não confirmada."); }
        var tables = new Dictionary<string,string[]> {
            ["conversations"] = ["id","sender","contact","data"], ["incoming"] = ["sender","message_id"],
            ["outgoing"] = ["id","conversation_id"], ["workspace"] = ["kind","id","data"],
            ["read_markers"] = ["actor","conversation_id","count"], ["quality_reviews"] = ["conversation_id","subject_id","version","data"],
            // A amostra da auditoria do atendimento (AuditoriaDoAtendimento.cs, 26/10/2026). Nasce na primeira rodada, depois da
            // partida: faltou nesta lista, e com ela no banco nem a versão anterior subia (CRM parado das 15:05 às 15:08).
            ["quality_picks"] = ["conversation_id","subject_id","data"],
            // A importação do histórico do celular (Store.HistoryImport.cs, coexistência, 23/11/2026). Também faltou aqui:
            // com elas no banco nenhuma versão subia (CRM parado às 10:56). O AUTOINCREMENT do history_inbox cria a
            // sqlite_sequence, tabela interna do SQLite que não se apaga.
            ["history_inbox"] = ["id","received_at","body"],
            ["history_messages"] = ["sender","message_id","conversation_id"],
            ["history_media_pending"] = ["sender","message_id","data"],
            ["sqlite_sequence"] = ["name","seq"]
        };
        // As tabelas que nascem com o uso (podem faltar num banco que ainda não as criou).
        string[] opcionais = ["quality_reviews", "quality_picks", "history_inbox", "history_messages", "history_media_pending", "sqlite_sequence"];
        cmd.CommandText = "SELECT type,name FROM sqlite_master WHERE type IN ('table','view','trigger')";
        var found = new List<string>();
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) {
            if (reader.GetString(0) != "table" || !tables.ContainsKey(reader.GetString(1))) throw new InvalidOperationException("Esquema não compatível.");
            found.Add(reader.GetString(1));
        }
        if (!tables.Keys.Where(n => !opcionais.Contains(n)).All(found.Contains)) throw new InvalidOperationException("Esquema não compatível.");
        foreach (var table in found) {
            cmd.CommandText = "PRAGMA table_info(" + table + ")"; var columns = new List<string>();
            using (var reader = cmd.ExecuteReader()) while (reader.Read()) columns.Add(reader.GetString(1));
            if (!columns.SequenceEqual(tables[table])) throw new InvalidOperationException("Esquema não compatível.");
        }
        cmd.CommandText = "SELECT COUNT(*) FROM workspace WHERE NOT json_valid(data) OR json_type(data)!='object'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) throw new InvalidOperationException("Configuração não compatível.");
        cmd.CommandText = "SELECT COUNT(*) FROM conversations WHERE NOT json_valid(data) OR json_type(data) IS NOT 'object' OR json_type(data,'$.Messages') IS NOT 'array' OR json_extract(data,'$.Id') IS NOT id";
        if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) throw new InvalidOperationException("Atendimento não compatível.");
        cmd.CommandText = "SELECT json_extract(data,'$.Mode') FROM workspace WHERE kind='ai-config' AND id='main'";
        if (cmd.ExecuteScalar() as string != "observer") throw new InvalidOperationException("Jade deve permanecer em observação.");
        cmd.CommandText = "SELECT COUNT(*) FROM workspace WHERE kind IN ('ai-knowledge','ai-training') AND json_extract(data,'$.Status')='published'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) throw new InvalidOperationException("A base publicada impede esta implantação.");
        if (!requireIdle) return; // Startup still recovers interrupted submissions as uncertain; a code switch must be idle.
        cmd.CommandText = "SELECT COUNT(*) FROM conversations c,json_each(c.data,'$.Messages') m WHERE json_extract(m.value,'$.Status')='sending'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) throw new InvalidOperationException("Envios em andamento exigem conferência.");
        cmd.CommandText = "SELECT COUNT(*) FROM workspace WHERE kind IN ('flowjob','ai-job') AND json_extract(data,'$.State')='processing'";
        if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) throw new InvalidOperationException("Trabalhos em andamento exigem conferência.");
    }
}
