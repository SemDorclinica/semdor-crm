using System.Text.RegularExpressions;
using Clinica.Crm;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Clinica.Crm.Tests;

/// <summary>
/// A queda de 23/12/2026: a ponte da clínica não respondeu, o prazo do HttpClient venceu e chegou como
/// TaskCanceledException. Os serviços de fundo a tomavam por desligamento, ela escapava e o .NET encerrava o CRM inteiro
/// (26 vezes de 01/12 a 23/12). Aqui o prazo vence DE VERDADE, no HttpClient de sempre; os dados são fictícios.
/// </summary>
public sealed class TempoEsgotadoNaoDerrubaOCrmTests : IDisposable
{
    const string Oficial = "5522999990000";
    readonly string pasta = Directory.CreateTempSubdirectory("crm-tempo-").FullName;
    readonly Settings settings;
    readonly Store store;
    readonly IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["CRM_CLINIC_URL"] = "http://10.8.0.1:5190", ["CRM_CLINIC_KEY"] = new string('k', 48), ["CRM_DAILY_SUMMARY_ENABLED"] = "true",
    }).Build();

    public TempoEsgotadoNaoDerrubaOCrmTests()
    {
        settings = new() { Demo = true, ClinicLogin = true, Database = Path.Combine(pasta, "crm.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new(Oficial, "WhatsApp")] };
        store = new(settings);
    }

    public void Dispose() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    /// <summary>A rede que engole o pedido: só o prazo do HttpClient devolve a chamada.</summary>
    sealed class RedeMuda : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("nunca chega aqui");
        }
    }

    ClinicConnector PonteMuda() => new(config, new HttpClient(new RedeMuda()) { Timeout = TimeSpan.FromMilliseconds(80) });
    IServiceScopeFactory Escopos() =>
        new ServiceCollection().AddSingleton<IClinicConnector>(PonteMuda()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    /// <summary>Avisa quando o serviço registrou a falha: o teste espera por ela, e não por um tempo fixo.</summary>
    sealed class Registro<T> : ILogger<T>
    {
        readonly TaskCompletionSource avisou = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Avisou => avisou.Task;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        { if (logLevel == LogLevel.Warning) avisou.TrySetResult(); }
    }

    /// <summary>O serviço registra a falha, continua rodando e só termina quando o CRM manda parar.</summary>
    static async Task ContinuaDePe(BackgroundService servico, Task avisou)
    {
        await servico.StartAsync(default);
        var primeiro = await Task.WhenAny(avisou, servico.ExecuteTask!, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.True(primeiro == avisou, $"o serviço não registrou a falha; a tarefa dele está {servico.ExecuteTask!.Status}");
        Assert.False(servico.ExecuteTask!.IsCompleted, "o serviço de fundo terminou com o tempo esgotado");

        await servico.StopAsync(default);
        await Task.WhenAny(servico.ExecuteTask, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.True(servico.ExecuteTask.IsCompleted, "o desligamento de verdade tem de encerrar o serviço");
    }

    [Fact]
    public async Task Equipe_fica_com_a_ultima_lista_e_o_servico_continua()
    {
        var registro = new Registro<ClinicTeamWorker>();
        var servico = new ClinicTeamWorker(settings, Escopos(), registro);

        Assert.False(await servico.RefreshAsync(default));
        Assert.Equal(["ana", "bia"], settings.Agents.Select(a => a.Id));
        await ContinuaDePe(new ClinicTeamWorker(settings, Escopos(), registro), registro.Avisou);
    }

    /// <summary>O caso inteiro, como em produção: quem desliga o CRM é o host, quando um serviço de fundo falha.</summary>
    [Fact]
    public async Task O_host_nao_se_encerra_quando_a_ponte_nao_responde()
    {
        var registro = new Registro<ClinicTeamWorker>();
        using var host = new HostBuilder().ConfigureServices(s => s
            .AddSingleton(settings).AddSingleton<IClinicConnector>(PonteMuda()).AddSingleton<ILogger<ClinicTeamWorker>>(registro)
            .AddHostedService<ClinicTeamWorker>()).Build();
        var encerrando = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() => encerrando.TrySetResult());

        await host.StartAsync();
        var primeiro = await Task.WhenAny(registro.Avisou, encerrando.Task, Task.Delay(TimeSpan.FromSeconds(20)));

        Assert.True(primeiro == registro.Avisou, "o host mandou encerrar o CRM (ou a falha não foi registrada)");
        Assert.False(encerrando.Task.IsCompleted);
        await host.StopAsync();
    }

    [Fact]
    public async Task O_desligamento_de_verdade_continua_passando()
    {
        using var desligando = new CancellationTokenSource();
        desligando.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ClinicTeamWorker(settings, Escopos(), NullLogger<ClinicTeamWorker>.Instance).RefreshAsync(desligando.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Resumo(NullLogger<DailySummaryWorker>.Instance).SendAsync(desligando.Token));
    }

    DailySummaryWorker Resumo(ILogger<DailySummaryWorker> registro) => new(config, store, settings, Escopos(), registro);

    [Fact]
    public async Task Resumo_do_dia_fica_para_a_proxima_volta()
    {
        var registro = new Registro<DailySummaryWorker>();
        Assert.Equal(0, await Resumo(NullLogger<DailySummaryWorker>.Instance).SendAsync(default));
        await ContinuaDePe(Resumo(registro), registro.Avisou);
    }

    [Fact]
    public async Task Historico_do_celular_espera_na_fila()
    {
        Assert.True(store.GuardarLoteDoHistorico("{}"));
        var registro = new Registro<HistoryImportWorker>();
        Assert.False(await new HistoryImportWorker(store, settings, PonteMuda(), NullLogger<HistoryImportWorker>.Instance).ProcessarUmAsync());
        await ContinuaDePe(new HistoryImportWorker(store, settings, PonteMuda(), registro), registro.Avisou);
        Assert.NotNull(store.ProximoLoteDoHistorico()); // nada foi importado sem a lista da equipe
    }

    /// <summary>A IA que não responde a tempo na primeira leitura.</summary>
    sealed class IaMuda : ISemDorSecretaria
    {
        public bool Ligada => true;
        public EstadoDoSemDor Estado => new(true, true, null, null, "");
        public Task<SugestaoDoSemDor?> SugerirAsync(ConversaParaIA conversa, string? rascunho, CancellationToken ct) => throw new NotSupportedException();
        public Task<ResumoDoSemDor?> ResumirAsync(ConversaParaIA conversa, CancellationToken ct) => throw new NotSupportedException();
        public async Task<TriagemDoSemDor?> TriarAsync(string mensagem, CancellationToken ct)
        {
            using var http = new HttpClient(new RedeMuda()) { Timeout = TimeSpan.FromMilliseconds(80) };
            await http.GetAsync("http://10.8.0.1/", ct);
            return null;
        }
    }

    void Receber(string contato, DateTimeOffset quando) =>
        store.Receive([new Incoming("wamid." + Guid.NewGuid().ToString("N"), Oficial, contato, "Paciente fictício", "Bom dia", "TEXT", quando)]);

    [Fact]
    public async Task Leitura_da_fila_pela_IA_tenta_de_novo()
    {
        Receber("5522988887777", DateTimeOffset.UtcNow);
        var registro = new Registro<SemDorTriagemWorker>();
        await ContinuaDePe(new SemDorTriagemWorker(store, new IaMuda(), registro), registro.Avisou);
    }

    /// <summary>O provedor que não responde à primeira mensagem e aceita a segunda.</summary>
    sealed class ProvedorLento : IMessageSender
    {
        public int Pedidos;
        public async Task<SendResult> Send(Conversation c, Message m)
        {
            if (++Pedidos > 1) return new("accepted", null, "wamid.ficticio");
            using var http = new HttpClient(new RedeMuda()) { Timeout = TimeSpan.FromMilliseconds(80) };
            await http.GetAsync("http://10.8.0.1/");
            return new("accepted");
        }
    }

    [Fact]
    public async Task Envio_agendado_sem_resposta_fica_sem_confirmacao_e_os_outros_saem()
    {
        var agora = DateTimeOffset.UtcNow;
        Receber("5522988887777", agora);
        Receber("5522988886666", agora);
        foreach (var c in store.List())
            store.Agendar(c.Id, "ana", new EnvioAgendado { Id = Guid.NewGuid().ToString("D"), Text = "Mensagem fictícia", At = agora.AddMinutes(5) }, agora);
        var provedor = new ProvedorLento();
        var servico = new EnviosAgendadosWorker(store, provedor, new RichMessaging(settings, new HttpClient()), null!, NullLogger<EnviosAgendadosWorker>.Instance);

        Assert.Equal(2, await servico.EnviarVencidosAsync(agora.AddMinutes(6)));

        // Pode ter saído: não é "falhou" nem "enviando" para sempre. A conferência do envio resolve.
        Assert.Equal(["accepted", "uncertain"], store.List().Select(c => c.Messages.Single(m => m.Direction == "out").Status).Order());
        Assert.All(store.List(), c => Assert.Equal("enviada", Assert.Single(c.Scheduled).State));
        Assert.Equal(0, await servico.EnviarVencidosAsync(agora.AddMinutes(7)));
        Assert.Equal(2, provedor.Pedidos);
    }

    /// <summary>
    /// O filtro que derrubava o CRM não volta: "não é OperationCanceledException" sozinho deixa o tempo esgotado escapar do
    /// serviço de fundo. Quem filtra pergunta também se o CRM está desligando.
    /// </summary>
    [Fact]
    public void Nenhum_filtro_confunde_tempo_esgotado_com_desligamento()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !Directory.Exists(Path.Combine(raiz.FullName, "src", "Clinica.Crm"))) raiz = raiz.Parent;
        var filtros = Directory.EnumerateFiles(Path.Combine(raiz!.FullName, "src", "Clinica.Crm"), "*.cs")
            .SelectMany(f => File.ReadLines(f).Select((linha, i) => (Onde: $"{Path.GetFileName(f)}:{i + 1}", linha)))
            .Where(x => x.linha.Contains("is not OperationCanceledException")).ToList();
        Assert.True(filtros.Count >= 10, "a varredura tem de achar os filtros dos serviços");
        Assert.Empty(filtros.Where(x => !Regex.IsMatch(x.linha, @"is not OperationCanceledException \|\| !\w+\.IsCancellationRequested")).Select(x => x.Onde));
    }
}
