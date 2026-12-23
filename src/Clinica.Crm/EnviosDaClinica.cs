using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

// "CRM com cara de WhatsApp" (nov/2026, F2b — docs/api-para-os-apps.md §16): o endereço da clínica (mensagem de LOCALIZAÇÃO da
// Meta), o cartão de contato do médico (mensagem de CONTATOS), os serviços (texto + imagem, sem preço) e o "enviar mais tarde".
// Os três primeiros são configurados pela gestão e enviados pela conversa como qualquer resposta (Store.Reserve/Complete: mesma
// janela de 24 h, mesma idempotência pelo Id, mesma trilha). Sem configuração, a lista do clipe vem vazia e nada muda.

/// <summary>O endereço da clínica que vai como mensagem de localização (um só por instalação).</summary>
public sealed class LocalDaClinica : WorkspaceItem
{
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
}

/// <summary>O cartão de contato de um profissional (médico) que a recepção manda ao paciente.</summary>
public sealed class CartaoDeContato : WorkspaceItem
{
    public string Name { get; set; } = "";
    /// <summary>Telefone com DDI, só dígitos (vira o "Conversar" do cartão no WhatsApp do paciente).</summary>
    public string Phone { get; set; } = "";
    /// <summary>O que ele faz, como aparece no cartão ("Acupuntura", "Clínico geral").</summary>
    public string Role { get; set; } = "";
    public bool Archived { get; set; }
}

/// <summary>Um serviço da clínica em cartão: título, texto e (opcional) uma imagem. SEM preço (decisão do dono).</summary>
public sealed class ServicoDaClinica : WorkspaceItem
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>A imagem no MediaStore (conversa "servicos"); nula = o serviço vai como texto.</summary>
    public string? ImageId { get; set; }
    public bool Archived { get; set; }
}

/// <summary>Os dados de uma mensagem de localização enviada (o corpo da Meta é montado deles).</summary>
public sealed record LocalizacaoEnviada(double Latitude, double Longitude, string Name, string Address);
/// <summary>Os dados de um cartão de contato enviado.</summary>
public sealed record ContatoEnviado(string Name, string Phone, string Role);

/// <summary>Uma mensagem agendada por uma pessoa ("enviar mais tarde"). Fica na conversa (Scheduled) e no índice "scheduled".</summary>
public sealed class EnvioAgendado
{
    public string Id { get; set; } = "";
    public string ConversationId { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string Text { get; set; } = "";
    public string? AttachmentId { get; set; }
    public TemplateSelection? Template { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>"agendada" | "enviando" | "enviada" | "cancelada" | "falhou".</summary>
    public string State { get; set; } = "agendada";
    /// <summary>A mensagem que o envio criou (o Id da AppMessage), depois de enviada.</summary>
    public string? MessageId { get; set; }
    public string? Error { get; set; }
}

public sealed partial class Store
{
    /// <summary>"Enviar mais tarde": de 1 minuto a 30 dias à frente.</summary>
    public static readonly TimeSpan MenorEspera = TimeSpan.FromMinutes(1), MaiorEspera = TimeSpan.FromDays(30);

    /// <summary>A janela de atendimento da Meta: mensagem livre só até 24 h depois da última do paciente.</summary>
    public static readonly TimeSpan Janela = TimeSpan.FromHours(24);

    /// <summary>Agenda. A pessoa é a dona do agendamento; a conversa mostra (Scheduled). O texto sai como resposta dela.</summary>
    public Conversation Agendar(string id, string actor, EnvioAgendado envio, DateTimeOffset agora) => Write(db =>
    {
        var c = Read(db, id);
        if (!Guid.TryParseExact(envio.Id, "D", out _)) throw new CrmException(400, "Identificador inválido (Guid com hífens).");
        if (c.Scheduled.FirstOrDefault(s => s.Id == envio.Id) is { } igual)
            return igual.AgentId == actor && igual.Text == envio.Text && igual.At == envio.At ? c : throw new CrmException(409, "Identificador já usado em outro agendamento.");
        // A trava da conversa (TravaDaConversa.cs): quem não a tem também não agenda. Agendar não pega a trava (nada sai agora);
        // na hora de sair, o envio passa pelo Reserve e confere de novo.
        ConferirTrava(db, c.Id, actor, presenceClock.GetUtcNow());
        if (envio.Template is null && string.IsNullOrWhiteSpace(envio.Text) && envio.AttachmentId is null) throw new CrmException(400, "Escreva a mensagem a agendar.");
        if ((envio.Text ?? "").Length > 4096) throw new CrmException(400, "Mensagem inválida (limite de 4.096 caracteres).");
        if (envio.At - agora < MenorEspera || envio.At - agora > MaiorEspera) throw new CrmException(400, "Escolha um horário de 1 minuto a 30 dias à frente.");
        if (SmsChannel.Is(c) && (envio.Template is not null || envio.AttachmentId is not null)) throw new CrmException(400, "SMS envia somente texto.");
        // Fora da janela de 24 h só modelo (regra da Meta): recusa já agora, e não às 3 da manhã, quando ninguém vê.
        if (!SmsChannel.Is(c) && envio.Template is null && envio.At >= c.LastIncoming + Janela)
            throw new CrmException(409, c.LastIncoming + Janela <= agora
                ? "A janela de 24 horas já fechou: agende um modelo aprovado do WhatsApp."
                : "Nesse horário a janela de 24 horas já terá fechado. Agende até " + Hora(c.LastIncoming + Janela) + " ou use um modelo aprovado.");
        if (c.Scheduled.Count(s => s.State == "agendada") >= 20) throw new CrmException(409, "Esta conversa já tem 20 mensagens agendadas. Cancele alguma antes.");
        envio.ConversationId = c.Id; envio.AgentId = actor; envio.CreatedAt = agora; envio.State = "agendada";
        c.Scheduled.Add(envio);
        FlowPut(db, "scheduled", envio.Id, new IndiceDoAgendamento(c.Id, envio.At, "agendada"));
        c.Audit.Add(new(agora, settings.Agents.Single(a => a.Id == actor).Name, "Agendou uma mensagem para " + Hora(envio.At)));
        Save(db, c, bump: false); return c;
    });

    /// <summary>Cancela um agendamento ainda não enviado. Só quem agendou ou a gestão (<paramref name="gestao"/>).</summary>
    public Conversation CancelarAgendamento(string id, string actor, string envioId, bool gestao) => Write(db =>
    {
        var c = Read(db, id);
        var s = c.Scheduled.FirstOrDefault(x => x.Id == envioId) ?? throw new CrmException(404, "Agendamento não encontrado nesta conversa.");
        if (s.AgentId != actor && !gestao) throw new CrmException(403, "Só quem agendou (ou a gestão) cancela.");
        if (s.State == "cancelada") return c;
        if (s.State != "agendada") throw new CrmException(409, s.State == "enviada" ? "Esta mensagem já foi enviada." : "Esta mensagem já está sendo enviada.");
        s.State = "cancelada";
        FlowPut(db, "scheduled", s.Id, new IndiceDoAgendamento(c.Id, s.At, "cancelada"));
        c.Audit.Add(new(DateTimeOffset.UtcNow, settings.Agents.Single(a => a.Id == actor).Name, "Cancelou a mensagem agendada para " + Hora(s.At)));
        Save(db, c, bump: false); return c;
    });

    /// <summary>Os agendamentos vencidos, marcados "enviando" na mesma transação (dois trabalhadores não pegam o mesmo).</summary>
    public List<EnvioAgendado> PegarVencidos(DateTimeOffset agora) => Write(db =>
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT id,data FROM workspace WHERE kind='scheduled'";
        var vencidos = new List<(string Id, IndiceDoAgendamento I)>();
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                if (JsonSerializer.Deserialize<IndiceDoAgendamento>(r.GetString(1)) is { State: "agendada" } i && i.At <= agora) vencidos.Add((r.GetString(0), i));
        var pegos = new List<EnvioAgendado>();
        foreach (var (envioId, indice) in vencidos)
        {
            Conversation c;
            try { c = Read(db, indice.ConversationId); } catch (CrmException) { FlowPut(db, "scheduled", envioId, indice with { State = "falhou" }); continue; }
            var s = c.Scheduled.FirstOrDefault(x => x.Id == envioId);
            if (s is null || s.State != "agendada") { FlowPut(db, "scheduled", envioId, indice with { State = s?.State ?? "falhou" }); continue; }
            s.State = "enviando";
            FlowPut(db, "scheduled", envioId, indice with { State = "enviando" });
            Save(db, c, bump: false); pegos.Add(s);
        }
        return pegos;
    });

    /// <summary>Grava o fim de um agendamento: "enviada" (com a mensagem criada) ou "falhou" (com a frase).</summary>
    public void FecharAgendamento(string conversationId, string envioId, string? messageId, string? erro) => Write(db =>
    {
        var c = Read(db, conversationId);
        var s = c.Scheduled.First(x => x.Id == envioId);
        s.State = erro is null ? "enviada" : "falhou"; s.MessageId = messageId; s.Error = erro;
        FlowPut(db, "scheduled", envioId, new IndiceDoAgendamento(c.Id, s.At, s.State));
        if (erro is not null) c.Audit.Add(new(DateTimeOffset.UtcNow, "Sistema", "A mensagem agendada para " + Hora(s.At) + " não saiu: " + erro));
        Save(db, c, bump: false); return true;
    });

    static string Hora(DateTimeOffset quando) =>
        TimeZoneInfo.ConvertTime(quando, CallbackZone).ToString("dd/MM 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR"));
}

/// <summary>O índice pequeno que o trabalhador lê a cada volta (o detalhe fica na conversa).</summary>
public sealed record IndiceDoAgendamento(string ConversationId, DateTimeOffset At, string State);

public sealed partial class WorkspaceStore
{
    public LocalDaClinica? Local() => List<LocalDaClinica>("share-location").FirstOrDefault();

    public LocalDaClinica SalvarLocal(LocalDaClinica item, string actor)
    {
        RequireManager(actor);
        item.Name = Required(item.Name, 120, "Nome do local");
        item.Address = Required(item.Address, 300, "Endereço");
        if (item.Latitude is < -90 or > 90 || item.Longitude is < -180 or > 180 || item.Latitude == 0 && item.Longitude == 0)
            throw new CrmException(400, "Informe a latitude e a longitude da clínica (no mapa: clique com o botão direito no local e copie os números).");
        item.Id = "main";
        return Save("share-location", item, actor);
    }

    public List<CartaoDeContato> Contatos() => List<CartaoDeContato>("share-contact").OrderBy(c => c.Archived).ThenBy(c => c.Name, StringComparer.CurrentCulture).ToList();

    public List<CartaoDeContato> SalvarContato(CartaoDeContato item, string actor)
    {
        RequireManager(actor);
        item.Name = Required(item.Name, 120, "Nome");
        item.Role = (item.Role ?? "").Trim(); if (item.Role.Length > 80) throw new CrmException(400, "O que ele faz: até 80 caracteres.");
        item.Phone = new string((item.Phone ?? "").Where(char.IsAsciiDigit).ToArray());
        if (item.Phone.Length is < 10 or > 15) throw new CrmException(400, "Use o telefone com DDI e DDD, somente números (ex.: 5522999990000).");
        if (string.IsNullOrEmpty(item.Id)) item.Id = Guid.NewGuid().ToString("D"); else ValidateId(item);
        Save("share-contact", item, actor); return Contatos();
    }

    public List<ServicoDaClinica> Servicos() => List<ServicoDaClinica>("share-service").OrderBy(s => s.Archived).ThenBy(s => s.Title, StringComparer.CurrentCulture).ToList();

    public List<ServicoDaClinica> SalvarServico(ServicoDaClinica item, string actor)
    {
        RequireManager(actor);
        item.Title = Required(item.Title, 80, "Título");
        item.Text = Required(item.Text, 1000, "Texto");
        // Sem preço (decisão do dono): valor em reais não entra no cartão.
        if (System.Text.RegularExpressions.Regex.IsMatch(item.Title + " " + item.Text, @"R\$\s*\d")) throw new CrmException(400, "O cartão de serviço não leva preço. Tire o valor do texto.");
        if (string.IsNullOrEmpty(item.Id)) item.Id = Guid.NewGuid().ToString("D"); else ValidateId(item);
        var antigo = List<ServicoDaClinica>("share-service").FirstOrDefault(s => s.Id == item.Id);
        item.ImageId ??= antigo?.ImageId; // a imagem tem rota própria; salvar o texto não a apaga
        Save("share-service", item, actor); return Servicos();
    }

    public List<ServicoDaClinica> ImagemDoServico(string id, string? imageId, string actor)
    {
        RequireManager(actor);
        var s = List<ServicoDaClinica>("share-service").FirstOrDefault(x => x.Id == id) ?? throw new CrmException(404, "Serviço não encontrado.");
        s.ImageId = imageId; Save("share-service", s, actor); return Servicos();
    }
}

/// <summary>As rotas da F2b (docs/api-para-os-apps.md §16).</summary>
public static class RotasDosEnviosDaClinica
{
    public const string ConversaDosServicos = "servicos";
    static string Quem(HttpContext ctx) => ctx.User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    static AppShareOptions Opcoes(WorkspaceStore w) => new(
        w.Local() is { } l ? new AppLocation(l.Name, l.Address, l.Latitude, l.Longitude) : null,
        w.Contatos().Select(c => new AppContactCard(c.Id, c.Name, c.Phone, c.Role, c.Archived, c.Version)).ToArray(),
        w.Servicos().Select(s => new AppService(s.Id, s.Title, s.Text, s.ImageId, s.Archived, s.Version)).ToArray());

    public static void MapEnviosDaClinica(this RouteGroupBuilder api)
    {
        api.MapGet("/share", (WorkspaceStore w) => Opcoes(w));
        api.MapPost("/share/location", (AppLocation input, HttpContext ctx, WorkspaceStore w) =>
        {
            var atual = w.Local();
            w.SalvarLocal(new LocalDaClinica { Name = input.Name ?? "", Address = input.Address ?? "", Latitude = input.Latitude, Longitude = input.Longitude, Version = atual?.Version ?? 0 }, Quem(ctx));
            return Opcoes(w);
        });
        api.MapPost("/share/contacts", (AppContactCard input, HttpContext ctx, WorkspaceStore w) =>
        {
            w.SalvarContato(new CartaoDeContato { Id = input.Id ?? "", Name = input.Name ?? "", Phone = input.Phone ?? "", Role = input.Role ?? "", Archived = input.Archived, Version = input.Version }, Quem(ctx));
            return Opcoes(w);
        });
        api.MapPost("/share/services", (AppService input, HttpContext ctx, WorkspaceStore w) =>
        {
            w.SalvarServico(new ServicoDaClinica { Id = input.Id ?? "", Title = input.Title ?? "", Text = input.Text ?? "", Archived = input.Archived, Version = input.Version }, Quem(ctx));
            return Opcoes(w);
        });
        // A imagem do serviço: multipart com um arquivo (só imagem); "remove=true" tira a imagem.
        api.MapPost("/share/services/{id}/image", async (string id, HttpContext ctx, WorkspaceStore w, MediaStore media) =>
        {
            var actor = Quem(ctx); w.RequireManager(actor);
            if (ctx.Request.HasFormContentType && (await ctx.Request.ReadFormAsync(ctx.RequestAborted)) is { } form)
            {
                if (form["remove"] == "true") { w.ImagemDoServico(id, null, actor); return Opcoes(w); }
                var file = form.Files.SingleOrDefault() ?? throw new CrmException(400, "Selecione uma imagem.");
                await using var stream = file.OpenReadStream();
                var a = await media.Save(ConversaDosServicos, actor, file.FileName, stream, ctx.RequestAborted);
                if (a.Type != "IMAGE") throw new CrmException(400, "Use uma imagem JPG ou PNG.");
                w.ImagemDoServico(id, a.Id, actor);
                return Opcoes(w);
            }
            throw new CrmException(400, "Selecione uma imagem.");
        });
        api.MapGet("/share/services/{id}/image", (string id, WorkspaceStore w, MediaStore media) =>
        {
            var s = w.Servicos().FirstOrDefault(x => x.Id == id && x.ImageId is not null) ?? throw new CrmException(404, "Serviço sem imagem.");
            var a = media.Get(s.ImageId!);
            return Results.File(media.FilePath(a.Id), a.Mime, a.Name);
        });

        // Envia um dos três pela conversa, como resposta da pessoa (Reserve/Complete: janela, idempotência, trilha).
        api.MapPost("/conversations/{id}/share", async (string id, AppShare input, HttpContext ctx, Store store, WorkspaceStore w, MediaStore media, IMessageSender sender, Settings settings) =>
        {
            var actor = Quem(ctx); var c = store.Get(id);
            if (SmsChannel.Is(c)) throw new CrmException(400, "Endereço, contato e serviço só vão pelo WhatsApp.");
            if (settings.SendRestriction(c.Contact, c.Sender) is { } restricao) throw new CrmException(409, restricao);
            var anterior = c.Messages.FirstOrDefault(m => m.Direction == "out" && m.Id == input.Id);
            var preparada = anterior ?? input.Kind switch
            {
                "location" => w.Local() is { } l
                    ? new Message { Type = "LOCATION", Text = "📍 " + l.Name + " — " + l.Address, Location = new(l.Latitude, l.Longitude, l.Name, l.Address) }
                    : throw new CrmException(409, "O endereço da clínica ainda não foi configurado (Configurações)."),
                "contact" => w.Contatos().FirstOrDefault(x => x.Id == input.ItemId && !x.Archived) is { } k
                    ? new Message { Type = "CONTACTS", Text = "👤 " + k.Name + (k.Role.Length > 0 ? " — " + k.Role : ""), SharedContact = new(k.Name, k.Phone, k.Role) }
                    : throw new CrmException(404, "Contato não encontrado."),
                "service" => w.Servicos().FirstOrDefault(x => x.Id == input.ItemId && !x.Archived) is { } s
                    ? s.ImageId is { } img
                        ? new Message { Type = "IMAGE", Text = "*" + s.Title + "*\n" + s.Text, AttachmentId = img, FileName = media.Get(img).Name, MediaUrl = settings.Demo ? null : media.DeliveryUrl(img) }
                        : new Message { Type = "TEXT", Text = "*" + s.Title + "*\n" + s.Text }
                    : throw new CrmException(404, "Serviço não encontrado."),
                _ => throw new CrmException(400, "Escolha endereço, contato ou serviço."),
            };
            var reply = new Reply(input.Version, input.Id ?? "", preparada.Text, preparada.AttachmentId);
            var reserva = store.Reserve(id, actor, reply, anterior ?? preparada);
            if (reserva.Created) store.Complete(id, reply.Id, await sender.Send(reserva.Conversation, reserva.Message));
            return store.Get(id);
        });

        // "Enviar mais tarde".
        api.MapPost("/conversations/{id}/scheduled", (string id, AppSchedule input, HttpContext ctx, Store store) =>
            store.Agendar(id, Quem(ctx), new EnvioAgendado
            {
                Id = input.Id ?? "", Text = input.Text ?? "", At = input.At, AttachmentId = input.AttachmentId,
                Template = input.Template is { } t ? new TemplateSelection(t.Name, t.Language, t.Parameters, t.ButtonPayloads) : null,
            }, DateTimeOffset.UtcNow));
        api.MapPost("/conversations/{id}/scheduled/{scheduleId}/cancel", (string id, string scheduleId, HttpContext ctx, Store store, WorkspaceStore w) =>
            store.CancelarAgendamento(id, Quem(ctx), scheduleId, w.Manager(Quem(ctx))));
    }
}

/// <summary>
/// Envia as mensagens agendadas que venceram, a cada 30 s. Cada uma sai como RESPOSTA de quem agendou, pelo mesmo caminho do
/// botão Enviar (RichMessaging.Prepare → Store.Reserve → IMessageSender → Store.Complete): a regra da janela, do modelo e do
/// anexo é a mesma, e a recusa vira "falhou" com a frase na conversa (a pessoa vê e decide).
/// </summary>
public sealed class EnviosAgendadosWorker(Store store, IMessageSender sender, RichMessaging rich, MediaStore media, ILogger<EnviosAgendadosWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try { await EnviarVencidosAsync(DateTimeOffset.UtcNow, ct); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { log.LogWarning("Envio agendado: volta interrompida ({Tipo}).", e.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    public async Task<int> EnviarVencidosAsync(DateTimeOffset agora, CancellationToken ct = default)
    {
        var enviados = 0;
        foreach (var s in store.PegarVencidos(agora))
        {
            try
            {
                var c = store.Get(s.ConversationId);
                var template = s.Template is { } t ? new TemplateSelection(t.Name, t.Language, t.Parameters) : null;
                var reply = new Reply(c.Version, s.Id, s.Text, s.AttachmentId, template);
                var preparada = await rich.Prepare(c, s.AgentId, reply, media);
                var reserva = store.Reserve(s.ConversationId, s.AgentId, reply, preparada);
                SendResult r;
                // Sem resposta do provedor, a mensagem pode ter saído: fica "sem confirmação" (ConfirmacaoDoEnvio), e não presa em "enviando".
                try { r = reserva.Created ? await sender.Send(reserva.Conversation, reserva.Message, ct) : new SendResult(reserva.Message.Status); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { r = new("uncertain", "O provedor não confirmou o envio a tempo."); }
                if (reserva.Created) store.Complete(s.ConversationId, s.Id, r);
                store.FecharAgendamento(s.ConversationId, s.Id, s.Id, r.Status == "failed" ? r.Error ?? "o provedor recusou" : null);
                enviados++;
            }
            catch (CrmException e) { store.FecharAgendamento(s.ConversationId, s.Id, null, e.Message); }
        }
        return enviados;
    }
}
