using System.Globalization;
using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// A TRAVA DA CONVERSA (dez/2026, decisão do dono: "duas pessoas diferentes não podem responder a mesma conversa").
/// A regra é dele e não muda aqui:
/// <list type="number">
/// <item>a conversa fica com quem DIGITOU (o pulso de POST …/typing) ou ENVIOU por último ao paciente;</item>
/// <item>por <see cref="Duracao"/> depois da última atividade dessa pessoa — cada atividade renova;</item>
/// <item>ninguém fura: não existe "assumir", "responder mesmo assim" nem exceção de perfil, nem para a gestão;</item>
/// <item>quem não tem a trava lê e deixa NOTA INTERNA, e não envia nada ao paciente por caminho nenhum;</item>
/// <item>libera antes só quando quem tem a trava marca Resolvido;</item>
/// <item>as automáticas (saudação, lembretes, @SemDor, documentos da clínica) não pegam nem respeitam; a mensagem do
/// paciente não libera;</item>
/// <item>sem dono permanente: não volta Assumir, Transferir nem turno.</item>
/// </list>
/// A trava mora FORA do JSON da conversa, numa linha da tabela <c>workspace</c> (kind <see cref="Tipo"/>, id = a conversa): o
/// pulso de 3 s de quem digita grava uma linha pequena, não regrava a conversa inteira nem sobe a <c>Version</c> que os outros
/// comparam. Tabela NOVA não: a conferência do esquema (DeploymentCheck) recusaria o banco na versão anterior, e o rollback do
/// CRM deixaria de subir — a mesma parada de 26/10 e 23/11. É decidida
/// DENTRO da transação do envio (<see cref="Store.Reserve"/> e os demais): de dois envios ao mesmo tempo, o segundo encontra
/// a trava do primeiro e recebe 409. Sobrevive ao reinício porque está no banco.
/// </summary>
public static class TravaDaConversa
{
    public static readonly TimeSpan Duracao = TimeSpan.FromMinutes(15);

    /// <summary>A chave estável do 409 (<see cref="AppLockedError.Code"/>): é por ela que o app sabe que é a trava.</summary>
    public const string Codigo = "conversa-travada";

    /// <summary>O kind da linha da trava na tabela <c>workspace</c>.</summary>
    public const string Tipo = "conversation-lock";

    static readonly TimeZoneInfo Fuso = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>A hora em que libera, no relógio da clínica, arredondada para CIMA: "libera às 14:33" nunca chega antes da hora.</summary>
    public static string Hora(DateTimeOffset ate)
    {
        var local = TimeZoneInfo.ConvertTime(ate, Fuso);
        var minuto = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, local.Offset);
        return (minuto < local ? minuto.AddMinutes(1) : minuto).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>A frase pronta do 409 (o app antigo a mostra como veio). Sem pronome: o nome não diz como a pessoa se trata.</summary>
    public static string Frase(AppConversationLock trava) =>
        $"{PrimeiroNome(trava.Name)} está respondendo esta conversa. Libera às {Hora(trava.Until)} se parar de responder.";

    /// <summary>
    /// O primeiro nome, como a faixa e o selo dos apps (<c>TravaDaConversaNoApp</c>, no Clinica): "Ana do balcão" vira "Ana".
    /// O nome inteiro continua no <see cref="AppConversationLock.Name"/>. Sem nome, "Outra pessoa da equipe".
    /// </summary>
    public static string PrimeiroNome(string? nome) =>
        (nome ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } partes && partes[0].Any(char.IsLetter)
            ? partes[0] : "Outra pessoa da equipe";
}

public sealed partial class Store
{
    sealed record TravaGravada(string AgentId, DateTimeOffset Until, DateTimeOffset Changed);

    static TravaGravada? LerTrava(SqliteConnection db, string id) => FlowRead<TravaGravada>(db, TravaDaConversa.Tipo, id);

    static void GravarTrava(SqliteConnection db, string id, string agente, DateTimeOffset ate, DateTimeOffset agora) =>
        FlowPut(db, TravaDaConversa.Tipo, id, new TravaGravada(agente, ate.ToUniversalTime(), agora.ToUniversalTime()));

    AppConversationLock Trava(TravaGravada t) => new(t.AgentId, settings.Agents.FirstOrDefault(a => a.Id == t.AgentId)?.Name ?? t.AgentId, t.Until);

    /// <summary>A trava que vale agora e é de OUTRA pessoa; nula quando não há, quando venceu ou quando é de quem pergunta.</summary>
    AppConversationLock? TravaDeOutra(TravaGravada? t, string actor, DateTimeOffset agora) =>
        t is not null && t.AgentId != actor && t.Until > agora ? Trava(t) : null;

    /// <summary>
    /// O passo de TODO envio de uma pessoa ao paciente, na transação dele: com a trava de outra pessoa, 409
    /// "conversa-travada" (e a transação desfaz o resto); senão, a trava fica (ou continua) com quem envia, por mais 15 min.
    /// </summary>
    void TravarParaResponder(SqliteConnection db, string id, string actor)
    {
        var agora = presenceClock.GetUtcNow();
        ConferirTrava(db, id, actor, agora);
        GravarTrava(db, id, actor, agora + TravaDaConversa.Duracao, agora);
    }

    /// <summary>Só confere (o "enviar mais tarde" agendado agora não fala com o paciente agora, então não pega a trava).</summary>
    void ConferirTrava(SqliteConnection db, string id, string actor, DateTimeOffset agora)
    {
        if (TravaDeOutra(LerTrava(db, id), actor, agora) is { } trava)
            throw new CrmException(409, TravaDaConversa.Frase(trava), new AppLockedError(TravaDaConversa.Frase(trava), TravaDaConversa.Codigo, trava));
    }

    /// <summary>
    /// O pulso de quem digita (POST …/typing): pega ou renova a trava de quem pulsa — e NÃO fura a de outra pessoa, que volta
    /// na resposta (o app troca o campo pela faixa na hora, sem esperar a releitura da lista). Nunca é erro: o pulso é ajuda.
    /// </summary>
    public AppConversationLock? PulsarTrava(string id, string actor) => Write(db =>
    {
        _ = Read(db, id); // 404 se não existe
        var agora = presenceClock.GetUtcNow();
        if (TravaDeOutra(LerTrava(db, id), actor, agora) is { } outra) return outra;
        GravarTrava(db, id, actor, agora + TravaDaConversa.Duracao, agora);
        return (AppConversationLock?)null;
    });

    /// <summary>O envio que não passa por <see cref="Reserve"/> (a reação): a mesma trava, numa transação só para ela.</summary>
    public void TravarParaEnviar(string id, string actor) => Write(db => { _ = Read(db, id); TravarParaResponder(db, id, actor); return true; });

    /// <summary>A trava de OUTRA pessoa nesta conversa, para quem pergunta (o campo <see cref="Conversation.Lock"/> da resposta).</summary>
    public AppConversationLock? TravaDeOutra(string id, string actor)
    {
        using var db = Open();
        return TravaDeOutra(LerTrava(db, id), actor, presenceClock.GetUtcNow());
    }

    /// <summary>
    /// Resolvido por QUEM TEM a trava: ela libera na hora (regra 5). Fica a linha, vencida agora, para o <c>?desde=</c> dos
    /// outros devolver a conversa sem a faixa. Resolvido por outra pessoa não mexe na trava.
    /// </summary>
    void LiberarTrava(SqliteConnection db, string id, string actor)
    {
        var agora = presenceClock.GetUtcNow();
        if (LerTrava(db, id) is { } t && t.AgentId == actor && t.Until > agora) GravarTrava(db, id, actor, agora, agora);
    }

    /// <summary>Todas as travas gravadas (uma linha pequena por conversa que alguém já respondeu).</summary>
    Dictionary<string, TravaGravada> Travas()
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,data FROM workspace WHERE kind=$k";
        cmd.Parameters.AddWithValue("$k", TravaDaConversa.Tipo);
        using var r = cmd.ExecuteReader();
        var travas = new Dictionary<string, TravaGravada>(StringComparer.Ordinal);
        while (r.Read()) if (System.Text.Json.JsonSerializer.Deserialize<TravaGravada>(r.GetString(1)) is { } t) travas[r.GetString(0)] = t;
        return travas;
    }

    /// <summary>A leitura da lista: a trava de outra pessoa por conversa (o selo "Fulana respondendo") e os ids cuja trava
    /// mudou depois do <c>?desde=</c> (pegou, renovou, liberou) — a trava fica fora da conversa e não carimba UpdatedAt.</summary>
    public (Func<string, AppConversationLock?> DeOutra, string[] Mudaram) TravasDaLista(string actor, DateTimeOffset? desde)
    {
        var travas = Travas(); var agora = presenceClock.GetUtcNow();
        var mudaram = desde is { } d ? travas.Where(t => t.Value.Changed > d - ListaDesde.Margem).Select(t => t.Key).ToArray() : [];
        return (id => TravaDeOutra(travas.GetValueOrDefault(id), actor, agora), mudaram);
    }
}
