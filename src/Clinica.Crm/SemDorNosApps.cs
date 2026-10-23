using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>
/// O @SemDor com IA nos apps do Clinica (out/2026 — Clinica#307, semdor-crm#34). A IA continua só
/// aqui, na VPS 2; a chave nunca vai às máquinas da clínica. Duas rotinas, pela ponte:
/// <list type="bullet">
/// <item>a cada <see cref="IntervaloDaFila"/>, lê a fila de perguntas do chat dos apps que as regras
///   não entenderam, reescreve cada uma com <see cref="ISemDorIA.ReescreverEquipeAsync"/> e devolve.
///   Quem responde é a clínica, com as permissões de quem perguntou. Ler a fila é também o pulso: sem
///   esta rotina, os apps respondem a ajuda de sempre na hora, sem prometer releitura;</item>
/// <item>a cada <see cref="IntervaloDosAvisos"/>, manda a lista dos avisos "Atenção"
///   (<see cref="ReceptionNotices.DoSemDor"/>) para o sino da Recepção dos apps — a lista inteira,
///   para o aviso resolvido aqui sumir lá.</item>
/// </list>
/// Liga com <c>CRM_SEMDOR_APPS_ENABLED=true</c>, depois de a ponte nova estar publicada, e só roda
/// com a IA ligada. Os avisos pedem <c>CRM_UI_URL</c> (https): é para onde o clique no sino leva.
/// </summary>
public sealed class SemDorNosAppsWorker(Store store, IClinicConnector clinic, IConfiguration config,
    ILogger<SemDorNosAppsWorker> log, ISemDorIA? ia = null) : BackgroundService
{
    public const string ChaveDeLigar = "CRM_SEMDOR_APPS_ENABLED";
    public static readonly TimeSpan IntervaloDaFila = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan IntervaloDosAvisos = TimeSpan.FromMinutes(1);

    public bool Ligado => config[ChaveDeLigar] == "true" && clinic.Configured && ia is { Ligada: true };

    /// <summary>
    /// Uma rodada da fila. A IA que falha ou não acha pergunta conhecida devolve nulo, e a pessoa
    /// recebe a ajuda logo — repetir a chamada a cada 5 s até a pergunta vencer seria custo sem resposta.
    /// </summary>
    public async Task<int> ResponderFilaAsync(CancellationToken ct)
    {
        if (!Ligado) return 0;
        var respondidas = 0;
        foreach (var q in await clinic.StaffQuestions(ct))
        {
            var reescrita = await ia!.ReescreverEquipeAsync(q.Text, ct);
            await clinic.StaffRewrite(new StaffRewrite(q.Id, reescrita), ct);
            respondidas++;
        }
        return respondidas;
    }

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
                await ResponderFilaAsync(ct);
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
            try { await Task.Delay(falhas > 0 ? TimeSpan.FromSeconds(30) : IntervaloDaFila, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
