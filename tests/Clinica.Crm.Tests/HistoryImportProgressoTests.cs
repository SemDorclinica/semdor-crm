using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// (6) O progresso da importação para a gestão e (10) as mensagens importadas fora do resumo do dia e das
/// métricas de atendimento. Números, nomes e textos FICTÍCIOS.
/// </summary>
public sealed class HistoryImportProgressoTests : IDisposable
{
    const string Oficial = "5522999990000";
    const string PhoneId = "1098765432101";
    const string Paciente = "5522988887777";
    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", PhoneId, Oficial,
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v25.0");
    static readonly Agent[] Agents = [new("ana", "Ana Souza")];

    readonly string directory = Path.Combine(Path.GetTempPath(), "crm-historico-progresso-" + Guid.NewGuid());
    readonly Store store;

    public HistoryImportProgressoTests()
    {
        Directory.CreateDirectory(directory);
        store = new Store(new Settings { Demo = true, Database = Path.Combine(directory, "crm.db"), Agents = [.. Agents], Inboxes = [new(Oficial, "WhatsApp oficial")], Meta = Opcoes });
    }

    public void Dispose() { try { Directory.Delete(directory, true); } catch (IOException) { } }

    static string Bloco(int fase, int progresso, string id, DateTimeOffset em, string contato = Paciente) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"history\",\"value\":{\"messaging_product\":\"whatsapp\"," +
        "\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"" + PhoneId + "\"},\"history\":[{\"metadata\":{\"phase\":" + fase +
        ",\"chunk_order\":1,\"progress\":" + progresso + "},\"threads\":[{\"id\":\"" + contato + "\",\"context\":{\"wa_id\":\"" + contato + "\"},\"messages\":[" +
        "{\"from\":\"" + contato + "\",\"from_user_id\":\"BR.1\",\"id\":\"" + id + "\",\"timestamp\":\"" + em.ToUnixTimeSeconds() + "\",\"type\":\"text\",\"text\":{\"body\":\"Mensagem antiga de teste\"}}]}]}]}}]}]}";

    static LoteDoHistorico Ler(string json, DateTimeOffset agora) { using var d = JsonDocument.Parse(json); return HistoryImport.Ler(d.RootElement, Opcoes, agora); }

    // ---------- (6) progresso ----------

    [Fact]
    public void O_resumo_guarda_a_fase_mais_adiantada_o_percentual_e_os_blocos()
    {
        var agora = new DateTimeOffset(2026, 11, 23, 13, 0, 0, TimeSpan.Zero);
        store.ImportarHistorico(Ler(Bloco(1, 40, "wamid.P1", agora.AddDays(-30)), agora));
        store.ImportarHistorico(Ler(Bloco(0, 100, "wamid.P2", agora.AddHours(-3)), agora)); // fora de ordem: não volta a fase
        store.ImportarHistorico(Ler(Bloco(1, 60, "wamid.P3", agora.AddDays(-40)), agora));
        var r = store.ResumoDaImportacao();
        Assert.Equal((1, 60, 3, 3), (r.Fase, r.Progresso, r.Blocos, r.Importadas));
    }

    [Fact]
    public void O_progresso_soma_puladas_e_total_e_conta_o_prazo_de_24_h_a_partir_do_cadastro()
    {
        var cadastro = new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
        var numero = new NumeroOficial { ConcluidoEm = cadastro, HistoricoPedidoEm = null };
        var resumo = new Store.ResumoDoHistorico(Importadas: 100, Repetidas: 5, DaEquipe: 10, SemTelefone: 5, Falhas: 1, Recusados: 1, Blocos: 3, Fase: 1, Progresso: 40);

        var p = HistoryImport.Progresso(resumo, naFila: 2, numero, cadastro.AddHours(4), ligado: true);
        Assert.Equal((120, 100, 20, 5, 2), (p.Recebidas, p.Importadas, p.Puladas, p.SemTelefone, p.Erros));
        Assert.Equal((cadastro.AddHours(24), false, 20), (p.PrazoAte!.Value, p.PrazoVencido, p.HorasRestantes));
        Assert.Equal(("Fase 2 de 3: até 90 dias", 2, false), (p.NomeDaFase, p.BlocosNaFila, p.Completo));
        Assert.Contains("Importando", p.Situacao);

        var vencido = HistoryImport.Progresso(new Store.ResumoDoHistorico(), 0, numero, cadastro.AddHours(25), true);
        Assert.True(vencido.PrazoVencido);
        Assert.Contains("prazo de 24 h", vencido.Situacao);

        var completo = HistoryImport.Progresso(resumo with { Fase = 2, Progresso = 100 }, 0, numero with { HistoricoPedidoEm = cadastro.AddMinutes(30) }, cadastro.AddHours(30), true);
        Assert.True(completo.Completo);
        Assert.Contains("por completo", completo.Situacao);

        Assert.Contains("desligada", HistoryImport.Progresso(resumo, 0, null, cadastro, ligado: false).Situacao);
        Assert.Null(HistoryImport.Progresso(resumo, 0, null, cadastro, true).PrazoAte);
    }

    [Fact]
    public void A_resposta_da_gestao_nao_leva_telefone_nome_texto_nem_token()
    {
        store.ImportarHistorico(Ler(Bloco(0, 100, "wamid.T1", DateTimeOffset.UtcNow.AddHours(-1)), DateTimeOffset.UtcNow));
        var json = JsonSerializer.Serialize(HistoryImport.Progresso(store.ResumoDaImportacao(), store.LotesNaFilaDoHistorico(),
            new NumeroOficial { ConcluidoEm = DateTimeOffset.UtcNow, TokenCifrado = "cifrado-de-teste", Numero = Oficial }, DateTimeOffset.UtcNow, true));
        Assert.DoesNotContain(Paciente, json);
        Assert.DoesNotContain(Oficial, json);
        Assert.DoesNotContain("Mensagem antiga", json);
        Assert.DoesNotContain("cifrado-de-teste", json);
    }

    // ---------- (10) fora do resumo do dia e das métricas ----------

    [Fact]
    public void Importada_nao_entra_no_resumo_do_dia_nem_nos_ciclos_de_atendimento()
    {
        var hoje = DateOnly.FromDateTime(DateTime.UtcNow);
        var ontem = DateTimeOffset.UtcNow.AddHours(-2);
        store.ImportarHistorico(Ler(Bloco(0, 100, "wamid.D1", ontem), DateTimeOffset.UtcNow));
        var importada = Assert.Single(store.List());
        Assert.Empty(ServiceMetrics.Calculate(importada, Agents));

        var r = DailySummary.Compute(hoje, store.List(), Agents, [], [], DateTimeOffset.UtcNow);
        Assert.Equal((0, 0, 0, 0), (r.MessagesIn, r.MessagesOut, r.ConversationsStarted, r.ConversationsClosed));
    }

    [Fact]
    public void Na_conversa_viva_o_tempo_de_resposta_ignora_a_importada()
    {
        var agora = DateTimeOffset.UtcNow;
        // O paciente escreveu agora; a importação traz, depois, uma mensagem da clínica de 10 min antes —
        // ela não pode virar "resposta" nem abrir ciclo.
        store.Receive([new("wamid.L1", Oficial, Paciente, "Paciente de Teste", "Oi", "TEXT", agora.AddMinutes(-5))]);
        var json = Bloco(0, 100, "wamid.L0", agora.AddMinutes(-10)).Replace("\"from\":\"" + Paciente + "\",\"from_user_id\":\"BR.1\"", "\"from\":\"" + Oficial + "\"");
        store.ImportarHistorico(Ler(json, agora));
        var c = store.List().Single();
        Assert.Equal(2, c.Messages.Count);
        var ciclo = Assert.Single(ServiceMetrics.Calculate(c, Agents));
        Assert.Equal(agora.AddMinutes(-5).ToUnixTimeSeconds(), ciclo.FirstIncomingAt!.Value.ToUnixTimeSeconds());
        Assert.Null(ciclo.FirstReplyAt);

        // O dia é o de Brasília (o resumo usa o fuso da clínica): com o dia UTC o teste falhava entre 00:00 e 03:00 UTC.
        var r = DailySummary.Compute(DailySummary.Hoje(agora.AddMinutes(-5)), store.List(), Agents, [], [], agora);
        Assert.Equal((1, 0), (r.MessagesIn, r.MessagesOut));
    }
}
