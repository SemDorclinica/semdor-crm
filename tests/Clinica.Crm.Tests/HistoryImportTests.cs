using System.Text.Json;
using Clinica.Crm;
using Clinica.Crm.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A importação do histórico do celular (coexistência): webhooks <c>history</c> e <c>smb_app_state_sync</c> no
/// formato da documentação da Meta, com números, nomes e textos FICTÍCIOS. Prova que nada dispara (PARAR,
/// confirmação, reabertura, "precisa responder", janela de 24 h), que a repetição não duplica, que contato só
/// muda nome e que a equipe não vira paciente.
/// </summary>
public sealed class HistoryImportTests : IDisposable
{
    const string Oficial = "5522999990000";
    const string PhoneId = "1098765432101";
    const string Paciente = "5522988887777";
    const string Medico = "5522977776666";
    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", PhoneId, Oficial,
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v25.0");
    static readonly DateTimeOffset Agora = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    readonly string directory = Path.Combine(Path.GetTempPath(), "crm-historico-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;

    public HistoryImportTests()
    {
        Directory.CreateDirectory(directory);
        settings = new() { Demo = true, Database = Path.Combine(directory, "crm.db"), Agents = [new("ana", "Ana Souza")], Inboxes = [new(Oficial, "WhatsApp oficial")], Meta = Opcoes };
        store = new Store(settings);
    }

    public void Dispose() { try { Directory.Delete(directory, true); } catch (IOException) { } }

    // ---------- os webhooks, no formato da documentação ----------

    static string Valor(string campo, string valor, string phoneId = PhoneId) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"102290129340398\",\"changes\":[{\"field\":\"" + campo + "\",\"value\":{" +
        "\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"" + phoneId + "\"}," + valor + "}}]}]}";

    static long Epoch(DateTimeOffset d) => d.ToUnixTimeSeconds();

    static string Historico(string contato, params string[] mensagens) => "\"history\":[{\"metadata\":{\"phase\":1,\"chunk_order\":1,\"progress\":55},\"threads\":[{\"id\":\"" + contato
        + "\",\"context\":{\"wa_id\":\"" + contato + "\",\"user_id\":\"BR.1234567890\"},\"messages\":[" + string.Join(",", mensagens) + "]}]}]";

    static string DoPaciente(string id, string contato, DateTimeOffset em, string texto) =>
        "{\"from\":\"" + contato + "\",\"from_user_id\":\"BR.1234567890\",\"id\":\"" + id + "\",\"timestamp\":\"" + Epoch(em) + "\",\"type\":\"text\",\"text\":{\"body\":\"" + texto + "\"},\"history_context\":{\"status\":\"READ\"}}";

    static string DaClinica(string id, DateTimeOffset em, string texto) =>
        "{\"from\":\"" + Oficial + "\",\"id\":\"" + id + "\",\"timestamp\":\"" + Epoch(em) + "\",\"type\":\"text\",\"text\":{\"body\":\"" + texto + "\"},\"history_context\":{\"status\":\"DELIVERED\"}}";

    static string Placeholder(string id, string contato, DateTimeOffset em) =>
        "{\"from\":\"" + contato + "\",\"from_user_id\":\"BR.1234567890\",\"id\":\"" + id + "\",\"timestamp\":\"" + Epoch(em) + "\",\"type\":\"media_placeholder\",\"history_context\":{\"status\":\"READ\"}}";

    static string MidiaAParte(string id, string contato, DateTimeOffset em, string mediaId) => Valor("history",
        "\"messages\":[{\"from\":\"" + contato + "\",\"id\":\"" + id + "\",\"timestamp\":\"" + Epoch(em) + "\",\"type\":\"image\",\"image\":{\"caption\":\"Exame de teste\",\"mime_type\":\"image/jpeg\",\"sha256\":\"abc\",\"id\":\"" + mediaId + "\"}}]");

    static string Contatos(params string[] itens) => Valor("smb_app_state_sync", "\"state_sync\":[" + string.Join(",", itens) + "]");

    static string Contato(string telefone, string nome, string acao = "add") =>
        "{\"type\":\"contact\",\"contact\":{\"full_name\":\"" + nome + "\",\"first_name\":\"" + nome.Split(' ')[0] + "\",\"phone_number\":\"" + telefone + "\",\"user_id\":\"BR.99\"},\"action\":\"" + acao + "\",\"metadata\":{\"timestamp\":\"" + Epoch(Agora) + "\"}}";

    static LoteDoHistorico Ler(string json) { using var d = JsonDocument.Parse(json); return HistoryImport.Ler(d.RootElement, Opcoes, Agora); }

    Conversation Conversa(string contato) => store.List().Single(c => c.Contact == contato && c.Sender == Oficial);

    // ---------- leitura ----------

    [Fact]
    public void A_leitura_separa_o_que_a_clinica_mandou_do_que_o_paciente_mandou_e_so_aceita_o_numero_oficial()
    {
        var json = Valor("history", Historico(Paciente,
            DoPaciente("wamid.H1", Paciente, Agora.AddDays(-30), "Bom dia, tem horario?"),
            DaClinica("wamid.H2", Agora.AddDays(-30).AddMinutes(5), "Temos sim, quinta as 10h.")));
        var lote = Ler(json);
        Assert.Equal(Oficial, lote.Sender);
        Assert.Collection(lote.Mensagens,
            m => Assert.Equal(("wamid.H1", Paciente, false), (m.Id, m.Contato, m.DaClinica)),
            m => Assert.Equal(("wamid.H2", Paciente, true), (m.Id, m.Contato, m.DaClinica)));
        Assert.Empty(Ler(json.Replace(PhoneId, "5555555555555")).Mensagens); // outro número: ignorado inteiro
        Assert.True(HistoryImport.TemHistorico(JsonDocument.Parse(json).RootElement));
        Assert.False(HistoryImport.TemHistorico(JsonDocument.Parse(Valor("messages", "\"messages\":[]")).RootElement));
    }

    [Fact]
    public void Recusa_do_celular_e_conversa_sem_telefone_sao_contadas_e_nada_importam()
    {
        var recusa = "{\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"" + PhoneId + "\"}," +
            "\"history\":[{\"errors\":[{\"code\":2593109,\"title\":\"History sync is turned off by the business from the WhatsApp Business App\"," +
            "\"message\":\"History sync is turned off by the business from the WhatsApp Business App\",\"error_data\":{\"details\":\"History sharing is turned off by the business\"}}]}]}";
        var lote = Ler(recusa);
        Assert.True(lote.Recusado);
        Assert.Empty(lote.Mensagens);
        Assert.True(HistoryImport.TemHistorico(JsonDocument.Parse(recusa).RootElement));

        var semTelefone = Ler(Valor("history", "\"history\":[{\"metadata\":{\"phase\":0,\"chunk_order\":1,\"progress\":100},\"threads\":[{\"id\":\"BR.777\",\"context\":{\"user_id\":\"BR.777\"},\"messages\":[" +
            "{\"from_user_id\":\"BR.777\",\"id\":\"wamid.S1\",\"timestamp\":\"" + Epoch(Agora.AddDays(-2)) + "\",\"type\":\"text\",\"text\":{\"body\":\"oi\"}}]}]}]"));
        Assert.Equal(1, semTelefone.SemTelefone);
        Assert.Empty(semTelefone.Mensagens);

        store.ImportarHistorico(lote);
        Assert.True(store.ResumoDaImportacao().CelularRecusou);
        Assert.Empty(store.List());
    }

    // ---------- importação ----------

    [Fact]
    public void Conversa_nova_nasce_encerrada_com_a_data_original_e_PARAR_ou_SIM_antigo_nao_dispara_nada()
    {
        var antes = Agora.AddDays(-40);
        var r = store.ImportarHistorico(Ler(Valor("history", Historico(Paciente,
            DaClinica("wamid.C1", antes, "Lembrete: sua consulta e amanha. Confirma?"),
            DoPaciente("wamid.C2", Paciente, antes.AddMinutes(3), "SIM"),
            DoPaciente("wamid.C3", Paciente, antes.AddMinutes(4), "PARAR")))));

        Assert.Equal((3, 0, 1), (r.Importadas, r.Repetidas, r.ConversasNovas));
        var c = Conversa(Paciente);
        Assert.True(c.Closed);
        Assert.Null(c.AgentId);
        Assert.Equal(default, c.LastIncoming);                 // a janela de 24 h não abre com mensagem antiga
        Assert.Equal(antes.AddMinutes(4), c.UpdatedAt);        // a conversa não sobe para o topo da caixa
        Assert.All(c.Messages, m => Assert.Equal(HistoryImport.StatusImportada, m.Status));
        Assert.Equal(new[] { "out", "in", "in" }, c.Messages.Select(m => m.Direction));
        Assert.Equal(HistoryImport.AgenteCelular, c.Messages[0].AgentId);
        Assert.Equal(antes, c.Messages[0].At);
        // Nenhum fluxo: só as duas linhas da importação na trilha — nada de reabertura, PARAR, confirmação ou roteamento.
        Assert.All(c.Audit, a => Assert.Equal("Sistema", a.Actor));
        Assert.Equal(2, c.Audit.Count);
        Assert.DoesNotContain(c.Audit, a => a.Action.Contains("Reaberta") || a.Action.Contains("acompanhamento retomado") || a.Action.Contains("PARAR", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(store.Jobs());
    }

    [Fact]
    public void Repeticao_da_Meta_nao_duplica_e_a_mensagem_ja_recebida_ao_vivo_tambem_nao()
    {
        store.Receive([new("wamid.R1", Oficial, Paciente, "Paciente", "Oi", "TEXT", Agora.AddDays(-1))]);
        var json = Valor("history", Historico(Paciente,
            DoPaciente("wamid.R1", Paciente, Agora.AddDays(-1), "Oi"),
            DoPaciente("wamid.R2", Paciente, Agora.AddDays(-3), "Mensagem antiga")));
        var primeira = store.ImportarHistorico(Ler(json));
        var segunda = store.ImportarHistorico(Ler(json));
        Assert.Equal((1, 1), (primeira.Importadas, primeira.Repetidas));
        Assert.Equal((0, 2), (segunda.Importadas, segunda.Repetidas));
        Assert.Equal(2, Conversa(Paciente).Messages.Count);
    }

    [Fact]
    public void Na_conversa_que_ja_existe_a_antiga_entra_na_ordem_da_data_sem_reabrir_nem_mexer_no_acompanhamento()
    {
        store.Receive([new("wamid.V1", Oficial, Paciente, "Maria de Teste", "Quero remarcar", "TEXT", Agora.AddHours(-2))]);
        var antes = Conversa(Paciente);
        store.ImportarHistorico(Ler(Valor("history", Historico(Paciente, DoPaciente("wamid.V0", Paciente, Agora.AddDays(-20), "Conversa de outubro")))));
        var depois = Conversa(Paciente);
        Assert.Equal(new[] { "wamid.V0", "wamid.V1" }, depois.Messages.Select(m => m.Id));
        Assert.Equal((antes.Closed, antes.FollowupState, antes.LastIncoming, antes.UpdatedAt, antes.AgentId, antes.Queue),
            (depois.Closed, depois.FollowupState, depois.LastIncoming, depois.UpdatedAt, depois.AgentId, depois.Queue));
    }

    [Fact]
    public void Conversa_com_alguem_da_equipe_nao_vira_conversa_de_paciente()
    {
        var r = store.ImportarHistorico(Ler(Valor("history", Historico(Medico, DoPaciente("wamid.M1", Medico, Agora.AddDays(-5), "Quem tenho amanha?")))),
            contato => contato == Medico);
        Assert.Equal((0, 1), (r.Importadas, r.DaEquipe));
        Assert.Empty(store.List());
    }

    [Fact]
    public void Contato_do_celular_so_troca_o_numero_pelo_nome_e_nunca_cria_conversa()
    {
        store.Receive([new("wamid.N1", Oficial, Paciente, Paciente, "Oi", "TEXT", Agora.AddHours(-1))]);
        store.Receive([new("wamid.N2", Oficial, "5522966665555", "Joana Ficticia", "Oi", "TEXT", Agora.AddHours(-1))]);
        var r = store.ImportarHistorico(Ler(Contatos(
            Contato(Paciente, "Maria de Teste"),          // conversa mostra o número: ganha o nome
            Contato("5522966665555", "Outro Nome"),       // já tem nome: fica como está
            Contato("5522955554444", "Sem Conversa"),     // não tem conversa: nada é criado
            Contato(Medico, "Doutor de Teste", "remove"))));
        Assert.Equal(1, r.NomesAtualizados);
        Assert.Equal("Maria de Teste", Conversa(Paciente).Name);
        Assert.Equal("Joana Ficticia", Conversa("5522966665555").Name);
        Assert.Equal(2, store.List().Count);
    }

    [Fact]
    public void Midia_dos_ultimos_14_dias_guarda_a_referencia_e_a_mais_antiga_nao()
    {
        var recente = Agora.AddDays(-3); var velha = Agora.AddDays(-30);
        store.ImportarHistorico(Ler(Valor("history", Historico(Paciente, Placeholder("wamid.F1", Paciente, recente), Placeholder("wamid.F2", Paciente, velha)))));
        var midias = Ler(MidiaAParte("wamid.F1", Paciente, recente, "1234567890"));
        Assert.Single(midias.Midias);
        Assert.Empty(Ler(MidiaAParte("wamid.F2", Paciente, velha, "1234567891")).Midias);
        Assert.Equal(1, store.ImportarHistorico(midias).MidiasGuardadas);

        var c = Conversa(Paciente);
        var f1 = c.Messages.Single(m => m.Id == "wamid.F1");
        Assert.Equal(("meta-media:1234567890", "IMAGE", "Exame de teste"), (f1.MediaUrl, f1.Type, f1.Text));
        var f2 = c.Messages.Single(m => m.Id == "wamid.F2");
        Assert.Null(f2.MediaUrl);
        Assert.Contains("14 dias", f2.Text);
    }

    [Fact]
    public void Midia_que_chega_antes_do_bloco_e_aplicada_quando_a_mensagem_chega()
    {
        var em = Agora.AddDays(-2);
        Assert.Equal(0, store.ImportarHistorico(Ler(MidiaAParte("wamid.P1", Paciente, em, "555"))).MidiasGuardadas);
        var r = store.ImportarHistorico(Ler(Valor("history", Historico(Paciente, Placeholder("wamid.P1", Paciente, em)))));
        Assert.Equal(1, r.MidiasGuardadas);
        Assert.Equal("meta-media:555", Conversa(Paciente).Messages.Single().MediaUrl);
    }

    // ---------- a fila ----------

    [Fact]
    public void A_fila_guarda_no_banco_tem_teto_e_recusa_corpo_grande_demais()
    {
        Assert.True(store.GuardarLoteDoHistorico("{}"));
        Assert.False(store.GuardarLoteDoHistorico(new string('x', HistoryImport.TetoDoCorpo + 1)));
        for (var i = 1; i < HistoryImport.TetoDaFila; i++) Assert.True(store.GuardarLoteDoHistorico("{}"));
        Assert.False(store.GuardarLoteDoHistorico("{}"));
        Assert.Equal(2, store.ResumoDaImportacao().Recusados);
        // Sobrevive a um reinício: a fila é do banco.
        Assert.NotNull(new Store(settings).ProximoLoteDoHistorico());
    }

    [Fact]
    public async Task O_servico_importa_a_fila_e_espera_quando_a_lista_da_equipe_nao_vem()
    {
        store.GuardarLoteDoHistorico(Valor("history", Historico(Paciente, DoPaciente("wamid.W1", Paciente, Agora.AddDays(-1), "Oi"))));
        var semPonte = new HistoryImportWorker(store, settings, new PonteDeTeste(falha: true), NullLogger<HistoryImportWorker>.Instance);
        Assert.False(await semPonte.ProcessarUmAsync());
        Assert.NotNull(store.ProximoLoteDoHistorico()); // esperou: nada foi importado sem o filtro da equipe

        var comPonte = new HistoryImportWorker(store, settings, new PonteDeTeste(falha: false), NullLogger<HistoryImportWorker>.Instance);
        Assert.True(await comPonte.ProcessarUmAsync());
        Assert.Null(store.ProximoLoteDoHistorico());
        Assert.Single(Conversa(Paciente).Messages);

        store.GuardarLoteDoHistorico("isto não é json");
        Assert.True(await comPonte.ProcessarUmAsync());
        Assert.Equal(1, store.ResumoDaImportacao().Falhas);
    }

    sealed class PonteDeTeste(bool falha) : IClinicConnector
    {
        public bool Configured => true;
        public Task<ClinicSnapshot> Snapshot(CancellationToken ct) => throw new NotImplementedException();
        public Task<ClinicDecisionResult> Decide(ClinicDecision command, CancellationToken ct) => throw new NotImplementedException();
        public Task<StaffNumbers> StaffNumbers(CancellationToken ct) =>
            falha ? Task.FromException<StaffNumbers>(new HttpRequestException("ponte fora")) : Task.FromResult(new StaffNumbers([Medico]));
    }
}
