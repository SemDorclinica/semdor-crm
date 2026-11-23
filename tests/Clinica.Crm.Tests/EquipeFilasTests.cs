using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>Equipe › Editar perfil e folgas: a fila Retenção salva pelo mesmo caminho das outras (defeito de 18/11/2026).</summary>
public class EquipeFilasTests
{
    [Fact]
    public void Marcar_Retencao_no_perfil_salva_e_volta_na_leitura()
    {
        var dir = Directory.CreateTempSubdirectory("crm-equipe-").FullName;
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("5522999990000", "WhatsApp")] };
        _ = new Store(settings);
        var workspace = new WorkspaceStore(settings);
        var bia = workspace.Team().Single(t => t.Id == "bia");
        bia.Queues = ["Recepção", Settings.RetentionQueue];

        workspace.SaveTeam(bia, "ana");

        Assert.Equal(["Recepção", Settings.RetentionQueue], workspace.Team().Single(t => t.Id == "bia").Queues);
        Assert.Contains(Settings.RetentionQueue, Settings.Queues);
    }
}
