using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>
/// O dia do CRM para a direção da clínica (out/2026, "caminho A"). O CRM calcula as contagens
/// do dia a partir das próprias conversas e manda à ponte; a ponte grava uma linha por dia no
/// banco da clínica e o Gerente as mostra na Mesa da direção. Só contagens: nenhum nome,
/// telefone ou texto de mensagem sai daqui.
///
/// O cálculo é PURO (recebe as conversas, o calendário e os lembretes) e reaproveita os ciclos
/// de <see cref="ServiceMetrics"/> — a mesma definição de "atendimento" e de "primeira
/// resposta" que a tela de indicadores da recepção usa. Duas definições dariam à direção um
/// número que a recepção não reconhece.
/// </summary>
public static class DailySummary
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    static readonly string[] Aceitos = ["accepted", "delivered", "seen", "uncertain"];

    public static CrmDailySummary Compute(DateOnly day, IReadOnlyList<Conversation> conversations,
        IEnumerable<Agent> agents, ReceptionCalendarRevision[] calendar, IReadOnlyList<ClinicFlowJob> jobs, DateTimeOffset now)
    {
        var start = Inicio(day); var end = Inicio(day.AddDays(1));
        bool NoDia(DateTimeOffset at) => at >= start && at < end;
        // Hoje ainda não acabou: o "aberto no fim do dia" é o aberto AGORA.
        var corte = now < end ? now : end;

        var ciclos = conversations.SelectMany(c => ServiceMetrics.Calculate(c, agents, calendar)).ToList();
        var respostas = ciclos.Where(m => m.FirstReplyAt is { } r && NoDia(r) && m.ReceptionResponseSeconds is not null)
            .Select(m => m.ReceptionResponseSeconds!.Value).Order().ToList();

        // O histórico importado do celular não é movimento do dia (ServiceMetrics.Importada).
        var mensagens = conversations.SelectMany(c => c.Messages.Select(m => (c, m))).Where(x => NoDia(x.m.At) && !ServiceMetrics.Importada(x.m)).ToList();
        var sms = mensagens.Where(x => x.m.Direction == "out" && SmsChannel.Is(x.c)).Select(x => x.m).ToList();
        var smsAceitos = sms.Where(m => Aceitos.Contains(m.Status)).ToList();

        var lembretes = jobs.Where(j => j.Kind == "reminder" && NoDia(j.At) && Aceitos.Contains(j.State)).ToList();
        var decididos = jobs.Where(j => j.Kind == "decision").Select(j => j.Token).ToHashSet();

        var resolucoes = conversations.SelectMany(c => c.Resolutions).Where(r => NoDia(r.At)).ToList();

        return new CrmDailySummary(day, now,
            ConversationsStarted: ciclos.Count(m => NoDia(m.StartedAt)),
            ConversationsClosed: ciclos.Count(m => m.ClosedAt is { } f && NoDia(f)),
            ConversationsOpen: ciclos.Count(m => m.StartedAt < corte && (m.ClosedAt is { } f ? f > corte : !m.Closed)),
            MessagesIn: mensagens.Count(x => x.m.Direction == "in"),
            MessagesOut: mensagens.Count(x => x.m.Direction == "out" && x.m.Status != "failed"),
            MedianResponseSeconds: Mediana(respostas),
            RepliesMeasured: respostas.Count,
            SmsSent: smsAceitos.Count,
            SmsSegments: smsAceitos.Sum(m => Math.Max(1, SmsChannel.Segments(m.Text))),
            SmsFailed: sms.Count(m => m.Status == "failed"),
            ConfirmationsAsked: lembretes.Count,
            ConfirmationsAnswered: lembretes.Count(j => decididos.Contains(j.Token)),
            Resolved: resolucoes.Count(r => r.Outcome is "resolved" or "information"),
            Scheduled: resolucoes.Count(r => r.Outcome == "scheduled"),
            NoResponse: resolucoes.Count(r => r.Outcome == "no_response"));
    }

    /// <summary>Meia-noite do dia no fuso da clínica.</summary>
    public static DateTimeOffset Inicio(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }

    public static DateOnly Hoje(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);

    static int? Mediana(List<double> ordenados) => ordenados.Count == 0 ? null
        : (int)Math.Round(ordenados.Count % 2 == 1 ? ordenados[ordenados.Count / 2]
            : (ordenados[ordenados.Count / 2 - 1] + ordenados[ordenados.Count / 2]) / 2);
}

/// <summary>
/// Manda à ponte, a cada 30 minutos, o dia de hoje (parcial) e o de ontem (fechado). Liga com
/// <c>CRM_DAILY_SUMMARY_ENABLED=true</c>; sem a variável, nada sai (regra 6 do CLAUDE.md).
/// Mandar ontem de novo é o que fecha o dia: o último envio antes da meia-noite é parcial, e a
/// ponte troca a linha só por um cálculo mais novo.
/// </summary>
public sealed class DailySummaryWorker(IConfiguration configuration, Store store, Settings settings,
    IServiceScopeFactory scopes, ILogger<DailySummaryWorker> log) : BackgroundService
{
    public static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(30);
    public bool Enabled => configuration["CRM_DAILY_SUMMARY_ENABLED"] == "true";

    public async Task<int> SendAsync(CancellationToken ct)
    {
        var enviados = 0;
        try
        {
            using var scope = scopes.CreateScope();
            var connector = scope.ServiceProvider.GetRequiredService<IClinicConnector>();
            if (!connector.Configured) return 0;
            var snapshot = store.MetricSnapshot();
            var jobs = store.Jobs();
            var hoje = DailySummary.Hoje(snapshot.At);
            foreach (var dia in new[] { hoje.AddDays(-1), hoje })
            {
                var resumo = DailySummary.Compute(dia, snapshot.Conversations, settings.Agents, snapshot.Calendar, jobs, snapshot.At);
                await connector.SendDailySummary(resumo, ct);
                enviados++;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A direção vê o atraso na Mesa ("o último resumo chegou em …"); aqui fica o motivo.
            log.LogWarning("Resumo diário não enviado à clínica: {Motivo}", ex.Message);
        }
        return enviados;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        using var timer = new PeriodicTimer(Intervalo);
        do await SendAsync(ct);
        while (await timer.WaitForNextTickAsync(ct));
    }
}
