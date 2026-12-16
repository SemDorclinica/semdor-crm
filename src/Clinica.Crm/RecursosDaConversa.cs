using System.Collections.Concurrent;
using System.Security.Claims;
using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// "CRM com cara de WhatsApp" (nov/2026, F2a — docs/api-para-os-apps.md §15): reações, quem está escrevendo, o "digitando…"
// ao paciente, etiquetas, ★ e conversas fixadas. Tudo que não tem configuração fica como antes: a etiqueta nasce com as quatro
// de partida, o "digitando…" ao paciente só sai com CRM_WA_TYPING_INDICATOR=true.

/// <summary>Uma etiqueta que a clínica usa nas conversas (Agendar, Convênio…). Fica no CRM: não usa as etiquetas do celular.</summary>
public sealed class EtiquetaDaConversa : WorkspaceItem
{
    public string Name { get; set; } = "";
    /// <summary>Arquivada: some da escolha, mas continua nas conversas que já a têm (o histórico não muda sozinho).</summary>
    public bool Archived { get; set; }

    /// <summary>As de partida, enquanto a gestão não salvar nenhuma. Ids fixos: a conversa marcada antes continua achando a sua.</summary>
    public static readonly (string Id, string Name)[] DePartida =
        [("agendar", "Agendar"), ("convenio", "Convênio"), ("retorno", "Retorno"), ("novo-paciente", "Novo paciente")];
}

/// <summary>As conversas que UMA pessoa fixou no topo da lista (até <see cref="Store.MaxFixadas"/>).</summary>
public sealed record ConversasFixadas(List<string> Ids);

/// <summary>
/// Quem da equipe está escrevendo em cada conversa: o app pulsa POST …/typing enquanto a pessoa digita, e o pulso vale
/// <see cref="Validade"/>. Só em memória (uma instância do CRM por banco): reiniciar o CRM esquece, e tudo bem — é passageiro.
/// </summary>
public static class QuemEscreve
{
    public static readonly TimeSpan Validade = TimeSpan.FromSeconds(6);
    /// <summary>O relógio (os testes o trocam).</summary>
    public static Func<DateTimeOffset> Relogio { get; set; } = () => DateTimeOffset.UtcNow;
    static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, DateTimeOffset>> Pulsos = new();

    public static void Pulsar(string conversa, string agente) =>
        Pulsos.GetOrAdd(conversa, _ => new())[agente] = Relogio() + Validade;

    public static void Parou(string conversa, string agente)
    { if (Pulsos.TryGetValue(conversa, out var d)) d.TryRemove(agente, out _); }

    /// <summary>Os ids de quem escreve agora, em ordem. Quem consome tira a si mesmo.</summary>
    public static string[] Agora(string conversa)
    {
        if (!Pulsos.TryGetValue(conversa, out var d)) return [];
        var agora = Relogio();
        foreach (var (agente, ate) in d) if (ate <= agora) d.TryRemove(agente, out _);
        return d.Where(p => p.Value > agora).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Esquece tudo (testes).</summary>
    public static void Limpar() => Pulsos.Clear();
}

public sealed partial class Store
{
    public const int MaxFixadas = 3;
    /// <summary>A Meta só entrega reação a mensagem de até 30 dias (erro 131009 depois disso).</summary>
    public static readonly TimeSpan IdadeMaximaParaReagir = TimeSpan.FromDays(30);

    /// <summary>
    /// A reação do PACIENTE (chegou pelo webhook): vai para a mensagem reagida (uma por paciente; sem emoji, tira). Devolve o
    /// Id da mensagem reagida, que a mensagem "Reagiu com …" guarda em ReactionTo; nulo se a mensagem não está nesta conversa.
    /// </summary>
    static string? ReagirDoPaciente(Conversation c, Incoming item)
    {
        var alvo = c.Messages.FirstOrDefault(m => m.Id == item.ReactionTo || m.ProviderId == item.ReactionTo);
        if (alvo is null) return null;
        alvo.Reactions.RemoveAll(r => r.FromPatient);
        if (item.ReactionEmoji.Length > 0) alvo.Reactions.Add(new(item.ReactionEmoji, null, true, item.At));
        return alvo.Id;
    }

    /// <summary>
    /// Confere se a CLÍNICA pode reagir a esta mensagem, antes de chamar a Meta. Devolve a mensagem reagida.
    /// Regras da Meta: só dentro da janela de 24 h (é mensagem de atendimento), a mensagem tem até 30 dias, não é reação.
    /// </summary>
    public Message PodeReagir(string id, string messageId, string emoji)
    {
        var c = Get(id);
        if (SmsChannel.Is(c)) throw new CrmException(400, "Reação só existe no WhatsApp.");
        if (emoji.Length > 20 || emoji.Any(char.IsAsciiLetterOrDigit)) throw new CrmException(400, "Escolha um emoji para reagir.");
        var alvo = c.Messages.FirstOrDefault(m => m.Id == messageId) ?? throw new CrmException(404, "Mensagem não encontrada nesta conversa.");
        if (alvo.ReactionTo is not null || alvo.Type == MetaWebhooks.TipoReacao) throw new CrmException(400, "Não dá para reagir a uma reação.");
        if (alvo.Status == HistoryImport.StatusImportada) throw new CrmException(409, "Mensagem importada do celular: reaja pelo celular.");
        if (DateTimeOffset.UtcNow - alvo.At > IdadeMaximaParaReagir) throw new CrmException(409, "O WhatsApp só aceita reação a mensagens de até 30 dias.");
        if (DateTimeOffset.UtcNow - c.LastIncoming >= TimeSpan.FromHours(24)) throw new CrmException(409, "A janela de 24 horas terminou: a reação não chega ao paciente.");
        if (alvo.Direction == "out" && alvo.ProviderId is null && !settings.Demo)
            throw new CrmException(409, "Esta mensagem ainda não foi confirmada pela Meta. Espere aparecer como enviada e tente de novo.");
        return alvo;
    }

    /// <summary>Grava a reação da clínica depois de a Meta aceitar (uma por mensagem, a regra do WhatsApp; emoji vazio tira).</summary>
    public Conversation RegistrarReacao(string id, string actor, string messageId, string emoji) => Write(db =>
    {
        var c = Read(db, id);
        var alvo = c.Messages.FirstOrDefault(m => m.Id == messageId) ?? throw new CrmException(404, "Mensagem não encontrada nesta conversa.");
        alvo.Reactions.RemoveAll(r => !r.FromPatient);
        if (emoji.Length > 0) alvo.Reactions.Add(new(emoji, actor, false, DateTimeOffset.UtcNow));
        Save(db, c, bump: false); return c;
    });

    /// <summary>As etiquetas da conversa, exatamente as marcadas. Ids das etiquetas da clínica (ativas ou arquivadas que a conversa já tinha).</summary>
    public Conversation Etiquetar(string id, string actor, string[] labels, IReadOnlyCollection<string> conhecidas) => Write(db =>
    {
        var c = Read(db, id);
        var novas = (labels ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToList();
        if (novas.Count > 10) throw new CrmException(400, "Use até 10 etiquetas por conversa.");
        if (novas.FirstOrDefault(x => !conhecidas.Contains(x) && !c.Labels.Contains(x)) is { } estranha) throw new CrmException(400, $"Etiqueta desconhecida: {estranha}.");
        if (novas.SequenceEqual(c.Labels)) return c;
        c.Labels = novas;
        c.Audit.Add(new(DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name, novas.Count == 0 ? "Tirou as etiquetas" : "Etiquetas: " + string.Join(", ", novas)));
        Save(db, c, bump: false); return c;
    });

    /// <summary>★ Marca ou desmarca a mensagem como importante (para todos da conversa).</summary>
    public Conversation Estrelar(string id, string actor, string messageId, bool estrela) => Write(db =>
    {
        var c = Read(db, id);
        var m = c.Messages.FirstOrDefault(x => x.Id == messageId) ?? throw new CrmException(404, "Mensagem não encontrada nesta conversa.");
        if (m.Starred == estrela) return c;
        m.Starred = estrela; m.StarredBy = estrela ? actor : null;
        Save(db, c, bump: false); return c;
    });

    /// <summary>As conversas que a pessoa fixou (na ordem em que fixou; as que sumiram do banco saem).</summary>
    public string[] Fixadas(string actor) { using var db = Open(); return (FlowRead<ConversasFixadas>(db, "pins", actor)?.Ids ?? []).ToArray(); }

    public string[] Fixar(string id, string actor, bool fixar) => Write(db =>
    {
        _ = Read(db, id); // 404 se não existe
        var ids = FlowRead<ConversasFixadas>(db, "pins", actor)?.Ids ?? [];
        if (fixar && !ids.Contains(id))
        {
            if (ids.Count >= MaxFixadas) throw new CrmException(409, $"Você já fixou {MaxFixadas} conversas. Desafixe uma para fixar esta.");
            ids.Add(id);
        }
        else if (!fixar) ids.Remove(id);
        FlowPut(db, "pins", actor, new ConversasFixadas(ids));
        // A lista com "desde" volta pela marca de leitura de quem fixou (a mesma que o "não lida" usa).
        StampReadMarker(db, actor, id);
        return ids.ToArray();
    });

    /// <summary>A recebida mais nova da conversa que a Meta conhece (para o "digitando…"); nula sem ela ou fora da janela.</summary>
    public static string? UltimaRecebidaNaJanela(Conversation c) =>
        SmsChannel.Is(c) || DateTimeOffset.UtcNow - c.LastIncoming >= TimeSpan.FromHours(24) ? null
        : c.Messages.LastOrDefault(m => m.Direction == "in" && m.Status != HistoryImport.StatusImportada && m.ReactionTo is null)?.Id;
}

public sealed partial class WorkspaceStore
{
    /// <summary>As etiquetas da clínica: as salvas pela gestão ou, se nenhuma, as de partida.</summary>
    public List<EtiquetaDaConversa> Etiquetas()
    {
        var salvas = List<EtiquetaDaConversa>("label");
        if (salvas.Count > 0) return salvas.OrderBy(e => e.Archived).ThenBy(e => e.Name, StringComparer.CurrentCulture).ToList();
        return EtiquetaDaConversa.DePartida.Select(e => new EtiquetaDaConversa { Id = e.Id, Name = e.Name }).ToList();
    }

    /// <summary>Cria ou muda uma etiqueta (só a gestão). Na primeira gravação, as de partida viram registros, para não sumirem.</summary>
    public List<EtiquetaDaConversa> SalvarEtiqueta(EtiquetaDaConversa item, string actor)
    {
        RequireManager(actor);
        item.Name = Required(item.Name, 30, "Nome da etiqueta");
        if (List<EtiquetaDaConversa>("label").Count == 0)
            foreach (var (id, nome) in EtiquetaDaConversa.DePartida)
                if (id != item.Id) Save("label", new EtiquetaDaConversa { Id = id, Name = nome }, actor);
        var atuais = Etiquetas();
        if (string.IsNullOrEmpty(item.Id)) item.Id = Guid.NewGuid().ToString("D");
        else if (!atuais.Any(e => e.Id == item.Id) && !Guid.TryParseExact(item.Id, "D", out _)) throw new CrmException(400, "Identificador inválido.");
        if (atuais.Any(e => e.Id != item.Id && !e.Archived && string.Equals(e.Name, item.Name, StringComparison.CurrentCultureIgnoreCase)))
            throw new CrmException(409, "Já existe uma etiqueta com esse nome.");
        if (!item.Archived && atuais.Count(e => !e.Archived && e.Id != item.Id) >= 20) throw new CrmException(409, "Use até 20 etiquetas ativas. Arquive uma antes.");
        // As de partida ainda não gravadas têm Version 0 nas duas pontas.
        Save("label", item, actor);
        return Etiquetas();
    }
}

/// <summary>As rotas da F2a (docs/api-para-os-apps.md §15). O filtro do grupo /api já confere sessão, CSRF e o acesso à conversa.</summary>
public static class RotasDosRecursosDaConversa
{
    static string Quem(HttpContext ctx) => ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // O "digitando…" ao paciente sai no máximo uma vez a cada 20 s por conversa (o indicador dura 25 s na Meta).
    static readonly ConcurrentDictionary<string, DateTimeOffset> UltimoDigitando = new();

    public static void MapRecursosDaConversa(this RouteGroupBuilder api)
    {
        api.MapPost("/conversations/{id}/react", async (string id, AppReact input, HttpContext ctx, Store store, IMessageSender sender) =>
        {
            var actor = Quem(ctx); var emoji = (input.Emoji ?? "").Trim();
            var alvo = store.PodeReagir(id, input.MessageId ?? "", emoji);
            store.TravarParaEnviar(id, actor); // a reação vai ao paciente: a mesma trava do Enviar (TravaDaConversa.cs)
            var c = store.Get(id);
            var reacao = new Message { Id = Guid.NewGuid().ToString("D"), Direction = "out", Type = MetaWebhooks.TipoReacao, Text = emoji, ReplyToId = alvo.Id, AgentId = actor, At = DateTimeOffset.UtcNow };
            var r = await sender.Send(c, reacao, ctx.RequestAborted);
            if (r.Status is "accepted" or "simulated" or "delivered" or "seen") return store.RegistrarReacao(id, actor, alvo.Id, emoji);
            throw new CrmException(r.Status == "uncertain" ? 502 : 409, r.Status == "uncertain"
                ? "A Meta não confirmou a reação. Se ela não aparecer para o paciente, reaja de novo."
                : "A reação não foi enviada. " + (r.Error ?? ""));
        });

        api.MapGet("/labels", (WorkspaceStore workspace) => workspace.Etiquetas().Select(Rotulo));
        api.MapPost("/labels", (AppLabelSave input, HttpContext ctx, WorkspaceStore workspace) =>
            workspace.SalvarEtiqueta(new EtiquetaDaConversa { Id = input.Id ?? "", Name = input.Name ?? "", Archived = input.Archived, Version = input.Version }, Quem(ctx)).Select(Rotulo));
        api.MapPost("/conversations/{id}/labels", (string id, AppConversationLabels input, HttpContext ctx, Store store, WorkspaceStore workspace) =>
            store.Etiquetar(id, Quem(ctx), input.Labels ?? [], workspace.Etiquetas().Where(e => !e.Archived).Select(e => e.Id).ToHashSet()));

        api.MapPost("/conversations/{id}/messages/{messageId}/star", (string id, string messageId, AppStar input, HttpContext ctx, Store store) =>
            store.Estrelar(id, Quem(ctx), messageId, input.Starred));

        api.MapGet("/pins", (HttpContext ctx, Store store) => new AppPins(store.Fixadas(Quem(ctx)), Store.MaxFixadas));
        api.MapPost("/conversations/{id}/pin", (string id, AppPin input, HttpContext ctx, Store store) =>
            new AppPins(store.Fixar(id, Quem(ctx), input.Pinned), Store.MaxFixadas));

        // "Fulana está escrevendo…": o app pulsa a cada ~3 s enquanto a pessoa digita; a resposta já traz quem mais escreve.
        api.MapPost("/conversations/{id}/typing", async (string id, HttpContext ctx, Store store, Settings settings, IServiceProvider services) =>
        {
            var actor = Quem(ctx);
            QuemEscreve.Pulsar(id, actor);
            // Digitar pega ou renova a trava de quem digita; a de outra pessoa volta na resposta, sem ser furada (TravaDaConversa.cs).
            var trava = store.PulsarTrava(id, actor);
            if (settings.PatientTyping && store.Get(id) is var c && Store.UltimaRecebidaNaJanela(c) is { } wamid)
            {
                var agora = DateTimeOffset.UtcNow;
                if (!UltimoDigitando.TryGetValue(id, out var antes) || agora - antes >= TimeSpan.FromSeconds(20))
                {
                    UltimoDigitando[id] = agora;
                    _ = await services.GetRequiredService<MetaCloudSender>().Digitando(wamid, ctx.RequestAborted);
                }
            }
            return new AppTyping(QuemEscreve.Agora(id).Where(a => a != actor).ToArray(), trava);
        });
        api.MapGet("/conversations/{id}/typing", (string id, HttpContext ctx, Store store) => new AppTyping(QuemEscreve.Agora(id).Where(a => a != Quem(ctx)).ToArray(), store.TravaDeOutra(id, Quem(ctx))));
        api.MapPost("/conversations/{id}/typing/stop", (string id, HttpContext ctx) => { QuemEscreve.Parou(id, Quem(ctx)); return Results.Ok(); });
    }

    static AppLabel Rotulo(EtiquetaDaConversa e) => new(e.Id, e.Name, e.Archived, e.Version);
}
