using Clinica.Crm;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

// O status real do envio (dez/2026): sem confirmação, o webhook resolve; senão, UM reenvio com o mesmo id; e só então a falha.
public sealed class ConfirmacaoDoEnvioTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-envio-" + Guid.NewGuid());
    readonly Store store; readonly string id;
    public ConfirmacaoDoEnvioTests()
    {
        Directory.CreateDirectory(dir);
        store = new Store(new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender1", "WhatsApp")] });
        store.Receive([new("in-1", "sender1", "5522988887777", "Paciente fictício", "Olá", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single(); id = store.Change(c.Id, "ana", "claim", new(c.Version, null, null)).Id;
    }
    Message Enviar(string texto = "Podemos ajudar?")
    {
        var r = store.Reserve(id, "ana", new(store.Get(id).Version, Guid.NewGuid().ToString(), texto));
        return r.Message;
    }
    Message Ler(string mid) => store.Get(id).Messages.Single(m => m.Id == mid);

    [Fact] public void Sem_confirmacao_reenvia_uma_vez_com_o_mesmo_id_e_so_depois_falha()
    {
        var m = Enviar(); var t0 = DateTimeOffset.UtcNow;
        store.Complete(id, m.Id, new("uncertain", "Resposta inconclusiva da Meta."));
        Assert.Equal("uncertain", Ler(m.Id).Status);
        Assert.Empty(store.ConferirEnvios(t0.AddMinutes(1)));            // ainda dentro da espera: o webhook pode chegar
        var reenvio = Assert.Single(store.ConferirEnvios(t0.AddMinutes(2).AddSeconds(5)));
        Assert.Equal(m.Id, reenvio.Message.Id);                          // o MESMO id interno vai de novo à Meta
        Assert.Equal("sending", Ler(m.Id).Status);
        Assert.Empty(store.ConferirEnvios(t0.AddMinutes(3)));            // em andamento: nada de segundo reenvio
        store.Complete(id, m.Id, new("uncertain", "Resposta inconclusiva da Meta."));
        Assert.Empty(store.ConferirEnvios(DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.Empty(store.ConferirEnvios(DateTimeOffset.UtcNow.AddMinutes(2).AddSeconds(5))); // nunca um terceiro envio
        Assert.Equal(("failed", Store.NaoConfirmou), (Ler(m.Id).Status, Ler(m.Id).Error));
        Assert.True(Store.FalhaDeEnvioPendente(store.Get(id)));
        Assert.Equal(m.Id, store.PodeReenviar(id, m.Id).Id);             // agora sim, o "Reenviar"
        Assert.Empty(store.ConferirEnvios(DateTimeOffset.UtcNow.AddHours(1)));

        store.Receipts([new(m.Id, "delivered", null, "wamid.tarde")]);   // o webhook que chega depois prevalece
        Assert.Equal(("delivered", (string?)null), (Ler(m.Id).Status, Ler(m.Id).Error));
    }

    [Fact] public void O_webhook_com_o_nosso_id_resolve_e_cancela_o_reenvio()
    {
        var m = Enviar(); var t0 = DateTimeOffset.UtcNow;
        store.Complete(id, m.Id, new("uncertain", "A Meta não confirmou o envio a tempo."));
        Assert.Throws<CrmException>(() => store.PodeReenviar(id, m.Id)); // ainda conferindo: não é falha
        Assert.False(Store.FalhaDeEnvioPendente(store.Get(id)));
        store.Receipts([new(m.Id, "accepted", null, "wamid.ok")]);       // "sent" da Meta
        Assert.Equal(("accepted", "wamid.ok"), (Ler(m.Id).Status, Ler(m.Id).ProviderId));
        Assert.Empty(store.ConferirEnvios(t0.AddMinutes(10)));
        Assert.Equal("accepted", Ler(m.Id).Status);
    }

    [Fact] public void Recibo_sem_o_nosso_id_casa_pelo_wamid_guardado()
    {
        var m = Enviar();
        store.Complete(id, m.Id, new("accepted", null, "wamid.guardado"));
        store.Receipts([new("", "seen", null, "wamid.guardado"), new("", "delivered", null, "wamid.de-ninguem")]);
        Assert.Equal("seen", Ler(m.Id).Status);
    }

    [Fact] public void Falha_que_a_Meta_mandou_nao_e_desfeita_por_um_sent_atrasado()
    {
        var m = Enviar();
        store.Complete(id, m.Id, new("accepted", null, "wamid.f"));
        store.Receipts([new(m.Id, "failed", "Número sem WhatsApp.", "wamid.f"), new(m.Id, "accepted", null, "wamid.f")]);
        Assert.Equal(("failed", "Número sem WhatsApp."), (Ler(m.Id).Status, Ler(m.Id).Error));
    }

    [Fact] public async Task A_volta_do_worker_reenvia_pelo_mesmo_caminho_do_envio()
    {
        var m = Enviar();
        store.Complete(id, m.Id, new("uncertain", "Resposta inconclusiva da Meta."));
        var enviados = new List<string>();
        var services = new ServiceCollection().AddSingleton<IMessageSender>(new Fake(enviados)).BuildServiceProvider();
        var worker = new ConfirmacaoDoEnvioWorker(store, services, NullLogger<ConfirmacaoDoEnvioWorker>.Instance);
        await worker.Rodada(default);
        Assert.Empty(enviados); // ainda na espera de 2 min
        foreach (var (c, msg) in store.ConferirEnvios(DateTimeOffset.UtcNow.AddMinutes(3)))
            store.Complete(c.Id, msg.Id, await services.GetRequiredService<IMessageSender>().Send(c, msg));
        Assert.Equal("accepted", Ler(m.Id).Status);
        Assert.Equal([m.Id], enviados);
    }

    sealed class Fake(List<string> enviados) : IMessageSender
    {
        public Task<SendResult> Send(Conversation c, Message m) { enviados.Add(m.Id); return Task.FromResult(new SendResult("accepted", null, "wamid.reenvio")); }
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
