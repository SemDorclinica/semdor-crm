using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// As conversas da retenção (nov/2026, pedido da direção): um número só, duas caixas. O convite que sai
/// pelo modo Retenção do app (<see cref="Reply.ContactRecordedByApp"/>) abre o caso com quem o enviou e
/// leva a conversa para a fila <see cref="Settings.RetentionQueue"/>, fora das filas da recepção.
/// Quando o paciente escreve de novo numa conversa concluída:
/// <list type="number">
/// <item>Ele está RESPONDENDO a quem cuida da retenção (a última mensagem da equipe foi dela, há até
/// <see cref="RetentionReplyDays"/> dias): a conversa volta para ela, sem o menu, mesmo se ela não estiver
/// conectada. Se o assunto for da recepção, ela passa a conversa adiante.</item>
/// <item>O caso está aberto, mas ele escreve por conta própria: o menu de sempre, com a opção
/// "0. Falar com {nome}" no topo. Escolhendo um setor, segue para a recepção como qualquer paciente.</item>
/// <item>Sem caso (nunca houve, ou passou <see cref="RetentionCaseDays"/> dias da última mensagem de quem
/// cuida): nada muda.</item>
/// </list>
/// Conversa ABERTA não muda de mãos: a mensagem nova fica com quem está atendendo, como sempre.
/// </summary>
public sealed partial class Store {
    /// <summary>Quanto tempo o caso vale depois da última mensagem de quem cuida da retenção.</summary>
    public const int RetentionCaseDays = 30;
    /// <summary>Até quantos dias depois da mensagem de quem cuida a resposta do paciente volta direto para ela.</summary>
    public const int RetentionReplyDays = 7;
    /// <summary>A opção a mais do menu ("0. Falar com …"): o zero não colide com os setores (1 a 9).</summary>
    public const string RetentionMenuKey = "0";
    public const string RetentionReturned = "Paciente respondeu a quem cuida da retenção";
    public const string RetentionChosen = "Paciente escolheu falar com quem cuida da retenção";
    public const string RetentionAck = "Certo! Sua conversa continua com *{nome}*. Ela responde por aqui em breve.";

    bool RetentionActive(Conversation c, DateTimeOffset at) =>
        c.RetentionAgentId is { } id && c.RetentionUntil > at && settings.Agents.Any(a => a.Id == id);

    /// <summary>O primeiro nome, sem o complemento da conta ("Patrycia • Gestão" vira "Patrycia").</summary>
    string RetentionName(string agentId) {
        var name = settings.Agents.FirstOrDefault(a => a.Id == agentId)?.Name ?? "";
        return name.Split('•', '-', '(')[0].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
    }

    /// <summary>
    /// Chamado em todo envio da equipe. O convite da retenção abre (ou passa) o caso para quem o enviou e
    /// leva a conversa para a fila Retenção; qualquer mensagem de quem já cuida do caso o renova.
    /// </summary>
    void MarkRetention(Conversation c, string actor, bool invite, DateTimeOffset at) {
        if (invite) {
            if (c.RetentionAgentId != actor || !RetentionActive(c, at))
                c.Audit.Add(new(at, settings.Agents.Single(a => a.Id == actor).Name, "Convite da retenção: a conversa passou para a fila Retenção"));
            c.RetentionAgentId = actor; c.Queue = Settings.RetentionQueue;
            c.RetentionUntil = at.AddDays(RetentionCaseDays);
        }
        else if (c.RetentionAgentId == actor && RetentionActive(c, at)) c.RetentionUntil = at.AddDays(RetentionCaseDays);
    }

    /// <summary>Regra 1: a resposta a quem cuida da retenção volta para ela. Verdadeiro quando entregou.</summary>
    bool ReturnToRetention(SqliteConnection db, Conversation c, Incoming input) {
        if (!RetentionActive(c, input.At)) return false;
        var last = c.Messages.Where(m => ServiceMetrics.HumanSent(m) && m.At <= input.At).MaxBy(m => m.At);
        if (last is null || last.AgentId != c.RetentionAgentId || input.At - last.At > TimeSpan.FromDays(RetentionReplyDays)) return false;
        AssignRetention(db, c, RetentionReturned, $"O paciente respondeu a {RetentionName(c.RetentionAgentId!)}: a conversa voltou para ela, sem o menu");
        return true;
    }

    /// <summary>Regra 2: a opção do menu, só na primeira página e só com o caso aberto.</summary>
    MenuOption? RetentionOption(Conversation c) =>
        RetentionActive(c, presenceClock.GetUtcNow())
            ? new MenuOption(RetentionMenuKey, "Falar com " + RetentionName(c.RetentionAgentId!), Settings.RetentionQueue,
                c.RetentionAgentId, "", Description: "Quem acompanha o seu tratamento")
            : null;

    static bool IsRetentionOption(MenuOption o) =>
        o.Key == RetentionMenuKey && o.Queue == Settings.RetentionQueue && o.AgentId is not null && o.SubmenuId is null;

    void ChooseRetention(SqliteConnection db, Conversation c, MenuOption option) {
        c.RetentionAgentId = option.AgentId;
        AssignRetention(db, c, RetentionChosen, $"Escolheu falar com {RetentionName(option.AgentId!)} no menu");
        EnqueueText(db, c, "ack", RetentionAck.Replace("{nome}", RetentionName(option.AgentId!)));
    }

    void AssignRetention(SqliteConnection db, Conversation c, string reason, string note) {
        var now = presenceClock.GetUtcNow();
        c.Queue = Settings.RetentionQueue; c.ReceptionTopic = ""; c.SpecialtyCode = ""; c.ServiceGroup = ""; c.Menu = null;
        c.AttendanceMode = "waiting-human"; c.HandoffReason = reason;
        StartHumanWait(db, c, now, true);
        c.AgentId = c.RetentionAgentId; MarkHumanTaken(db, c);
        c.Audit.Add(new(now, "Distribuição da retenção", note));
    }
}
