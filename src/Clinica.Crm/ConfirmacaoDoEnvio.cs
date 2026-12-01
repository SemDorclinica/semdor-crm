using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

/// <summary>
/// A conferência de uma mensagem cujo envio ficou SEM CONFIRMAÇÃO ("uncertain"). Guardada no banco (workspace,
/// kind "send-check"), sobrevive a reinício.
/// </summary>
/// <param name="Tentativas">Quantas vezes a mensagem já foi à Meta.</param>
/// <param name="Desde">Quando começou a espera atual (a do envio original ou a do reenvio).</param>
/// <param name="PodeReenviar">Só o envio do WhatsApp cuja resposta da Meta foi inconclusiva se reenvia sozinho.</param>
public sealed record ConferenciaDoEnvio(string ConversationId, string MessageId, int Tentativas, DateTimeOffset Desde, bool PodeReenviar);

/// <summary>Onde o recibo que chegou SEM o nosso id acha a mensagem: o wamid da Meta (kind "wamid").</summary>
public sealed record MensagemDoWamid(string ConversationId, string MessageId);

/// <summary>
/// O STATUS REAL DO ENVIO (dez/2026, pedido do dono). Antes, quando a resposta HTTP da Meta não chegava (5xx, tempo
/// esgotado), a mensagem ficava "uncertain" para sempre e a atendente via um erro que, quase sempre, era falso — ou a
/// mensagem saiu e o webhook confirma, ou não saiu e precisava de um novo envio.
///
/// Agora, sem confirmação:
/// <list type="number">
/// <item>Qualquer webhook de status com o nosso id (<c>biz_opaque_callback_data</c>) ou com o wamid resolve: "sent" vira
/// ✓ (accepted), "delivered"/"read" vira entregue/lida, "failed" vira falha com o motivo da Meta.</item>
/// <item>Sem nenhum webhook em <see cref="EsperaAntesDeReenviar"/>, o WhatsApp é reenviado UMA vez, com o MESMO id interno
/// (o recibo de qualquer das duas tentativas cai na mesma mensagem).</item>
/// <item>Sem confirmação <see cref="EsperaDepoisDoReenvio"/> depois do reenvio, vira "failed" com <see cref="NaoConfirmou"/>
/// — e aí aparece o "Reenviar". Webhook que chegar depois prevalece.</item>
/// </list>
/// O envio interrompido por reinício do servidor e o SMS não se reenviam sozinhos (a regra antiga: o que pode já ter saído
/// não é repetido às cegas); viram falha depois de <see cref="EsperaSemReenvio"/> sem relatório.
/// ⚠️ Limite honesto: a Meta não aceita chave de idempotência. Se ela RECEBEU o primeiro envio e todos os webhooks dele
/// atrasarem mais de 2 min, o paciente recebe duas vezes. Os 4 casos medidos (24/11–1/12) eram HTTP 5xx ou tempo esgotado
/// sem nenhum webhook depois — a mensagem não tinha saído.
/// </summary>
public sealed partial class Store
{
    public static readonly TimeSpan EsperaAntesDeReenviar = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan EsperaDepoisDoReenvio = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan EsperaSemReenvio = TimeSpan.FromMinutes(30);

    public const string NaoConfirmou = "A Meta não confirmou o envio, nem depois de uma nova tentativa automática. Use Reenviar.";
    public const string SemRelatorio = "O envio não foi confirmado pelo provedor. Use Reenviar.";

    /// <summary>A mensagem ficou sem confirmação: abre (ou renova) a conferência dela. O reenvio mantém a contagem.</summary>
    static void ConferirDepois(SqliteConnection db, Conversation c, Message m, bool podeReenviar, DateTimeOffset agora)
    {
        var antes = FlowRead<ConferenciaDoEnvio>(db, "send-check", m.Id);
        FlowPut(db, "send-check", m.Id, antes is null
            ? new ConferenciaDoEnvio(c.Id, m.Id, 1, agora, podeReenviar && !SmsChannel.Is(c))
            : antes with { Desde = agora });
    }

    static void GuardarWamid(SqliteConnection db, string conversationId, Message m)
    {
        if (m.ProviderId is { Length: > 0 } wamid) FlowPut(db, "wamid", wamid, new MensagemDoWamid(conversationId, m.Id));
    }

    /// <summary>O recibo sem o nosso id (só o wamid): acha a mensagem pelo wamid guardado.</summary>
    static string? MensagemPeloWamid(SqliteConnection db, string? wamid)
        => wamid is { Length: > 0 } w ? FlowRead<MensagemDoWamid>(db, "wamid", w)?.MessageId : null;

    /// <summary>
    /// A volta da conferência (a cada ~15 s). Reenvio devido: a mensagem passa a "sending" e volta na lista — quem chama
    /// envia FORA da transação e entrega o resultado em <see cref="Complete"/>. Prazo vencido sem reenvio: vira falha.
    /// Mensagem já resolvida por um webhook: a conferência some.
    /// </summary>
    public IReadOnlyList<(Conversation Conversation, Message Message)> ConferirEnvios(DateTimeOffset agora) => Write(db =>
    {
        var reenviar = new List<(Conversation, Message)>();
        foreach (var item in AiItems<ConferenciaDoEnvio>(db, "send-check"))
        {
            Conversation c;
            try { c = Read(db, item.ConversationId); } catch (CrmException) { Apagar(db, item.MessageId); continue; }
            var m = c.Messages.FirstOrDefault(x => x.Id == item.MessageId && x.Direction == "out");
            if (m is null || m.Status != "uncertain") { if (m?.Status != "sending") Apagar(db, item.MessageId); continue; }
            var espera = item.PodeReenviar ? item.Tentativas < 2 ? EsperaAntesDeReenviar : EsperaDepoisDoReenvio : EsperaSemReenvio;
            if (agora - item.Desde < espera) continue;
            if (item.PodeReenviar && item.Tentativas < 2)
            {
                FlowPut(db, "send-check", item.MessageId, item with { Tentativas = 2, Desde = agora });
                m.Status = "sending"; m.Error = null;
                c.Audit.Add(new(agora, "Sistema", "Mensagem sem confirmação da Meta: reenviada automaticamente (uma vez)"));
                Save(db, c, bump: false);
                reenviar.Add((c, m));
                continue;
            }
            m.Status = "failed"; m.Error = item.PodeReenviar ? NaoConfirmou : SemRelatorio;
            Save(db, c, bump: false);
            Apagar(db, item.MessageId);
        }
        return (IReadOnlyList<(Conversation, Message)>)reenviar;
    });

    static void Apagar(SqliteConnection db, string messageId)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "DELETE FROM workspace WHERE kind='send-check' AND id=$i";
        cmd.Parameters.AddWithValue("$i", messageId); cmd.ExecuteNonQuery();
    }

    /// <summary>A falha que o próprio CRM declarou por falta de confirmação (um webhook que chegar depois a desfaz).</summary>
    public static bool FalhaPorFaltaDeConfirmacao(Message m) => m.Status == "failed" && m.Error is NaoConfirmou or SemRelatorio;
}

/// <summary>A volta da conferência do envio (<see cref="Store.ConferirEnvios"/>): a cada 15 s, reenvia o que venceu.</summary>
public sealed class ConfirmacaoDoEnvioWorker(Store store, IServiceProvider services, ILogger<ConfirmacaoDoEnvioWorker> logger) : BackgroundService
{
    public async Task Rodada(CancellationToken ct)
    {
        foreach (var (c, m) in store.ConferirEnvios(DateTimeOffset.UtcNow))
        {
            SendResult resultado;
            try { resultado = await services.GetRequiredService<IMessageSender>().Send(c, m, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            { resultado = new("uncertain", "A Meta não confirmou o reenvio."); }
            store.Complete(c.Id, m.Id, resultado);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Rodada(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Conferência do envio interrompida nesta rodada; dados omitidos."); }
            try { await Task.Delay(TimeSpan.FromSeconds(15), ct); } catch (OperationCanceledException) { break; }
        }
    }
}
