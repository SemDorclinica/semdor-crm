using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// Nov/2026, pedido do dono: "a escolha do menu poderia virar uma tag na conversa lateral para identificarmos".
// Quando o paciente escolhe o setor (botão, número ou resposta curta) ou o CRM o devolve ao setor de antes, a conversa ganha
// a ETIQUETA do setor (as etiquetas da F2, §15). Uma de setor por conversa: escolher outro troca; as manuais da equipe ficam.
// A equipe tira ou troca à mão como qualquer etiqueta. Nada vai ao paciente.
public sealed partial class Store
{
    /// <summary>Ids das etiquetas automáticas de setor: "setor-" + o nome da opção do menu sem acento.</summary>
    public const string PrefixoDaEtiquetaDeSetor = "setor-";

    public static string IdDaEtiquetaDoSetor(string setor) =>
        PrefixoDaEtiquetaDeSetor + Regex.Replace(NormalizeReceptionText(setor), "[^a-z0-9]+", "-").Trim('-');

    /// <summary>Põe na conversa a etiqueta do <paramref name="setor"/> (cria se não existir) e tira a de outro setor.</summary>
    void EtiquetarSetor(SqliteConnection db, Conversation c, string setor)
    {
        if (string.IsNullOrWhiteSpace(setor)) return;
        var id = IdDaEtiquetaDoSetor(setor);
        if (id.Length <= PrefixoDaEtiquetaDeSetor.Length) return;
        var manuais = c.Labels.Where(l => !l.StartsWith(PrefixoDaEtiquetaDeSetor, StringComparison.Ordinal)).ToList();
        if (manuais.Count >= 10) return; // o limite de 10 por conversa é da equipe: a automática não tira etiqueta manual
        GarantirEtiqueta(db, id, setor.Trim(), "Menu de atendimento", "Criou a etiqueta do setor");
        var novas = manuais.Append(id).ToList();
        if (!novas.SequenceEqual(c.Labels)) c.Labels = novas;
    }

    /// <summary>Tira da conversa a etiqueta de setor (a opção recomeça: saudação de novo, MENU, "0").
    /// As manuais da equipe ficam.</summary>
    static void LimparSetor(Conversation c)
    {
        if (c.Labels.Any(l => l.StartsWith(PrefixoDaEtiquetaDeSetor, StringComparison.Ordinal)))
            c.Labels = c.Labels.Where(l => !l.StartsWith(PrefixoDaEtiquetaDeSetor, StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// Cria a etiqueta do setor no cadastro de etiquetas, se faltar. Enquanto a gestão não salvou nenhuma, a lista mostra as
    /// de partida (Agendar, Convênio…); gravar a primeira as faria sumir — por isso elas são gravadas junto, como no
    /// <see cref="WorkspaceStore.SalvarEtiqueta"/>. Etiqueta que já existe não muda (a gestão pode ter renomeado ou arquivado).
    /// </summary>
    static void GarantirEtiqueta(SqliteConnection db, string id, string nome, string quem, string acao)
    {
        using (var existe = db.CreateCommand())
        {
            existe.CommandText = "SELECT COUNT(*) FROM workspace WHERE kind='label' AND id=$id"; existe.Parameters.AddWithValue("$id", id);
            if (Convert.ToInt64(existe.ExecuteScalar()) > 0) return;
        }
        long salvas;
        using (var conta = db.CreateCommand()) { conta.CommandText = "SELECT COUNT(*) FROM workspace WHERE kind='label'"; salvas = Convert.ToInt64(conta.ExecuteScalar()); }
        var agora = DateTimeOffset.UtcNow;
        if (salvas == 0)
            foreach (var (pid, pnome) in EtiquetaDaConversa.DePartida)
                Gravar(new EtiquetaDaConversa { Id = pid, Name = pnome, Version = 1, UpdatedAt = agora });
        Gravar(new EtiquetaDaConversa { Id = id, Name = nome.Length > 30 ? nome[..30] : nome, Version = 1, UpdatedAt = agora,
            Audit = [new(agora, quem, acao)] });

        void Gravar(EtiquetaDaConversa e)
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO workspace VALUES('label',$i,$d) ON CONFLICT(kind,id) DO NOTHING";
            cmd.Parameters.AddWithValue("$i", e.Id); cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(e)); cmd.ExecuteNonQuery();
        }
    }
}
