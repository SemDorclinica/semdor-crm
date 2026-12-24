using System.Text.Json;
using Clinica.Crm;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A PARTIDA do CRM (dez/2026): com a IA suspensa, a abertura do banco relia a fila de envios inteira uma vez para CADA
/// conversa. Com 1.893 conversas e 4.883 itens na fila eram 9 milhões de leituras, e o CRM levava 198 s para voltar.
/// </summary>
public sealed class PartidaDoCrmTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-partida-" + Guid.NewGuid());
    public PartidaDoCrmTests() => Directory.CreateDirectory(dir);
    Settings Config() => new() { Demo = true, AiSuspended = true, Database = Path.Combine(dir, "test.db"),
        Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };

    void Gravar(Action<Action<string, string, object>> itens)
    {
        using var db = new SqliteConnection("Data Source=" + Path.Combine(dir, "test.db")); db.Open();
        using var tx = db.BeginTransaction();
        itens((tipo, id, valor) =>
        {
            using var cmd = db.CreateCommand();
            if (valor is Conversation c)
            {
                cmd.CommandText = "INSERT INTO conversations VALUES($i,$s,$c,$d)";
                cmd.Parameters.AddWithValue("$s", c.Sender); cmd.Parameters.AddWithValue("$c", c.Contact);
            }
            else { cmd.CommandText = "INSERT INTO workspace VALUES($k,$i,$d)"; cmd.Parameters.AddWithValue("$k", tipo); }
            cmd.Parameters.AddWithValue("$i", id); cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(valor, valor.GetType()));
            cmd.ExecuteNonQuery();
        });
        tx.Commit();
    }

    /// <summary>Conta a memória pedida pela abertura, e não o relógio: o número é o mesmo em máquina rápida ou lenta.</summary>
    [Fact]
    public void Abrir_o_banco_le_a_fila_uma_vez_e_nao_uma_vez_por_conversa()
    {
        _ = new Store(Config());
        Gravar(gravar =>
        {
            for (var i = 0; i < 200; i++)
            {
                var c = new Conversation { Sender = "sender", Contact = "55119999" + i.ToString("00000"), Name = "Fictício " + i };
                gravar("", c.Id, c);
                for (var j = 0; j < 3; j++)
                {
                    var item = new ClinicFlowJob { Kind = "reminder", State = "seen", ConversationId = c.Id, Text = new string('x', 300) };
                    gravar("flowjob", item.Id, item);
                }
            }
        });

        var antes = GC.GetAllocatedBytesForCurrentThread();
        var store = new Store(Config());
        var megas = (GC.GetAllocatedBytesForCurrentThread() - antes) / 1_000_000.0;

        Assert.Equal(200, store.List().Count);
        Assert.True(megas < 40, $"A partida pediu {megas:0} MB para 200 conversas e 600 itens: voltou a reler a fila por conversa?");
    }

    [Fact]
    public void A_partida_continua_cancelando_so_o_que_a_IA_tinha_na_fila()
    {
        _ = new Store(Config());
        var a = new Conversation { Sender = "sender", Contact = "5511999990001", Name = "Fictício A" };
        var b = new Conversation { Sender = "sender", Contact = "5511999990002", Name = "Fictício B", Closed = true };
        AiJob Ia(string conversa, string estado) => new() { ConversationId = conversa, State = estado };
        ClinicFlowJob Fila(string conversa, string tipo, string estado) => new() { ConversationId = conversa, Kind = tipo, State = estado, Description = "antes" };
        var ias = new[] { Ia(a.Id, "queued"), Ia(b.Id, "processing"), Ia(a.Id, "done"), Ia("conversa-que-nao-existe", "queued") };
        var filas = new[] { Fila(a.Id, "ai-reply", "queued"), Fila(b.Id, "ai-reply", "processing"), Fila(a.Id, "ai-reply", "seen"),
            Fila(b.Id, "reminder", "queued"), Fila("conversa-que-nao-existe", "ai-reply", "queued") };
        Gravar(gravar =>
        {
            gravar("", a.Id, a); gravar("", b.Id, b);
            foreach (var j in ias) gravar("ai-job", j.Id, j);
            foreach (var j in filas) gravar("flowjob", j.Id, j);
        });

        var store = new Store(Config());

        var depoisIa = store.AiJobs().ToDictionary(j => j.Id, j => j.State);
        Assert.Equal(["skipped", "skipped", "done", "queued"], ias.Select(j => depoisIa[j.Id]));
        var depois = store.Jobs().ToDictionary(j => j.Id);
        Assert.Equal(["skipped", "skipped", "seen", "queued", "queued"], filas.Select(j => depois[j.Id].State));
        Assert.Equal("Nova mensagem ou controle humano invalidou a resposta", depois[filas[0].Id].Description);
        Assert.Equal("antes", depois[filas[3].Id].Description);
    }

    [Fact]
    public void Conversa_que_estava_com_a_IA_passa_para_a_recepcao()
    {
        _ = new Store(Config());
        var aberta = new Conversation { Sender = "sender", Contact = "5511999990001", Name = "Fictício A", AttendanceMode = "ai" };
        var encerrada = new Conversation { Sender = "sender", Contact = "5511999990002", Name = "Fictício B", AttendanceMode = "ai", Closed = true };
        Gravar(gravar => { gravar("", aberta.Id, aberta); gravar("", encerrada.Id, encerrada); });

        var store = new Store(Config());

        Assert.NotEqual("ai", store.Get(aberta.Id).AttendanceMode);
        Assert.Equal("ai", store.Get(encerrada.Id).AttendanceMode);
    }

    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
