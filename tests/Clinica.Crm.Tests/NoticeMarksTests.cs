using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

// O sino com visto/lido (out/2026): o número conta o que ela ainda não viu; o destaque, o que ainda não tratou.
public sealed class NoticeMarksTests
{
    [Fact] public void Abrir_o_sino_ve_tudo_e_o_numero_some_mas_nada_fica_lido()
    {
        var m = NoticeMarks.Empty.See(["not-coming:1", "no-answer:2"]);
        Assert.Equal(0, m.Unseen(["not-coming:1", "no-answer:2"]));
        Assert.Empty(m.Read);
    }

    [Fact] public void Aviso_novo_e_uma_chave_nova_mesmo_para_o_mesmo_horario()
    {
        var m = NoticeMarks.Empty.See(["no-answer:7"]);
        // Quem não respondeu e depois avisou que não vem volta a acender o sino.
        Assert.Equal(1, m.Unseen(["no-answer:7", "not-coming:7"]));
    }

    [Fact] public void Ler_implica_ver_e_marcar_todas_soma_sem_repetir()
    {
        var m = NoticeMarks.Empty.ReadAll(["a", "b"]).ReadAll(["b", "c", ""]);
        Assert.Equal(["a", "b", "c"], m.Read);
        Assert.Equal(["a", "b", "c"], m.Seen);
    }

    [Fact] public void Conjunto_tem_teto_e_perde_o_mais_antigo()
    {
        var m = NoticeMarks.Empty.See(Enumerable.Range(0, NoticeMarks.Cap + 10).Select(i => "k" + i));
        Assert.Equal(NoticeMarks.Cap, m.Seen.Count);
        Assert.DoesNotContain("k0", m.Seen);
        Assert.Contains("k" + (NoticeMarks.Cap + 9), m.Seen);
    }
}
