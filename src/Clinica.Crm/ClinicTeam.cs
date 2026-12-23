using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>
/// O acesso ao CRM é o acesso do SISTEMA (out/2026, pedido da direção): com
/// <c>CRM_CLINIC_LOGIN=true</c> o CRM não guarda conta nem senha. A equipe (quem aparece para
/// atribuir conversas, no rodízio e nas métricas) é a lista que a ponte devolve — usuários
/// ativos do Clinica que mexem na agenda — e a senha é conferida lá, com o travamento dos apps.
///
/// A lista é relida a cada 2 minutos: quem a direção desliga em Acessos deixa de entrar no CRM
/// sem ninguém mexer na VPS. Ponte fora do ar NÃO esvazia a equipe — fica a última lista boa —,
/// senão uma queda do túnel derrubaria a sessão de todo mundo no meio do atendimento.
/// </summary>
public sealed class ClinicTeamWorker(Settings settings, IServiceScopeFactory scopes, ILogger<ClinicTeamWorker> log) : BackgroundService
{
    public static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(2);

    public static Agent[] Agentes(IEnumerable<ClinicTeamMember> team) =>
        team.Where(m => !string.IsNullOrWhiteSpace(m.Login) && !string.IsNullOrWhiteSpace(m.Name))
            .GroupBy(m => m.Login).Select(g => new Agent(g.Key, g.First().Name, Admin: g.First().Admin)).ToArray();

    public async Task<bool> RefreshAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var team = await scope.ServiceProvider.GetRequiredService<IClinicConnector>().Team(ct);
            settings.ReplaceAgents(Agentes(team));
            return true;
        }
        // TEMPO ESGOTADO NÃO É DESLIGAMENTO (23/12/2026): o prazo do HttpClient chega como TaskCanceledException. Sem o
        // "!ct.IsCancellationRequested", ela escapava daqui e o .NET encerrava o CRM inteiro — 26 vezes em dezembro.
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("Equipe do CRM não atualizada (fica a última lista): {Motivo}", ex.Message);
            return false;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!settings.ClinicLogin) return;
        using var timer = new PeriodicTimer(Intervalo);
        do await RefreshAsync(ct);
        while (await timer.WaitForNextTickAsync(ct));
    }
}
