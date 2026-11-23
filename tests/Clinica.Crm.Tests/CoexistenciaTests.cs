using System.Text.Json;
using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// COEXISTÊNCIA (nov/2026): o número oficial no app do celular E na Cloud API. O eco do que a recepção manda
/// pelo celular, a edição e o apagar, o BSUID sem telefone e a troca de número. Só dados fictícios.
/// </summary>
public sealed class CoexistenciaTests : IDisposable
{
    const string Oficial = "5522999990000";
    const string Anterior = "5522988880000";
    const string Paciente = "5522988887777";
    const string Medico = "5522999422253";
    const string BsuidFicticio = "BR.1349120865530274191";

    readonly string dir = Path.Combine(Path.GetTempPath(), "coexistencia-" + Guid.NewGuid());
    readonly Settings settings;
    readonly Store store;

    static readonly MetaCloudOptions Opcoes = new(true, "token-de-acesso-de-teste-123", "1098765432101", Oficial,
        "token-de-verificacao-com-24-ou-mais", "segredo-do-app-de-teste", "v25.0");

    public CoexistenciaTests()
    {
        Directory.CreateDirectory(dir);
        settings = new()
        {
            Demo = true, Database = Path.Combine(dir, "crm.db"), Agents = [new("ana", "Ana")],
            Inboxes = [new(Oficial, "WhatsApp 1"), new(Anterior, "Número anterior")], Meta = Opcoes
        };
        store = new(settings);
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement;
    static string Envelope(string campo, string value) =>
        "{\"object\":\"whatsapp_business_account\",\"entry\":[{\"id\":\"1\",\"changes\":[{\"field\":\"" + campo + "\",\"value\":" + value + "}]}]}";
    static string Meta() => "\"messaging_product\":\"whatsapp\",\"metadata\":{\"display_phone_number\":\"" + Oficial + "\",\"phone_number_id\":\"1098765432101\"}";
    static long Agora(int deslocamento = 0) => DateTimeOffset.UtcNow.AddMinutes(deslocamento).ToUnixTimeSeconds();

    Incoming DoPaciente(string id, string texto, string contato = Paciente, int minutos = -10)
        => new(id, Oficial, contato, "Paciente Exemplo", texto, "TEXT", DateTimeOffset.UtcNow.AddMinutes(minutos));

    Conversation Conversa(string contato = Paciente, string sender = Oficial)
        => store.List().Single(c => c.Contact == contato && c.Sender == sender);

    [Fact]
    public void Eco_do_celular_e_lido_como_saida_para_o_paciente()
    {
        var corpo = Envelope("smb_message_echoes", "{" + Meta() + ",\"message_echoes\":[{\"from\":\"" + Oficial + "\",\"to\":\"" + Paciente
            + "\",\"id\":\"eco1\",\"timestamp\":\"" + Agora() + "\",\"type\":\"text\",\"text\":{\"body\":\"Bom dia! Pode vir às 10h.\"}}]}");
        var (ecos, alteracoes) = MetaWebhooks.ParseCoexistencia(Json(corpo), Opcoes);
        var eco = Assert.Single(ecos);
        Assert.Empty(alteracoes);
        Assert.Equal(Paciente, eco.Contact);
        Assert.Equal(Oficial, eco.Sender);
        Assert.Equal("Bom dia! Pode vir às 10h.", eco.Text);
        // O Parse de sempre não vê o eco (não é mensagem de paciente).
        var (mensagens, _) = MetaWebhooks.Parse(Json(corpo), Opcoes);
        Assert.Empty(mensagens);
    }

    [Fact]
    public void Eco_grava_saida_pelo_celular_marca_respondida_e_nao_duplica()
    {
        store.Receive([DoPaciente("w1", "Oi, posso remarcar?")]);
        Assert.Equal("needs-reply", Conversa().FollowupState);

        var eco = new Incoming("eco1", Oficial, Paciente, Paciente, "Pode sim, amanhã às 9h?", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.Equal(1, store.ReceberEcos([eco]));
        Assert.Equal(0, store.ReceberEcos([eco])); // a Meta repete webhook

        var c = Conversa();
        var saida = Assert.Single(c.Messages, m => m.Direction == "out");
        Assert.Equal(Store.AgenteCelular, saida.AgentId);
        Assert.Equal("waiting-patient", c.FollowupState);
        Assert.True(ServiceMetrics.HumanSent(saida)); // conta como resposta humana nas métricas
    }

    [Fact]
    public void Eco_com_PARAR_ou_SIM_nao_roda_fluxo_de_paciente()
    {
        store.Receive([DoPaciente("w1", "Quero parar de receber")]);
        var antes = Conversa();
        store.ReceberEcos([new Incoming("eco-parar", Oficial, Paciente, Paciente, "PARAR", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-1)),
                           new Incoming("eco-sim", Oficial, Paciente, Paciente, "SIM", "TEXT", DateTimeOffset.UtcNow)]);
        var depois = Conversa();
        // Nada de entrada nova, nada de "última mensagem do paciente" mexida, nada de reabrir.
        Assert.Equal(antes.Messages.Count(m => m.Direction == "in"), depois.Messages.Count(m => m.Direction == "in"));
        Assert.Equal(antes.LastIncoming, depois.LastIncoming);
        Assert.DoesNotContain(depois.Audit, a => a.Action.Contains("PARAR", StringComparison.OrdinalIgnoreCase) || a.Action.Contains("Recall", StringComparison.OrdinalIgnoreCase));
        Assert.All(depois.Messages.Where(m => m.Id.StartsWith("eco")), m => Assert.Equal("out", m.Direction));
    }

    [Fact]
    public void Edicao_e_apagar_viram_selos_sem_perder_o_texto()
    {
        store.Receive([DoPaciente("w1", "Chego às 9h")]);
        store.ReceberEcos([new Incoming("eco1", Oficial, Paciente, Paciente, "Confirmado às 9h", "TEXT", DateTimeOffset.UtcNow)]);

        var editarPaciente = Envelope("messages", "{" + Meta() + ",\"messages\":[{\"from\":\"" + Paciente + "\",\"id\":\"w2\",\"timestamp\":\"" + Agora()
            + "\",\"type\":\"edit\",\"edit\":{\"original_message_id\":\"w1\",\"message\":{\"type\":\"text\",\"text\":{\"body\":\"Chego às 10h\"}}}}]}");
        var apagarEco = Envelope("smb_message_echoes", "{" + Meta() + ",\"message_echoes\":[{\"from\":\"" + Oficial + "\",\"to\":\"" + Paciente
            + "\",\"id\":\"eco2\",\"timestamp\":\"" + Agora() + "\",\"type\":\"revoke\",\"revoke\":{\"original_message_id\":\"eco1\"}}]}");

        // Edição/apagar não viram mensagem nova no Parse de sempre.
        Assert.Empty(MetaWebhooks.Parse(Json(editarPaciente), Opcoes).Mensagens);
        var alteracoes = MetaWebhooks.ParseCoexistencia(Json(editarPaciente), Opcoes).Alteracoes
            .Concat(MetaWebhooks.ParseCoexistencia(Json(apagarEco), Opcoes).Alteracoes).ToList();
        Assert.Equal(2, alteracoes.Count);
        Assert.Equal(2, store.AplicarAlteracoes(alteracoes));
        Assert.Equal(0, store.AplicarAlteracoes(alteracoes.Where(a => a.Apagada).ToList())); // apagar repetido

        var c = Conversa();
        var editada = c.Messages.Single(m => m.Id == "w1");
        Assert.Equal("Chego às 10h", editada.Text);
        Assert.Equal("Chego às 9h", editada.TextoAntesDaEdicao);
        Assert.NotNull(editada.EditadaEm);
        var apagada = c.Messages.Single(m => m.Id == "eco1");
        Assert.NotNull(apagada.ApagadaEm);
        Assert.Equal("Confirmado às 9h", apagada.Text); // o registro da clínica fica
    }

    [Fact]
    public void Alteracao_de_mensagem_desconhecida_e_ignorada()
    {
        store.Receive([DoPaciente("w1", "Oi")]);
        Assert.Equal(0, store.AplicarAlteracoes([new AlteracaoNoWhatsApp(Oficial, Paciente, "nao-existe", "x", false, DateTimeOffset.UtcNow, false)]));
    }

    [Fact]
    public void BSUID_sem_telefone_abre_conversa_e_o_telefone_depois_junta()
    {
        var semTelefone = Envelope("messages", "{" + Meta() + ",\"contacts\":[{\"user_id\":\"" + BsuidFicticio + "\",\"profile\":{\"name\":\"Paciente Exemplo\"}}],"
            + "\"messages\":[{\"from_user_id\":\"" + BsuidFicticio + "\",\"id\":\"b1\",\"timestamp\":\"" + Agora(-20) + "\",\"type\":\"text\",\"text\":{\"body\":\"Oi\"}}]}");
        var m1 = Assert.Single(MetaWebhooks.Parse(Json(semTelefone), Opcoes).Mensagens);
        Assert.Equal(BsuidFicticio, m1.Contact);
        Assert.Equal("Paciente Exemplo", m1.Name);
        store.Receive([m1]);
        Assert.Single(store.List());

        var comTelefone = Envelope("messages", "{" + Meta() + ",\"messages\":[{\"from\":\"" + Paciente + "\",\"from_user_id\":\"" + BsuidFicticio
            + "\",\"id\":\"b2\",\"timestamp\":\"" + Agora(-10) + "\",\"type\":\"text\",\"text\":{\"body\":\"Meu número apareceu\"}}]}");
        var m2 = Assert.Single(MetaWebhooks.Parse(Json(comTelefone), Opcoes).Mensagens);
        Assert.Equal(BsuidFicticio, m2.UserId);
        store.Receive([m2]);

        var c = Assert.Single(store.List());
        Assert.Equal(Paciente, c.Contact);
        Assert.Equal(BsuidFicticio, c.UserId);
        Assert.Equal(2, c.Messages.Count(m => m.Direction == "in"));
    }

    [Fact]
    public void BSUID_e_telefone_com_conversas_separadas_viram_uma()
    {
        store.Receive([DoPaciente("t1", "Pelo telefone", minutos: -30)]);
        store.Receive([new Incoming("b1", Oficial, BsuidFicticio, "Paciente Exemplo", "Pelo id", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-20))]);
        Assert.Equal(2, store.List().Count);
        store.Receive([DoPaciente("t2", "Agora com os dois", minutos: -5) with { UserId = BsuidFicticio }]);
        var c = Assert.Single(store.List());
        Assert.Equal(new[] { "t1", "b1", "t2" }, c.Messages.Where(m => m.Direction == "in").Select(m => m.Id));
    }

    [Fact]
    public void Conversa_sem_telefone_responde_por_recipient()
    {
        var corpo = MetaWebhooks.Corpo(new Conversation { Sender = Oficial, Contact = BsuidFicticio }, new Message { Id = "m1", Text = "Olá" });
        Assert.Equal(BsuidFicticio, corpo["recipient"]);
        Assert.False(corpo.ContainsKey("to"));
        Assert.Equal(Paciente, MetaWebhooks.Corpo(new Conversation { Sender = Oficial, Contact = Paciente }, new Message { Id = "m2", Text = "Olá" })["to"]);
    }

    [Fact]
    public void Troca_de_numero_passa_as_conversas_para_o_oficial_juntando_e_e_idempotente()
    {
        store.Receive([new Incoming("a1", Anterior, Paciente, "Paciente Exemplo", "No número antigo", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-60))]);
        store.Receive([new Incoming("a2", Anterior, "5522977776666", "Outra Pessoa", "Só no antigo", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-50))]);
        store.Receive([DoPaciente("o1", "Já no oficial", minutos: -5)]);

        Assert.Equal(2, store.MigrarRemetente(Anterior, Oficial));
        Assert.Equal(0, store.MigrarRemetente(Anterior, Oficial)); // idempotente

        var conversas = store.List();
        Assert.All(conversas, c => Assert.Equal(Oficial, c.Sender));
        Assert.Equal(2, conversas.Count);
        var juntada = conversas.Single(c => c.Contact == Paciente);
        Assert.Equal(new[] { "a1", "o1" }, juntada.Messages.Select(m => m.Id));
        // A deduplicação vai junto: a Meta repetindo a1 não duplica no oficial.
        Assert.Equal(0, store.Receive([new Incoming("a1", Oficial, Paciente, "Paciente Exemplo", "No número antigo", "TEXT", DateTimeOffset.UtcNow.AddMinutes(-60))]));
        Assert.Equal(0, store.MigrarRemetente(Oficial, Oficial));
    }
}
