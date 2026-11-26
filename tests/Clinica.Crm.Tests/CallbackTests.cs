using Clinica.Crm;
using Clinica.Crm.Contracts;
using Xunit;

namespace Clinica.Crm.Tests;

public sealed class CallbackTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "crm-callback-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    const string Phone = "5511987650002";
    public CallbackTests()
    {
        Directory.CreateDirectory(dir);
        settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"), Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")], Sms = new("demo", "SemDor") };
        store = new(settings); workspace = new(settings);
    }
    void Incoming(string text, string sender = "sender", string id = "") =>
        store.Receive([new(id.Length > 0 ? id : Guid.NewGuid().ToString(), sender, Phone, "Joana", text, "TEXT", DateTimeOffset.UtcNow)]);

    [Theory]
    [InlineData("LIGAR", true)] [InlineData("Me liga por favor", true)] [InlineData("pode me ligar?", true)] [InlineData("Retorno", true)]
    [InlineData("Poderiam me retornar amanhã", true)] [InlineData("não precisa me ligar", false)] [InlineData("liguei ontem e ninguém atendeu", false)]
    [InlineData("Quero agendar", false)]
    public void RecognizesExplicitCallbackRequests(string text, bool expected) => Assert.Equal(expected, Store.RequestsCallback(text));

    [Fact] public void PatientAskingForACallOpensOneRequestPerPhoneInAnyChannel()
    {
        Incoming("me liga por favor");
        var item = Assert.Single(store.Callbacks());
        Assert.Equal("whatsapp", item.Origin); Assert.Equal(Phone, item.Phone); Assert.Equal("open", item.State); Assert.NotNull(item.ConversationId);
        Assert.Single(store.Jobs(), j => j.Kind == "ack");
        Assert.Equal("waiting-human", store.Get(item.ConversationId!).AttendanceMode);
        Incoming("LIGAR", SmsChannel.Sender);
        item = Assert.Single(store.Callbacks());
        Assert.Equal(2, item.Requests);
        Assert.Single(store.Jobs(), j => j.Kind == "ack"); // asking again does not pay another SMS
    }
    [Fact] public void SmsWithoutNameIsNamedByTheClinicAgendaUnlessThePhoneIsShared()
    {
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(1, 9, "Carla Souza", Phone, DateTimeOffset.UtcNow.AddDays(2), "acup", "Acupuntura", "Dra. Ana", "scheduled", "r", "pending")]));
        store.Receive([new("sms:1", SmsChannel.Sender, Phone, Phone, "pode me ligar?", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal("Carla Souza", Assert.Single(store.Callbacks()).Name);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(1, 9, "Carla Souza", "5511987650009", DateTimeOffset.UtcNow.AddDays(2), "a", "A", "", "scheduled", "r", "pending"),
            new(2, 10, "Pedro Souza", "5511987650009", DateTimeOffset.UtcNow.AddDays(3), "a", "A", "", "scheduled", "r", "pending")]));
        store.Receive([new("sms:2", SmsChannel.Sender, "5511987650009", "5511987650009", "Oi", "TEXT", DateTimeOffset.UtcNow)]);
        Assert.Equal("5511987650009", store.List().Single(c => c.Contact == "5511987650009").Name);
    }
    [Fact] public void AMenuOptionWithTheSameWordIsStillAMenuAnswer()
    {
        var c = store.Start("ana", new("sender", Phone, "Joana"));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var menu = new PendingMenu(DateTimeOffset.UtcNow, [new("1", "Retorno", "Agendamento", null, "")], "job-x");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + settings.Database))
        {
            db.Open(); c.Menu = menu; using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE conversations SET data=$d WHERE id=$id"; cmd.Parameters.AddWithValue("$d", System.Text.Json.JsonSerializer.Serialize(c)); cmd.Parameters.AddWithValue("$id", c.Id); cmd.ExecuteNonQuery();
        }
        Incoming("Retorno");
        Assert.Empty(store.Callbacks());
        Incoming("me liga por favor");
        Assert.Single(store.Callbacks());
    }
    [Fact] public void CallWindowSkipsNightsAndWeekends()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        DateTimeOffset Local(int y, int m, int d, int h) => new(new DateTime(y, m, d, h, 0, 0), zone.GetUtcOffset(new DateTime(y, m, d, h, 0, 0)));
        var saturday = Store.NextCallWindow(Local(2026, 10, 17, 10));
        Assert.Equal(new DateTime(2026, 10, 19, 8, 0, 0), TimeZoneInfo.ConvertTime(saturday, zone).DateTime);
        var night = Store.NextCallWindow(Local(2026, 10, 14, 20));
        Assert.Equal(new DateTime(2026, 10, 15, 8, 0, 0), TimeZoneInfo.ConvertTime(night, zone).DateTime);
        var afternoon = Store.NextCallWindow(Local(2026, 10, 14, 9), "afternoon");
        Assert.Equal(13, TimeZoneInfo.ConvertTime(afternoon, zone).Hour);
        var inside = Local(2026, 10, 14, 10);
        Assert.Equal(inside, Store.NextCallWindow(inside));
    }
    [Fact] public void AttemptsRescheduleAndOutcomeClosesWithHistory()
    {
        var item = store.CreateCallback("ana", new("Joana", "(11) 98765-0002", "Quer saber do BSV", "telefone", "Outubro rosa", null, null, null, null));
        Assert.Equal(Phone, item.Phone); Assert.Equal("ana", item.AgentId);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.CloseCallback(item.Id, "ana", new(item.Version, "unreachable", null))).Status);
        var before = item.DueAt;
        item = store.RecordAttempt(item.Id, "ana", new(item.Version, "no-answer", "Chamou e caiu"));
        Assert.True(item.DueAt > before.AddMinutes(90) || item.DueAt > DateTimeOffset.UtcNow.AddMinutes(110));
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.RecordAttempt(item.Id, "ana", new(item.Version - 1, "answered", null))).Status);
        item = store.RecordAttempt(item.Id, "ana", new(item.Version, "answered", null));
        item = store.CloseCallback(item.Id, "ana", new(item.Version, "scheduled", "Marcou quinta 14h"));
        Assert.Equal("done", item.State); Assert.Equal("scheduled", item.Outcome);
        Assert.Contains(item.Audit, a => a.Action.Contains("agendou"));
        item = store.ReopenCallback(item.Id, "ana", item.Version);
        Assert.Equal("open", item.State);
    }
    [Fact] public void OnlyManagersAssignToSomeoneElse()
    {
        var item = store.CreateCallback("bia", new("Joana", Phone, null, null, null, null, null, null, null));
        Assert.Equal(403, Assert.Throws<CrmException>(() => store.AssignCallback(item.Id, "bia", new(item.Version, "ana"), manager: false)).Status);
        item = store.AssignCallback(item.Id, "ana", new(item.Version, "ana"), manager: true);
        Assert.Equal("ana", item.AgentId);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.AssignCallback(item.Id, "bia", new(item.Version, null), manager: false)).Status);
    }
    [Fact] public void LeadFormCreatesContactAndCallbackAndMergesRepeats()
    {
        var first = store.CaptureLead(new("Paula", "11987650002", "Dor lombar", "Google outubro", "Site", true, "morning"));
        Assert.Equal("site", first.Origin); Assert.True(first.MarketingConsent); Assert.Equal("Google outubro", first.Campaign);
        var card = workspace.List<ContactCard>("contact").Single();
        Assert.Contains("lead", card.Tags); Assert.Equal("Site", card.Source); Assert.Equal(Phone, card.Phone);
        var again = store.CaptureLead(new("Paula", "+55 11 98765-0002", "Quer horário à tarde", null, null, null, null));
        Assert.Equal(first.Id, again.Id); Assert.Equal(2, again.Requests); Assert.Contains("tarde", again.Reason);
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.CaptureLead(new("", "11", null, null, null, null, null))).Status);
    }
    [Fact] public void SummaryShowsConversionByOriginAndWhatTheAgendaConfirms()
    {
        var a = store.CaptureLead(new("Paula", Phone, null, "Instagram", "Instagram", false, null));
        a = store.RecordAttempt(a.Id, "ana", new(a.Version, "answered", null));
        store.CloseCallback(a.Id, "ana", new(a.Version, "scheduled", null));
        var b = store.CreateCallback("ana", new("Rui", "5511987650003", null, "telefone", null, null, null, null, null));
        store.RecordAttempt(b.Id, "ana", new(b.Version, "no-answer", null));
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(1, 9, "Paula", Phone, DateTimeOffset.UtcNow.AddDays(3), "acup", "Acupuntura", "Dra. Ana", "scheduled", "r", "pending")]));
        var s = store.CallbackSummary(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMinutes(1), DateTimeOffset.UtcNow);
        Assert.Equal(2, s.Created); Assert.Equal(1, s.Reached); Assert.Equal(1, s.Scheduled); Assert.Equal(1, s.OnAgenda); Assert.Equal(1, s.Open);
        Assert.Equal(100, s.ByOrigin.Single(o => o.Key == "site").ConversionRate);
        Assert.Equal(0, s.ByOrigin.Single(o => o.Key == "telefone").ConversionRate);
        Assert.Equal("Instagram", Assert.Single(s.ByCampaign).Key);
        Assert.NotNull(store.View(store.Callbacks().Single(c => c.Phone == Phone), DateTimeOffset.UtcNow, store.ClinicData()).NextAppointment);
    }
    [Fact] public void ThreeUnansweredCallsSuggestAMessageInsteadOfCallingForever()
    {
        var item = store.CreateCallback("ana", new("Rui", Phone, null, null, null, null, null, null, null));
        for (var i = 0; i < 3; i++) item = store.RecordAttempt(item.Id, "ana", new(item.Version, "no-answer", null));
        var view = store.View(item, DateTimeOffset.UtcNow, null);
        Assert.Equal(3, view.UnansweredAttempts); Assert.Contains("envie uma mensagem", view.Situation); Assert.True(view.Mobile);
    }
    [Fact] public void AccessFollowsTheRequestQueue()
    {
        var item = store.CreateCallback("ana", new("Rui", Phone, null, null, null, "Financeiro", null, null, null));
        var team = workspace.Team().Single(t => t.Id == "bia"); team.Queues = ["Recepção"]; workspace.SaveTeam(team, "ana");
        var access = new AccessPolicy(workspace, store);
        Assert.False(access.CanReadCallback("bia", item)); Assert.True(access.CanReadCallback("ana", item));
        Assert.Equal(403, Assert.Throws<CrmException>(() => access.RequireCallback("bia", item.Id)).Status);
    }
    [Theory] [InlineData("cancel-requested", "pedido de cancelamento")] [InlineData("cancelled", "foi cancelado")]
    public void PatientIsToldWhatTheClinicActuallyDid(string status, string expected)
    {
        var f = store.FlowConfig(); f.RemindersEnabled = true; f.ReminderHour = 0; f.TemplateName = "confirmacao_consulta"; store.SaveFlow(f, "ana", workspace);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(1, 1, "Joana", Phone, DateTimeOffset.UtcNow.AddHours(20), "", "", "Equipe", "scheduled", "r1", "pending")]));
        store.PlanReminders(DateTimeOffset.UtcNow); var reminder = Assert.Single(store.Jobs()); store.FinishJob(reminder.Id, "simulated", "Teste");
        Incoming("CANCELAR " + reminder.Token);
        var decision = store.TakeFlowJob(Assert.Single(store.Jobs(), j => j.Kind == "decision").Id)!;
        store.DecisionApplied(decision, new ClinicDecisionResult(status, "Agenda"));
        Assert.Contains(expected, Assert.Single(store.Jobs(), j => j.Kind == "ack").Text);
    }
    [Fact] public void RescheduleIsRecordedInTheClinicWithoutASecondMessage()
    {
        var f = store.FlowConfig(); f.RemindersEnabled = true; f.ReminderHour = 0; f.TemplateName = "confirmacao_consulta"; store.SaveFlow(f, "ana", workspace);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(1, 1, "Joana", Phone, DateTimeOffset.UtcNow.AddHours(20), "", "", "Equipe", "scheduled", "r1", "pending")]));
        store.PlanReminders(DateTimeOffset.UtcNow); var reminder = Assert.Single(store.Jobs()); store.FinishJob(reminder.Id, "simulated", "Teste");
        Incoming("REMARCAR " + reminder.Token);
        var decision = store.TakeFlowJob(Assert.Single(store.Jobs(), j => j.Kind == "decision").Id)!;
        Assert.Equal("reschedule", decision.Decision!.Decision);
        store.DecisionApplied(decision, new ClinicDecisionResult("reschedule-requested", "Agenda"));
        Assert.Single(store.Jobs(), j => j.Kind == "ack"); // only the "recebemos seu pedido de remarcação"
    }
    // Reserva sem ficha (nov/2026, decisão do dono): recebe o MESMO lembrete e só ele; a resposta volta com o Id negativo;
    // quando vira paciente no mesmo horário, o agendamento novo não recebe um segundo lembrete; o sino avisa.
    [Fact] public void ReservaSemFichaRecebeSoOLembreteEARespostaVoltaParaAReserva()
    {
        var f = store.FlowConfig(); f.RemindersEnabled = true; f.BookingEnabled = true; f.BookingTemplateName = "agendamento_feito"; f.ReminderHour = 0; f.TemplateName = "confirmacao_consulta"; store.SaveFlow(f, "ana", workspace);
        var inicio = DateTimeOffset.UtcNow.AddHours(20);
        var reserva = new ClinicAppointment(-5, 0, "Visitante Fictícia", Phone, inicio, "AcupunturaSimples", "Acupuntura", "Dra. Fictícia", "scheduled", "rv1", "pending", CreatedAt: DateTimeOffset.UtcNow);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [], [reserva]));
        store.PlanReminders(DateTimeOffset.UtcNow); store.PlanReminders(DateTimeOffset.UtcNow);
        var reminder = Assert.Single(store.Jobs()); // sem a mensagem de "agendamento feito"
        Assert.Equal(("reminder", -5), (reminder.Kind, reminder.Appointment!.Id));
        store.FinishJob(reminder.Id, "simulated", "Teste");

        Incoming("CONFIRMAR " + reminder.Token);
        var decision = Assert.Single(store.Jobs(), j => j.Kind == "decision");
        Assert.Equal((-5, "rv1", "confirm"), (decision.Decision!.AppointmentId, decision.Decision.Revision, decision.Decision.Decision));

        // Virou paciente: o agendamento novo, no mesmo horário, já foi lembrado pela reserva.
        var agendamento = new ClinicAppointment(77, 9, "Visitante Fictícia", Phone, inicio, "", "", "Dra. Fictícia", "scheduled", "r77", "notified");
        Assert.True(Store.JaLembradoPelaReserva(agendamento, store.Jobs()));
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [agendamento]));
        store.PlanReminders(DateTimeOffset.UtcNow);
        Assert.Single(store.Jobs(), j => j.Kind == "reminder");

        var naoVem = ReceptionNotices.From(new(DateTimeOffset.UtcNow, [], [], [reserva with { Answer = "not-coming", Confirmation = "responded" }]), [], DateTimeOffset.UtcNow);
        Assert.Equal(("not-coming", -5), (Assert.Single(naoVem).Kind, naoVem[0].AppointmentId));
    }

    // Lembrete enviado e sem resposta perto do horário = alguém da equipe liga.
    [Fact] public void UnansweredReminderBecomesACallAndClosesItselfWhenThePatientAnswers()
    {
        ClinicAppointment Ap(string confirmation, double hours) => new(7, 9, "Rita", Phone, DateTimeOffset.UtcNow.AddHours(hours), "", "", "Dra. Ana", "scheduled", "r", confirmation);
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [Ap("notified", 30), Ap("pending", 5) with { Id = 8 }]));
        Assert.Equal(0, store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow)); // longe do horário, ou sem lembrete: ainda não
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [Ap("notified", 6)]));
        Assert.Equal(1, store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow));
        Assert.Equal(0, store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow)); // um pedido por horário
        var item = Assert.Single(store.Callbacks());
        Assert.Equal("confirmacao", item.Origin); Assert.Contains("Não respondeu à confirmação", item.Reason); Assert.True(item.DueAt <= DateTimeOffset.UtcNow.AddHours(6));
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [Ap("responded", 5)]));
        store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow);
        item = Assert.Single(store.Callbacks());
        Assert.Equal("closed", item.State); Assert.Equal("resolved", item.Outcome);
    }
    [Fact] public void AnsweredReminderDoesNotCloseACallSomeoneAlreadyStarted()
    {
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(7, 9, "Rita", Phone, DateTimeOffset.UtcNow.AddHours(6), "", "", "", "scheduled", "r", "notified")]));
        store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow);
        var item = store.Callbacks().Single();
        store.RecordAttempt(item.Id, "ana", new(item.Version, "no-answer", null));
        store.SyncClinic(new(DateTimeOffset.UtcNow, [], [new(7, 9, "Rita", Phone, DateTimeOffset.UtcNow.AddHours(5), "", "", "", "scheduled", "r", "responded")]));
        store.PlanUnansweredConfirmations(DateTimeOffset.UtcNow);
        Assert.Equal("open", store.Callbacks().Single().State);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
