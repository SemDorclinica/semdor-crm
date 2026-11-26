using Clinica.Crm.Contracts;

namespace Clinica.Crm;

public sealed record ReceptionNotice(string Id, string Kind, int AppointmentId, string Name, string Phone,
    DateTimeOffset StartsAt, string Professional, string Specialty, DateTimeOffset At, string? ConversationId);

/// <summary>
/// O que ESTA atendente já viu e já leu no sino (out/2026 — a mesma regra do sino do Clinica,
/// <c>MarcasDoSino</c>): o número do sino contava as pendências e nunca sumia.
/// <list type="bullet">
/// <item><b>Visto</b> é o NÚMERO do sino: abrir o sino vê tudo o que está nele, e o número some.</item>
/// <item><b>Lido</b> é o DESTAQUE dentro do sino: sai ao clicar no aviso ou em "Marcar todas como lidas".</item>
/// </list>
/// Por CHAVE do aviso (<see cref="ReceptionNotice.Id"/> — tipo e horário), nunca por "lido até tal
/// hora": quem não respondeu e depois avisou que não vem é uma chave nova, logo notícia nova.
/// Fica no servidor, por atendente, para valer em qualquer computador da recepção.
/// </summary>
public sealed record NoticeMarks(IReadOnlyList<string> Seen, IReadOnlyList<string> Read)
{
    /// <summary>Teto de cada conjunto: sai o mais antigo, que deixou de ser aviso há muito.</summary>
    public const int Cap = 500;
    public static NoticeMarks Empty { get; } = new([], []);

    /// <summary>Abrir o sino: tudo o que está nele passa a visto.</summary>
    public NoticeMarks See(IEnumerable<string> ids) => this with { Seen = Add(Seen, ids) };
    /// <summary>Clicar no aviso ou "Marcar todas como lidas": lido implica visto.</summary>
    public NoticeMarks ReadAll(IEnumerable<string> ids) { var list = ids.ToList(); return new(Add(Seen, list), Add(Read, list)); }
    /// <summary>Quantos destes ainda não foram vistos — o número do sino.</summary>
    public int Unseen(IEnumerable<string> ids) => ids.Distinct().Count(id => !Seen.Contains(id));

    static IReadOnlyList<string> Add(IReadOnlyList<string> current, IEnumerable<string> more)
    {
        var list = current.ToList(); var set = new HashSet<string>(list);
        foreach (var id in more) if (!string.IsNullOrWhiteSpace(id) && id.Length <= 80 && set.Add(id)) list.Add(id);
        return list.Count > Cap ? list.Skip(list.Count - Cap).ToList() : list;
    }
}

/// <summary>As chaves que a tela marca como vistas ou lidas.</summary>
public sealed record NoticeKeys(string[] Ids);

/// <summary>
/// Os avisos da recepção (out/2026): o que o paciente respondeu ao lembrete da agenda e quem
/// não respondeu, para a secretária ENXERGAR e correr atrás — antes isso só aparecia na tela de
/// relacionamento. A leitura vem da agenda que a ponte sincroniza (a resposta é classificada
/// lá, pela mesma regra do balcão do Clinica), e as três regras moram aqui, num lugar só:
///
/// - <b>confirmed</b>: confirmou nas últimas 48 h, para um horário que ainda vai acontecer;
/// - <b>not-coming</b>: avisou que não vem (ou pediu para remarcar) — fica até o horário
///   passar, porque é a vaga que a recepção precisa remarcar e oferecer;
/// - <b>no-answer</b>: o lembrete saiu há pelo menos 3 h, ninguém respondeu e o horário cai
///   dentro do horizonte (<see cref="HorizonEnd"/>) — é a ligação que a recepção ainda
///   consegue fazer a tempo.
/// </summary>
public static class ReceptionNotices
{
    public static readonly TimeSpan ConfirmedWindow = TimeSpan.FromHours(48), SilenceAfter = TimeSpan.FromHours(3), Horizon = TimeSpan.FromHours(36);

    /// <summary>
    /// Até quando a recepção precisa saber de quem não respondeu: o maior entre agora + 36 h e
    /// o fim do PRÓXIMO DIA ÚTIL, no horário de Brasília. É a mesma regra do sino do Clinica
    /// (<c>AvisosDeConfirmacao.FimDoHorizonte</c>): só 36 h esconderiam, na sexta, a segunda —
    /// e o lembrete da segunda sai justamente na sexta.
    /// </summary>
    public static DateTimeOffset HorizonEnd(DateTimeOffset now)
    {
        var local = now.ToOffset(Brasilia);
        var next = local.Date.AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) next = next.AddDays(1);
        var endOfNext = new DateTimeOffset(next.AddDays(1), Brasilia);
        var minimum = now + Horizon;
        return endOfNext > minimum ? endOfNext : minimum;
    }

    static readonly TimeSpan Brasilia = TimeSpan.FromHours(-3);

    public static ReceptionNotice[] From(ClinicSnapshot? snapshot, IReadOnlyCollection<Conversation> conversations, DateTimeOffset now)
    {
        if (snapshot is null) return [];
        string? Conversation(string phone) => conversations.Where(c => c.Contact == phone)
            .OrderBy(c => c.Closed).ThenByDescending(c => SmsChannel.Is(c)).ThenByDescending(c => c.UpdatedAt).FirstOrDefault()?.Id;
        var result = new List<ReceptionNotice>();
        // A reserva sem ficha (Id negativo) também avisa: quem confirmou, quem não vem e quem não respondeu ao lembrete.
        foreach (var a in snapshot.Appointments.Concat(snapshot.Reservations ?? []).Where(a => a.Status == "scheduled" && a.StartsAt > now))
        {
            var kind = a.Answer switch
            {
                "confirmed" when a.AnsweredAt is { } answered && now - answered <= ConfirmedWindow => "confirmed",
                "not-coming" => "not-coming",
                "" when a.Confirmation == "notified" && a.NotifiedAt is { } sent && now - sent >= SilenceAfter && a.StartsAt <= HorizonEnd(now) => "no-answer",
                _ => null
            };
            if (kind is null) continue;
            var moment = kind == "no-answer" ? a.NotifiedAt!.Value + SilenceAfter : a.AnsweredAt ?? a.StartsAt;
            result.Add(new(kind + ":" + a.Id, kind, a.Id, a.Name, a.Phone, a.StartsAt, a.Professional, a.SpecialtyName, moment, Conversation(a.Phone)));
        }
        // Quem pede ação vem primeiro (não vem, depois sem resposta), e dentro de cada um o
        // horário mais próximo — é a ordem em que a recepção precisa ligar.
        return result.OrderBy(n => n.Kind switch { "not-coming" => 0, "no-answer" => 1, _ => 2 }).ThenBy(n => n.StartsAt).ToArray();
    }

    /// <summary>
    /// O aviso do @SemDor (out/2026): a mensagem nova que ele leu como <b>sintoma grave, reação ao
    /// tratamento ou reclamação</b> (<see cref="TemasDoSemDor.PedeAtencao"/>) e que a clínica ainda
    /// não respondeu. Vem ANTES dos avisos da agenda: é quem precisa de resposta agora. A chave é a
    /// mensagem lida — a resposta da clínica tira o aviso; uma mensagem nova grave é aviso novo.
    /// </summary>
    public static ReceptionNotice[] DoSemDor(IReadOnlyCollection<Conversation> conversations, IReadOnlyDictionary<string, SemDorTriagem> triagens)
        => conversations
            .Where(c => !c.Closed && c.Messages.LastOrDefault() is { Direction: "in" } ultima
                        && triagens.TryGetValue(c.Id, out var t) && t.Urgente && t.MensagemId == ultima.Id)
            .Select(c =>
            {
                var t = triagens[c.Id];
                var nome = c.PatientName is { Length: > 0 } p ? p : c.Name;
                return new ReceptionNotice(ChaveDoSemDor(t.MensagemId), KindSemDor, 0, nome, c.Contact, t.Em, "",
                    TemasDoSemDor.Rotulo(t.Tema), t.Em, c.Id);
            })
            .OrderByDescending(n => n.At).ToArray();

    public const string KindSemDor = "semdor-atencao";

    /// <summary>Curta e estável (o sino guarda até 80 caracteres por chave; o id do WhatsApp é longo).</summary>
    public static string ChaveDoSemDor(string mensagemId)
        => "semdor:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(mensagemId)))[..20].ToLowerInvariant();
}
