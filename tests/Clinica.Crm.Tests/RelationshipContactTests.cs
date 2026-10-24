using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// Fase 2 (docs/modo-recepcao.md): a mensagem que a equipe manda pelo CRM a um paciente IDENTIFICADO
// vira um registro para o Acompanhamento do Clinica — um por conversa por dia, só o que saiu.
public sealed class RelationshipContactTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-contato-" + Guid.NewGuid().ToString("N"));
    readonly Store store;

    public RelationshipContactTests()
    {
        Directory.CreateDirectory(dir);
        var settings = new Settings { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana do balcão")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings);
    }

    string Enviar(int? paciente, string status = "accepted", bool registradoPeloApp = false)
    {
        store.Receive([new(Guid.NewGuid().ToString(), "sender", "5522999422253", "Maria Fictícia", "Oi", "TEXT", DateTimeOffset.UtcNow)]);
        var c = store.List().Single();
        if (paciente is { } p && store.Get(c.Id).PatientId != p) store.LinkPatient(c.Id, "ana", p, "Maria Fictícia");
        c = store.TakeHuman(c.Id, "ana", store.Get(c.Id).Version);
        var reply = new Reply(c.Version, Guid.NewGuid().ToString(), "Olá, Maria!", ContactRecordedByApp: registradoPeloApp);
        store.Reserve(c.Id, "ana", reply); store.Complete(c.Id, reply.Id, new(status));
        return c.Id;
    }

    ClinicFlowJob[] Avisos() => store.Jobs().Where(j => j.Kind == "contact-notice").ToArray();

    [Fact] public void Mensagem_da_equipe_a_paciente_identificado_vai_ao_acompanhamento()
    {
        Enviar(42);
        var job = Assert.Single(Avisos());
        Assert.Equal("queued", job.State);
        Assert.Equal((42, "whatsapp", "Ana do balcão"), (job.ContactNotice!.PatientId, job.ContactNotice.Channel, job.ContactNotice.Agent));
        Assert.True(Guid.TryParseExact(job.ContactNotice.CommandId, "N", out _));
    }

    [Fact] public void Um_registro_por_conversa_por_dia()
    {
        Enviar(42); Enviar(42);
        Assert.Single(Avisos());
    }

    [Fact] public void Sem_ficha_identificada_nao_registra()
    {
        Enviar(null);
        Assert.Empty(Avisos());
    }

    [Fact] public void Convite_que_o_app_ja_registrou_nao_conta_duas_vezes()
    {
        // O convite da retenção enviado pela Recepção: o app gravou o contato no caso; daqui, nada.
        Enviar(42, registradoPeloApp: true);
        Assert.Empty(Avisos());
    }

    [Fact] public void Envio_que_falhou_nao_registra()
    {
        Enviar(42, status: "failed");
        Assert.Empty(Avisos());
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }
}
