using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>POST /api/conversations/{id}/resolved. Reason: null ou "scheduled" (Agendado conta como resolvido, com o motivo).</summary>
public sealed record MarcarResolvido(int Version, bool Resolved, string? Reason = null);

/// <summary>O que a migração das notas fez (guardado no banco e no log, para a conferência depois da publicação).</summary>
public sealed record MigracaoDasNotas(DateTimeOffset At, int Resolvidas, int Agendadas, int PacienteEscreveuDepois, int NotaMaisRecenteNaoEStatus);

/// <summary>
/// "RESOLVIDO / NÃO RESOLVIDO" (dez/2026, pedido do dono). A Flavia usava a nota interna como marcação ("resolvido",
/// "janela fechada não consigo responder mais", "agendado") e, com a conversa aberta, ninguém sabia quem já tinha sido
/// atendido. Agora a situação é um dado da conversa, com quem marcou e quando:
/// <list type="bullet">
/// <item><b>resolved</b>: marcada como resolvida (<see cref="Conversation.ResolvedAt"/>). Marcar também CONCLUI a conversa;
/// mensagem nova do paciente a devolve para "A atender" sozinha.</item>
/// <item><b>window-closed</b>: WhatsApp sem resolução e a janela de 24 h fechada — só um modelo aprovado alcança o paciente.
/// Calculada, não marcada: ela abre e fecha com as mensagens do paciente.</item>
/// <item><b>attend</b>: o resto — "A atender".</item>
/// </list>
/// A nota interna continua existindo para texto livre de verdade.
/// </summary>
public static class SituacaoDaConversa
{
    public const string Resolvida = "resolved", JanelaFechada = "window-closed", AAtender = "attend";
    public const string Agendado = "scheduled";
    public static readonly TimeSpan Janela = TimeSpan.FromHours(24);

    public static string Estado(Conversation c, DateTimeOffset agora)
        => c.ResolvedAt is not null ? Resolvida
            : !SmsChannel.Is(c) && agora - c.LastIncoming >= Janela ? JanelaFechada
            : AAtender;

    /// <summary>Minúsculas, sem acento, espaços simples, sem pontuação nas pontas.</summary>
    public static string Normalizar(string? texto)
    {
        var d = (texto ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sem = new string(d.Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(sem, @"\s+", " ").Trim(' ', '.', '!', ',', ';');
    }

    /// <summary>
    /// A nota de status que a migração reconhece: "resolvido" (e o erro de digitação "resovlido") vira resolvida;
    /// "agendado/agendada" vira resolvida com o motivo Agendado. "não resolvido" NÃO conta. "janela fechada" sozinha não é
    /// gravada — a situação dela é calculada. Nulo = a nota não é de status.
    /// </summary>
    public static (bool Resolvida, string? Motivo)? DaNota(string? texto)
    {
        var t = Normalizar(texto);
        if (Regex.IsMatch(t, @"\bnao (foi )?(resolvid|resovlid)")) return null;
        var agendado = Regex.IsMatch(t, @"\bagendad");
        var resolvido = Regex.IsMatch(t, @"\b(resolvid|resovlid)");
        return agendado ? (true, Agendado) : resolvido ? (true, null) : null;
    }
}

public sealed partial class Store
{
    public Conversation MarcarSituacao(string id, string actor, MarcarResolvido input) => Write(db =>
    {
        var c = Read(db, id);
        if (!new AccessPolicy(new WorkspaceStore(settings), this).CanRead(actor, c)) throw new CrmException(403, "Atendimento fora do seu acesso.");
        if (input.Reason is not (null or SituacaoDaConversa.Agendado)) throw new CrmException(400, "Motivo inválido.");
        // Resolvido por quem tem a trava libera a conversa na hora (TravaDaConversa.cs, regra 5) — também no clique repetido.
        if (input.Resolved) LiberarTrava(db, c.Id, actor);
        var ja = input.Resolved ? c.ResolvedAt is not null && c.ResolvedReason == input.Reason : c.ResolvedAt is null;
        if (ja) return c; // idempotente: o mesmo clique de novo não mexe
        CheckTeam(c, input.Version);
        var agora = DateTimeOffset.UtcNow;
        var nome = settings.Agents.Single(a => a.Id == actor).Name;
        if (input.Resolved)
        {
            if (c.Messages.Any(m => m.Status == "sending")) throw new CrmException(409, "Aguarde o envio em andamento.");
            c.ResolvedAt = agora; c.ResolvedBy = actor; c.ResolvedReason = input.Reason;
            // Marcar resolvido CONCLUI (pedido do dono): sai da fila de quem atende. Já concluída, só a situação muda.
            if (!c.Closed)
            {
                var outcome = input.Reason == SituacaoDaConversa.Agendado ? "scheduled" : "resolved";
                c.Resolutions.Add(new(outcome, "Marcado como resolvido na conversa.", actor, agora, null));
                RecordServiceClosure(db, c, agora);
                c.Closed = true; c.ClosedAt = agora;
            }
            c.Audit.Add(new(agora, nome, input.Reason == SituacaoDaConversa.Agendado ? "Marcou como resolvido (agendado)" : "Marcou como resolvido"));
        }
        else
        {
            c.ResolvedAt = null; c.ResolvedBy = null; c.ResolvedReason = null;
            if (c.Closed) { c.Closed = false; c.ClosedAt = null; }
            c.Audit.Add(new(agora, nome, "Marcou como não resolvido"));
        }
        Save(db, c, mantemAtividade: true); return c;
    });

    /// <summary>Mensagem nova do paciente: a resolvida volta para "A atender" (chamado no <see cref="Receive"/>).</summary>
    static void VoltarParaAAtender(Conversation c, DateTimeOffset at)
    {
        if (c.ResolvedAt is null || at <= c.ResolvedAt) return;
        c.ResolvedAt = null; c.ResolvedBy = null; c.ResolvedReason = null;
        c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Nova mensagem do paciente: voltou para A atender"));
    }

    /// <summary>
    /// A MIGRAÇÃO ÚNICA das notas de status (dez/2026). Para cada conversa ainda sem situação: só a nota MAIS RECENTE conta, e
    /// só se o paciente não escreveu depois dela. "resolvido"/"agendado" viram a situação, com quem escreveu a nota e quando.
    /// Nada é apagado: as notas ficam como estão e a conversa não é concluída (a situação já a tira de "A atender").
    /// Roda uma vez (marca "migration/situacao-das-notas"); devolve a contagem também nas outras partidas.
    /// </summary>
    public MigracaoDasNotas MigrarNotasDeStatus() => Write(db =>
    {
        if (FlowRead<MigracaoDasNotas>(db, "migration", "situacao-das-notas") is { } feita) return feita;
        int resolvidas = 0, agendadas = 0, depois = 0, outra = 0;
        foreach (var c in All(db).ToList())
        {
            if (c.ResolvedAt is not null || c.Notes.Count == 0) continue;
            var nota = c.Notes.MaxBy(n => n.At)!;
            if (SituacaoDaConversa.DaNota(nota.Text) is not { } status)
            {
                if (c.Notes.Any(n => SituacaoDaConversa.DaNota(n.Text) is not null)) outra++;
                continue;
            }
            if (c.Messages.Any(m => m.Direction == "in" && m.At > nota.At)) { depois++; continue; }
            c.ResolvedAt = nota.At; c.ResolvedBy = nota.AgentId; c.ResolvedReason = status.Motivo;
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Situação convertida da nota interna: resolvido" + (status.Motivo is null ? "" : " (agendado)")));
            Save(db, c, bump: false);
            if (status.Motivo is null) resolvidas++; else agendadas++;
        }
        var r = new MigracaoDasNotas(DateTimeOffset.UtcNow, resolvidas, agendadas, depois, outra);
        FlowPut(db, "migration", "situacao-das-notas", r);
        return r;
    });
}
