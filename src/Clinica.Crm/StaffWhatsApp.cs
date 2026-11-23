using System.Threading.Channels;
using Clinica.Crm.Contracts;

namespace Clinica.Crm;

/// <summary>
/// O número de quem é da equipe, no formato que a ponte grava (55 + DDD + 9 dígitos). A Meta às
/// vezes entrega o celular brasileiro sem o nono dígito, e comparar o texto cru faria o médico não
/// ser reconhecido — a mensagem dele abriria conversa de PACIENTE. A regra é a mesma do Clinica
/// (<c>TelefoneDaEquipe.Chave</c>).
/// </summary>
public static class StaffPhone
{
    public static string? Key(string? phone)
    {
        var d = new string((phone ?? "").Where(char.IsDigit).ToArray()).TrimStart('0');
        if (d.Length is 12 or 13 && d.StartsWith("55")) d = d[2..];
        if (d.Length == 10 && d[2] is >= '6' and <= '9') d = d[..2] + "9" + d[2..];
        if (d.Length != 11 || d[0] == '0' || d[2] != '9') return null;
        return "55" + d;
    }
}

/// <summary>
/// A equipe pergunta ao sistema pelo WhatsApp da clínica (out/2026). O médico manda ao número da
/// clínica "qual a minha agenda de hoje?"; o CRM reconhece o celular (a lista vem da ponte, que a
/// lê dos usuários do Clinica), NÃO abre conversa de paciente, pergunta à ponte em nome daquele
/// login e responde pelo mesmo WhatsApp. Quem decide o que a resposta diz é o Clinica; aqui só se
/// encaminha. A conversa fica registrada no chat do sistema, nos apps — não no CRM.
///
/// Também leva de volta o desfecho do pedido à recepção ("Rayssa concluiu o seu pedido…").
/// Liga com CRM_STAFF_WHATSAPP_ENABLED=true (precisa da Meta e da ponte configuradas).
/// </summary>
public sealed class StaffWhatsApp(Settings settings, IClinicConnector clinic, IMessageSender sender, Store store,
    IConfiguration config, ILogger<StaffWhatsApp> logger, ISemDorIA? ia = null, IServiceProvider? servicos = null) : BackgroundService
{
    /// <summary>
    /// De onde vêm os modelos aprovados da conta (por remetente). Em produção é o
    /// <see cref="RichMessaging"/> — resolvido a cada uso, porque ele é um cliente HTTP tipado e
    /// este serviço vive o processo inteiro. Os testes trocam por uma lista.
    /// </summary>
    public Func<string, Task<WhatsAppTemplate[]>>? Modelos { get; set; }

    public static readonly TimeSpan IntervaloDaLista = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan IntervaloDosAvisos = TimeSpan.FromMinutes(1);

    public bool Enabled => config["CRM_STAFF_WHATSAPP_ENABLED"] == "true" && !settings.Demo && settings.Meta.Enabled && clinic.Configured;

    HashSet<string> numeros = [];
    readonly Channel<Incoming> fila = Channel.CreateBounded<Incoming>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });

    /// <summary>Para os testes e para quem ainda não leu a ponte: substitui a lista de números.</summary>
    public void DefinirNumeros(IEnumerable<string> lista) => numeros = lista.Select(StaffPhone.Key).OfType<string>().ToHashSet();

    public bool IsStaff(Incoming m) => Enabled && StaffPhone.Key(m.Contact) is { } k && numeros.Contains(k);

    /// <summary>
    /// Separa as mensagens da equipe das dos pacientes. As da equipe vão para a fila (o webhook
    /// responde à Meta na hora) e não chegam ao Store. A Meta repete webhook: a chave fica na mesma
    /// tabela de deduplicação do Store, com outro remetente, e a repetição não pergunta duas vezes.
    /// </summary>
    /// <summary>
    /// COEXISTÊNCIA (nov/2026, tudo no número oficial): o eco do que foi mandado pelo app do celular A UM NÚMERO
    /// DA EQUIPE (o médico perguntou e a recepção respondeu pelo celular, ou a resposta do sistema aparece no app)
    /// não é conversa de paciente nem pergunta da equipe: sai daqui. Filtra pelo DESTINATÁRIO (<see cref="Incoming.Contact"/>
    /// do eco) — a lista de números da equipe é a mesma do <see cref="Separar"/>.
    /// </summary>
    public IReadOnlyList<Incoming> SemEcosDaEquipe(IReadOnlyList<Incoming> ecos)
        => !Enabled || numeros.Count == 0 ? ecos : ecos.Where(e => !(StaffPhone.Key(e.Contact) is { } k && numeros.Contains(k))).ToList();

    public IReadOnlyList<Incoming> Separar(IReadOnlyList<Incoming> mensagens)
    {
        if (!Enabled || numeros.Count == 0) return mensagens;
        var pacientes = new List<Incoming>(mensagens.Count);
        foreach (var m in mensagens)
        {
            if (!IsStaff(m)) { pacientes.Add(m); continue; }
            if (store.ClaimIncoming("staff:" + m.Sender, m.Id)) fila.Writer.TryWrite(m);
        }
        return pacientes;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (config["CRM_STAFF_WHATSAPP_ENABLED"] != "true") return;
        await Task.WhenAll(Responder(ct), Periodico(ct));
    }

    async Task Responder(CancellationToken ct)
    {
        try
        {
            await foreach (var m in fila.Reader.ReadAllAsync(ct))
                await ResponderUma(m, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public async Task ResponderUma(Incoming m, CancellationToken ct)
    {
        string texto;
        try
        {
            var pergunta = await PerguntaParaAsRegrasAsync(m, ct);
            var r = await clinic.StaffAsk(new StaffAsk(m.Contact, pergunta, m.Id), ct);
            if (!r.Staff)
            {
                // Saiu da equipe entre a leitura da lista e agora: segue como paciente.
                store.Receive([m]);
                return;
            }
            texto = string.IsNullOrWhiteSpace(r.Reply) ? "Não entendi. Mande, por exemplo, \"minha agenda de hoje\"." : r.Reply;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("WhatsApp da equipe: a ponte não respondeu ({Erro}).", ex.GetType().Name);
            texto = "Não consegui consultar o sistema da clínica agora. Tente de novo em alguns minutos.";
        }
        var res = await Enviar(m.Contact, texto, ct);
        if (res.Status is not ("accepted" or "simulated"))
            logger.LogWarning("WhatsApp da equipe: a resposta não saiu ({Status}: {Erro}).", res.Status, res.Error);
    }

    /// <summary>
    /// A pergunta que vai às regras da clínica (@SemDor fase 2). Sem IA, o texto como veio. Com IA, a
    /// ponte primeiro diz se as regras ENTENDEM (sem gravar nada); só quando não entendem a IA reescreve
    /// para uma das perguntas conhecidas — e quem responde continua sendo a clínica.
    /// </summary>
    async Task<string> PerguntaParaAsRegrasAsync(Incoming m, CancellationToken ct)
    {
        var texto = m.Text ?? "";
        if (ia is not { Ligada: true } || string.IsNullOrWhiteSpace(texto)) return texto;
        try
        {
            var sonda = await clinic.StaffAsk(new StaffAsk(m.Contact, texto, m.Id, Probe: true), ct);
            if (!sonda.Staff || sonda.Understood) return texto;
            return await ia.ReescreverEquipeAsync(texto, ct) ?? texto;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("WhatsApp da equipe: a reescrita pelo @SemDor falhou ({Erro}).", ex.GetType().Name);
            return texto;
        }
    }

    async Task<SendResult> Enviar(string contato, string texto, CancellationToken ct)
        => await sender.Send(new Conversation { Sender = settings.Meta.Sender, Contact = contato, Name = "Equipe" },
            new Message { Id = "staff-" + Guid.NewGuid().ToString("N"), Direction = "out", Text = texto, Type = "TEXT", At = DateTimeOffset.UtcNow }, ct);

    /// <summary>
    /// O aviso como modelo da Meta — ou nulo, e quem chamou manda o texto livre. Nulo quando o aviso
    /// não pede modelo, quando o modelo não está APROVADO na conta com o mesmo número de campos (e
    /// de botões), quando um campo tem quebra de linha (a Meta recusa) ou quando o catálogo não
    /// respondeu. Quem decide o CONTEÚDO é o Clinica; aqui só se confere que ele cabe no modelo.
    /// </summary>
    async Task<SendResult?> EnviarModelo(StaffNotice n, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(n.Template)) return null;
        var campos = n.Parameters ?? [];
        var botoes = n.ButtonPayloads ?? [];
        if (campos.Any(v => string.IsNullOrWhiteSpace(v) || v.Length > 500 || v.Contains('\n') || v.Contains('\r') || v.Contains('\t'))) return null;
        WhatsAppTemplate? modelo;
        try
        {
            var fonte = Modelos ?? (servicos?.GetService(typeof(RichMessaging)) is RichMessaging rich ? rich.Templates : null);
            if (fonte is null) return null;
            modelo = (await fonte(settings.Meta.Sender))
                .Where(t => t.Name == n.Template && t.Supported && t.Parameters == campos.Length
                            && (t.Buttons.Length == 0 || t.Buttons.Length == botoes.Length))
                .OrderByDescending(t => t.Language == "pt_BR").FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("WhatsApp da equipe: os modelos da conta não puderam ser lidos ({Erro}); o aviso vai como texto.", ex.GetType().Name);
            return null;
        }
        if (modelo is null)
        {
            logger.LogInformation("WhatsApp da equipe: o modelo {Modelo} não está aprovado na conta com {Campos} campo(s); o aviso vai como texto (só chega dentro da janela de 24 h).", n.Template, campos.Length);
            return null;
        }
        var texto = System.Text.RegularExpressions.Regex.Replace(modelo.Text, @"\{\{(\d+)\}\}", m => campos[int.Parse(m.Groups[1].Value) - 1]);
        return await sender.Send(new Conversation { Sender = settings.Meta.Sender, Contact = n.Phone, Name = "Equipe" },
            new Message
            {
                Id = "staff-" + Guid.NewGuid().ToString("N"), Direction = "out", Type = "TEMPLATE", At = DateTimeOffset.UtcNow, Text = texto,
                Template = new(modelo.Name, modelo.Language, campos, modelo.Buttons.Length == 0 ? null : botoes),
            }, ct);
    }

    async Task Periodico(CancellationToken ct)
    {
        var ultimaLista = DateTimeOffset.MinValue;
        var falhas = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Enabled)
                {
                    if (DateTimeOffset.UtcNow - ultimaLista >= IntervaloDaLista)
                    {
                        DefinirNumeros((await clinic.StaffNumbers(ct)).Phones);
                        ultimaLista = DateTimeOffset.UtcNow;
                    }
                    await EnviarAvisos(ct);
                }
                if (falhas > 0) logger.LogInformation("WhatsApp da equipe: ponte de volta depois de {Falhas} tentativa(s).", falhas);
                falhas = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Mantém a última lista: sem ela, o médico passaria a abrir conversa de paciente.
                if (falhas == 0) logger.LogWarning("WhatsApp da equipe: a ponte não respondeu ({Erro}); a lista de números anterior continua valendo.", ex.GetType().Name);
                falhas++;
            }
            try { await Task.Delay(IntervaloDosAvisos, ct); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// O desfecho do pedido à recepção, de volta a quem pediu. Entregue ou não, a ponte é avisada
    /// (fora da janela de 24 h a Meta recusa mensagem livre, e repetir não muda isso); o desfecho
    /// continua no chat do sistema, nos apps.
    /// </summary>
    public async Task EnviarAvisos(CancellationToken ct)
    {
        foreach (var n in await clinic.StaffNotices(ct))
        {
            // Aviso com MODELO (o pedido de liberação da trava de consulta, nov/2026): modelo aprovado
            // é o que chega fora da janela de 24 h. Sem o modelo na conta, vai o texto, como sempre.
            var res = await EnviarModelo(n, ct) ?? await Enviar(n.Phone, n.Text, ct);
            var ok = res.Status is "accepted" or "simulated";
            await clinic.StaffNoticeAck(new StaffNoticeAck(n.RequestId, ok, ok ? null : $"{res.Status}: {res.Error}"), ct);
        }
    }
}
