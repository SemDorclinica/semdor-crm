using System.Text;
using System.Text.Json;
using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// Uma conversa escolhida para a auditoria da semana: de quem (SubjectId), por quê (Reason) e quantas vezes o
/// @SemDor já tentou pré-avaliar (Attempts — duas falhas e ela fica na fila sem sugestão).
/// </summary>
public sealed record QualityPick(string ConversationId, string SubjectId, string Reason, DateTimeOffset PickedAt, DateTimeOffset ClosedAt, int Attempts = 0);

/// <summary>
/// A AUDITORIA DO ATENDIMENTO para o app do Gerente (26/10/2026, pedido da direção: há dúvida sobre o atendimento
/// das secretárias). Três peças sobre a auditoria que já existia no CRM web (QualityAudit):
/// <list type="number">
/// <item>o painel por secretária — números do próprio CRM, sem IA (<see cref="Painel"/>);</item>
/// <item>a amostra da semana — as conversas encerradas com sinal de problema e um sorteio até a cota por secretária
/// (<see cref="SelecionarAmostra"/>);</item>
/// <item>o rascunho do @SemDor — as cinco notas SUGERIDAS, citando as mensagens (<see cref="PreAvaliarAsync"/>). Fica
/// guardado como uma versão com ReviewerId "semdor" e State "draft"; a nota que vale é a da gerente (Save).</item>
/// </list>
/// Só a secretária (perfil "attendant") é auditada: quem é da gestão não entra no painel nem na amostra.
/// Desenho e decisões: docs/auditoria-do-atendimento.md.
/// </summary>
public sealed partial class QualityAudit
{
    public const string RevisorSemDor = "semdor";
    /// <summary>Em até quantos minutos úteis a primeira resposta conta como "no prazo".</summary>
    public const int PrazoDaRespostaEmMinutos = 15;
    /// <summary>A partir de quantos minutos úteis a primeira resposta vira motivo de auditoria.</summary>
    public const int EsperaLongaEmMinutos = 60;

    public const string MotivoReclamacao = "Reclamação ou pedido de esclarecimento";
    public const string MotivoSemResposta = "Encerrada com mensagem sem resposta";
    public const string MotivoEsperaLonga = "Espera longa pela primeira resposta";
    public const string MotivoSorteio = "Sorteio da semana";

    static TimeSpan Uteis(DateTimeOffset de, DateTimeOffset ate) => EncerramentoPorInatividade.Uteis(de, ate);

    /// <summary>As secretárias: perfil "attendant" e com conta no CRM. A gestão não se audita aqui.</summary>
    List<Agent> Secretarias() => settings.Agents.Where(a => workspace.Team().Any(t => t.Id == a.Id && t.Role == "attendant")).ToList();

    string NomeDe(string id) => settings.Agents.FirstOrDefault(a => a.Id == id)?.Name ?? id;

    static string PacienteDe(Conversation c) => ConversaParaIA.PrimeiroNomeDe(c.PatientName is { Length: > 0 } p ? p : c.Name) is { Length: > 0 } n ? n : "Paciente";

    // ------------------------------------------------------------------ o painel
    public AppQualityPanel Painel(string actor, Store store, int dias, bool semdorLigado)
    {
        workspace.RequireManager(actor);
        dias = dias == 30 ? 30 : 7;
        var ate = DateTimeOffset.UtcNow; var de = ate.AddDays(-dias);
        var conversas = store.List();
        var ultimas = Ultimas(History(actor));
        var escolhidas = Escolhidas();
        var metricas = conversas.ToDictionary(c => c.Id, c => ServiceMetrics.Calculate(c, settings.Agents));
        var linhas = Secretarias().Select(s =>
        {
            var (atendidas, respostas, noPrazo, resolvidas, semRetorno) = Atendimento(s.Id, de, ate, conversas, metricas);
            var esperando = conversas.Count(c => !c.Closed && c.AgentId == s.Id && Store.WaitingSince(c) is { } w && Uteis(w, ate).TotalMinutes >= PrazoDaRespostaEmMinutos);
            var transferencias = conversas.Sum(c => c.Transfers.Count(t => (t.RequestedBy == s.Id || t.From == s.Id) && t.At >= de));
            var finais = ultimas.Where(r => r.SubjectId == s.Id && r.State == "final" && r.ReviewerId != RevisorSemDor && r.ReviewedAt >= de && r.Score is not null).ToList();
            var paraConferir = escolhidas.Count(p => p.SubjectId == s.Id && Situacao(ultimas, p) == "para-conferir");
            return new AppQualityAgent(s.Id, s.Name, atendidas, Mediana(respostas), noPrazo, respostas.Count, esperando, resolvidas, semRetorno,
                transferencias, finais.Count, finais.Count == 0 ? null : Math.Round(finais.Average(r => r.Score!.Value), 0), paraConferir);
        }).OrderBy(a => a.Name, StringComparer.CurrentCulture).ToArray();
        return new(de, ate, linhas, semdorLigado);
    }

    /// <summary>O que a secretária fez entre os dois instantes: conversas em que escreveu (pelo início do ciclo), as primeiras
    /// respostas dela em minutos úteis (e quantas no prazo) e os encerramentos dela pelo resultado.</summary>
    (int Atendidas, List<double> Respostas, int NoPrazo, int Resolvidas, int SemRetorno) Atendimento(string id, DateTimeOffset de, DateTimeOffset ate,
        List<Conversation> conversas, Dictionary<string, ServiceMetric[]> metricas)
    {
        int atendidas = 0, resolvidas = 0, semRetorno = 0, noPrazo = 0;
        var respostas = new List<double>();
        foreach (var c in conversas)
        foreach (var m in metricas[c.Id])
        {
            var fim = m.ClosedAt ?? DateTimeOffset.UtcNow;
            if (m.StartedAt >= de && m.StartedAt < ate && c.Messages.Any(x => ServiceMetrics.HumanSent(x) && x.AgentId == id && x.At >= m.StartedAt && x.At <= fim)) atendidas++;
            if (m.FirstReplyAgentId == id && m.FirstReplyAt is { } r && r >= de && r < ate && (m.HumanReadyAt ?? m.FirstIncomingAt) is { } pronta && r >= pronta)
            {
                var minutos = Uteis(pronta, r).TotalMinutes;
                respostas.Add(minutos);
                if (minutos <= PrazoDaRespostaEmMinutos) noPrazo++;
            }
            if (m.Closed && m.ClosedAt >= de && m.ClosedAt < ate && m.AgentId == id && m.Resolution is { } res)
            {
                if (res.Outcome is "resolved" or "scheduled" or "information") resolvidas++;
                else if (res.Outcome == "no_response") semRetorno++;
            }
        }
        return (atendidas, respostas, noPrazo, resolvidas, semRetorno);
    }

    // ------------------------------------------------------------------ a evolução semana a semana
    /// <summary>
    /// A evolução por secretária, de segunda a domingo (horário de Brasília), a semana mais antiga primeiro e a corrente por
    /// último (parcial). A nota da semana é a média das avaliações FINAIS da gerente sobre as conversas ENCERRADAS naquela
    /// semana — mostra quando o atendimento aconteceu, não quando a gerente avaliou.
    /// </summary>
    public AppQualityTrend Evolucao(string actor, Store store, int semanas)
    {
        workspace.RequireManager(actor);
        semanas = Math.Clamp(semanas, 4, 26);
        var hoje = ReceptionSchedule.LocalDate(DateTimeOffset.UtcNow);
        var segunda = hoje.AddDays(-(((int)hoje.DayOfWeek + 6) % 7));
        var inicios = Enumerable.Range(0, semanas).Select(i => segunda.AddDays(-7 * (semanas - 1 - i))).ToArray();
        var conversas = store.List();
        var metricas = conversas.ToDictionary(c => c.Id, c => ServiceMetrics.Calculate(c, settings.Agents));
        var finais = Ultimas(History(actor)).Where(r => r.State == "final" && r.ReviewerId != RevisorSemDor && r.Score is not null).ToList();
        var escolhidas = Escolhidas();
        var porId = conversas.ToDictionary(c => c.Id);
        DateOnly Quando(QualityReview r) => ReceptionSchedule.LocalDate(
            escolhidas.FirstOrDefault(p => p.ConversationId == r.ConversationId && p.SubjectId == r.SubjectId)?.ClosedAt
            ?? (porId.TryGetValue(r.ConversationId, out var c) ? c.ClosedAt : null) ?? r.ReviewedAt);
        var agentes = Secretarias().Select(s => new AppQualityTrendAgent(s.Id, s.Name, inicios.Select(ini =>
        {
            var de = Inicio(ini); var ate = Inicio(ini.AddDays(7));
            var (atendidas, respostas, noPrazo, _, _) = Atendimento(s.Id, de, ate, conversas, metricas);
            var notas = finais.Where(r => r.SubjectId == s.Id && Quando(r) >= ini && Quando(r) < ini.AddDays(7)).ToList();
            return new AppQualityWeek(ini, atendidas, Mediana(respostas), noPrazo, respostas.Count,
                notas.Count == 0 ? null : Math.Round(notas.Average(r => r.Score!.Value), 0), notas.Count);
        }).ToArray())).OrderBy(a => a.Name, StringComparer.CurrentCulture).ToArray();
        return new(inicios, agentes);
    }

    /// <summary>A meia-noite (Brasília) do dia, em UTC.</summary>
    static DateTimeOffset Inicio(DateOnly dia) => new(dia.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3));

    static double? Mediana(List<double> valores)
    {
        if (valores.Count == 0) return null;
        var o = valores.Order().ToArray(); var meio = o.Length / 2;
        return Math.Round(o.Length % 2 == 1 ? o[meio] : (o[meio - 1] + o[meio]) / 2, 1);
    }

    static List<QualityReview> Ultimas(IEnumerable<QualityReview> historico)
        => historico.GroupBy(r => (r.ConversationId, r.SubjectId)).Select(g => g.MaxBy(r => r.Version)!).ToList();

    static string Situacao(List<QualityReview> ultimas, QualityPick p)
        => ultimas.FirstOrDefault(r => r.ConversationId == p.ConversationId && r.SubjectId == p.SubjectId) is { State: "final" } r && r.ReviewerId != RevisorSemDor
            ? "avaliada" : "para-conferir";

    // ------------------------------------------------------------------ a fila
    /// <summary>As conversas escolhidas nos últimos 30 dias: as que esperam a gerente primeiro, depois a mais recente.</summary>
    public AppQualityItem[] Fila(string actor, Store store)
    {
        workspace.RequireManager(actor);
        var ultimas = Ultimas(History(actor));
        var desde = DateTimeOffset.UtcNow.AddDays(-30);
        var porId = store.List().ToDictionary(c => c.Id);
        return Escolhidas().Where(p => p.PickedAt >= desde && porId.ContainsKey(p.ConversationId)).Select(p =>
        {
            var c = porId[p.ConversationId];
            var revisoes = ultimas.Where(r => r.ConversationId == p.ConversationId && r.SubjectId == p.SubjectId).ToList();
            var ultima = revisoes.FirstOrDefault();
            var rascunho = History(actor, p.ConversationId).Where(r => r.SubjectId == p.SubjectId && r.ReviewerId == RevisorSemDor).MaxBy(r => r.Version);
            var situacao = Situacao(ultimas, p);
            return new AppQualityItem(p.ConversationId, p.SubjectId, NomeDe(p.SubjectId), PacienteDe(c), p.ClosedAt, p.Reason, situacao,
                rascunho is null ? null : NotaSugerida(rascunho.Answers), situacao == "avaliada" ? ultima?.Score : null,
                ultima is not null && ultima.Fingerprint != Fingerprint(c));
        }).OrderBy(i => i.State == "para-conferir" ? 0 : 1).ThenByDescending(i => i.At).ToArray();
    }

    /// <summary>A nota 0–100 que as notas sugeridas dariam (a mesma conta da avaliação final).</summary>
    public static decimal? NotaSugerida(IEnumerable<QualityAnswer> respostas)
    {
        var notas = respostas.Where(a => a.Score >= 0).Select(a => a.Score!.Value).ToArray();
        return notas.Length == 0 ? null : Math.Round((decimal)notas.Average() * 50m, 0);
    }

    // ------------------------------------------------------------------ a amostra da semana
    List<QualityPick> Escolhidas()
    {
        using var db = Open(); CriarTabelaDaAmostra(db);
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM quality_picks";
        using var rows = cmd.ExecuteReader(); var lista = new List<QualityPick>();
        while (rows.Read()) lista.Add(JsonSerializer.Deserialize<QualityPick>(rows.GetString(0))!);
        return lista;
    }

    static void CriarTabelaDaAmostra(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS quality_picks(conversation_id TEXT NOT NULL,subject_id TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(conversation_id,subject_id))";
        cmd.ExecuteNonQuery();
    }

    static void Guardar(SqliteConnection db, QualityPick p)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO quality_picks VALUES($c,$s,$d) ON CONFLICT(conversation_id,subject_id) DO UPDATE SET data=$d";
        cmd.Parameters.AddWithValue("$c", p.ConversationId); cmd.Parameters.AddWithValue("$s", p.SubjectId); cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(p));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Escolhe as conversas da semana: encerradas nos últimos 7 dias em que a secretária escreveu no último ciclo.
    /// Primeiro as que têm sinal de problema (reclamação, mensagem sem resposta ao encerrar, espera longa), depois um
    /// sorteio, até <paramref name="porSecretaria"/> por secretária na janela de 7 dias. Nenhuma conversa entra duas
    /// vezes para a mesma pessoa. Devolve quantas entraram.
    /// </summary>
    public int SelecionarAmostra(Store store, DateTimeOffset agora, int porSecretaria, Random sorteio)
    {
        var escolhidas = Escolhidas();
        var semana = agora.AddDays(-7);
        var novas = new List<QualityPick>();
        var conversas = store.List().Where(c => c.Closed && c.ClosedAt >= semana).ToList();
        foreach (var s in Secretarias())
        {
            var cota = porSecretaria - escolhidas.Count(p => p.SubjectId == s.Id && p.PickedAt >= semana);
            if (cota <= 0) continue;
            var candidatas = new List<(Conversation C, string Motivo, int Peso)>();
            foreach (var c in conversas)
            {
                if (escolhidas.Any(p => p.ConversationId == c.Id && p.SubjectId == s.Id)) continue;
                var ciclo = ServiceMetrics.Calculate(c, settings.Agents).LastOrDefault(m => m.Closed);
                if (ciclo is null) continue;
                var inicio = ciclo.StartedAt; var fim = ciclo.ClosedAt ?? agora;
                var mensagens = c.Messages.Where(m => m.At >= inicio && m.At <= fim).ToList();
                if (!mensagens.Any(m => ServiceMetrics.HumanSent(m) && m.AgentId == s.Id)) continue;
                var achados = Findings(c, agora).Select(f => f.Code).ToHashSet();
                var espera = ciclo.FirstReplyAgentId == s.Id && ciclo.FirstReplyAt is { } r && (ciclo.HumanReadyAt ?? ciclo.FirstIncomingAt) is { } pronta
                    ? Uteis(pronta, r).TotalMinutes : 0;
                var (motivo, peso) = achados.Contains("clarification") ? (MotivoReclamacao, 3)
                    : achados.Contains("awaiting") ? (MotivoSemResposta, 2)
                    : espera >= EsperaLongaEmMinutos ? (MotivoEsperaLonga, 1)
                    : (MotivoSorteio, 0);
                candidatas.Add((c, motivo, peso));
            }
            var ordem = candidatas.Where(x => x.Peso > 0).OrderByDescending(x => x.Peso).ThenByDescending(x => x.C.ClosedAt)
                .Concat(candidatas.Where(x => x.Peso == 0).OrderBy(_ => sorteio.Next()));
            novas.AddRange(ordem.Take(cota).Select(x => new QualityPick(x.C.Id, s.Id, x.Motivo, agora, x.C.ClosedAt ?? agora)));
        }
        if (novas.Count == 0) return 0;
        using var db = Open(); CriarTabelaDaAmostra(db);
        foreach (var p in novas) Guardar(db, p);
        return novas.Count;
    }

    // ------------------------------------------------------------------ o rascunho do @SemDor
    /// <summary>
    /// A conversa como o @SemDor lê: só o último ciclo, uma fala por linha, numerada, com quem falou
    /// ("Secretária avaliada", "Outra pessoa da equipe", "Mensagem automática", "Paciente") e os números longos e
    /// e-mails mascarados. Devolve também o mapa número → id da mensagem, para as evidências.
    /// </summary>
    public static (string Texto, Dictionary<int, string> Ids) Transcrever(Conversation c, string secretaria)
    {
        var limite = ServiceMetrics.ClosureTimes(c).Where(t => t < (c.ClosedAt ?? DateTimeOffset.MaxValue)).Select(t => (DateTimeOffset?)t).LastOrDefault();
        var falas = c.Messages.Where(m => m.Direction is "in" or "out" && (limite is null || m.At > limite) && (m.Direction == "in" || m.Status != "failed"))
            .OrderBy(m => m.At).TakeLast(40).ToList();
        var sb = new StringBuilder(); var ids = new Dictionary<int, string>();
        for (var i = 0; i < falas.Count; i++)
        {
            var m = falas[i]; var n = i + 1; ids[n] = m.Id;
            var quem = m.Direction == "in" ? "Paciente"
                : m.AgentId is null or "automation" ? "Mensagem automática"
                : m.AgentId == secretaria ? "Secretária avaliada" : "Outra pessoa da equipe";
            var texto = m.Type == "TEXT" || m.Type == "TEMPLATE" ? m.Text.Trim() : m.Type switch
            {
                "AUDIO" or "VOICE" => "[áudio]", "IMAGE" => "[imagem] " + m.Text, "DOCUMENT" or "FILE" => "[arquivo]", "VIDEO" => "[vídeo]", _ => m.Text.Trim()
            };
            texto = ConversaParaIA.Mascarar(texto);
            if (texto.Length > 600) texto = texto[..600] + "…";
            sb.AppendLine($"[{n}] {quem}: {texto}");
        }
        return (sb.ToString(), ids);
    }

    /// <summary>
    /// Pede ao @SemDor as notas das escolhidas que ainda não têm avaliação nenhuma (no máximo <paramref name="limite"/>
    /// por rodada; cada pedido é uma chamada paga). As notas viram respostas válidas para o Save: evidência que não é da
    /// conversa sai, e Cordialidade/Clareza sem uma mensagem da própria secretária viram "não avaliável".
    /// </summary>
    public async Task<int> PreAvaliarAsync(Store store, ISemDorAuditoria ia, int limite, CancellationToken ct)
    {
        if (!ia.Ligada) return 0;
        var feitas = 0;
        var comAvaliacao = Ultimas(HistoryAll()).Select(r => (r.ConversationId, r.SubjectId)).ToHashSet();
        foreach (var p in Escolhidas().Where(p => p.Attempts < 2 && !comAvaliacao.Contains((p.ConversationId, p.SubjectId))).OrderBy(p => p.PickedAt).Take(limite))
        {
            ct.ThrowIfCancellationRequested();
            Conversation c;
            try { c = store.Get(p.ConversationId); } catch (CrmException) { continue; }
            var (texto, ids) = Transcrever(c, p.SubjectId);
            var notas = await ia.AvaliarAsync(texto, Criteria, ct);
            using (var db = Open()) { CriarTabelaDaAmostra(db); Guardar(db, p with { Attempts = p.Attempts + 1 }); }
            if (notas is null) continue;
            GuardarRascunho(c, p.SubjectId, Respostas(c, p.SubjectId, notas, ids));
            feitas++;
        }
        return feitas;
    }

    QualityAnswer[] Respostas(Conversation c, string secretaria, IReadOnlyList<NotaDoSemDor> notas, Dictionary<int, string> ids)
        => Criteria.Select(k =>
        {
            var n = notas.FirstOrDefault(x => x.Criterio == k.Id);
            if (n is null) return new QualityAnswer(k.Id, null, "", []);
            var evidencias = n.Mensagens.Where(ids.ContainsKey).Select(i => ids[i]).Distinct().ToArray();
            var score = (int?)n.Nota;
            var dela = evidencias.Any(id => c.Messages.Any(m => m.Id == id && Sent(m) && m.AgentId == secretaria));
            if (score >= 0 && (evidencias.Length == 0 || k.Id is "courtesy" or "clarity" && !dela)) score = -1;
            return new QualityAnswer(k.Id, score, n.Motivo, evidencias);
        }).ToArray();

    void GuardarRascunho(Conversation c, string secretaria, QualityAnswer[] respostas)
    {
        using var db = Open(); using var tx = db.BeginTransaction(deferred: false); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT MAX(version) FROM quality_reviews WHERE conversation_id=$id AND subject_id=$subject";
        cmd.Parameters.AddWithValue("$id", c.Id); cmd.Parameters.AddWithValue("$subject", secretaria);
        if (cmd.ExecuteScalar() is long) return; // a gerente (ou outra rodada) chegou antes: não sobrescreve
        var rascunho = new QualityReview
        {
            ConversationId = c.Id, SubjectId = secretaria, Version = 1, Fingerprint = Fingerprint(c), State = "draft", Answers = respostas,
            Outcome = "inconclusive", ReviewerId = RevisorSemDor, ReviewedAt = DateTimeOffset.UtcNow, Snapshot = c.Messages.ToArray()
        };
        cmd.CommandText = "INSERT INTO quality_reviews VALUES($id,$subject,1,$data)";
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(rascunho)); cmd.ExecuteNonQuery(); tx.Commit();
    }

    /// <summary>Todo o histórico, sem conferir quem pede (uso interno da rodada do @SemDor).</summary>
    List<QualityReview> HistoryAll()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT data FROM quality_reviews";
        using var rows = cmd.ExecuteReader(); var result = new List<QualityReview>(); while (rows.Read()) result.Add(JsonSerializer.Deserialize<QualityReview>(rows.GetString(0))!); return result;
    }
}

/// <summary>
/// A rodada da auditoria: a cada hora escolhe a amostra da semana e pede ao @SemDor as notas de até 10 conversas.
/// Liga com CRM_QUALITY_SEMDOR_ENABLED=true (e o @SemDor ligado). CRM_QUALITY_SAMPLE: quantas conversas por secretária
/// por semana (padrão 5, de 1 a 20).
/// </summary>
public sealed class AuditoriaSemanalWorker(QualityAudit auditoria, Store store, ISemDorAuditoria ia, IConfiguration config, ILogger<AuditoriaSemanalWorker> log) : BackgroundService
{
    public bool Ligada => config["CRM_QUALITY_SEMDOR_ENABLED"] == "true" && ia.Ligada;
    int PorSecretaria => int.TryParse(config["CRM_QUALITY_SAMPLE"], out var n) && n is >= 1 and <= 20 ? n : 5;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Ligada) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                var escolhidas = auditoria.SelecionarAmostra(store, DateTimeOffset.UtcNow, PorSecretaria, Random.Shared);
                var avaliadas = await auditoria.PreAvaliarAsync(store, ia, 10, ct);
                if (escolhidas + avaliadas > 0) log.LogInformation("Auditoria: {Escolhidas} conversa(s) na amostra, {Avaliadas} pré-avaliada(s) pelo @SemDor.", escolhidas, avaliadas);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogWarning("Auditoria interrompida ({Erro}); dados de atendimento omitidos.", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
