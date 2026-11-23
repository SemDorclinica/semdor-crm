using Clinica.Crm;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class DeploymentCheckTests : IDisposable {
    readonly ProductionFixture fixture = new();
    Settings Settings => Clinica.Crm.Settings.Read(fixture.Config(), fixture.Environment());
    void Initialize() { _ = new Store(Settings); }
    string Snapshot() { using var db = new SqliteConnection("Data Source=" + Settings.Database); db.Open(); using var cmd=db.CreateCommand(); cmd.CommandText="SELECT kind||':'||id||':'||data FROM workspace ORDER BY kind,id"; var rows=new List<string>(); using var reader=cmd.ExecuteReader(); while(reader.Read()) rows.Add(reader.GetString(0)); return string.Join("\n",rows); }
    void Sql(string sql) { using var db = new SqliteConnection("Data Source=" + Settings.Database); db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText=sql; cmd.ExecuteNonQuery(); }
    [Fact] public void MissingDatabaseIsNotCreatedByPreflightOrGuard() {
        var settings=Settings; Assert.Throws<InvalidOperationException>(()=>DeploymentCheck.Validate(settings));
        fixture.Values["CRM_REQUIRE_EXISTING_DATABASE"]="true";
        Assert.Throws<InvalidOperationException>(()=>DeploymentCheck.RequireExisting(settings,fixture.Config()));
        Assert.False(File.Exists(settings.Database));
    }
    [Fact] public void ProductionCannotDisableTheExistingDatabaseGuard() {
        fixture.Values["CRM_REQUIRE_EXISTING_DATABASE"]="false";
        Assert.Throws<InvalidOperationException>(()=>DeploymentCheck.RequireExisting(Settings,fixture.Config()));
        Assert.False(File.Exists(Settings.Database));
    }
    [Fact] public void NormalProductionHostRefusesAnAbsentDatabaseBeforeStoreCanCreateIt() {
        fixture.Values["CRM_REQUIRE_EXISTING_DATABASE"]="false";
        using var factory=new WebApplicationFactory<Program>().WithWebHostBuilder(b=> {
            b.UseEnvironment("Production");
            foreach(var (key,value) in fixture.Values) b.UseSetting(key,value);
            b.ConfigureAppConfiguration((_,c)=>c.AddInMemoryCollection(fixture.Values));
        });
        Assert.ThrowsAny<Exception>(()=>factory.CreateClient());
        Assert.False(File.Exists(Settings.Database));
    }
    [Fact] public void CompatibleObserverDatabaseIsReadableWithoutChangingRecords() {
        Initialize(); var before=Snapshot();
        DeploymentCheck.Validate(Settings,true); Assert.Equal(before,Snapshot());
    }
    // As tabelas que a auditoria cria com o uso também passam (26/10/2026: sem a quality_picks na lista, o CRM não subia).
    [Fact] public void TabelasDaAuditoriaCriadasComOUsoPassamNaConferencia() {
        Initialize();
        Sql("CREATE TABLE IF NOT EXISTS quality_reviews(conversation_id TEXT NOT NULL,subject_id TEXT NOT NULL,version INTEGER NOT NULL,data TEXT NOT NULL,PRIMARY KEY(conversation_id,subject_id,version))");
        Sql("CREATE TABLE IF NOT EXISTS quality_picks(conversation_id TEXT NOT NULL,subject_id TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(conversation_id,subject_id))");
        DeploymentCheck.Validate(Settings, true);
    }
    // As tabelas da importação do histórico do celular e a sqlite_sequence que o AUTOINCREMENT cria (23/11/2026: sem elas
    // na lista, nenhuma versão do CRM subia depois da primeira partida com a importação ligada).
    [Fact] public void TabelasDoHistoricoDoCelularPassamNaConferencia() {
        Initialize();
        Sql("CREATE TABLE IF NOT EXISTS history_inbox(id INTEGER PRIMARY KEY AUTOINCREMENT, received_at TEXT NOT NULL, body TEXT NOT NULL)");
        Sql("CREATE TABLE IF NOT EXISTS history_messages(sender TEXT NOT NULL, message_id TEXT NOT NULL, conversation_id TEXT NOT NULL, PRIMARY KEY(sender,message_id))");
        Sql("CREATE TABLE IF NOT EXISTS history_media_pending(sender TEXT NOT NULL, message_id TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(sender,message_id))");
        Sql("INSERT INTO history_inbox(received_at,body) VALUES('2026-11-23T10:00:00Z','{}')");
        Sql("DELETE FROM history_inbox");
        DeploymentCheck.Validate(Settings, true);
    }
    [Fact] public void ATabelaDaAmostraEAMesmaQueAAuditoriaCria() {
        Initialize();
        var auditoria = new QualityAudit(Settings, new WorkspaceStore(Settings));
        auditoria.SelecionarAmostra(new Store(Settings), DateTimeOffset.UtcNow, 5, new Random(1)); // cria quality_picks como em produção
        _ = auditoria.History(Settings.Agents[0].Id);                                              // cria quality_reviews
        DeploymentCheck.Validate(Settings, true);
    }
    [Theory][InlineData("DROP TABLE incoming")][InlineData("ALTER TABLE incoming ADD COLUMN unexpected TEXT")]
    [InlineData("CREATE TABLE unknown(id TEXT)")][InlineData("CREATE VIEW private_view AS SELECT * FROM workspace")]
    [InlineData("UPDATE workspace SET data='invalid' WHERE kind='ai-config'")]
    public void MissingOrChangedSchemaAndInvalidRecordsAreRefused(string sql) {
        Initialize(); Sql(sql); Assert.ThrowsAny<Exception>(()=>DeploymentCheck.Validate(Settings));
    }
    [Theory][InlineData("UPDATE workspace SET data=json_set(data,'$.Mode','automatic') WHERE kind='ai-config'")]
    [InlineData("INSERT INTO workspace VALUES('ai-knowledge','published','{\"Status\":\"published\"}')")]
    [InlineData("INSERT INTO workspace VALUES('ai-training','published','{\"Status\":\"published\"}')")]
    public void ObserverAndUnpublishedBaseRemainRequired(string sql) {
        Initialize(); Sql(sql); Assert.Throws<InvalidOperationException>(()=>DeploymentCheck.Validate(Settings));
    }
    [Theory][InlineData("INSERT INTO workspace VALUES('flowjob','stale','{\"State\":\"processing\"}')")]
    [InlineData("INSERT INTO conversations VALUES('fictitious','sender','contact','{\"Id\":\"fictitious\",\"Messages\":[{\"Status\":\"sending\"}]}')")]
    public void CodeSwitchRequiresIdleButRestartCanStillRecoverInterruptedWork(string sql) {
        Initialize(); Sql(sql); Assert.Throws<InvalidOperationException>(()=>DeploymentCheck.Validate(Settings,true));
        DeploymentCheck.Validate(Settings,false);
    }
    [Fact] public void OfflineInitializationDoesNotOverwriteAnExistingDatabase() {
        fixture.Values["CRM_SEND_ENABLED"]="false";
        Assert.Equal(0,DeploymentCheck.Execute("--crm-initialize-installation",fixture.Config(),fixture.Environment()));
        var before=Snapshot();
        Assert.Equal(1,DeploymentCheck.Execute("--crm-initialize-installation",fixture.Config(),fixture.Environment()));
        Assert.Equal(before,Snapshot());
    }
    [Fact] public void OfflineCommandRefusesLiveDatabaseLeaseAndEnabledSending() {
        Initialize(); fixture.Values["CRM_SEND_ENABLED"]="false";
        using(var lease=new FileStream(Settings.Database+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            Assert.Equal(1,DeploymentCheck.Execute("--crm-check-installation",fixture.Config(),fixture.Environment()));
        fixture.Values["CRM_SEND_ENABLED"]="true";
        Assert.Equal(1,DeploymentCheck.Execute("--crm-check-installation",fixture.Config(),fixture.Environment()));
    }
    [Fact] public void RestorationMarkerPreventsOfflineProductionActivation() {
        Initialize(); fixture.Values["CRM_SEND_ENABLED"]="false";
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Settings.Database)!,RecoveryGuard.Marker),"{}");
        Assert.Equal(1,DeploymentCheck.Execute("--crm-check-installation",fixture.Config(),fixture.Environment()));
    }
    public void Dispose() { SqliteConnection.ClearAllPools(); fixture.Dispose(); }
}
