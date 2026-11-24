using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class EncerramentoEAssinaturaTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "crm-inatividade-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;
    static readonly Func<DateTimeOffset, DateTimeOffset, TimeSpan> Corrido = (de, ate) => ate - de;

    public EncerramentoEAssinaturaTests()
    {
        Directory.CreateDirectory(directory);
        settings = new() { Demo = true, InactivityClose = true, AgentSignature = true, Database = Path.Combine(directory, "crm.db"),
            Agents = [new("ana", "Ana Souza"), new("bia", "Bia • Recepção")], Inboxes = [new("5511000000001", "Teste")] };
        store = new(settings);
    }
    public void Dispose() { try { Directory.Delete(directory, true); } catch (IOException) { } }

    Conversation Recebe(string texto, DateTimeOffset em, string contato = "5511999990001")
    {
        store.Receive([new(Guid.NewGuid().ToString(), settings.Inboxes[0].Sender, contato, "Paciente", texto, "TEXT", em)]);
        return store.List().Single(c => c.Contact == contato);
    }
    Conversation Responde(Conversation c, string texto = "Bom dia, em que posso ajudar?")
    {
        c = store.TakeHuman(c.Id, "ana", c.Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), texto);
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new("accepted"));
        return store.Get(c.Id);
    }
    /// <summary>Nov/2026, pedido do dono: o encerramento é SILENCIOSO — nem aviso nem despedida ao paciente.</summary>
    void NenhumaMensagemDeEncerramento(Conversation c)
    {
        Assert.DoesNotContain(store.Jobs(), j => j.ConversationId == c.Id && j.Kind is "idle-warn" or "idle-close" or "ack" or "human-ack");
        Assert.DoesNotContain(store.Get(c.Id).Messages, m => m.Direction == "out" && m.AgentId == "automation");
    }

    [Fact] public void PacienteSomeEncerraEmSilencioDepoisDeTresHorasUteis()
    {
        var c = Responde(Recebe("Oi, queria marcar", DateTimeOffset.UtcNow.AddMinutes(-5)));
        var agora = DateTimeOffset.UtcNow;
        Assert.Equal(0, store.EncerrarInativas(agora.AddHours(1), Corrido));
        Assert.Equal(0, store.EncerrarInativas(agora.AddHours(2.5), Corrido));
        Assert.False(store.Get(c.Id).Closed);
        Assert.Equal(1, store.EncerrarInativas(agora.AddHours(3.1), Corrido));
        var fechada = store.Get(c.Id);
        Assert.True(fechada.Closed);
        Assert.Equal("no_response", Assert.Single(fechada.Resolutions).Outcome);
        NenhumaMensagemDeEncerramento(fechada);
    }

    [Fact] public void AvisoEDespedidaQueFicaramNaFilaNaoSaemENaoTravamOEncerramento()
    {
        var c = Responde(Recebe("Oi", DateTimeOffset.UtcNow.AddMinutes(-5)));
        // Um aviso da versão anterior, parado na fila desta conversa (o banco de produção pode ter um).
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + settings.Database))
        {
            db.Open(); using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO workspace VALUES('flowjob','velho',json_object('Id','velho','Kind','idle-warn','State','queued','ConversationId',$c,'Text','Ainda podemos ajudar?','At',$at))";
            cmd.Parameters.AddWithValue("$c", c.Id); cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O")); cmd.ExecuteNonQuery();
        }
        Assert.Equal(1, store.EncerrarInativas(DateTimeOffset.UtcNow.AddHours(4), Corrido));
        Assert.True(store.Get(c.Id).Closed);
        Assert.Equal("skipped", store.Jobs().Single(j => j.Id == "velho").State);
        Assert.False(ReceptionFlowWorker.Handles("idle-warn")); Assert.False(ReceptionFlowWorker.Handles("idle-close"));
    }

    [Fact] public void UltimaMensagemDoPacienteNuncaEncerra()
    {
        var c = Responde(Recebe("Oi", DateTimeOffset.UtcNow.AddMinutes(-10)));
        Recebe("Ainda estou esperando o horário", DateTimeOffset.UtcNow);
        Assert.Equal(0, store.EncerrarInativas(DateTimeOffset.UtcNow.AddDays(2), Corrido));
        Assert.False(store.Get(c.Id).Closed);
    }

    [Fact] public void RespostaDoPacienteAntesDoPrazoMantemAberta()
    {
        var c = Responde(Recebe("Oi", DateTimeOffset.UtcNow.AddMinutes(-10)));
        Assert.Equal(0, store.EncerrarInativas(DateTimeOffset.UtcNow.AddHours(2), Corrido));
        Recebe("Preciso sim, um momento", DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(0, store.EncerrarInativas(DateTimeOffset.UtcNow.AddHours(6), Corrido));
        Assert.False(store.Get(c.Id).Closed);
    }

    [Fact] public void ForaDaJanelaDoWhatsAppTambemEncerraSemMensagem()
    {
        var c = Responde(Recebe("Oi", DateTimeOffset.UtcNow.AddHours(-20)));
        Assert.Equal(1, store.EncerrarInativas(DateTimeOffset.UtcNow.AddHours(5), Corrido));
        Assert.True(store.Get(c.Id).Closed);
        NenhumaMensagemDeEncerramento(c);
    }

    [Fact] public void SoConfirmacaoEncerraNoFimDoDiaESemMensagem()
    {
        var confirmou = Recebe("CONFIRMAR ABCDEF123456", DateTimeOffset.UtcNow.AddMinutes(-5), "5511999990002");
        var escreveu = Recebe("Posso levar acompanhante?", DateTimeOffset.UtcNow.AddMinutes(-5), "5511999990003");
        Assert.Equal(1, store.EncerrarInativas(DateTimeOffset.UtcNow.AddDays(1), Corrido));
        var fechada = store.Get(confirmou.Id);
        Assert.True(fechada.Closed); Assert.Equal("resolved", Assert.Single(fechada.Resolutions).Outcome);
        Assert.False(store.Get(escreveu.Id).Closed);
        Assert.DoesNotContain(store.Jobs(), j => j.Kind is "idle-warn" or "idle-close");
    }

    [Fact] public void AgradecimentoDepoisDeConfirmarTambemEncerra()
    {
        var antes = DateTimeOffset.UtcNow.AddMinutes(-10);
        var agradeceu = Recebe("CONFIRMAR ABCDEF123456", antes, "5511999990004");
        Recebe("Ok, obrigada! 🙏", antes.AddMinutes(1), "5511999990004");
        var perguntou = Recebe("CONFIRMAR ABCDEF654321", antes, "5511999990005");
        Recebe("ok, posso chegar mais cedo?", antes.AddMinutes(1), "5511999990005");
        var soAgradeceu = Recebe("obrigada", antes, "5511999990006");
        var digitouConfirmo = Recebe("Confirmo", antes, "5511999990007");
        var digitouEDepoisTocou = Recebe("Sim, confirmado", antes, "5511999990008");
        Recebe("CONFIRMAR ABCDEF111111", antes.AddMinutes(1), "5511999990008");
        Assert.Equal(3, store.EncerrarInativas(DateTimeOffset.UtcNow.AddDays(1), Corrido));
        Assert.True(store.Get(agradeceu.Id).Closed);
        Assert.True(store.Get(soAgradeceu.Id).Closed);
        Assert.True(store.Get(digitouEDepoisTocou.Id).Closed);
        Assert.False(store.Get(perguntou.Id).Closed);
        Assert.False(store.Get(digitouConfirmo.Id).Closed); // sem o toque a agenda não confirmou: a recepção confere
    }

    [Theory]
    [InlineData("ok", true)] [InlineData("Obrigada!", true)] [InlineData("Tá bom, obrigado", true)] [InlineData("👍", true)]
    [InlineData("Até lá", true)] [InlineData("Confirmado", false)] [InlineData("ok?", false)] [InlineData("Obrigada, vou levar os exames", false)]
    public void Cortesia(string texto, bool esperado)
        => Assert.Equal(esperado, EncerramentoPorInatividade.Cortesia(new Message { Direction = "in", Text = texto }));

    [Fact] public void DesligadoNaoMexeEmNada()
    {
        var desligado = new Store(new Settings { Demo = true, Database = Path.Combine(directory, "crm.db"), Agents = settings.Agents, Inboxes = settings.Inboxes });
        Responde(Recebe("Oi", DateTimeOffset.UtcNow.AddHours(-5)));
        Assert.Equal(0, desligado.EncerrarInativas());
    }

    [Fact] public void ExpedienteNaoContaNoiteNemDomingo()
    {
        // Sábado 12h → segunda 8h (Brasília): 1 h no sábado + 1 h na segunda.
        var sabado = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.FromHours(-3));
        Assert.Equal(TimeSpan.FromHours(2), EncerramentoPorInatividade.Uteis(sabado, sabado.AddDays(2).AddHours(-4)));
    }

    [Fact] public void AssinaturaSaiSoNoEnvioDaEquipePeloWhatsApp()
    {
        var c = new Conversation { Sender = "5511000000001", Contact = "5511999990001" };
        var m = new Message { Direction = "out", AgentId = "ana", Text = "Bom dia, em que posso ajudar?" };
        Assert.Equal("*Ana:*\nBom dia, em que posso ajudar?", AssinaturaDaEquipe.Assinar(settings, c, m).Text);
        Assert.Equal("Bom dia, em que posso ajudar?", m.Text);
        Assert.Equal("*Bia:*\nOi", AssinaturaDaEquipe.Assinar(settings, c, new Message { Direction = "out", AgentId = "bia", Text = "Oi" }).Text);
        var automatica = new Message { Direction = "out", AgentId = "automation", Text = "Lembrete" };
        Assert.Same(automatica, AssinaturaDaEquipe.Assinar(settings, c, automatica));
        var modelo = new Message { Direction = "out", AgentId = "ana", Text = "Modelo", Template = new("semdor_recall", "pt_BR", []) };
        Assert.Same(modelo, AssinaturaDaEquipe.Assinar(settings, c, modelo));
        var sms = new Conversation { Sender = SmsChannel.Sender, Contact = "5511999990001" };
        Assert.Same(m, AssinaturaDaEquipe.Assinar(settings, sms, m));
        var desligada = new Settings { Agents = settings.Agents };
        Assert.Same(m, AssinaturaDaEquipe.Assinar(desligada, c, m));
    }
}
