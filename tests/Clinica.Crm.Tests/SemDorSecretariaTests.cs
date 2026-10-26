using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// O @SemDor das secretárias (out/2026): o que vai ao modelo (o mínimo, mascarado), a etiqueta da
/// fila (lida uma vez, guardada fora da conversa) e o motivo da falha que a gestão lê. A IA aqui é
/// FALSA — nenhum teste chama a internet.
/// </summary>
public sealed class SemDorSecretariaTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-semdor-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;

    public SemDorSecretariaTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings);
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    static Message Fala(string direcao, string texto, string tipo = "TEXT", int minutos = 0)
        => new() { Id = Guid.NewGuid().ToString(), Direction = direcao, Text = texto, Type = tipo, At = DateTimeOffset.UtcNow.AddMinutes(minutos) };

    [Theory]
    [InlineData("Meu CPF é 123.456.789-00", "Meu CPF é [número]")]
    [InlineData("liga no (11) 99999-0001 por favor", "liga no [número] por favor")]
    [InlineData("+55 11 99999 0001", "[número]")]
    [InlineData("manda para maria.silva@gmail.com", "manda para [e-mail]")]
    public void Documento_telefone_e_email_nao_vao_ao_modelo(string texto, string esperado)
        => Assert.Equal(esperado, ConversaParaIA.Mascarar(texto));

    [Theory]
    [InlineData("pode ser às 14:30 do dia 23/10?")]
    [InlineData("a sessão de 23/10/2026 às 9h")]
    [InlineData("preciso de atestado de 2 dias")]
    [InlineData("fiz 10 sessões, sala 3")]
    public void Hora_data_e_numero_curto_continuam_legiveis(string texto)
        => Assert.Equal(texto, ConversaParaIA.Mascarar(texto));

    [Theory]
    [InlineData("MARIA OLIVEIRA SANTOS", "Maria")]
    [InlineData("5511999990001", "")]
    [InlineData("", "")]
    [InlineData("joão", "João")]
    public void So_o_primeiro_nome_vai_ao_modelo(string nome, string esperado)
        => Assert.Equal(esperado, ConversaParaIA.PrimeiroNomeDe(nome));

    [Fact]
    public void A_conversa_vai_sem_conteudo_de_anexo_e_sem_as_notas_internas()
    {
        var c = new Conversation { Id = "c1", Name = "Maria Oliveira", Notes = [new("n1", "nota interna: paciente difícil", "ana", DateTimeOffset.UtcNow)] };
        var figurinha = Fala("in", "", "IMAGE", 1); figurinha.Sticker = true;
        c.Messages.AddRange([Fala("in", "Oi, preciso remarcar"), Fala("in", "", "AUDIO", 1), figurinha, Fala("out", "Claro, Maria!", minutos: 2)]);
        var conversa = ConversaParaIA.De(c);
        var texto = conversa.Transcrever();
        Assert.Contains("Primeiro nome do paciente: Maria.", texto);
        Assert.Contains("Paciente: [áudio]", texto);
        Assert.Contains("Paciente: [figurinha]", texto);
        Assert.Contains("Clínica: Claro, Maria!", texto);
        Assert.DoesNotContain("nota interna", texto);
        Assert.DoesNotContain("Oliveira", texto);
    }

    [Fact]
    public void So_as_ultimas_falas_vao_ao_modelo()
    {
        var c = new Conversation { Id = "c1", Name = "Ana" };
        for (var i = 0; i < 40; i++) c.Messages.Add(Fala(i % 2 == 0 ? "in" : "out", $"fala {i}", minutos: i));
        var conversa = ConversaParaIA.De(c);
        Assert.Equal(ConversaParaIA.MaximoDeFalas, conversa.Falas.Count);
        Assert.Equal("fala 39", conversa.Falas[^1].Texto);
    }

    [Fact]
    public void O_workspace_da_chave_vai_em_toda_chamada_quando_configurado()
    {
        var com = SemDorIA.ClienteHttp(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CRM_ANTHROPIC_WORKSPACE_ID"] = " wrkspc_01ABC " }).Build());
        Assert.Equal("wrkspc_01ABC", Assert.Single(com.DefaultRequestHeaders.GetValues("anthropic-workspace-id")));
        var sem = SemDorIA.ClienteHttp(new ConfigurationBuilder().Build());
        Assert.False(sem.DefaultRequestHeaders.Contains("anthropic-workspace-id"));
    }

    [Fact]
    public void O_motivo_da_falha_e_uma_frase_e_nunca_traz_a_chave()
    {
        var workspace = SemDorIA.Motivo(new InvalidOperationException("This API key is not scoped to a workspace, so this request must include the anthropic-workspace-id header"));
        Assert.Contains("CRM_ANTHROPIC_WORKSPACE_ID", workspace);
        var outra = SemDorIA.Motivo(new InvalidOperationException("erro estranho com sk-ant-api03-AAAABBBBCCCC no meio"));
        Assert.DoesNotContain("sk-ant-", outra);
        Assert.Contains("[chave]", outra);
        Assert.Contains("conexão", SemDorIA.Motivo(new HttpRequestException("dns")));
    }

    [Fact]
    public void Reclamacao_e_urgencia_sempre_pedem_atencao()
    {
        Assert.True(TemasDoSemDor.PedeAtencao(new("reclamacao", false)));
        Assert.True(TemasDoSemDor.PedeAtencao(new("urgencia", false)));
        Assert.False(TemasDoSemDor.PedeAtencao(new("duvida", false)));
        Assert.Equal("Remarcar", TemasDoSemDor.Rotulo("remarcar"));
        Assert.Equal("Outro assunto", TemasDoSemDor.Rotulo("inventado"));
    }

    [Fact]
    public void A_fila_le_so_quem_espera_a_clinica_e_cada_mensagem_uma_vez()
    {
        var agora = DateTimeOffset.UtcNow;
        var esperando = new Conversation { Id = "a" };
        esperando.Messages.AddRange([Fala("out", "Olá!", minutos: -10), Fala("in", "quero remarcar", minutos: -2), Fala("in", "pode ser sexta?", minutos: -1)]);
        var respondida = new Conversation { Id = "b" };
        respondida.Messages.AddRange([Fala("in", "oi", minutos: -5), Fala("out", "Olá!", minutos: -1)]);
        var fechada = new Conversation { Id = "c", Closed = true };
        fechada.Messages.Add(Fala("in", "obrigada", minutos: -1));
        var antiga = new Conversation { Id = "d" };
        antiga.Messages.Add(new() { Id = "x", Direction = "in", Text = "oi", Type = "TEXT", At = agora.AddDays(-5) });
        var soAudio = new Conversation { Id = "e" };
        soAudio.Messages.Add(Fala("in", "", "AUDIO", -1));

        var pendentes = SemDorTriagemWorker.Pendentes([esperando, respondida, fechada, antiga, soAudio], new Dictionary<string, SemDorTriagem>(), agora).ToList();
        var (c, ultima, texto) = Assert.Single(pendentes);
        Assert.Equal("a", c.Id);
        Assert.Equal("quero remarcar\npode ser sexta?", texto);

        var lida = new Dictionary<string, SemDorTriagem> { ["a"] = new(ultima.Id, "remarcar", false, agora) };
        Assert.Empty(SemDorTriagemWorker.Pendentes([esperando], lida, agora));
    }

    sealed class FakeSecretaria : ISemDorSecretaria
    {
        public List<string> Lidas { get; } = [];
        public bool Ligada => true;
        public EstadoDoSemDor Estado => new(true, true, null, null, "");
        public Task<SugestaoDoSemDor?> SugerirAsync(ConversaParaIA conversa, string? rascunho, CancellationToken ct) => Task.FromResult<SugestaoDoSemDor?>(null);
        public Task<ResumoDoSemDor?> ResumirAsync(ConversaParaIA conversa, CancellationToken ct) => Task.FromResult<ResumoDoSemDor?>(null);
        public Task<TriagemDoSemDor?> TriarAsync(string mensagem, CancellationToken ct) { Lidas.Add(mensagem); return Task.FromResult<TriagemDoSemDor?>(new("reclamacao", false)); }
    }

    [Fact]
    public async Task A_etiqueta_fica_fora_da_conversa_e_nao_muda_a_versao_nem_a_ordem()
    {
        store.Receive([new Incoming(Guid.NewGuid().ToString(), "sender", "5511999990001", "Maria", "estou muito insatisfeita com o atendimento", "TEXT", DateTimeOffset.UtcNow)]);
        var antes = Assert.Single(store.List());
        var ia = new FakeSecretaria();
        var worker = new SemDorTriagemWorker(store, ia, NullLogger<SemDorTriagemWorker>.Instance);

        Assert.Equal(1, await worker.RodarAsync(default));
        var depois = Assert.Single(store.List());
        Assert.Equal((antes.Version, antes.UpdatedAt), (depois.Version, depois.UpdatedAt));
        var t = store.Triagens()[antes.Id];
        Assert.Equal("reclamacao", t.Tema);
        Assert.True(t.Urgente); // reclamação sempre pede atenção

        // A mesma mensagem não vai ao modelo duas vezes.
        Assert.Equal(0, await worker.RodarAsync(default));
        Assert.Single(ia.Lidas);
    }

    [Fact]
    public void O_que_o_SemDor_leu_como_grave_toca_o_sino_ate_a_clinica_responder()
    {
        var agora = DateTimeOffset.UtcNow;
        var grave = new Conversation { Id = "g", Name = "Maria", Contact = "5511999990001" };
        grave.Messages.Add(new() { Id = "wamid.HBgNNTUxMTk5OTk5MDAwMRUCABIYFjNFQjBDMDk0QkU2RDFBM0VGNUU1QzQA", Direction = "in", Text = "estou com falta de ar depois da infusão", Type = "TEXT", At = agora });
        var leve = new Conversation { Id = "l", Name = "João", Contact = "5511999990002" };
        leve.Messages.Add(Fala("in", "qual o valor da sessão?"));
        var triagens = new Dictionary<string, SemDorTriagem>
        {
            ["g"] = new(grave.Messages[0].Id, "urgencia", true, agora),
            ["l"] = new(leve.Messages[0].Id, "valores", false, agora),
        };

        var aviso = Assert.Single(ReceptionNotices.DoSemDor([grave, leve], triagens));
        Assert.Equal((ReceptionNotices.KindSemDor, "g", "Urgência clínica"), (aviso.Kind, aviso.ConversationId, aviso.Specialty));
        Assert.True(aviso.Id.Length <= 80); // o sino guarda chaves de até 80 caracteres

        // A clínica respondeu: o aviso sai.
        grave.Messages.Add(Fala("out", "Procure o pronto-socorro agora, estamos avisando a equipe.", minutos: 1));
        Assert.Empty(ReceptionNotices.DoSemDor([grave, leve], triagens));
    }

    [Fact]
    public async Task A_demonstracao_sugere_com_o_campo_vazio_e_revisa_com_texto()
    {
        var demo = new SemDorSecretariaDemo();
        var conversa = new ConversaParaIA("Maria", [new(true, "posso remarcar?", DateTimeOffset.UtcNow)]);
        Assert.Equal("sugestao", (await demo.SugerirAsync(conversa, null, default))!.Modo);
        var revisada = await demo.SugerirAsync(conversa, "pode sim maria", default);
        Assert.Equal(("revisao", "Pode sim maria."), (revisada!.Modo, revisada.Texto));
    }
}
