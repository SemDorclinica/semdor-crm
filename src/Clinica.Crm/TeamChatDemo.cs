using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>
/// O chat da equipe na DEMONSTRAÇÃO (CRM_DEMO): pessoas e pacientes FICTÍCIOS, em memória, para
/// ver e testar a tela sem ponte. Nada aqui é regra: as respostas do sistema são um retrato do
/// que o Sistema SemDor responde de verdade (Clinica, SistemaEquipeRegras), com as mesmas palavras.
/// </summary>
public sealed class DemoTeamChat : ITeamChat
{
    sealed record Person(int Id, string Name, string Role);
    sealed class Msg
    {
        public int Id; public string Conversation = ""; public int AuthorId; public string AuthorName = ""; public string Text = "";
        public DateTimeOffset SentAt; public DateTimeOffset? EditedAt; public bool FromSystem; public TeamChatCard? Card;
    }

    static readonly TimeSpan Zone = TimeSpan.FromHours(-3);
    readonly object gate = new();
    readonly List<Msg> messages = [];
    readonly List<TeamRequest> requests = [];
    readonly Dictionary<(int, string), int> reads = [];
    readonly Person[] people =
    [
        new(1, "Ana • Recepção", "recepção"), new(2, "Bia • Agendamento", "recepção"),
        new(3, "Dra. Helena Duarte (fictícia)", "atendimento"), new(4, "Dr. Paulo Lima (fictício)", "atendimento"),
        new(5, "Joana Reis (fictícia)", "enfermagem"), new(6, "Otávio Diretor (fictício)", "direção"),
    ];
    int next = 1;

    public DemoTeamChat()
    {
        var today = Today();
        Add("canal:geral", 6, today.AddHours(7.9), "Bom dia, equipe! A tarde está cheia — quem puder, adianta as confirmações de amanhã.");
        Add("canal:recepcao", 5, today.AddHours(8.4), "Sala de infusão pronta. Faltam duas caixas de scalp 23 — já pedi ao estoque.");
        var r1 = Request(3, "remarcar", "Remarcar", "Mariana Costa (fictícia)", today.AddHours(15), "Para a semana que vem, de manhã — ela pediu.", today.AddHours(9.2));
        var r2 = Request(4, "avisar", "Avisar o paciente", "Roberto Alves (fictício)", today.AddDays(1).AddHours(10), "Trazer a ressonância na próxima sessão.", today.AddHours(9.6));
        Add("canal:recepcao", 3, r1.RequestedAt, $"Pedido à recepção: Remarcar · {r1.PatientName}", RequestCard(r1));
        Add("canal:recepcao", 4, r2.RequestedAt, $"Pedido à recepção: Avisar o paciente · {r2.PatientName}", RequestCard(r2));
        Add(Direct(1, 3), 3, today.AddHours(9.7), "Ana, a Mariana das 15h pediu para remarcar — deixei o pedido no # Recepção. Obrigada!");
    }

    static DateTimeOffset Today() { var now = DateTimeOffset.UtcNow.ToOffset(Zone); return new DateTimeOffset(now.Date, Zone); }
    static string Direct(int a, int b) => $"direta:{Math.Min(a, b)}:{Math.Max(a, b)}";
    static string Initials(string name) => string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetter(w[0]) && !w.EndsWith('.')).Take(2).Select(w => char.ToUpperInvariant(w[0])));
    int Me(string login) => login switch { "bia" => 2, _ => 1 };

    Msg Add(string conversation, int author, DateTimeOffset at, string text, TeamChatCard? card = null, bool fromSystem = false)
    {
        var p = people.First(x => x.Id == author);
        var m = new Msg { Id = next++, Conversation = conversation, AuthorId = author, AuthorName = fromSystem ? "Sistema SemDor" : p.Name, Text = text, SentAt = at, Card = card, FromSystem = fromSystem };
        messages.Add(m); return m;
    }

    TeamRequest Request(int by, string kind, string label, string patient, DateTimeOffset at, string detail, DateTimeOffset requested)
    {
        var r = new TeamRequest(requests.Count + 1, kind, label, 900 + requests.Count, patient, 5000 + requests.Count, at, detail,
            people.First(x => x.Id == by).Name, requested, "Aberto", "Aberto", "", null, "", null, true, false);
        requests.Add(r); return r;
    }

    static TeamChatCard RequestCard(TeamRequest r) => new("pedido", "Pedido à recepção · " + r.KindLabel, "de " + r.RequestedBy, [],
        [
            new(r.AppointmentAt?.ToOffset(Zone).ToString("HH:mm") ?? "", r.PatientName, r.AppointmentAt?.ToOffset(Zone).ToString("ddd, dd/MM 'às' HH:mm", new System.Globalization.CultureInfo("pt-BR")), r.StateLabel, Tone(r.State), r.PatientId, null, false),
            .. r.Detail.Length > 0 ? new[] { new TeamChatCardLine("", "Pedido", r.Detail, null, "neutro", null, null, false) } : [],
            .. r.Owner.Length > 0 ? new[] { new TeamChatCardLine("", (r.State == "Concluido" ? "Feito por " : r.State == "NaoFeito" ? "Respondido por " : "Com ") + r.Owner, r.Outcome.Length > 0 ? r.Outcome : null, null, "neutro", null, null, false) } : [],
        ], [], null, r.Id, r.State);

    static string Tone(string state) => state switch { "Aberto" => "atencao", "EmAndamento" => "info", "Concluido" => "ok", "NaoFeito" => "alerta", _ => "neutro" };

    bool Sees(int me, string conversation) => conversation switch
    {
        "canal:geral" or "canal:recepcao" => true,
        _ when conversation.StartsWith("sistema:") => conversation == "sistema:" + me,
        _ when conversation.StartsWith("direta:") => conversation.Split(':').Skip(1).Select(int.Parse).Contains(me),
        _ => false,
    };

    TeamChatMessage View(Msg m, int me) => new(m.Id, m.AuthorName, m.FromSystem ? "S" : Initials(m.AuthorName), m.Text, m.SentAt,
        m.Card is null ? m.EditedAt : null, m.AuthorId == me && !m.FromSystem, m.Text.Contains("@" + people.First(p => p.Id == me).Name.Split(' ')[0]),
        m.FromSystem, null, null, null, null, false, m.Card);

    int Unread(int me, string c) { reads.TryGetValue((me, c), out var last); return messages.Count(m => m.Conversation == c && m.Id > last && (m.AuthorId != me || m.FromSystem)); }

    public Task<TeamChatPanel> Panel(string login, CancellationToken ct)
    {
        lock (gate)
        {
            var me = Me(login);
            TeamChatItem Item(string key, string title, string sub, string kind, int? person = null)
            {
                var last = messages.LastOrDefault(m => m.Conversation == key);
                return new(key, title, sub, Unread(me, key), last is null ? null : (last.AuthorId == me && !last.FromSystem ? "Você" : last.AuthorName.Split(' ')[0]) + ": " + Preview(last.Text),
                    last?.SentAt, kind, person, person is { } p ? Initials(people.First(x => x.Id == p).Name) : "", person is 3 or 6 ? "online" : person == 4 ? "busy" : "away", true);
            }
            var items = new List<TeamChatItem>
            {
                Item("sistema:" + me, "Sistema SemDor", "Agenda, confirmações e pedidos à recepção", "system"),
                Item("canal:geral", "Geral", "Toda a equipe", "channel"), Item("canal:recepcao", "Recepção", "Balcão, enfermagem e direção", "channel"),
            };
            items.AddRange(people.Where(p => p.Id != me).Select(p => Item(Direct(me, p.Id), p.Name, p.Role, "direct", p.Id))
                .OrderByDescending(i => i.Unread > 0).ThenByDescending(i => i.LastAt ?? DateTimeOffset.MinValue));
            return Task.FromResult(new TeamChatPanel(items.ToArray(), items.Sum(i => i.Unread), 3));
        }
    }

    static string Preview(string t) { t = string.Join(' ', t.Split((char[])['\n', '\r'], StringSplitOptions.RemoveEmptyEntries)); return t.Length > 70 ? t[..70] + "…" : t; }

    (string Title, string Sub) Header(int me, string c) => c switch
    {
        "canal:geral" => ("# Geral", "Toda a equipe · 6 pessoas"),
        "canal:recepcao" => ("# Recepção", "Balcão, enfermagem e direção · 4 pessoas"),
        _ when c.StartsWith("sistema:") => ("Sistema SemDor", "Agenda, confirmações e pedidos à recepção"),
        _ => (people.First(p => p.Id == c.Split(':').Skip(1).Select(int.Parse).First(x => x != me)).Name, "online"),
    };

    public Task<TeamChatConversation> Open(string login, string conversation, int? before, CancellationToken ct)
    {
        lock (gate)
        {
            var me = Me(login);
            if (!Sees(me, conversation)) throw new CrmException(403, "Esta conversa não é sua.");
            reads.TryGetValue((me, conversation), out var lastRead);
            var list = messages.Where(m => m.Conversation == conversation && (before is null || m.Id < before)).TakeLast(40).Select(m => View(m, me)).ToArray();
            if (before is null && list.Length > 0) reads[(me, conversation)] = list[^1].Id;
            var (t, s) = Header(me, conversation);
            return Task.FromResult(new TeamChatConversation(conversation, t, s, list, lastRead, [], false, DateTimeOffset.UtcNow, false));
        }
    }

    public Task<TeamChatConversation> Update(string login, string conversation, int after, DateTimeOffset? editedSince, CancellationToken ct)
    {
        lock (gate)
        {
            var me = Me(login);
            if (!Sees(me, conversation)) throw new CrmException(403, "Esta conversa não é sua.");
            var since = editedSince ?? DateTimeOffset.MinValue;
            var list = messages.Where(m => m.Conversation == conversation && (m.Id > after || m.EditedAt > since)).Select(m => View(m, me)).ToArray();
            if (list.Length > 0) reads[(me, conversation)] = Math.Max(list.Max(m => m.Id), reads.GetValueOrDefault((me, conversation)));
            return Task.FromResult(new TeamChatConversation(conversation, "", "", list, 0, [], false, DateTimeOffset.UtcNow, false));
        }
    }

    public Task<int> Send(string login, string conversation, string text, CancellationToken ct)
    {
        lock (gate)
        {
            var me = Me(login);
            if (!Sees(me, conversation)) throw new CrmException(403, "Esta conversa não é sua.");
            var m = Add(conversation, me, DateTimeOffset.UtcNow, BridgeTeamChat.Text(text));
            if (conversation.StartsWith("sistema:"))
            {
                var (answer, card) = Answer(m.Text);
                var r = Add(conversation, me, DateTimeOffset.UtcNow, answer, card, fromSystem: true);
                reads[(me, conversation)] = r.Id;
            }
            return Task.FromResult(m.Id);
        }
    }

    /// <summary>Um retrato das respostas do Sistema SemDor, com as palavras da agenda do balcão.</summary>
    (string, TeamChatCard) Answer(string question)
    {
        var q = question.ToLowerInvariant();
        var today = Today();
        TeamChatCardLine L(double h, string who, string what, string badge, string tone, bool req = true) =>
            new(today.AddHours(h).ToString("HH:mm"), who, what, badge, tone, 900, 5000, req);
        if (q.Contains("pedido"))
        {
            var open = requests.Where(r => r.State is "Aberto" or "EmAndamento").ToList();
            return ("Pedidos da equipe em aberto", new("lista", "Pedidos da equipe em aberto", null, [new("em aberto", open.Count, open.Count > 0 ? "atencao" : "neutro")],
                open.Select(r => new TeamChatCardLine(r.RequestedAt.ToOffset(Zone).ToString("HH:mm"), r.KindLabel + " · " + r.PatientName, "de " + r.RequestedBy, r.StateLabel, Tone(r.State), r.PatientId, null, false)).ToArray(),
                ["Agenda de hoje"], open.Count == 0 ? "Nenhum pedido em aberto." : null, null, null));
        }
        if (q.Contains("confirm") || q.Contains("remarc") || q.Contains("agenda") || q.Contains("amanh") || q.Contains("hoje"))
            return ("Agenda da clínica", new("agenda", "Agenda da clínica", "Hoje", [new("horários", 6, "neutro"), new("confirmaram", 3, "ok"), new("remarcar", 1, "alerta"), new("não confirmaram", 1, "atencao"), new("na clínica", 1, "info")],
                [L(8, "Rosana Lemos (fictícia)", "Acupuntura · Dra. Helena Duarte (fictícia)", "Atendido", "ok", false),
                 L(9.5, "Felipe Nogueira (fictício)", "BSV + acupuntura · Dr. Paulo Lima (fictício)", "Em atendimento", "info", false),
                 L(11, "Tereza Bastos (fictícia)", "BSV · Dra. Helena Duarte (fictícia)", "Confirmou", "ok"),
                 L(14, "Bento Moraes (fictício)", "Consulta · Dr. Paulo Lima (fictício)", "Não confirmou", "atencao"),
                 L(15, "Mariana Costa (fictícia)", "Acupuntura · Dra. Helena Duarte (fictícia)", "Não vem — remarcar", "alerta"),
                 L(16.5, "Lúcia Carvalho (fictícia)", "Acupuntura · Dr. Paulo Lima (fictício)", "Confirmou", "ok")],
                ["Agenda de amanhã", "Quem não confirmou", "Quem pediu para remarcar"], null, null, null));
        return ("O que posso responder", new("ajuda", "O que posso responder", "Respostas do sistema da clínica, com os dados da agenda — nada sai da clínica.", [],
            [new("", "Minha agenda de hoje", "também: amanhã, sexta, 24/10, \"agenda da Dra. Helena\"", null, "neutro", null, null, false),
             new("", "Quem confirmou · Quem não confirmou", "a resposta de cada paciente ao lembrete", null, "neutro", null, null, false),
             new("", "Quem pediu para remarcar", "\"Não vem — remarcar\" e \"Pediu para cancelar\"", null, "neutro", null, null, false),
             new("", "Pedidos", "os pedidos da equipe em aberto", null, "neutro", null, null, false)],
            ["Agenda de hoje", "Quem não confirmou", "Pedidos"], null, null, null));
    }

    public Task<string> FullText(string login, int messageId, CancellationToken ct) { lock (gate) return Task.FromResult(messages.FirstOrDefault(m => m.Id == messageId)?.Text ?? ""); }
    public Task<TeamChatPulse> Pulse(string login, int after, CancellationToken ct)
    {
        lock (gate)
        {
            var me = Me(login);
            var news = after == 0 ? [] : messages.Where(m => m.Id > after && Sees(me, m.Conversation) && (m.AuthorId != me || m.FromSystem && !m.Conversation.StartsWith("sistema:")))
                .Select(m => new TeamChatNews(m.Id, m.Conversation, Header(me, m.Conversation).Title, m.AuthorName, Preview(m.Text), m.SentAt,
                    m.Conversation.StartsWith("direta:") ? "direct" : m.Card?.RequestId is not null ? "request" : "")).ToArray();
            return Task.FromResult(new TeamChatPulse(messages.Count == 0 ? 0 : messages.Max(m => m.Id), news));
        }
    }
    public Task Signal(string login, string? conversation, CancellationToken ct) => Task.CompletedTask;
    public Task<TeamChatHit[]> Search(string login, string text, CancellationToken ct)
    {
        lock (gate)
        {
            var me = Me(login); var t = (text ?? "").Trim().ToLowerInvariant();
            return Task.FromResult(t.Length < 2 ? [] : messages.Where(m => Sees(me, m.Conversation) && m.Text.ToLowerInvariant().Contains(t)).OrderByDescending(m => m.Id).Take(30)
                .Select(m => new TeamChatHit(m.Id, m.Conversation, Header(me, m.Conversation).Title, m.AuthorName, m.SentAt, Preview(m.Text))).ToArray());
        }
    }
    public Task<TeamRequest[]> Requests(string login, CancellationToken ct) { lock (gate) return Task.FromResult(requests.Where(r => r.State is "Aberto" or "EmAndamento").ToArray()); }
    public Task<TeamRequest> Act(string login, int requestId, string action, string? outcome, CancellationToken ct)
    {
        lock (gate)
        {
            var i = requests.FindIndex(r => r.Id == requestId);
            if (i < 0) throw new CrmException(404, "Pedido não encontrado.");
            var r = requests[i];
            if (r.State is "Concluido" or "NaoFeito") throw new CrmException(409, "Este pedido já foi encerrado.");
            if (action == "not-done" && string.IsNullOrWhiteSpace(outcome)) throw new CrmException(409, "Diga por que não foi possível — a resposta vai para quem pediu.");
            var me = people.First(p => p.Id == Me(login)).Name;
            var now = DateTimeOffset.UtcNow;
            r = action switch
            {
                "take" => r with { State = "EmAndamento", StateLabel = "Em andamento", Owner = me, TakenAt = now },
                "done" => r with { State = "Concluido", StateLabel = "Concluído", Owner = me, Outcome = outcome?.Trim() ?? "", ClosedAt = now },
                "not-done" => r with { State = "NaoFeito", StateLabel = "Não foi possível", Owner = me, Outcome = outcome!.Trim(), ClosedAt = now },
                _ => throw new CrmException(400, "Ação desconhecida."),
            };
            requests[i] = r;
            foreach (var m in messages.Where(m => m.Card?.RequestId == r.Id)) { m.Card = RequestCard(r); m.EditedAt = now; }
            return Task.FromResult(r);
        }
    }
}
