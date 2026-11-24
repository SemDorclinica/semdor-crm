using Microsoft.Data.Sqlite;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

/// <summary>
/// Encerramento por inatividade (out/2026, decisão da direção), como nos atendimentos grandes por
/// WhatsApp. Sem ele as conversas ficavam abertas para sempre, e a mensagem seguinte do paciente
/// caía na conversa velha: sem menu, sem setor, sem distribuição. Três regras:
/// <list type="number">
/// <item>A equipe respondeu e o paciente sumiu: depois de <see cref="EncerraApos"/> úteis, encerra EM SILÊNCIO.
/// Nov/2026, pedido do dono: o aviso "Ainda podemos ajudar?" e a despedida "Atendimento encerrado…" saíram por inteiro
/// (docs/menos-mensagens-automaticas.md). Quem escrever depois abre um atendimento novo, como sempre.</item>
/// <item>A conversa só teve mensagens automáticas da clínica (lembrete, horário marcado) e, do
/// paciente, no máximo o toque em Confirmar e agradecimentos ("ok", "obrigada", 👍 —
/// <see cref="Cortesia"/>): encerra sem mensagem no fim do dia. "Sim"/"confirmo" digitado só conta
/// quando houve o toque no botão: sem ele a agenda não registrou a confirmação.</item>
/// <item>A última mensagem é do paciente: nunca encerra sozinha. Ele espera a clínica.</item>
/// </list>
/// "Úteis" conta só o expediente da recepção (<see cref="Expediente"/>). Liga com
/// <c>CRM_INACTIVITY_CLOSE_ENABLED=true</c>. Os avisos do sino vêm da agenda e não dependem de a
/// conversa estar aberta; quem volta em até 7 dias reencontra a mesma equipe (ReceptionRules.ReturnDays).
/// </summary>
public static class EncerramentoPorInatividade
{
    /// <summary>A equipe respondeu e o paciente não voltou: encerra depois deste tanto de expediente (as 2 h + 1 h de antes, sem as mensagens).</summary>
    public static readonly TimeSpan EncerraApos = TimeSpan.FromHours(3);
    /// <summary>A partir desta hora (Brasília) a conversa só automática do dia é encerrada.</summary>
    public const int FimDoDia = 20;

    /// <summary>Segunda a sexta das 7h às 19h e sábado das 7h às 13h, no horário de Brasília.</summary>
    static readonly ReceptionCalendarRevision[] Expediente = [new() {
        From = DateTimeOffset.MinValue, Enabled = true,
        Windows = [.. Enumerable.Range(1, 5).Select(dia => new ReceptionWindow(dia, 7 * 60, 19 * 60)), new ReceptionWindow(6, 7 * 60, 13 * 60)]
    }];

    /// <summary>Quanto do expediente passou entre os dois instantes.</summary>
    public static TimeSpan Uteis(DateTimeOffset de, DateTimeOffset ate) => TimeSpan.FromSeconds(ReceptionCalendar.Seconds(Expediente, de, ate) ?? 0);

    /// <summary>O toque em Confirmar do lembrete (o botão manda "CONFIRMAR" e o código do lembrete).</summary>
    public static bool ToqueEmConfirmar(Message m) => m.Direction == "in"
        && Regex.IsMatch((m.ActionId ?? m.Text).Trim(), @"^CONFIRMAR\s+[A-F0-9]{12}$", RegexOptions.IgnoreCase);

    static readonly HashSet<string> PalavrasDeCortesia = [
        "ok", "okay", "okk", "obrigado", "obrigada", "obrigadu", "obg", "brigado", "brigada", "grato", "grata", "valeu", "vlw",
        "blz", "beleza", "certo", "certinho", "combinado", "ta", "to", "bom", "boa",
        "perfeito", "otimo", "amem", "dia", "tarde", "noite", "ate", "la", "entao", "muito", "mto", "e", "de", "nada", "show", "joia", "top"
    ];

    /// <summary>
    /// O agradecimento depois de confirmar ("ok", "obrigada", "tá bom, obrigado", 👍, a reação na
    /// mensagem): não pede resposta. Até 40 caracteres e só palavras de cortesia — qualquer outra
    /// palavra ("ok, mas posso chegar mais cedo?") deixa a conversa aberta para a recepção.
    /// </summary>
    public static bool Cortesia(Message m) => m.Direction == "in" && (m.Type == "REACTION" || Palavras(m) is { } p && p.All(PalavrasDeCortesia.Contains));

    static readonly HashSet<string> PalavrasDeConfirmar = ["sim", "confirmo", "confirmado", "confirmada", "confirma", "confirmar"];

    /// <summary>"Sim", "confirmo", "confirmado, obrigada" digitado: a confirmação que só vale com o toque no botão.</summary>
    public static bool ConfirmaPorTexto(Message m) => m.Direction == "in" && Palavras(m) is { } p
        && p.Any(PalavrasDeConfirmar.Contains) && p.All(w => PalavrasDeConfirmar.Contains(w) || PalavrasDeCortesia.Contains(w));

    static string[]? Palavras(Message m) => m.Type != "TEXT" || m.Text.Length > 40 || m.Text.Contains('?') ? null
        : Regex.Split(Store.NormalizeReceptionText(m.Text), "[^a-z0-9]+").Where(p => p.Length > 0).ToArray();
}

public sealed partial class Store
{
    DateTimeOffset ultimaVarreduraDeInatividade;

    /// <summary>A varredura do <see cref="ReceptionFlowWorker"/>: no máximo uma por minuto.</summary>
    public int EncerrarInativas()
    {
        var agora = DateTimeOffset.UtcNow;
        if (!settings.InactivityClose || agora - ultimaVarreduraDeInatividade < TimeSpan.FromMinutes(1)) return 0;
        ultimaVarreduraDeInatividade = agora;
        return EncerrarInativas(agora, EncerramentoPorInatividade.Uteis);
    }

    /// <summary>Aplica as regras de <see cref="EncerramentoPorInatividade"/>. Devolve quantas conversas mudaram.</summary>
    public int EncerrarInativas(DateTimeOffset agora, Func<DateTimeOffset, DateTimeOffset, TimeSpan> uteis) => Write(db =>
    {
        DescartarAvisosAntigos(db);
        var comEnvio = ConversasComEnvioNaFila(db);
        var mudou = 0;
        foreach (var c in All(db).Where(c => !c.Closed && !comEnvio.Contains(c.Id) && !c.Messages.Any(m => m.Status == "sending")))
        {
            var limite = ServiceMetrics.LastClosure(c);
            var ciclo = c.Messages.Where(m => limite is null || m.At > limite).ToArray();
            if (ciclo.Length == 0) continue;
            var ultimaDaEquipe = ciclo.Where(ServiceMetrics.HumanSent).Select(m => (DateTimeOffset?)m.At).Max();
            var ultimaDoPaciente = ciclo.Where(m => m.Direction == "in").Select(m => (DateTimeOffset?)m.At).Max();
            var whatsApp = !SmsChannel.Is(c);
            if (ultimaDaEquipe is { } equipe)
            {
                // Regra 3: a última palavra é do paciente — a clínica deve a resposta.
                if (ultimaDoPaciente >= equipe || c.AttendanceMode == "ai") continue;
                if (uteis(equipe, agora) < EncerramentoPorInatividade.EncerraApos) continue;
                EncerrarSozinha(db, c, agora, "no_response", "Encerrado automaticamente, sem mensagem ao paciente: a equipe respondeu e ele não voltou em 3 h de expediente.");
                mudou++;
                continue;
            }
            // Regra 2: só a clínica falou (automático) e o paciente, no máximo, confirmou.
            if (c.AgentId is not null || c.Menu is not null || c.AttendanceMode != "assisted"
                || ciclo.Any(m => m.Direction == "in" && !EncerramentoPorInatividade.ToqueEmConfirmar(m) && !EncerramentoPorInatividade.Cortesia(m)
                    && !(EncerramentoPorInatividade.ConfirmaPorTexto(m) && c.Messages.Any(EncerramentoPorInatividade.ToqueEmConfirmar)))) continue;
            var ultima = ciclo.Max(m => m.At);
            var hoje = ReceptionSchedule.LocalDate(agora);
            if (agora - ultima < TimeSpan.FromHours(1)
                || ReceptionSchedule.LocalDate(ultima) == hoje && ReceptionSchedule.Local(agora).Hour < EncerramentoPorInatividade.FimDoDia) continue;
            EncerrarSozinha(db, c, agora, "resolved", "Encerrado automaticamente no fim do dia: só mensagens automáticas da clínica.");
            mudou++;
        }
        return mudou;
    });

    /// <summary>Encerra sem mandar nada ao paciente (nov/2026: nenhuma mensagem de encerramento).</summary>
    void EncerrarSozinha(SqliteConnection db, Conversation c, DateTimeOffset agora, string resultado, string resumo)
    {
        c.Resolutions.Add(new(resultado, resumo, "automation", agora, null));
        RecordServiceClosure(db, c, agora);
        c.Closed = true; c.ClosedAt = agora; c.Menu = null;
        CancelAi(db, c);
        c.Audit.Add(new(agora, "Sistema", resumo));
        Save(db, c);
    }

    /// <summary>
    /// Aviso ("Ainda podemos ajudar?") e despedida que a versão anterior deixou NA FILA não saem mais: viram "skipped". Sem isto,
    /// a conversa com um deles parado nunca encerraria (ela tem envio na fila) e a fila nunca os mandaria (o tipo saiu).
    /// </summary>
    static void DescartarAvisosAntigos(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE workspace SET data=json_set(data,'$.State','skipped','$.Description','Mensagem de encerramento retirada (nov/2026): não sai mais') "
            + "WHERE kind='flowjob' AND json_extract(data,'$.Kind') IN ('idle-warn','idle-close') AND json_extract(data,'$.State') IN ('queued','processing')";
        cmd.ExecuteNonQuery();
    }

    static HashSet<string> ConversasComEnvioNaFila(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT json_extract(data,'$.ConversationId') FROM workspace WHERE kind='flowjob' AND json_extract(data,'$.State') IN ('queued','processing')";
        using var r = cmd.ExecuteReader(); var ids = new HashSet<string>(StringComparer.Ordinal);
        while (r.Read()) if (!r.IsDBNull(0)) ids.Add(r.GetString(0));
        return ids;
    }
}
