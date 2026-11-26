using Clinica.Crm.Contracts;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

public interface IClinicConnector
{
    Task<BookingCatalog> BookingCatalog(BookingCatalogQuery input, CancellationToken ct) => Task.FromException<BookingCatalog>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    Task<BookingCalendar> BookingCalendar(BookingCalendarQuery input, CancellationToken ct) => Task.FromException<BookingCalendar>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    Task<BookingSlots> BookingSlots(BookingQuery input, CancellationToken ct) => Task.FromException<BookingSlots>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    Task<BookingReservation> BookingHold(BookingHold input, CancellationToken ct) => Task.FromException<BookingReservation>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    Task<BookingReservation> BookingStatus(BookingAction input, CancellationToken ct) => Task.FromException<BookingReservation>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    Task<BookingReservation> BookingConfirm(BookingAction input, CancellationToken ct) => Task.FromException<BookingReservation>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    Task<BookingReservation> BookingRelease(BookingAction input, CancellationToken ct) => Task.FromException<BookingReservation>(new CrmException(409, "Atualize a ponte para novos agendamentos."));
    // Reserva de horário SEM FICHA (nov/2026): o horário fica ocupado no Clinica sem criar paciente.
    Task<ClinicReservation[]> Reservations(ClinicReservationQuery input, CancellationToken ct) => Task.FromException<ClinicReservation[]>(new CrmException(409, "Atualize a ponte para reservar horário sem ficha."));
    Task<ClinicReservation> Reserve(ClinicReservationRequest input, CancellationToken ct) => Task.FromException<ClinicReservation>(new CrmException(409, "Atualize a ponte para reservar horário sem ficha."));
    Task<ClinicReservation> CancelReservation(ClinicReservationCancel input, CancellationToken ct) => Task.FromException<ClinicReservation>(new CrmException(409, "Atualize a ponte para reservar horário sem ficha."));
    Task<ClinicReservation> RescheduleReservation(ClinicReservationReschedule input, CancellationToken ct) => Task.FromException<ClinicReservation>(new CrmException(409, "Atualize a ponte para reservar horário sem ficha."));
    bool Configured { get; }
    Task<ClinicSnapshot> Snapshot(CancellationToken ct);
    Task<ClinicDispatch[]> Dispatches(string consumer, CancellationToken ct) => Task.FromException<ClinicDispatch[]>(new CrmException(409, "Atualize a ponte para envios clínicos."));
    Task<ClinicDispatch> ClaimDispatch(string id, string consumer, CancellationToken ct) => Task.FromException<ClinicDispatch>(new CrmException(409, "Atualize a ponte para envios clínicos."));
    Task<ClinicDispatchPermit> SubmitDispatch(string id, string consumer, CancellationToken ct) => Task.FromException<ClinicDispatchPermit>(new CrmException(409, "Atualize a ponte para autorizar a submissão."));
    Task<ClinicDecisionResult> ReportDispatch(string id, ClinicDispatchReport report, CancellationToken ct) => Task.FromException<ClinicDecisionResult>(new CrmException(409, "Atualize a ponte para envios clínicos."));

    Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct);
    Task<ClinicSlots> Slots(ClinicSlotQuery input, CancellationToken ct) => Task.FromException<ClinicSlots>(new CrmException(409, "Atualize a integração para consultar vagas."));
    Task<ClinicRescheduleResult> Reschedule(ClinicReschedule input, CancellationToken ct) => Task.FromException<ClinicRescheduleResult>(new CrmException(409, "Atualize a integração para remarcar."));
    Task<ClinicCancelResult> Cancel(ClinicCancel input, CancellationToken ct) => Task.FromException<ClinicCancelResult>(new CrmException(409, "Atualize a ponte para cancelar pela equipe."));
    Task<RecallSnapshot> Recall(CancellationToken ct)=>Task.FromException<RecallSnapshot>(new CrmException(409,"Atualize a integração para consultar recall."));
    Task<RelationshipSnapshot> Relationship(CancellationToken ct)=>Task.FromException<RelationshipSnapshot>(new CrmException(409,"Atualize a ponte do Clinica para ver o relacionamento."));
    Task<ClinicDecisionResult> RecordRecall(RecallNotice notice,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a integração para registrar recall."));
    // Um PARAR só (fase 3 Recepção×CRM): o PARAR do CRM revoga a autorização de mensagens no Clinica.
    Task<ClinicDecisionResult> ConsentOptOut(ConsentOptOut input,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a ponte do Clinica para revogar a autorização de mensagens."));
    // Fase 2 (out/2026): a mensagem da equipe a um paciente identificado entra no Acompanhamento dele.
    Task<ClinicDecisionResult> RecordContact(ClinicContactNotice notice,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a ponte do Clinica para registrar o contato no acompanhamento."));
    // O acesso ao CRM é o do sistema (CRM_CLINIC_LOGIN=true): a equipe e a senha vêm da ponte.
    Task<ClinicTeamMember[]> Team(CancellationToken ct)=>Task.FromException<ClinicTeamMember[]>(new CrmException(409,"Atualize a ponte do Clinica para entrar com o login do sistema."));
    Task<ClinicLoginResult> Login(string login,string password,CancellationToken ct)=>Task.FromException<ClinicLoginResult>(new CrmException(409,"Atualize a ponte do Clinica para entrar com o login do sistema."));
    // Modo Recepção (out/2026): o bilhete de uso único que o app da Recepção emite; a ponte confere.
    Task<ClinicLoginResult> LoginTicket(string ticket,CancellationToken ct)=>Task.FromException<ClinicLoginResult>(new CrmException(409,"Atualize a ponte do Clinica para entrar pela Recepção."));
    // Quem é o paciente da conversa (out/2026): fichas candidatas pelo telefone e pelo nome/documento.
    Task<ClinicPatientCard[]> Patients(ClinicPatientLookup input,CancellationToken ct)=>Task.FromException<ClinicPatientCard[]>(new CrmException(409,"Atualize a ponte do Clinica para identificar o paciente."));
    // O dia do CRM para a direção (out/2026, caminho A): só contagens, gravadas no banco da clínica.
    Task<ClinicDecisionResult> SendDailySummary(CrmDailySummary summary,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a ponte do Clinica para receber o resumo diário."));
    // A equipe pergunta ao sistema pelo WhatsApp da clínica (out/2026, StaffWhatsApp).
    Task<StaffNumbers> StaffNumbers(CancellationToken ct)=>Task.FromException<StaffNumbers>(new CrmException(409,"Atualize a ponte do Clinica para o WhatsApp da equipe."));
    Task<StaffAnswer> StaffAsk(StaffAsk input,CancellationToken ct)=>Task.FromException<StaffAnswer>(new CrmException(409,"Atualize a ponte do Clinica para o WhatsApp da equipe."));
    Task<StaffNotice[]> StaffNotices(CancellationToken ct)=>Task.FromException<StaffNotice[]>(new CrmException(409,"Atualize a ponte do Clinica para o WhatsApp da equipe."));
    Task StaffNoticeAck(StaffNoticeAck input,CancellationToken ct)=>Task.FromException(new CrmException(409,"Atualize a ponte do Clinica para o WhatsApp da equipe."));
    // A remarcação pedida pelo paciente (PatientOffers): a fila de mensagens da clínica e o toque num horário.
    Task<PatientMessage[]> PatientMessages(CancellationToken ct)=>Task.FromException<PatientMessage[]>(new CrmException(409,"Atualize a ponte do Clinica para a remarcação pelo paciente."));
    Task PatientMessageAck(PatientMessageAck input,CancellationToken ct)=>Task.FromException(new CrmException(409,"Atualize a ponte do Clinica para a remarcação pelo paciente."));
    Task<PatientChoiceAnswer> PatientChoice(PatientChoice input,CancellationToken ct)=>Task.FromException<PatientChoiceAnswer>(new CrmException(409,"Atualize a ponte do Clinica para a remarcação pelo paciente."));
    // O @SemDor com IA nos apps (SemDorNosAppsWorker): a fila de perguntas do chat dos apps e os avisos para o sino da Recepção.
    Task<StaffQuestion[]> StaffQuestions(CancellationToken ct)=>Task.FromException<StaffQuestion[]>(new CrmException(409,"Atualize a ponte do Clinica para o @SemDor nos apps."));
    Task<ClinicDecisionResult> StaffRewrite(StaffRewrite input,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a ponte do Clinica para o @SemDor nos apps."));
    Task<ClinicDecisionResult> SemDorAlerts(SemDorAlerts input,CancellationToken ct)=>Task.FromException<ClinicDecisionResult>(new CrmException(409,"Atualize a ponte do Clinica para o @SemDor nos apps."));
}

/// <summary>A resposta da ponte à senha: o membro quando entrou; senão a frase e o código (401/403).</summary>
public sealed record ClinicLoginResult(ClinicTeamMember? Member, string? Error, int Status);
public sealed class ClinicConnector(IConfiguration configuration,HttpClient http) : IClinicConnector
{
    public Task<BookingCatalog> BookingCatalog(BookingCatalogQuery input, CancellationToken ct) => Send<BookingCatalog>("/crm/v1/booking/catalog", input, ct);
    public Task<ClinicPatientCard[]> Patients(ClinicPatientLookup input, CancellationToken ct) => Send<ClinicPatientCard[]>("/crm/v1/patients/lookup", input, ct);
    public Task<BookingCalendar> BookingCalendar(BookingCalendarQuery input, CancellationToken ct) => Send<BookingCalendar>("/crm/v1/booking/calendar", input, ct);
    public Task<BookingSlots> BookingSlots(BookingQuery input, CancellationToken ct) => Send<BookingSlots>("/crm/v1/booking/slots", input, ct);
    public Task<BookingReservation> BookingHold(BookingHold input, CancellationToken ct) => Send<BookingReservation>("/crm/v1/booking/hold", input, ct);
    public Task<BookingReservation> BookingStatus(BookingAction input, CancellationToken ct) => Send<BookingReservation>("/crm/v1/booking/status", input, ct);
    public Task<BookingReservation> BookingConfirm(BookingAction input, CancellationToken ct) => Send<BookingReservation>("/crm/v1/booking/confirm", input, ct);
    public Task<BookingReservation> BookingRelease(BookingAction input, CancellationToken ct) => Send<BookingReservation>("/crm/v1/booking/release", input, ct);
    public Task<ClinicReservation[]> Reservations(ClinicReservationQuery input, CancellationToken ct) => Send<ClinicReservation[]>("/crm/v1/reservations/list", input, ct);
    public Task<ClinicReservation> Reserve(ClinicReservationRequest input, CancellationToken ct) => Send<ClinicReservation>("/crm/v1/reservations", input, ct);
    public Task<ClinicReservation> CancelReservation(ClinicReservationCancel input, CancellationToken ct) => Send<ClinicReservation>("/crm/v1/reservations/cancel", input, ct);
    public Task<ClinicReservation> RescheduleReservation(ClinicReservationReschedule input, CancellationToken ct) => Send<ClinicReservation>("/crm/v1/reservations/reschedule", input, ct);
    public bool Configured => HasConfiguration(configuration);
    public static bool HasConfiguration(IConfiguration configuration) => Uri.TryCreate(configuration["CRM_CLINIC_URL"],UriKind.Absolute,out var u)
        && (u.Scheme=="https" || u.Scheme=="http" && (u.IsLoopback || PrivateHost(u.Host))) && u.UserInfo=="" && u.Query=="" && u.Fragment==""
        && (configuration["CRM_CLINIC_KEY"]?.Length??0)>=32;
    // A ponte mora noutra VPS, atrás de um túnel WireGuard (out/2026): o túnel cifra, e a ponte
    // não tem certificado próprio. Por isso http é aceito também para IP de REDE PRIVADA (o do
    // túnel) — nunca para nome de máquina nem IP público, onde ele iria aberto pela internet.
    public static bool PrivateHost(string host) {
        if (!System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return (b[0] & 0xFE) == 0xFC;
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and <= 127;
    }
    async Task<T> Send<T>(string path,object? body,CancellationToken ct)
    {
        if(!Configured)throw new CrmException(409,"A conexão com a agenda ainda não foi configurada.");
        using var req=new HttpRequestMessage(body is null?HttpMethod.Get:HttpMethod.Post,configuration["CRM_CLINIC_URL"]!.TrimEnd('/')+path);
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",configuration["CRM_CLINIC_KEY"]);
        if(body is not null)req.Content=JsonContent.Create(body);
        using var res=await http.SendAsync(req,ct);
        if((int)res.StatusCode==409)throw new CrmException(409,await ClinicReason(res,ct)??"A agenda mudou. A recepção precisa conferir este pedido.");
        if(!res.IsSuccessStatusCode)throw new CrmException(502,"Não foi possível consultar ou atualizar a agenda da clínica.");
        return await res.Content.ReadFromJsonAsync<T>(cancellationToken:ct)??throw new CrmException(502,"Resposta inválida da agenda.");
    }
    // A ponte diz POR QUE recusou ("a vaga deixou de estar disponível", "não habilitado"):
    // trocar a frase dela por uma genérica manda a secretária adivinhar o que fazer.
    static async Task<string?> ClinicReason(HttpResponseMessage res,CancellationToken ct){
        try{using var doc=System.Text.Json.JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("error",out var e)&&e.GetString() is {Length:>0 and <=300} m?m:null;}
        catch(System.Text.Json.JsonException){return null;}
    }
    public Task<ClinicTeamMember[]> Team(CancellationToken ct)=>Send<ClinicTeamMember[]>("/crm/team",null,ct);
    // A senha volta como RESULTADO, não como exceção: 401 e 403 são respostas normais da ponte
    // ("usuário ou senha inválidos", "travado por 5 min", "sem acesso ao CRM") e a frase dela é
    // o que a secretária precisa ler. Só a ponte fora do ar vira erro de conexão.
    public Task<ClinicLoginResult> Login(string login,string password,CancellationToken ct)=>Enter("/crm/login",new ClinicLogin(login,password),"Usuário ou senha inválidos.",ct);
    // O bilhete recusado (vencido, já usado, assinatura errada) também é RESULTADO: a tela mostra a
    // frase e oferece o login normal.
    public Task<ClinicLoginResult> LoginTicket(string ticket,CancellationToken ct)=>Enter("/crm/login/ticket",new ClinicTicketLogin(ticket),"Não foi possível entrar pela Recepção. Entre com seu usuário e senha.",ct);
    async Task<ClinicLoginResult> Enter<T>(string path,T body,string refused,CancellationToken ct)
    {
        if(!Configured)throw new CrmException(409,"A conexão com a agenda ainda não foi configurada.");
        using var req=new HttpRequestMessage(HttpMethod.Post,configuration["CRM_CLINIC_URL"]!.TrimEnd('/')+path);
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",configuration["CRM_CLINIC_KEY"]);
        req.Content=JsonContent.Create(body);
        using var res=await http.SendAsync(req,ct);
        var code=(int)res.StatusCode;
        if(code is 401 or 403)return new(null,await ClinicReason(res,ct)??refused,code);
        if(!res.IsSuccessStatusCode)throw new CrmException(502,"Não foi possível conferir o acesso com o sistema da clínica.");
        var member=await res.Content.ReadFromJsonAsync<ClinicTeamMember>(cancellationToken:ct);
        return member is {Login.Length:>0,Name.Length:>0}?new(member,null,200):throw new CrmException(502,"Resposta inválida do sistema da clínica.");
    }
    public Task<RecallSnapshot> Recall(CancellationToken ct)=>Send<RecallSnapshot>("/crm/recall",null,ct);
    public Task<RelationshipSnapshot> Relationship(CancellationToken ct)=>Send<RelationshipSnapshot>("/crm/relationship",null,ct);
    public Task<ClinicDecisionResult> RecordRecall(RecallNotice notice,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/recall/notice",notice,ct);
    public Task<ClinicDecisionResult> ConsentOptOut(ConsentOptOut input,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/v1/consent/optout",input,ct);
    public Task<ClinicDecisionResult> RecordContact(ClinicContactNotice notice,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/relationship/contact",notice,ct);
    public Task<ClinicDecisionResult> SendDailySummary(CrmDailySummary summary,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/v1/summary/daily",summary,ct);
    public Task<StaffNumbers> StaffNumbers(CancellationToken ct)=>Send<StaffNumbers>("/crm/v1/staff/numbers",null,ct);
    public Task<StaffAnswer> StaffAsk(StaffAsk input,CancellationToken ct)=>Send<StaffAnswer>("/crm/v1/staff/ask",input,ct);
    public Task<StaffNotice[]> StaffNotices(CancellationToken ct)=>Send<StaffNotice[]>("/crm/v1/staff/notices",null,ct);
    public Task StaffNoticeAck(StaffNoticeAck input,CancellationToken ct)=>Send<System.Text.Json.JsonElement>("/crm/v1/staff/notices/ack",input,ct);
    public Task<PatientMessage[]> PatientMessages(CancellationToken ct)=>Send<PatientMessage[]>("/crm/v1/patient/messages",null,ct);
    public Task PatientMessageAck(PatientMessageAck input,CancellationToken ct)=>Send<System.Text.Json.JsonElement>("/crm/v1/patient/messages/ack",input,ct);
    public Task<PatientChoiceAnswer> PatientChoice(PatientChoice input,CancellationToken ct)=>Send<PatientChoiceAnswer>("/crm/v1/patient/choice",input,ct);
    public Task<StaffQuestion[]> StaffQuestions(CancellationToken ct)=>Send<StaffQuestion[]>("/crm/v1/staff/questions",null,ct);
    public Task<ClinicDecisionResult> StaffRewrite(StaffRewrite input,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/v1/staff/questions/answer",input,ct);
    public Task<ClinicDecisionResult> SemDorAlerts(SemDorAlerts input,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/v1/semdor/alerts",input,ct);
    public Task<ClinicDispatch[]> Dispatches(string consumer, CancellationToken ct) => Send<ClinicDispatch[]>("/crm/v1/dispatches?consumer=" + Uri.EscapeDataString(consumer), null, ct);
    public Task<ClinicDispatch> ClaimDispatch(string id, string consumer, CancellationToken ct) => Send<ClinicDispatch>("/crm/v1/dispatches/" + Uri.EscapeDataString(id) + "/claim", new ClinicDispatchClaim(consumer, 2), ct);
    public Task<ClinicDispatchPermit> SubmitDispatch(string id, string consumer, CancellationToken ct) => Send<ClinicDispatchPermit>("/crm/v1/dispatches/" + Uri.EscapeDataString(id) + "/submit", new ClinicDispatchClaim(consumer, 2), ct);
    public Task<ClinicDecisionResult> ReportDispatch(string id, ClinicDispatchReport report, CancellationToken ct) => Send<ClinicDecisionResult>("/crm/v1/dispatches/" + Uri.EscapeDataString(id) + "/report", report, ct);
    public Task<ClinicSnapshot> Snapshot(CancellationToken ct)=>Send<ClinicSnapshot>("/crm/snapshot",null,ct);
    public Task<ClinicDecisionResult> Decide(ClinicDecision command,CancellationToken ct)=>Send<ClinicDecisionResult>("/crm/decision",command,ct);
    public Task<ClinicSlots> Slots(ClinicSlotQuery input, CancellationToken ct) => Send<ClinicSlots>("/crm/v1/appointments/slots", input, ct);
    public Task<ClinicRescheduleResult> Reschedule(ClinicReschedule input, CancellationToken ct) => Send<ClinicRescheduleResult>("/crm/v1/appointments/reschedule", input, ct);
    public Task<ClinicCancelResult> Cancel(ClinicCancel input, CancellationToken ct) => Send<ClinicCancelResult>("/crm/v1/appointments/cancel", input, ct);
}

public sealed class ClinicFlowWorker(Store store,IClinicConnector clinic,IMessageSender sender,RichMessaging rich,ILogger<ClinicFlowWorker> logger, OperationPulse? pulse = null, IConfiguration? configuration = null, ISemDorIA? ia = null) : BackgroundService
{
    public DateTimeOffset? LastSync {get;private set;}
    public string ConnectionStatus {get;private set;}="Aguardando conexão com a agenda";
    DateTimeOffset? lastRecallAttempt;
    public DateTimeOffset? LastRecallSync {get;private set;}
    public string RecallStatus {get;private set;}="Aguardando sincronização do recall";
    public async Task SyncRecall(CancellationToken ct) { lastRecallAttempt=DateTimeOffset.UtcNow;var snapshot=await clinic.Recall(ct);store.SyncRecall(snapshot);LastRecallSync=DateTimeOffset.UtcNow;RecallStatus="Recall sincronizado com a clínica"; }
    readonly SemaphoreSlim gate=new(1,1);
    public async Task Sync(CancellationToken ct)
    {
        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);LastSync=DateTimeOffset.UtcNow;ConnectionStatus="Agenda sincronizada";
    }
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try {
            store.RecoverFlowJobs();
            while(!ct.IsCancellationRequested) {
                try {await (pulse is null ? Tick(ct, false) : pulse.Observe(WorkerRoutine.Clinic, () => Tick(ct, false), ct));}
                catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                catch(Exception){ConnectionStatus="Falha na conexão; verifique a agenda antes de agir";logger.LogWarning("Rotina da agenda interrompida; dados e credenciais omitidos.");}
                try {await Task.Delay(TimeSpan.FromSeconds(15),ct);}catch(OperationCanceledException){break;}
            }
        } finally { pulse?.Stop(WorkerRoutine.Clinic); }
    }
    public async Task Tick(CancellationToken ct, bool includeReception = true)
    {
        if(!await gate.WaitAsync(0,ct))return;
        try
        {
            if(clinic.Configured && (LastSync is null||DateTimeOffset.UtcNow-LastSync>TimeSpan.FromMinutes(1)))
                try {await Sync(ct);} catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){ConnectionStatus="Agenda indisponível; lembretes aguardam sincronização";}
            if(clinic.Configured && (lastRecallAttempt is null||DateTimeOffset.UtcNow-lastRecallAttempt>TimeSpan.FromMinutes(2)))
                try {await SyncRecall(ct);}catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){RecallStatus="Recall indisponível; envios aguardam sincronização";}
            // Recover missing clinic acknowledgements from persisted successful sends or delivery receipts.
            // This only registers history; it never re-submits a WhatsApp message.
            foreach(var sent in store.Jobs().Where(j=>j.Kind is "recall" or "reminder" && j.State is "accepted" or "delivered" or "seen" or "simulated"))
                if(sent.Kind=="recall")store.PlanRecallNotice(sent);else store.PlanSentNotice(sent);
            // Vale também para quem foi avisado pelo balcão (o SMS da véspera do Clinica saiu na fase 3).
            store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow);
            // CENTRALIZAR os contatos no Clínico é uma decisão SEPARADA de ligar a fila de envios
            // (out/2026): ligar CRM_CLINICAL_DISPATCH_ENABLED para mandar documentos não pode
            // calar o lembrete das 06:00 nem a mensagem de marcação. Só com
            // CRM_CLINICAL_CENTRALIZED_CONTACTS=true o CRM deixa de planejar lembrete e recall
            // e bloqueia os que estavam na fila — aí quem pede é o Clínico. Padrão: desligado.
            var clinicalDispatch = configuration?["CRM_CLINICAL_CENTRALIZED_CONTACTS"] == "true";
            if (!clinicalDispatch) {
                store.PlanReminders(DateTimeOffset.UtcNow);
                store.PlanRecall(DateTimeOffset.UtcNow);
            }
            // A remarcação pedida pelo paciente (PatientOffers): o que a recepção ofereceu ou confirmou no
            // Clinica entra na fila de envios daqui; o que não pode sair volta já com o motivo.
            var patientOffers=configuration?[PatientOffers.ChaveDeLigar]=="true"&&clinic.Configured;
            if(patientOffers)
                try {foreach(var m in await clinic.PatientMessages(ct))if(store.PlanPatientMessage(m) is {} motivo)await clinic.PatientMessageAck(new(m.Id,false,motivo),ct);}
                catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){logger.LogWarning("Fila de remarcação do paciente indisponível nesta rodada.");}
            foreach(var pending in store.Jobs().Where(j=>j.State=="queued" && (includeReception || !ReceptionFlowWorker.Handles(j.Kind))).OrderBy(j=>j.At).Take(50))
            {
                if (clinicalDispatch && pending.Kind is "reminder" or "recall") {
                    store.FinishJob(pending.Id, "blocked", "Contatos centralizados na fila do Clínico. Solicite o envio na origem."); continue;
                }
                var job=store.TakeFlowJob(pending.Id);if(job is null)continue;
                try
                {
                    if(job.Kind=="recall-notice") {
                        await clinic.RecordRecall(job.RecallNotice!,ct);store.FinishJob(job.Id,"done","Envio de recall registrado no sistema da clínica");LastRecallSync=null;continue;
                    }
                    // Um PARAR só: a autorização de mensagens cai também no Clinica. Sem ponte, não há o que revogar lá.
                    if(job.Kind=="consent-optout") {
                        if(!clinic.Configured){store.FinishJob(job.Id,"skipped","Sem ponte com a clínica: o PARAR vale só no CRM");continue;}
                        var revogado=await clinic.ConsentOptOut(job.ConsentOptOut!,ct);store.FinishJob(job.Id,"done",revogado.Description);LastRecallSync=null;continue;
                    }
                    // O contato da equipe no Acompanhamento (fase 2): só registro, nenhuma mensagem. Ponte fora
                    // do ar volta para a fila (o CommandId torna a repetição inofensiva).
                    if(job.Kind=="contact-notice") {
                        try {await clinic.RecordContact(job.ContactNotice!,ct);store.FinishJob(job.Id,"done","Contato registrado no acompanhamento da clínica");}
                        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested){store.FinishJob(job.Id,"queued","Ponte indisponível; o registro tenta de novo na próxima rodada");}
                        continue;
                    }
                    // O texto livre depois do lembrete (@SemDor fase 2): a IA lê; o resultado vira o pedido de
                    // remarcação ou segue para a recepção (FreeTextRead). Sem IA, segue para a recepção.
                    if(job.Kind=="ai-intent")
                    {
                        var leitura=ia is {Ligada:true}&&job.Appointment is {} sessao?await ia.LerPacienteAsync(job.Text,sessao.StartsAt,ct):null;
                        store.FreeTextRead(job,leitura);continue;
                    }
                    if(job.Kind=="offer-choice")
                    {
                        if(!clinic.Configured)throw new CrmException(409,"Conecte a agenda para registrar a escolha do paciente.");
                        var conversa=store.Get(job.ConversationId);
                        store.PatientChoiceApplied(job,await clinic.PatientChoice(new(conversa.Contact,job.Text,job.PatientMessageId),ct));continue;
                    }
                    if(job.Kind is "decision" or "notice")
                    {
                        if(!clinic.Configured)throw new CrmException(409,"Conecte a agenda para processar a resposta do paciente.");
                        var result=await clinic.Decide(job.Decision!,ct);
                        if(job.Kind=="decision")store.DecisionApplied(job,result);else store.FinishJob(job.Id,"done","Envio registrado na confirmação da clínica");
                        LastSync=null;continue;
                    }
                    Message message=new(){Text=job.Text,Interactive=job.Interactive,Type=job.Interactive is null?"TEXT":"INTERACTIVE"};
                    if(job.Kind=="recall") {
                        await SyncRecall(ct);
                        var config=store.RecallConfig();var c=store.Get(job.ConversationId);
                        var name=job.Recall!.Name.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"Olá";
                        if(name.Length>100||name.Contains('\n')||name.Contains('\r'))throw new CrmException(409,"Nome inválido para o modelo.");
                        if(SmsChannel.Is(c)) {
                            if(!config.SmsText.Contains("PARAR",StringComparison.OrdinalIgnoreCase))throw new CrmException(409,"O SMS de recall precisa informar a opção PARAR.");
                            message=new(){Text=config.SmsText.Replace("{nome}",name)};
                        } else {
                        WhatsAppTemplate? template=null;
                        try{template=(await rich.Templates(c.Sender)).FirstOrDefault(t=>t.Name==config.TemplateName&&t.Language==config.TemplateLanguage&&t.Supported&&t.Parameters==1&&t.Buttons.Length==0);}
                        catch(CrmException) when(config.Channel=="whatsapp-sms"){}
                        if((template is null||!template.Text.Contains("PARAR",StringComparison.OrdinalIgnoreCase))&&store.PlanRecallSmsFallback(job,"modelo indisponível")) {store.FinishJob(job.Id,"skipped","Modelo do WhatsApp indisponível; convite reprogramado por SMS");continue;}
                        if(template is null)throw new CrmException(409,"Recall exige modelo aprovado com um parâmetro: primeiro nome. Inclua a opção PARAR no texto aprovado.");
                        if(!template.Text.Contains("PARAR",StringComparison.OrdinalIgnoreCase))throw new CrmException(409,"O modelo de recall precisa informar a opção PARAR.");
                        message=new(){Type="TEMPLATE",Template=new(template.Name,template.Language,[name]),Text=template.Text.Replace("{{1}}",name)};
                        }
                    }
                    if(job.Kind=="reminder")
                    {
                        // Re-read the source before sending: moved/cancelled appointments invalidate the old reminder.
                        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);
                        var ap=snapshot.Appointments.Concat(snapshot.Reservations??[]).FirstOrDefault(a=>a.Id==job.Appointment!.Id);
                        if(!Store.LembreteAindaVale(ap,job.Appointment!,DateTimeOffset.UtcNow))
                        {store.FinishJob(job.Id,"skipped","Horário alterado, já respondido ou cancelado na clínica");continue;}
                        var config=store.FlowConfig();var c=store.Get(job.ConversationId);
                        var template=(await rich.Templates(c.Sender)).FirstOrDefault(t=>t.Name==config.TemplateName&&t.Language==config.TemplateLanguage&&t.Supported&&(t.Parameters==3||t.Parameters==2&&t.Buttons.SequenceEqual(new[]{"Confirmar","Remarcar","Cancelar"},StringComparer.OrdinalIgnoreCase)));
                        if(template is null)throw new CrmException(409,"Use um modelo aprovado: nome e horário com os três botões; ou nome, horário e instruções no modelo por texto.");
                        if(template.Buttons.Length>0&&!template.Buttons.SequenceEqual(new[]{"Confirmar","Remarcar","Cancelar"},StringComparer.OrdinalIgnoreCase))throw new CrmException(409,"Use os botões Confirmar, Remarcar e Cancelar, nessa ordem.");
                        // The full instructions occupy the last placeholder; numeric menu choices never cancel appointments.
                        var local=TimeZoneInfo.ConvertTime(ap.StartsAt,TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
                        string[] values=[ap.Name.Split(' ')[0],local.ToString("dd/MM/yyyy 'às' HH:mm"),$"Responda CONFIRMAR {job.Token}, REMARCAR {job.Token} ou CANCELAR {job.Token}. Remarcações serão atendidas pela equipe."];
                        if(template.Parameters==2)values=values[..2];
                        if(values.Any(v=>v.Length>500||v.Contains('\n')||v.Contains('\r')))throw new CrmException(409,"Confira os dados do agendamento antes de enviar o lembrete.");
                        message=new(){Type="TEMPLATE",Template=new(template.Name,template.Language,values,template.Buttons.Length==0?null:[$"CONFIRMAR {job.Token}",$"REMARCAR {job.Token}",$"CANCELAR {job.Token}"]),Text=Regex.Replace(template.Text,@"\{\{(\d+)\}\}",m=>values[int.Parse(m.Groups[1].Value)-1])};
                    }
                    if(job.Kind=="booked")
                    {
                        // Relê a agenda antes de enviar: horário cancelado no meio do caminho não recebe "foi agendada".
                        var snapshot=await clinic.Snapshot(ct);store.SyncClinic(snapshot);
                        var ap=snapshot.Appointments.FirstOrDefault(a=>a.Id==job.Appointment!.Id);
                        if(ap is null||ap.Status!="scheduled"||ap.StartsAt<=DateTimeOffset.UtcNow)
                        {store.FinishJob(job.Id,"skipped","Horário cancelado ou já passou antes do envio");continue;}
                        var config=store.FlowConfig();var c=store.Get(job.ConversationId);
                        var template=(await rich.Templates(c.Sender)).FirstOrDefault(t=>t.Name==config.BookingTemplateName&&t.Language==config.TemplateLanguage&&t.Supported&&t.Parameters==2&&t.Buttons.Length==0);
                        if(template is null)throw new CrmException(409,"Use um modelo aprovado de texto, sem botões, com 2 campos: nome e data/hora.");
                        var local=TimeZoneInfo.ConvertTime(ap.StartsAt,TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
                        string[] values=[ap.Name.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"Olá",local.ToString("dd/MM/yyyy 'às' HH:mm")];
                        if(values.Any(v=>v.Length>500||v.Contains('\n')||v.Contains('\r')))throw new CrmException(409,"Confira os dados do agendamento antes de enviar.");
                        message=new(){Type="TEMPLATE",Template=new(template.Name,template.Language,values),Text=Regex.Replace(template.Text,@"\{\{(\d+)\}\}",m=>values[int.Parse(m.Groups[1].Value)-1])};
                    }
                    var reservation=store.ReserveFlowMessage(job,message);var resultSend=await sender.Send(reservation.Conversation,reservation.Message);
                    store.Complete(job.ConversationId,job.MessageId,resultSend);store.FinishJob(job.Id,resultSend.Status,resultSend.Error??"Mensagem "+resultSend.Status);
                    if(job.Kind=="ai-reply"&&resultSend.Status is "failed" or "uncertain")store.AiDeliveryFailed(job);
                    if(job.Kind=="reminder"&&resultSend.Status is "accepted" or "delivered" or "seen" or "simulated")store.PlanSentNotice(job);
                    if(job.Kind=="recall"&&resultSend.Status is "accepted" or "delivered" or "seen" or "simulated")store.PlanRecallNotice(job);
                    if(job.Kind=="recall"&&resultSend.Status=="failed")store.PlanRecallSmsFallback(job,resultSend.Error??"recusado");
                }
                catch(CrmException ex){store.FinishJob(job.Id,"blocked",ex.Message);if(job.Kind=="ai-reply")store.AiDeliveryFailed(job);}
                catch(Exception)
                {store.FinishJob(job.Id,"uncertain","Resultado não confirmado. Confira a agenda e o envio no provedor antes de reenviar.");if(job.Kind=="ai-reply")store.AiDeliveryFailed(job);}
            }
            // A clínica sabe o que aconteceu com cada mensagem que pediu: chegou, ou por que não.
            if(patientOffers)
                foreach(var feito in store.Jobs().Where(j=>PatientOffers.Envio(j.Kind)&&!j.ClinicAcked&&PatientOffers.Final(j.State)))
                    try {await clinic.PatientMessageAck(new(feito.PatientMessageId,PatientOffers.Entregue(feito.State),PatientOffers.Entregue(feito.State)?null:feito.Description),ct);store.PatientMessageAcked(feito.Id);}
                    catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or CrmException){break;}
        }
        finally{gate.Release();}
    }
}
