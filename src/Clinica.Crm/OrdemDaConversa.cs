namespace Clinica.Crm;

/// <summary>
/// A ORDEM E A CITAÇÃO DA CONVERSA (24/11/2026, pedido do dono: "correção do tempo e histórico das conversas/respostas").
/// <list type="bullet">
/// <item><b>Uma regra só para a ordem</b>: as mensagens da conversa ficam em ordem de <c>At</c> (estável: no empate, a
/// ordem de chegada). <see cref="Ordenar"/> roda na gravação e na leitura (<c>Store.Save</c>/<c>Store.Read</c>). A
/// mensagem que chega atrasada (webhook repetido pela Meta, eco do celular atrasado, histórico importado) cai no lugar
/// da hora dela.</item>
/// <item><b>O relógio do servidor</b>: o <c>At</c> da mensagem que o CRM manda é a hora DO SERVIDOR; o da que chega é a
/// hora DA META. Em 24/11/2026 o relógio da VPS 2 estava 37 s atrasado (o provedor bloqueia o NTP, UDP 123): a resposta
/// da clínica saía com hora ANTERIOR à pergunta do paciente que veio antes dela, e 127 conversas ficaram fora de ordem.
/// O relógio passou a ser acertado pelo HTTPS (<c>htpdate</c>, docs/crm-mais-perto-do-whatsapp.md). O que já estava
/// gravado é corrigido por <see cref="Corrigir"/>, uma vez, na partida (depois do backup da publicação).</item>
/// <item><b>Citação</b>: a resposta do paciente a uma mensagem traz o id da Meta da mensagem citada
/// (<c>context.id</c>); <see cref="Citacao"/> o traduz para o id da mensagem NA conversa — a recebida já é o wamid; a
/// enviada guarda o wamid em <c>ProviderId</c>.</item>
/// </list>
/// </summary>
/// <summary>
/// Um item da linha do tempo. <see cref="Kind"/>: "message" (Ref = Id da mensagem), "note" (Ref = Id da nota) ou "event"
/// (Ref = a posição do evento na trilha <c>Audit</c>, "0", "1"…). <see cref="At"/>: o horário real do fato, em UTC.
/// </summary>
public sealed record ItemDaLinhaDoTempo(string Kind, string Ref, DateTimeOffset At);

public static class OrdemDaConversa
{
    /// <summary>
    /// A LINHA DO TEMPO ÚNICA: mensagens (recebidas, enviadas, do celular, importadas), notas internas e eventos da trilha
    /// (assumiu, transferiu, setor, lembrete, falha…), em ordem do horário REAL do fato — o da Meta para o que veio do
    /// WhatsApp, o da gravação para nota e evento; a enviada fica no horário em que foi ENVIADA (o recibo "entregue/lido"
    /// não mexe no <c>At</c>). Desempate estável, para dois itens no mesmo instante não trocarem de lugar a cada
    /// atualização: primeiro a mensagem, depois a nota, depois o evento; dentro de cada um, a ordem em que foi gravado.
    /// As reações não são itens: vão no balão da mensagem reagida (<c>Message.Reactions</c>).
    /// </summary>
    public static IReadOnlyList<ItemDaLinhaDoTempo> LinhaDoTempo(Conversation c) =>
        c.Messages.Select((m, i) => (Item: new ItemDaLinhaDoTempo("message", m.Id, m.At.ToUniversalTime()), Peso: 0, Seq: i))
            .Concat(c.Notes.Select((n, i) => (Item: new ItemDaLinhaDoTempo("note", n.Id, n.At.ToUniversalTime()), Peso: 1, Seq: i)))
            .Concat(c.Audit.Select((e, i) => (Item: new ItemDaLinhaDoTempo("event", i.ToString(System.Globalization.CultureInfo.InvariantCulture), e.At.ToUniversalTime()), Peso: 2, Seq: i)))
            .OrderBy(x => x.Item.At).ThenBy(x => x.Peso).ThenBy(x => x.Seq)
            .Select(x => x.Item).ToList();

    /// <summary>Põe as mensagens em ordem de <c>At</c>, estável, NA MESMA lista. Verdadeiro quando mudou alguma posição.</summary>
    public static bool Ordenar(List<Message> mensagens)
    {
        for (var i = 1; i < mensagens.Count; i++)
        {
            if (mensagens[i].At >= mensagens[i - 1].At) continue;
            var ordenadas = mensagens.OrderBy(m => m.At).ToList(); // OrderBy é estável: o empate fica na ordem de chegada
            mensagens.Clear(); mensagens.AddRange(ordenadas);
            return true;
        }
        return false;
    }

    /// <summary>
    /// A hora de uma mensagem que o SERVIDOR carimba agora (a saudação automática, o envio da equipe): o relógio do servidor,
    /// mas nunca antes da última mensagem já na conversa. A hora da Meta chega em segundos inteiros e pode estar alguns
    /// segundos à frente do relógio do servidor — sem este piso, a saudação enviada DEPOIS do "Bom dia" ficava com hora
    /// anterior e a conversa a mostrava ANTES dele, como se a clínica tivesse começado (dez/2026). O piso é 1 ms depois da
    /// última, o mesmo critério da <see cref="Corrigir"/>, e o desempate fica na ordem em que o CRM gravou. Só vale para a
    /// diferença de relógio de segundos (<see cref="ToleranciaDoRelogio"/>): uma mensagem datada muito à frente é outro
    /// problema (relógio errado, dado estranho) e não arrasta a hora da resposta junto.
    /// </summary>
    public static DateTimeOffset CarimboDoEnvio(Conversation c, DateTimeOffset agora)
    {
        var teto = agora + ToleranciaDoRelogio;
        var ultima = c.Messages.Where(m => m.At <= teto).Select(m => m.At).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return agora > ultima ? agora : ultima.AddMilliseconds(1);
    }

    /// <summary>Quanto a hora da Meta pode estar adiantada em relação ao relógio do servidor e ainda ser tratada como atraso de relógio.</summary>
    public static readonly TimeSpan ToleranciaDoRelogio = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A hora desta mensagem veio do RELÓGIO DO SERVIDOR (o envio da equipe ou da automação), e não da Meta (recebida,
    /// eco do celular, histórico importado) — é a hora que o relógio atrasado deixou errada.
    /// </summary>
    public static bool CarimboDoServidor(Message m) =>
        m.Direction == "out" && m.Status != HistoryImport.StatusImportada && m.AgentId != Store.AgenteCelular;

    /// <summary>
    /// Corrige a conversa gravada com o relógio atrasado, SEM trocar quem veio antes de quem: a mensagem da clínica cuja
    /// hora ficou antes da mensagem que a precede (na ordem em que o CRM as gravou) passa a 1 ms depois dela. Depois,
    /// <see cref="Ordenar"/> põe no lugar o que chegou atrasado da Meta. Idempotente: a segunda vez não muda nada.
    /// Devolve quantas mensagens tiveram a hora ajustada (a ordem também conta: devolve 1 quando só a ordem mudou).
    /// </summary>
    public static int Corrigir(Conversation c)
    {
        var ajustadas = 0;
        DateTimeOffset? anterior = null;
        foreach (var m in c.Messages)
        {
            if (anterior is { } a && m.At < a && CarimboDoServidor(m))
            {
                m.At = a.AddMilliseconds(1);
                ajustadas++;
            }
            if (anterior is null || m.At > anterior) anterior = m.At;
        }
        var reordenou = Ordenar(c.Messages);
        return ajustadas > 0 ? ajustadas : reordenou ? 1 : 0;
    }

    /// <summary>
    /// O id, NA conversa, da mensagem que o paciente citou (o <c>context.id</c> da Meta, um wamid): a recebida tem o
    /// wamid como Id; a enviada, em ProviderId. Não achou (mensagem de antes do CRM): fica o próprio wamid — a tela
    /// não acha a citada e não desenha nada, e uma mensagem que chegar depois com esse id passa a ser achada.
    /// </summary>
    public static string? Citacao(Conversation c, string? wamid)
    {
        if (string.IsNullOrWhiteSpace(wamid)) return null;
        return c.Messages.FirstOrDefault(m => m.Id == wamid || m.ProviderId == wamid)?.Id ?? wamid;
    }
}

public sealed partial class Store
{
    /// <summary>
    /// Como a conversa vai ao banco: igual ao padrão, MENOS a <see cref="Conversation.Timeline"/> — ela é calculada da
    /// conversa a cada leitura (gravá-la seria uma segunda verdade, que envelhece).
    /// </summary>
    public static readonly System.Text.Json.JsonSerializerOptions ArmazenamentoJson = new()
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                tipo =>
                {
                    if (tipo.Type != typeof(Conversation)) return;
                    for (var i = tipo.Properties.Count - 1; i >= 0; i--)
                        if (tipo.Properties[i].Name is nameof(Conversation.Timeline) or nameof(Conversation.Lock)) tipo.Properties.RemoveAt(i);
                }
            }
        }
    };

    /// <summary>
    /// A correção das conversas gravadas com o relógio atrasado (<see cref="OrdemDaConversa.Corrigir"/>), na partida.
    /// Grava SÓ o documento da conversa: não mexe na <c>Version</c> nem no <c>UpdatedAt</c> — corrigir a hora não é
    /// novidade, e a caixa de entrada não pode embaralhar por causa disso. Idempotente: a segunda partida não acha nada.
    /// Roda depois do backup da publicação (o <c>crm-release.py select</c> copia o banco antes de subir a versão nova).
    /// </summary>
    public (int Conversas, int Mensagens) CorrigirOrdemDasConversas() => Write(db =>
    {
        var conversas = 0; var mensagens = 0;
        foreach (var c in All(db))
        {
            var ajustadas = OrdemDaConversa.Corrigir(c);
            if (ajustadas == 0) continue;
            using var cmd = db.CreateCommand(); cmd.CommandText = "UPDATE conversations SET data=$d WHERE id=$id";
            cmd.Parameters.AddWithValue("$d", System.Text.Json.JsonSerializer.Serialize(c, ArmazenamentoJson)); cmd.Parameters.AddWithValue("$id", c.Id);
            cmd.ExecuteNonQuery();
            conversas++; mensagens += ajustadas;
        }
        return (conversas, mensagens);
    });
}
