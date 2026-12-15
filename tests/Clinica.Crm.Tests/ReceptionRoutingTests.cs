using Clinica.Crm;
using Xunit;

namespace Clinica.Crm.Tests;
public sealed class ReceptionRoutingTests : IDisposable {
    readonly string dir = Path.Combine(Path.GetTempPath(), "routing-" + Guid.NewGuid());
    readonly Settings settings; readonly Store store; readonly WorkspaceStore workspace;
    public ReceptionRoutingTests() {
        Directory.CreateDirectory(dir); settings = new() { Demo = true, Database = Path.Combine(dir, "test.db"),
            Agents = [new("ana", "Ana"), new("bia", "Bia")], Inboxes = [new("sender", "WhatsApp")] };
        store = new(settings); workspace = new(settings);
    }
    ClinicFlowConfig Configure() {
        var c = store.FlowConfig(); c.MenuEnabled = true; c.AlwaysUseList = true;
        c.Options = [new("1", "Clínica Sem Dor", "Recepção", null, "", SubmenuId: "semdor", Description: "Dor, acupuntura, bloqueios e infiltrações"), new("2", "Outras Especialidades", "Recepção", null, "", SubmenuId: "outras")];
        c.Submenus = [new("semdor", "Clínica Sem Dor", "Escolha o atendimento:", [new("1", "Tratamento para Dor", "Recepção", null, "ClinicaDaDor"), new("2", "Acupuntura", "Recepção", null, "Acupuntura")]),
            new("outras", "Outras Especialidades", "Escolha a especialidade:", [new("1", "Psiquiatria", "Recepção", null, "Psiquiatria")])];
        return store.SaveFlow(c, "ana", workspace);
    }
    Incoming Input(string text, string? id = null) => new(id ?? Guid.NewGuid().ToString(), "sender", "5511999990001", "Pessoa fictícia", text, "TEXT", DateTimeOffset.UtcNow);
    ClinicFlowJob SendNext() {
        var j = store.Jobs().Single(j => j.State == "queued"); Assert.NotNull(store.TakeFlowJob(j.Id));
        var r = store.ReserveFlowMessage(j, new() { Text = j.Text, Interactive = j.Interactive, Type = "INTERACTIVE" });
        store.Complete(r.Conversation.Id, r.Message.Id, new("simulated")); store.FinishJob(j.Id, "simulated", "Teste"); return j;
    }
    [Theory]
    [InlineData("1", "Clínica SemDor", "ClinicaDaDor", "Clínica SemDor")]
    [InlineData("2", "SemDor Acupuntura", "Acupuntura", "Clínica SemDor")]
    [InlineData("3", "Clínica Mater Yang", "", "Clínica Mater Yang")]
    [InlineData("4", "Outras especialidades", "", "Outras especialidades")]
    public void Menu_dos_quatro_setores_encaminha_cada_escolha_direto(string key, string label, string specialty, string group) {
        var config = store.ReceptionPreset(0, "ana", workspace);
        Assert.Empty(config.Submenus); Assert.Equal(4, config.Options.Length);
        Assert.StartsWith("Olá, seja bem-vindo(a)!", config.Greeting);
        Assert.All(config.Options, option => Assert.Null(option.SubmenuId));
        store.Receive([Input("Gostaria de saber os horários.")]); var menu = SendNext();
        Assert.True(menu.Interactive!.UsesList); Assert.Equal(4, menu.Interactive.Choices.Length);
        // Nov/2026: no menu com botões o corpo é curto — a lista numerada saía repetida em cima dos botões.
        Assert.EndsWith(Store.MenuCurto, menu.Text);
        Assert.DoesNotContain("3. Clínica Mater Yang", menu.Text);
        Assert.Contains(menu.Interactive.Choices, o => o.Description.StartsWith("Infertilidade"));
        Assert.DoesNotContain("HUMANO", menu.Text);
        var selected = config.Options.Single(option => option.Key == key);
        var choice = Input(menu.Interactive.Choices[Array.IndexOf(config.Options, selected)].Id);
        store.Receive([choice, choice]); var c = store.List().Single();
        Assert.Equal(group, c.ServiceGroup); Assert.Equal(label, c.ReceptionTopic);
        Assert.Equal(specialty, c.SpecialtyCode); Assert.Null(c.Menu);
        Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Single(store.Jobs().Where(job => job.Kind == "menu"));
        Assert.Single(store.Jobs().Where(job => job.Kind == "route"));
        Assert.Contains(c.Messages, message => message.Text == "Gostaria de saber os horários.");
    }
    [Fact] public void SemDorPresetKeepsTheQueueOfTheSameSpecialtyButNoOwner() {
        var config = Configure();
        config.Submenus[0] = config.Submenus[0] with { Options = [new("1", "Acupuntura", "Agendamento", "bia", "Acupuntura")] };
        config = store.SaveFlow(config, "ana", workspace);
        config = store.ReceptionPreset(config.Version, "ana", workspace);
        // A opção mudou de nome ("SemDor Acupuntura"), mas a especialidade é a mesma: a fila fica. Desde a caixa
        // única (dez/2026) a responsável antiga não: a opção é só um filtro da lista.
        var acupuncture = config.Options.Single(option => option.Label == "SemDor Acupuntura");
        Assert.Equal("Agendamento", acupuncture.Queue); Assert.Null(acupuncture.AgentId); Assert.Empty(acupuncture.CoverAgentIds ?? []);
        Assert.Equal("Acupuntura", acupuncture.SpecialtyCode);
        Assert.Empty(config.Submenus);
        Assert.Contains(config.Options, option => option.Label == "Clínica Mater Yang" && option.Group == "Clínica Mater Yang");
    }
    [Fact] public void HierarchyRoutesSpecialtyForSharedHumanReceptionWithoutDuplicateWebhookReplies() {
        Configure(); var first = Input("Boa noite, qual horário?"); store.Receive([first, first]);
        var root = SendNext(); Assert.True(root.Interactive!.UsesList); Assert.Single(store.Jobs());
        store.Receive([Input(root.Interactive.Choices[0].Id)]); var child = SendNext();
        Assert.Equal("Clínica Sem Dor", store.List().Single().ServiceGroup);
        Assert.Contains(child.Interactive!.Choices, o => o.Title == "Voltar ao início");
        var choice = Input(child.Interactive.Choices[1].Id); store.Receive([choice, choice]);
        var c = store.List().Single(); Assert.Equal("Acupuntura", c.SpecialtyCode); Assert.Equal("Acupuntura", c.ReceptionTopic);
        Assert.Equal("waiting-human", c.AttendanceMode); Assert.Null(c.AgentId); Assert.Null(c.Menu); Assert.Empty(store.AiJobs());
        SendNext(); Assert.Single(store.Jobs().Where(j => j.Kind == "route"));
        store.Receive([Input(choice.Text)]); Assert.Single(store.Jobs().Where(j => j.Kind == "route"));
    }
    [Fact] public void StaleTokenCannotSelectAnotherStepAndBackReturnsToRoot() {
        Configure(); store.Receive([Input("Oi")]); var root = SendNext(); store.Receive([Input("1")]); var child = SendNext();
        store.Receive([Input(root.Interactive!.Choices[1].Id)]); Assert.Equal("semdor", store.List().Single().Menu!.PageId);
        store.Receive([Input(child.Interactive!.Choices.Last().Id)]); SendNext();
        Assert.Equal("root", store.List().Single().Menu!.PageId); Assert.Equal("", store.List().Single().ServiceGroup);
    }
    [Fact] public void EscolhaInvalidaPassaParaARecepcaoEmSilencio() {
        // Nov/2026: nada de repetir o menu nem de "Vou encaminhar…": a recepção vê a conversa e responde.
        Configure(); store.Receive([Input("Oi")]); SendNext(); store.Receive([Input("99")]);
        var c = store.List().Single(); Assert.Null(c.Menu); Assert.Equal("waiting-human", c.AttendanceMode);
        Assert.Empty(store.Jobs().Where(j => j.State == "queued"));
        store.Receive([Input("Não sei escolher")]); Assert.Empty(store.Jobs().Where(j => j.State == "queued"));
    }
    [Fact] public void ConfigurationChangeInvalidatesSendingAndSelectionsBeforeApplyingOldDestinations() {
        var config = Configure(); store.Receive([Input("Oi")]); var job = store.TakeFlowJob(store.Jobs().Single().Id)!;
        config.Greeting = "Olá! Escolha o atendimento atualizado."; store.SaveFlow(config, "ana", workspace);
        Assert.Equal(409, Assert.Throws<CrmException>(() => store.ReserveFlowMessage(job, new() { Text = job.Text })).Status);
        store.FinishJob(job.Id, "blocked", "Configurado novamente"); store.Receive([Input("1")]); SendNext();
        Assert.Equal("root", store.List().Single().Menu!.PageId); Assert.Empty(store.Jobs().Where(j => j.Kind == "route"));
    }
    [Fact] public void HumanRequestAndHumanClaimSuppressPendingSubmenuAndPreserveOriginalQuestion() {
        Configure(); store.Receive([Input("Qual horário de atendimento?")]); SendNext(); store.Receive([Input("1")]); var submenu = store.Jobs().Single(j => j.State == "queued");
        store.Receive([Input("HUMANO")]); Assert.Null(store.TakeFlowJob(submenu.Id));
        var c = store.List().Single(); Assert.Equal("Clínica Sem Dor", c.ServiceGroup); Assert.Contains(c.Messages, m => m.Text == "Qual horário de atendimento?");
        c = store.TakeHuman(c.Id, "ana", c.Version); Assert.Equal("human", c.AttendanceMode);
        Assert.Null(store.TakeFlowJob(store.Jobs().Single(j => j.Kind == "human-ack").Id));
    }
    [Fact] public void OneNumberAllowsOnlyOneWinnerAndTransferRetainsSpecialtyAndConversation() {
        Configure(); store.Receive([Input("Oi")]); SendNext(); store.Receive([Input("1")]); SendNext(); store.Receive([Input("2")]);
        var c = store.List().Single(); var version = c.Version;
        var attempts = Task.WhenAll(new[] { "ana", "bia" }.Select(actor => Task.Run(() => {
            try { return store.Change(c.Id, actor, "claim", new(version, null, null)).AgentId; } catch (CrmException e) { Assert.Equal(409, e.Status); return null; }
        }))).GetAwaiter().GetResult();
        var owner = Assert.Single(attempts.Where(x => x is not null)); c = store.Get(c.Id);
        var other = owner == "ana" ? "bia" : "ana"; c = store.Change(c.Id, owner!, "transfer", new(c.Version, other, "Recepção", "Continuar o atendimento de acupuntura"));
        Assert.Equal("sender", c.Sender); Assert.Equal("Acupuntura", c.SpecialtyCode); Assert.Equal("Acupuntura", c.ReceptionTopic); Assert.Equal(other, c.AgentId);
        // Todos escrevem (nov/2026): quem transferiu ainda responde, e a conversa continua com quem recebeu.
        Assert.True(store.Reserve(c.Id, owner!, new(c.Version, Guid.NewGuid().ToString(), "Resposta de quem transferiu")).Created); Assert.Equal(other, store.Get(c.Id).AgentId);
    }
    [Theory] [InlineData("cycle")][InlineData("missing")][InlineData("overflow")][InlineData("duplicate")]
    public void InvalidGraphAndListLimitsAreRejected(string problem) {
        var c = Configure();
        if (problem == "cycle") c.Submenus[0] = c.Submenus[0] with { Options = [new("1", "Voltar", "Recepção", null, "", SubmenuId: "root")] };
        if (problem == "missing") c.Options[0] = c.Options[0] with { SubmenuId = "inexistente" };
        if (problem == "overflow") c.Submenus[0] = c.Submenus[0] with { Options = Enumerable.Range(1, 10).Select(n => new MenuOption(n.ToString(), "Opção " + n, "Recepção", null, "")).ToArray() };
        if (problem == "duplicate") c.Submenus[0] = c.Submenus[0] with { Options = [c.Submenus[0].Options[0], c.Submenus[0].Options[0]] };
        Assert.Equal(400, Assert.Throws<CrmException>(() => store.SaveFlow(c, "ana", workspace)).Status);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
}
