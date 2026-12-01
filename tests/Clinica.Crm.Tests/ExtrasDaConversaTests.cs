using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>F2c (docs/api-para-os-apps.md §17): as regras que não dependem de HTTP. Dados fictícios.</summary>
public class ExtrasDaConversaTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("crm-f2c-").FullName;
    readonly Store store;

    public ExtrasDaConversaTests()
    {
        store = new Store(new Settings { Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana")], Inboxes = [new("5522999990000", "WhatsApp")] });
    }

    public void Dispose() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    [Fact] public void Opcoes_ficam_entre_duas_e_tres_sem_repetidas_e_curtas()
    {
        Assert.Null(OpcoesDoSemDor.Limpar(["Só uma"]));
        Assert.Null(OpcoesDoSemDor.Limpar(["Igual", "igual ", ""]));
        Assert.Equal(["A", "B", "C"], OpcoesDoSemDor.Limpar(["A", "B", "C", "D"]));
        Assert.Equal(["A", "B"], OpcoesDoSemDor.Limpar(["A", new string('x', 200), "B"]));
    }

    [Fact] public async Task Demonstracao_sugere_tres_opcoes_com_o_primeiro_nome()
    {
        store.Receive([new Incoming("wamid.p1", "5522999990000", "5522988887777", "Paciente Fictícia", "Tem horário amanhã?", "TEXT", DateTimeOffset.UtcNow)]);
        var opcoes = await new SemDorSecretariaDemo().OpcoesAsync(ConversaParaIA.De(store.List().Single()), default);
        Assert.Equal(3, opcoes!.Length);
        Assert.Contains("Paciente", opcoes[0]);
    }

    [Fact] public async Task Transcricao_desligada_nao_le_o_arquivo_e_a_da_demonstracao_e_ficticia()
    {
        var lido = false;
        Assert.False(new TranscricaoDesligada().Ligada);
        Assert.Null(await new TranscricaoDesligada().TranscreverAsync(() => { lido = true; return Task.FromResult((Array.Empty<byte>(), "audio/ogg")); }, default));
        Assert.False(lido);
        Assert.Contains("fictícia", await new TranscricaoDeDemonstracao().TranscreverAsync(() => throw new InvalidOperationException(), default));
    }

    [Fact] public void Transcricao_fica_na_mensagem()
    {
        store.Receive([new Incoming("wamid.a1", "5522999990000", "5522988887777", "Paciente", "", "AUDIO", DateTimeOffset.UtcNow)]);
        var id = store.List().Single().Id;
        Assert.Equal("Texto do áudio", store.SalvarTranscricao(id, "wamid.a1", "Texto do áudio").Messages[0].Transcript);
    }

    [Fact] public void Tentar_de_novo_so_vale_para_falha_de_gente()
    {
        store.Receive([new Incoming("wamid.p1", "5522999990000", "5522988887777", "Paciente", "Oi", "TEXT", DateTimeOffset.UtcNow)]);
        var id = store.List().Single().Id;
        var r = store.Reserve(id, "ana", new Reply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Olá"));
        store.Complete(id, r.Message.Id, new SendResult("accepted"));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.PodeReenviar(id, r.Message.Id)).Status);

        var r2 = store.Reserve(id, "ana", new Reply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "De novo"));
        store.Complete(id, r2.Message.Id, new SendResult("uncertain", "A Meta não confirmou."));
        // dez/2026: a sem confirmação o CRM confere sozinho (webhook, um reenvio e só então a falha) — não se reenvia à mão.
        Assert.StartsWith("O envio desta mensagem ainda está sendo confirmado.", Assert.Throws<CrmException>(() => store.PodeReenviar(id, r2.Message.Id)).Message);

        var r3 = store.Reserve(id, "ana", new Reply(store.Get(id).Version, Guid.NewGuid().ToString("D"), "Falhou"));
        store.Complete(id, r3.Message.Id, new SendResult("failed", "A Meta recusou."));
        Assert.Equal(r3.Message.Id, store.PodeReenviar(id, r3.Message.Id).Id);
        Assert.Equal(404, Assert.Throws<CrmException>(() => store.PodeReenviar(id, "wamid.p1")).Status);
    }
}
