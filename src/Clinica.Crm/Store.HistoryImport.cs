using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Clinica.Crm;

/// <summary>
/// A importação do histórico do celular (<see cref="HistoryImport"/>), separada do <see cref="Receive"/> DE
/// PROPÓSITO: nenhum fluxo de paciente roda sobre mensagem antiga. Aqui não há "precisa responder", reabertura,
/// roteamento, PARAR, confirmação, retenção, IA nem aviso — e a janela de 24 h (<see cref="Conversation.LastIncoming"/>)
/// e a ordem da caixa de entrada (<see cref="Conversation.UpdatedAt"/> de conversa que já existia) não mudam.
/// </summary>
public sealed partial class Store
{
    const string KindResumoDoHistorico = "history-import";

    static void GarantirTabelasDoHistorico(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS history_inbox(id INTEGER PRIMARY KEY AUTOINCREMENT, received_at TEXT NOT NULL, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS history_messages(sender TEXT NOT NULL, message_id TEXT NOT NULL, conversation_id TEXT NOT NULL, PRIMARY KEY(sender,message_id));
            CREATE TABLE IF NOT EXISTS history_media_pending(sender TEXT NOT NULL, message_id TEXT NOT NULL, data TEXT NOT NULL, PRIMARY KEY(sender,message_id));
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Guarda o corpo de um webhook de histórico na fila (o webhook responde à Meta na hora). Falso quando o
    /// corpo passa do teto ou a fila está cheia: nada é guardado pela metade.
    /// </summary>
    public bool GuardarLoteDoHistorico(string corpo) => Write(db =>
    {
        GarantirTabelasDoHistorico(db);
        if (string.IsNullOrEmpty(corpo) || System.Text.Encoding.UTF8.GetByteCount(corpo) > HistoryImport.TetoDoCorpo) return Recusar(db, "Bloco do histórico acima do teto.");
        using var conta = db.CreateCommand(); conta.CommandText = "SELECT count(*) FROM history_inbox";
        if ((long)conta.ExecuteScalar()! >= HistoryImport.TetoDaFila) return Recusar(db, "Fila do histórico cheia.");
        using var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO history_inbox(received_at, body) VALUES($a,$b)";
        cmd.Parameters.AddWithValue("$a", DateTimeOffset.UtcNow.ToString("O")); cmd.Parameters.AddWithValue("$b", corpo); cmd.ExecuteNonQuery();
        return true;
    });

    bool Recusar(SqliteConnection db, string motivo) { AtualizarResumo(db, r => r with { Recusados = r.Recusados + 1, UltimaFalha = motivo }); return false; }

    public sealed record LoteNaFila(long Id, string Corpo);

    /// <summary>O lote mais antigo da fila (nulo = vazia).</summary>
    public LoteNaFila? ProximoLoteDoHistorico() => Write(db =>
    {
        GarantirTabelasDoHistorico(db);
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id, body FROM history_inbox ORDER BY id LIMIT 1";
        using var r = cmd.ExecuteReader();
        return r.Read() ? new LoteNaFila(r.GetInt64(0), r.GetString(1)) : null;
    });

    public void ApagarLoteDoHistorico(long id) => Write(db =>
    {
        GarantirTabelasDoHistorico(db);
        using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM history_inbox WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery();
    });

    public void RegistrarFalhaDoHistorico(string motivo) => Write(db => { AtualizarResumo(db, r => r with { Falhas = r.Falhas + 1, UltimaFalha = motivo }); return true; });

    /// <summary>O resumo da importação até agora (só contagens), para conferir no dia da troca.</summary>
    public sealed record ResumoDoHistorico(int Importadas = 0, int Repetidas = 0, int ConversasNovas = 0, int DaEquipe = 0, int MidiasGuardadas = 0,
        int NomesAtualizados = 0, int SemTelefone = 0, int Recusados = 0, int Falhas = 0, bool CelularRecusou = false, string? UltimaFalha = null,
        DateTimeOffset? AtualizadoEm = null, int Blocos = 0, int? Fase = null, int? Progresso = null);

    /// <summary>Quantos blocos do histórico esperam na fila.</summary>
    public int LotesNaFilaDoHistorico() => Write(db =>
    {
        GarantirTabelasDoHistorico(db);
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT count(*) FROM history_inbox"; return (int)(long)cmd.ExecuteScalar()!;
    });

    public ResumoDoHistorico ResumoDaImportacao() { using var db = Open(); return FlowRead<ResumoDoHistorico>(db, KindResumoDoHistorico, "resumo") ?? new(); }

    void AtualizarResumo(SqliteConnection db, Func<ResumoDoHistorico, ResumoDoHistorico> mudar) =>
        FlowPut(db, KindResumoDoHistorico, "resumo", mudar(FlowRead<ResumoDoHistorico>(db, KindResumoDoHistorico, "resumo") ?? new()) with { AtualizadoEm = DateTimeOffset.UtcNow });

    /// <summary>
    /// Importa um lote do histórico do celular. <paramref name="ehEquipe"/> diz se o telefone é de alguém da
    /// equipe: a conversa com um médico não vira conversa de paciente nem entra na caixa de entrada.
    /// </summary>
    public ResultadoDaImportacao ImportarHistorico(LoteDoHistorico lote, Func<string, bool>? ehEquipe = null) => Write(db =>
    {
        GarantirTabelasDoHistorico(db);
        ehEquipe ??= _ => false;
        int importadas = 0, repetidas = 0, novas = 0, equipe = 0, midias = 0, nomes = 0;
        var tocadas = new Dictionary<string, (Conversation C, bool Nova)>();

        (Conversation C, bool Nova)? Achar(string contato, bool criar)
        {
            if (tocadas.Values.FirstOrDefault(x => x.C.Contact == contato) is { C: not null } ja) return ja;
            using var busca = db.CreateCommand(); busca.CommandText = "SELECT id FROM conversations WHERE sender=$s AND contact=$c";
            busca.Parameters.AddWithValue("$s", lote.Sender); busca.Parameters.AddWithValue("$c", contato);
            if (busca.ExecuteScalar() is string id) { var c = Read(db, id); tocadas[c.Id] = (c, false); return (c, false); }
            if (!criar) return null;
            var nova = new Conversation { Sender = lote.Sender, Contact = contato, Name = contato, Closed = true, AgentId = null };
            nova.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Conversa criada pela importação do histórico do celular (já encerrada)."));
            tocadas[nova.Id] = (nova, true); novas++;
            return (nova, true);
        }

        if (lote.Sender.Length > 0)
        {
            foreach (var m in lote.Mensagens.OrderBy(m => m.Em))
            {
                if (ehEquipe(m.Contato)) { equipe++; continue; }
                using var dedup = db.CreateCommand(); dedup.CommandText = "INSERT OR IGNORE INTO incoming VALUES($s,$m)";
                dedup.Parameters.AddWithValue("$s", lote.Sender); dedup.Parameters.AddWithValue("$m", m.Id);
                if (dedup.ExecuteNonQuery() == 0) { repetidas++; continue; }
                var (c, nova) = Achar(m.Contato, criar: true)!.Value;
                var msg = new Message
                {
                    Id = m.Id, Direction = m.DaClinica ? "out" : "in", Text = m.Texto, Type = m.Tipo, At = m.Em, Status = HistoryImport.StatusImportada,
                    AgentId = m.DaClinica ? HistoryImport.AgenteCelular : null, MediaUrl = m.MediaUrl, FileName = m.Arquivo,
                    Sticker = m.Figurinha && m.MediaUrl is not null, Animated = m.Animada && m.MediaUrl is not null,
                    ReplyToId = OrdemDaConversa.Citacao(c, m.Citada)
                };
                // A mídia que chegou ANTES do bloco (webhook à parte) é aplicada agora.
                using (var pendente = db.CreateCommand())
                {
                    pendente.CommandText = "DELETE FROM history_media_pending WHERE sender=$s AND message_id=$m RETURNING data";
                    pendente.Parameters.AddWithValue("$s", lote.Sender); pendente.Parameters.AddWithValue("$m", m.Id);
                    if (pendente.ExecuteScalar() is string json && JsonSerializer.Deserialize<MidiaDoHistorico>(json) is { } md) { AplicarMidia(msg, md); midias++; }
                }
                var posicao = c.Messages.FindLastIndex(x => x.At <= m.Em) + 1;
                c.Messages.Insert(posicao, msg);
                if (nova && (c.ClosedAt is null || m.Em > c.ClosedAt)) c.ClosedAt = m.Em;
                using var mapa = db.CreateCommand(); mapa.CommandText = "INSERT OR IGNORE INTO history_messages VALUES($s,$m,$c)";
                mapa.Parameters.AddWithValue("$s", lote.Sender); mapa.Parameters.AddWithValue("$m", m.Id); mapa.Parameters.AddWithValue("$c", c.Id); mapa.ExecuteNonQuery();
                importadas++;
            }

            foreach (var md in lote.Midias)
            {
                using var mapa = db.CreateCommand(); mapa.CommandText = "SELECT conversation_id FROM history_messages WHERE sender=$s AND message_id=$m";
                mapa.Parameters.AddWithValue("$s", lote.Sender); mapa.Parameters.AddWithValue("$m", md.Id);
                if (mapa.ExecuteScalar() is not string conversaId)
                {
                    using var guarda = db.CreateCommand(); guarda.CommandText = "INSERT OR REPLACE INTO history_media_pending VALUES($s,$m,$d)";
                    guarda.Parameters.AddWithValue("$s", lote.Sender); guarda.Parameters.AddWithValue("$m", md.Id); guarda.Parameters.AddWithValue("$d", JsonSerializer.Serialize(md));
                    guarda.ExecuteNonQuery(); continue;
                }
                var c = tocadas.TryGetValue(conversaId, out var t) ? t.C : Read(db, conversaId);
                tocadas[c.Id] = tocadas.TryGetValue(c.Id, out var antes) ? antes : (c, false);
                if (c.Messages.FirstOrDefault(x => x.Id == md.Id && x.Status == HistoryImport.StatusImportada) is { } alvo && alvo.MediaUrl != md.MediaUrl)
                { AplicarMidia(alvo, md); midias++; }
            }

            // Contatos da agenda do celular: só o NOME de conversa que já existe e ainda mostra o número.
            foreach (var contato in lote.Contatos.Where(x => !x.Removido && x.Nome.Length is > 0 and <= 120))
            {
                if (ehEquipe(contato.Telefone)) continue;
                if (Achar(contato.Telefone, criar: false) is not { } achada) continue;
                var c = achada.C;
                if (c.Name.Length > 0 && c.Name != c.Contact) continue;
                c.Name = contato.Nome; nomes++;
                c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Nome atualizado pela agenda do celular da clínica."));
            }
        }

        foreach (var (c, nova) in tocadas.Values)
        {
            var importadasAqui = c.Messages.Count(x => x.Status == HistoryImport.StatusImportada);
            if (importadasAqui > 0 && !c.Audit.Any(a => a.Action.StartsWith("Histórico do celular importado", StringComparison.Ordinal)))
                c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Histórico do celular importado (mensagens antigas, sem aviso nem fluxo)."));
            SalvarSemMexerNaOrdem(db, c, nova);
        }
        AtualizarResumo(db, r => r with
        {
            Importadas = r.Importadas + importadas, Repetidas = r.Repetidas + repetidas, ConversasNovas = r.ConversasNovas + novas,
            DaEquipe = r.DaEquipe + equipe, MidiasGuardadas = r.MidiasGuardadas + midias, NomesAtualizados = r.NomesAtualizados + nomes,
            SemTelefone = r.SemTelefone + lote.SemTelefone, CelularRecusou = r.CelularRecusou || lote.Recusado,
            Blocos = r.Blocos + lote.Blocos,
            Fase = lote.Fase is { } f && (r.Fase is null || f > r.Fase || f == r.Fase && lote.Progresso > r.Progresso) ? f : r.Fase,
            Progresso = lote.Fase is { } g && (r.Fase is null || g > r.Fase || g == r.Fase && lote.Progresso > r.Progresso) ? lote.Progresso : r.Progresso
        });
        return new ResultadoDaImportacao(importadas, repetidas, novas, equipe, midias, nomes);
    });

    static void AplicarMidia(Message alvo, MidiaDoHistorico md)
    {
        alvo.MediaUrl = md.MediaUrl; alvo.Type = md.Tipo; alvo.FileName = md.Arquivo;
        alvo.Text = md.Texto; alvo.Sticker = md.Figurinha; alvo.Animated = md.Animada;
    }

    /// <summary>
    /// Grava SEM mexer na ordem da caixa de entrada: a conversa que já existia mantém o UpdatedAt (a caixa do CRM e a aba
    /// WhatsApp da Recepção ordenam por ele); a nova nasce com a data da última mensagem dela.
    /// </summary>
    static void SalvarSemMexerNaOrdem(SqliteConnection db, Conversation c, bool nova) =>
        SalvarPreservandoOrdem(db, c, nova ? (c.Messages.Count > 0 ? c.Messages.Max(m => m.At) : DateTimeOffset.UtcNow) : null);

    /// <summary>
    /// A gravação de quem NÃO traz mensagem nova (importação do histórico, troca de número, junção de conversas,
    /// edição/apagar, telefone que chegou depois do BSUID): o <see cref="Save"/> põe UpdatedAt = agora e jogaria a
    /// conversa para o topo da lista (23/11/2026: a troca para o número oficial regravou 319 conversas assim).
    /// <paramref name="updatedAt"/> nulo = mantém o que a conversa já tinha.
    /// </summary>
    internal static void SalvarPreservandoOrdem(SqliteConnection db, Conversation c, DateTimeOffset? updatedAt = null)
    {
        NormalizeConversationWorkflow(c);
        c.Version++;
        if (updatedAt is { } u) c.UpdatedAt = u;
        else if (c.UpdatedAt == default) c.UpdatedAt = c.Messages.Count > 0 ? c.Messages.Max(m => m.At) : DateTimeOffset.UtcNow;
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO conversations VALUES($id,$sender,$contact,$data) ON CONFLICT(id) DO UPDATE SET data=$data";
        cmd.Parameters.AddWithValue("$id", c.Id); cmd.Parameters.AddWithValue("$sender", c.Sender);
        cmd.Parameters.AddWithValue("$contact", c.Contact); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(c, ArmazenamentoJson)); cmd.ExecuteNonQuery();
    }
}
