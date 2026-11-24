using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// COEXISTÊNCIA (nov/2026): o número oficial da clínica no app WhatsApp Business do celular E na Cloud API.
/// <list type="bullet">
/// <item><b>Eco do celular</b> (<see cref="ReceberEcos"/>): o que a recepção manda pelo app entra na conversa
/// como SAÍDA "pelo celular" e marca a conversa como respondida. Separado do <see cref="Receive"/> DE
/// PROPÓSITO: o texto é da clínica, e nenhum fluxo de paciente (PARAR, confirmação, retorno, retenção, IA,
/// roteamento, aviso) pode rodar sobre ele — um eco "PARAR" explicando ao paciente como sair não é opt-out.</item>
/// <item><b>Edição e apagar</b> (<see cref="AplicarAlteracoes"/>): viram selos; o texto anterior e o apagado
/// ficam no registro do CRM.</item>
/// <item><b>BSUID</b> (<see cref="ConversaDoContato"/>): a mensagem pode chegar sem telefone, só com o id do
/// usuário; quando o telefone aparecer, as duas conversas viram uma.</item>
/// <item><b>Troca de número</b> (<see cref="MigrarRemetente"/>): a conversa é a chave (remetente, contato); trocar
/// o número sem migrar partiria cada histórico em dois.</item>
/// </list>
/// </summary>
public sealed partial class Store
{
    /// <summary>Quem mandou pelo app do celular — o "agente" das mensagens de eco.</summary>
    public const string AgenteCelular = "celular";

    public int ReceberEcos(IReadOnlyList<Incoming> ecos) => Write(db =>
    {
        var gravados = 0;
        foreach (var e in ecos)
        {
            if (!settings.KnownSender(e.Sender)) throw new CrmException(400, "Remetente não configurado.");
            using var dedup = db.CreateCommand(); dedup.CommandText = "INSERT OR IGNORE INTO incoming VALUES($s,$m)";
            dedup.Parameters.AddWithValue("$s", e.Sender); dedup.Parameters.AddWithValue("$m", e.Id);
            if (dedup.ExecuteNonQuery() == 0) continue; // a Meta repete webhook
            var c = ConversaDoContato(db, e.Sender, e.Contact, e.UserId) is { } id ? Read(db, id)
                : new Conversation { Sender = e.Sender, Contact = e.Contact, Name = e.Contact };
            if (e.UserId is not null) c.UserId = e.UserId;
            c.Messages.Add(new Message
            {
                Id = e.Id, Direction = "out", AgentId = AgenteCelular, Status = "accepted", Text = e.Text, Type = e.Type, At = e.At,
                MediaUrl = e.MediaUrl, FileName = e.FileName, Sticker = e.Sticker,
                Animated = e.Animated, ReplyToId = OrdemDaConversa.Citacao(c, e.ReplyTo)
            });
            // Respondida pelo celular: sai de "precisa de resposta" (só se o eco é posterior à última mensagem do paciente).
            if (e.At >= c.LastIncoming && c.FollowupState == "needs-reply")
            {
                c.FollowupState = "waiting-patient"; c.FollowupChangedAt = e.At; c.ResumeAt = null;
            }
            if (c.AttendanceMode == "ai") CancelAi(db, c);
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Mensagem enviada pelo celular da clínica"));
            Save(db, c, bump: false); gravados++; // o eco do celular não derruba o clique de quem está no CRM
        }
        return gravados;
    });

    public int AplicarAlteracoes(IReadOnlyList<AlteracaoNoWhatsApp> alteracoes) => Write(db =>
    {
        var aplicadas = 0;
        foreach (var a in alteracoes)
        {
            if (!settings.KnownSender(a.Sender)) continue;
            if (ConversaDoContato(db, a.Sender, a.Contact, null) is not { } id) continue;
            var c = Read(db, id);
            var m = c.Messages.FirstOrDefault(x => x.Id == a.MensagemId);
            if (m is null) continue; // mensagem que o CRM não tem (anterior ao CRM): nada a marcar
            var quem = a.PeloCelular ? "pelo celular da clínica" : "pelo paciente";
            if (a.Apagada)
            {
                if (m.ApagadaEm is not null) continue;
                m.ApagadaEm = a.At;
                c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Mensagem apagada no WhatsApp " + quem));
            }
            else if (a.NovoTexto is { } novo && novo != m.Text)
            {
                m.TextoAntesDaEdicao ??= m.Text;
                m.Text = novo; m.EditadaEm = a.At;
                c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Mensagem editada no WhatsApp " + quem));
            }
            else continue;
            SalvarPreservandoOrdem(db, c); aplicadas++; // editar/apagar não é mensagem nova: a conversa não sobe na lista
        }
        return aplicadas;
    });

    /// <summary>
    /// A conversa deste contato no remetente, ou nulo. Com o BSUID (<paramref name="userId"/>) e o telefone juntos:
    /// a conversa que só tinha o BSUID passa a ser a do telefone; se as duas existem, viram uma.
    /// </summary>
    private string? ConversaDoContato(SqliteConnection db, string sender, string contato, string? userId)
    {
        var pelo = IdDaConversa(db, sender, contato);
        if (userId is null || !Bsuid.Valido(userId) || userId == contato) return pelo;
        var peloBsuid = IdDaConversa(db, sender, userId);
        if (peloBsuid is null) return pelo;
        if (pelo is null)
        {
            var c = Read(db, peloBsuid);
            c.Contact = contato; c.UserId = userId;
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Telefone do paciente recebido: a conversa do id do WhatsApp passou a ser deste número"));
            using var cmd = db.CreateCommand(); cmd.CommandText = "UPDATE conversations SET contact=$c WHERE id=$id";
            cmd.Parameters.AddWithValue("$c", contato); cmd.Parameters.AddWithValue("$id", peloBsuid); cmd.ExecuteNonQuery();
            SalvarPreservandoOrdem(db, c); // quem chamou grava a mensagem nova depois — e aí, sim, ela sobe
            return peloBsuid;
        }
        Juntar(db, pelo, peloBsuid, "a conversa do id do WhatsApp (sem telefone) foi juntada a esta");
        return pelo;
    }

    private static string? IdDaConversa(SqliteConnection db, string sender, string contato)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id FROM conversations WHERE sender=$s AND contact=$c";
        cmd.Parameters.AddWithValue("$s", sender); cmd.Parameters.AddWithValue("$c", contato);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Junta <paramref name="origemId"/> em <paramref name="destinoId"/> (mensagens, notas e trilha) e apaga a origem.</summary>
    private static void Juntar(SqliteConnection db, string destinoId, string origemId, string motivo)
    {
        var destino = Read(db, destinoId); var origem = Read(db, origemId);
        var ids = destino.Messages.Select(m => m.Id).ToHashSet();
        destino.Messages.AddRange(origem.Messages.Where(m => !ids.Contains(m.Id)));
        destino.Messages = destino.Messages.OrderBy(m => m.At).ToList();
        destino.Notes.AddRange(origem.Notes.Where(n => destino.Notes.All(x => x.Id != n.Id)));
        destino.Audit.AddRange(origem.Audit);
        destino.Audit = destino.Audit.OrderBy(a => a.At).ToList();
        if (origem.LastIncoming > destino.LastIncoming) destino.LastIncoming = origem.LastIncoming;
        destino.UserId ??= origem.UserId;
        if (destino.PatientId is null && origem.PatientId is not null) { destino.PatientId = origem.PatientId; destino.PatientName = origem.PatientName; }
        destino.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Conversas juntadas: " + motivo));
        // A conversa juntada fica onde a mais recente das duas estava na lista (juntar não é mensagem nova).
        SalvarPreservandoOrdem(db, destino, origem.UpdatedAt > destino.UpdatedAt ? origem.UpdatedAt : destino.UpdatedAt);
        using var del = db.CreateCommand(); del.CommandText = "DELETE FROM conversations WHERE id=$id";
        del.Parameters.AddWithValue("$id", origemId); del.ExecuteNonQuery();
    }

    /// <summary>
    /// A TROCA DE NÚMERO (nov/2026, número oficial): as conversas do remetente <paramref name="antigo"/> passam
    /// para <paramref name="novo"/>; quando o mesmo contato já tem conversa no novo, as duas viram uma. A
    /// deduplicação do webhook vai junto. Idempotente: rodar de novo não acha nada no antigo e devolve 0.
    /// </summary>
    public int MigrarRemetente(string antigo, string novo) => Write(db =>
    {
        if (antigo.Length == 0 || novo.Length == 0 || antigo == novo || !antigo.All(char.IsAsciiDigit) || !novo.All(char.IsAsciiDigit)) return 0;
        var ids = new List<(string Id, string Contato)>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT id, contact FROM conversations WHERE sender=$s"; cmd.Parameters.AddWithValue("$s", antigo);
            using var rows = cmd.ExecuteReader();
            while (rows.Read()) ids.Add((rows.GetString(0), rows.GetString(1)));
        }
        foreach (var (id, contato) in ids)
        {
            if (IdDaConversa(db, novo, contato) is { } existente)
            {
                Juntar(db, existente, id, "conversa do número anterior (" + antigo + ") juntada à do número oficial");
                continue;
            }
            var c = Read(db, id);
            c.Sender = novo;
            c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "Conversa passou do número anterior (" + antigo + ") para o número oficial"));
            using var upd = db.CreateCommand(); upd.CommandText = "UPDATE conversations SET sender=$n WHERE id=$id";
            upd.Parameters.AddWithValue("$n", novo); upd.Parameters.AddWithValue("$id", id); upd.ExecuteNonQuery();
            SalvarPreservandoOrdem(db, c); // trocar de número não é mensagem nova: a ordem da lista fica como estava
        }
        using (var inc = db.CreateCommand())
        {
            inc.CommandText = "INSERT OR IGNORE INTO incoming SELECT $n, message_id FROM incoming WHERE sender=$a; DELETE FROM incoming WHERE sender=$a";
            inc.Parameters.AddWithValue("$n", novo); inc.Parameters.AddWithValue("$a", antigo); inc.ExecuteNonQuery();
        }
        return ids.Count;
    });
}
