using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed partial class Store {
    bool AssignSpecialtyOwner(SqliteConnection db, Conversation c, MenuOption option, List<Conversation>? workload = null, string? except = null) {
        var now = presenceClock.GetUtcNow();
        var members = (option.CoverAgentIds ?? []).Append(option.AgentId ?? "").ToHashSet(StringComparer.Ordinal);
        var connected = ReceptionSessions.ConnectedActors(db, now);
        workload ??= All(db);
        var eligible = TeamProfiles(db).Where(p => members.Contains(p.Id) && p.Id != except && p.Available
            && !p.DaysOff.Contains(ReceptionSchedule.LocalDate(now)) && connected.Contains(p.Id)
            && !Capacity(p, workload, c.Id).Reached).ToArray();
        var owner = eligible.FirstOrDefault(p => p.Id == option.AgentId)
            ?? eligible.OrderBy(p => workload.Count(x => !x.Closed && x.Id != c.Id && x.AgentId == p.Id))
                .ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
        if (owner is null) return false;
        c.AgentId = owner.Id; MarkHumanTaken(db, c);
        c.Audit.Add(new(now, "Distribuição por especialidade", "Encaminhou " + option.Label + " para "
            + settings.Agents.Single(a => a.Id == owner.Id).Name
            + (option.AgentId is not null && owner.Id != option.AgentId ? " (cobertura da responsável indisponível)" : "")));
        return true;
    }

    // Retry only unowned menu handoffs. Never move an ongoing human conversation.
    // The immediate SQLite write transaction serializes this with claims and capacity checks.
    //
    // Roda a cada volta do ReceptionFlowWorker (500 ms). Nov/2026, CPU em produção: com ~1.500 conversas (~19 MB de JSON) a
    // versão anterior desserializava TODAS duas vezes por volta sempre que havia conversa esperando setor sem ninguém
    // conectado para recebê-la (a madrugada inteira). Agora a pergunta "há quem esperar?" e "algo mudou desde a última
    // tentativa sem sucesso?" são feitas em SQL, sem carregar conversa; a tentativa completa só roda quando a resposta pode mudar.
    public int AssignPendingSpecialtyConversations() {
        string assinatura;
        using (var db = Open()) {
            var config = FlowConfig(db);
            if (!config.MenuEnabled || !config.RouteBySpecialty) return 0;
            var esperando = ConversasEsperandoSetor(db);
            if (esperando.Length == 0) { tentativaSemSucesso = null; return 0; }
            assinatura = AssinaturaDaDistribuicao(db, config, esperando);
            if (assinatura == tentativaSemSucesso) return 0;
        }
        Interlocked.Increment(ref tentativasCompletas);
        var feitas = Write(db => {
            var config = FlowConfig(db);
            if (!config.MenuEnabled || !config.RouteBySpecialty) return 0;
            var changed = 0;
            var conversations = All(db);
            foreach (var c in conversations.Where(WaitingForSector)
                .OrderBy(c => WaitingSince(c) ?? c.UpdatedAt).ThenBy(c => c.Id, StringComparer.Ordinal).Take(100)) {
                // Quem passou a conversa para o setor não a recebe de volta sozinha.
                var except = c.HandoffReason == SectorTransferred ? c.Transfers.LastOrDefault(t => t.Status == "released")?.From : null;
                if (SectorOf(config, c) is { } option && AssignSpecialtyOwner(db, c, option, conversations, except)) { Save(db, c); changed++; }
            }
            return changed;
        });
        tentativaSemSucesso = feitas == 0 ? assinatura : null;
        return feitas;
    }

    /// <summary>A assinatura da última tentativa que não distribuiu nada (nula quando a última distribuiu ou não havia quem esperar).</summary>
    volatile string? tentativaSemSucesso;
    int tentativasCompletas;
    /// <summary>Quantas vezes a distribuição carregou as conversas e tentou (para o teste que trava a varredura leve).</summary>
    public int TentativasCompletasDeDistribuicao => Volatile.Read(ref tentativasCompletas);

    /// <summary>Id e versão das conversas em <see cref="WaitingForSector"/>, lidos em SQL (mesmas condições, sem desserializar).</summary>
    static string[] ConversasEsperandoSetor(SqliteConnection db) {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT id || ':' || COALESCE(json_extract(data,'$.Version'),0) FROM conversations
            WHERE COALESCE(json_extract(data,'$.Closed'),0)=0 AND json_extract(data,'$.AgentId') IS NULL AND json_extract(data,'$.Menu') IS NULL
              AND json_extract(data,'$.AttendanceMode')='waiting-human' AND length(COALESCE(json_extract(data,'$.ReceptionTopic'),''))>0
            ORDER BY id
            """;
        var ids = new List<string>();
        using (var r = cmd.ExecuteReader()) while (r.Read()) ids.Add(r.GetString(0));
        return ids.ToArray();
    }

    /// <summary>
    /// Tudo de que <see cref="AssignSpecialtyOwner"/> depende: as conversas que esperam (e a versão de cada), a configuração,
    /// quem está conectado, os perfis da equipe (disponível, folgas, limite), o dia e quantas conversas abertas cada um tem.
    /// Igual à da última tentativa sem sucesso = a nova tentativa daria o mesmo resultado.
    /// </summary>
    string AssinaturaDaDistribuicao(SqliteConnection db, ClinicFlowConfig config, string[] esperando) {
        var now = presenceClock.GetUtcNow();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT a || '=' || n FROM (SELECT json_extract(data,'$.AgentId') AS a, COUNT(*) AS n FROM conversations "
            + "WHERE COALESCE(json_extract(data,'$.Closed'),0)=0 AND json_extract(data,'$.AgentId') IS NOT NULL GROUP BY a) ORDER BY a";
        var abertas = new List<string>();
        using (var r = cmd.ExecuteReader()) while (r.Read()) abertas.Add(r.GetString(0));
        return string.Join("|", [
            config.Version.ToString(), ReceptionSchedule.LocalDate(now).ToString("yyyy-MM-dd"),
            string.Join(",", ReceptionSessions.ConnectedActors(db, now).Order(StringComparer.Ordinal)),
            System.Text.Json.JsonSerializer.Serialize(TeamProfiles(db)),
            string.Join(",", abertas), string.Join(",", esperando)]);
    }
}
