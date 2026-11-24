using System.Text.Json;
using Clinica.Crm;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>F2b (docs/api-para-os-apps.md §16): o corpo da Meta para localização e contato e o "enviar mais tarde". Dados fictícios.</summary>
public class EnviosDaClinicaTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("crm-f2b-").FullName;
    readonly Settings settings;
    readonly Store store;

    public EnviosDaClinicaTests()
    {
        settings = new Settings { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("5522999990000", "WhatsApp")] };
        store = new Store(settings);
    }

    public void Dispose() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    string Receber(DateTimeOffset quando)
    {
        store.Receive([new Incoming("wamid." + Guid.NewGuid().ToString("N"), "5522999990000", "5522988887777", "Paciente fictício", "Bom dia", "TEXT", quando)]);
        return store.List().Single().Id;
    }

    [Fact] public void Localizacao_e_contato_vao_no_formato_da_Meta()
    {
        var c = new Conversation { Sender = "5522999990000", Contact = "5522988887777" };
        var local = JsonSerializer.SerializeToElement(MetaWebhooks.Corpo(c, new Message { Id = "l", Type = "LOCATION", Text = "📍", Location = new(-22.9, -42.1, "Clínica Fictícia", "Rua Exemplo, 100") }));
        Assert.Equal("location", local.GetProperty("type").GetString());
        Assert.Equal(("-22.9", "-42.1", "Clínica Fictícia", "Rua Exemplo, 100"), (local.GetProperty("location").GetProperty("latitude").GetString(),
            local.GetProperty("location").GetProperty("longitude").GetString(), local.GetProperty("location").GetProperty("name").GetString(), local.GetProperty("location").GetProperty("address").GetString()));

        var contato = JsonSerializer.SerializeToElement(MetaWebhooks.Corpo(c, new Message { Id = "k", Type = "CONTACTS", Text = "👤", SharedContact = new("Dra. Fictícia Souza", "5522999991111", "Acupuntura") }));
        var k = contato.GetProperty("contacts")[0];
        Assert.Equal("contacts", contato.GetProperty("type").GetString());
        Assert.Equal(("Dra. Fictícia Souza", "+5522999991111", "5522999991111", "Acupuntura"), (k.GetProperty("name").GetProperty("formatted_name").GetString(),
            k.GetProperty("phones")[0].GetProperty("phone").GetString(), k.GetProperty("phones")[0].GetProperty("wa_id").GetString(), k.GetProperty("org").GetProperty("title").GetString()));
    }

    [Fact] public void Agendar_respeita_horario_janela_e_idempotencia()
    {
        var agora = DateTimeOffset.UtcNow;
        var id = Receber(agora.AddHours(-2));
        var envio = new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Lembrete fictício", At = agora.AddHours(1) };
        var c = store.Agendar(id, "ana", envio, agora);
        Assert.Equal(("agendada", "ana"), (Assert.Single(c.Scheduled).State, c.Scheduled[0].AgentId));
        // Repetir o mesmo pedido não duplica.
        Assert.Single(store.Agendar(id, "ana", new EnvioAgendado { Id = envio.Id, Text = envio.Text, At = envio.At }, agora).Scheduled);

        Assert.Equal(400, Assert.Throws<CrmException>(() => store.Agendar(id, "ana", new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "x", At = agora.AddSeconds(10) }, agora)).Status);
        // Texto livre depois do fim da janela (24 h após a última do paciente) é recusado já agora, dizendo até que horas vale.
        var depois = Assert.Throws<CrmException>(() => store.Agendar(id, "ana", new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "x", At = agora.AddHours(23) }, agora));
        Assert.Equal(409, depois.Status); Assert.StartsWith("Nesse horário a janela de 24 horas já terá fechado. Agende até ", depois.Message);
        // Com modelo pode.
        Assert.Equal(2, store.Agendar(id, "ana", new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "", At = agora.AddHours(23), Template = new("recall_semdor", "pt_BR", ["Paciente"]) }, agora).Scheduled.Count);
    }

    [Fact] public void Cancelar_e_de_quem_agendou_ou_da_gestao()
    {
        var agora = DateTimeOffset.UtcNow;
        var id = Receber(agora);
        var envio = new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Até amanhã", At = agora.AddHours(1) };
        store.Agendar(id, "ana", envio, agora);
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.CancelarAgendamento(id, "bia", envio.Id, gestao: false)).Status);
        Assert.Equal("cancelada", store.CancelarAgendamento(id, "bia", envio.Id, gestao: true).Scheduled[0].State);
        Assert.Empty(store.PegarVencidos(agora.AddDays(2)));
    }

    sealed class Provedor : IMessageSender
    {
        public List<Message> Enviadas { get; } = [];
        public Task<SendResult> Send(Conversation c, Message m) { Enviadas.Add(m); return Task.FromResult(new SendResult("accepted", null, "wamid.ag")); }
    }

    [Fact] public async Task O_trabalhador_envia_o_vencido_como_resposta_de_quem_agendou_e_so_uma_vez()
    {
        var agora = DateTimeOffset.UtcNow;
        var id = Receber(agora);
        var envio = new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Mensagem agendada fictícia", At = agora.AddMinutes(5) };
        store.Agendar(id, "ana", envio, agora);
        var provedor = new Provedor();
        var worker = new EnviosAgendadosWorker(store, provedor, new RichMessaging(settings, new HttpClient()), null!, NullLogger<EnviosAgendadosWorker>.Instance);

        Assert.Equal(0, await worker.EnviarVencidosAsync(agora));
        Assert.Equal(1, await worker.EnviarVencidosAsync(agora.AddMinutes(6)));
        Assert.Equal(0, await worker.EnviarVencidosAsync(agora.AddMinutes(7)));

        var c = store.Get(id);
        var m = c.Messages.Single(x => x.Direction == "out");
        Assert.Equal(("ana", "Mensagem agendada fictícia", "accepted", "wamid.ag"), (m.AgentId, m.Text, m.Status, m.ProviderId));
        Assert.Equal(("enviada", envio.Id), (c.Scheduled[0].State, c.Scheduled[0].MessageId));
        Assert.Single(provedor.Enviadas);
    }

    sealed class ProvedorRecusa : IMessageSender
    {
        public Task<SendResult> Send(Conversation c, Message m) => Task.FromResult(new SendResult("failed", "A Meta recusou o envio (HTTP 400): Re-engagement message."));
    }

    [Fact] public async Task Recusa_do_provedor_vira_falhou_com_a_frase_na_conversa_e_nao_tenta_de_novo()
    {
        var agora = DateTimeOffset.UtcNow;
        var id = Receber(agora);
        var envio = new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Recusada", At = agora.AddMinutes(1) };
        store.Agendar(id, "ana", envio, agora);
        var worker = new EnviosAgendadosWorker(store, new ProvedorRecusa(), new RichMessaging(settings, new HttpClient()), null!, NullLogger<EnviosAgendadosWorker>.Instance);

        await worker.EnviarVencidosAsync(agora.AddMinutes(2));
        await worker.EnviarVencidosAsync(agora.AddMinutes(3));

        var c = store.Get(id);
        Assert.Equal(("falhou", "A Meta recusou o envio (HTTP 400): Re-engagement message."), (c.Scheduled[0].State, c.Scheduled[0].Error));
        Assert.Equal("failed", Assert.Single(c.Messages, m => m.Direction == "out").Status);
        Assert.Contains(c.Audit, a => a.Action.StartsWith("A mensagem agendada para ") && a.Action.Contains("não saiu"));
    }
}
