using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>
/// Os avisos "Atenção" do CRM para o sino da Recepção dos apps do Clinica (Clinica#307, semdor-crm#34).
/// SEM IA (decisão da direção, 17/12/2026): a releitura de perguntas do chat dos apps saiu; ficou só
/// a regra de <see cref="ReceptionNotices.DoSemDor"/>, enviada a cada <see cref="IntervaloDosAvisos"/>
/// pela ponte — a lista inteira, para o aviso resolvido aqui sumir lá.
/// Liga com <c>CRM_SEMDOR_APPS_ENABLED=true</c> e pede <c>CRM_UI_URL</c> (https): é para onde o clique no sino leva.
/// </summary>
public sealed class SemDorNosAppsWorker(Store store, IClinicConnector clinic, IConfiguration config,
    ILogger<SemDorNosAppsWorker> log) : BackgroundService
{
    public const string ChaveDeLigar = "CRM_SEMDOR_APPS_ENABLED";
    public static readonly TimeSpan Passo = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan IntervaloDosAvisos = TimeSpan.FromMinutes(1);

    public bool Ligado => config[ChaveDeLigar] == "true" && clinic.Configured;

    /// <summary>A lista dos avisos para o sino da Recepção; nula sem um endereço https da tela do CRM.</summary>
    public static SemDorAlerts? Avisos(IEnumerable<ReceptionNotice> avisos, string? enderecoDaTela, DateTimeOffset agora)
    {
        if (!Uri.TryCreate(enderecoDaTela, UriKind.Absolute, out var tela) || tela.Scheme != Uri.UriSchemeHttps) return null;
        var origem = tela.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return new(agora, avisos
            .Where(a => a.Kind == ReceptionNotices.KindSemDor && a.ConversationId is { Length: > 0 })
            .Take(50)
            // Só o primeiro nome sai daqui: o sino fica na tela do balcão.
            .Select(a => new SemDorAlert(a.Id, (a.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Paciente",
                a.Specialty, a.At, origem + "/#inbox/" + Uri.EscapeDataString(a.ConversationId!)))
            .ToArray());
    }

    public async Task<bool> EnviarAvisosAsync(CancellationToken ct)
    {
        if (!Ligado) return false;
        var snapshot = store.MetricSnapshot();
        if (Avisos(ReceptionNotices.DoSemDor(snapshot.Conversations, store.Triagens()), config["CRM_UI_URL"], DateTimeOffset.UtcNow) is not { } lista)
            return false;
        await clinic.SemDorAlerts(lista, ct);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (config[ChaveDeLigar] != "true") return;
        var ultimosAvisos = DateTimeOffset.MinValue;
        var falhas = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (DateTimeOffset.UtcNow - ultimosAvisos >= IntervaloDosAvisos)
                {
                    await EnviarAvisosAsync(ct);
                    ultimosAvisos = DateTimeOffset.UtcNow;
                }
                if (falhas > 0) log.LogInformation("@SemDor nos apps: ponte de volta depois de {Falhas} tentativa(s).", falhas);
                falhas = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Uma linha por queda, não uma a cada 5 s: a pergunta parada vira ajuda na clínica.
                if (falhas == 0) log.LogWarning("@SemDor nos apps: a ponte não respondeu ({Erro}); tenta de novo.", ex.GetType().Name);
                falhas++;
            }
            try { await Task.Delay(falhas > 0 ? TimeSpan.FromSeconds(30) : Passo, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
