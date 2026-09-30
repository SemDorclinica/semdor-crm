namespace Clinica.Crm;

public sealed record InteractiveChoice(string Id, string Title, string Description = "");
public sealed record InteractiveMenu(string Body, InteractiveChoice[] Choices)
{
    public bool ForceList { get; init; }
    public string SectionTitle { get; init; } = "Clínica Sem Dor";
    public bool UsesList => ForceList || Choices.Length > 3 || Choices.Any(c => c.Title.Length > 20 || c.Description.Length > 0);

    public static InteractiveMenu Create(string greeting, MenuOption[] options, string jobId)
    {
        var choices = options.Select(o => new InteractiveChoice("MENU:" + jobId + ":" + o.Key,
            o.Label.Length <= 24 ? o.Label : "Opção " + o.Key, o.Description.Length > 0 ? o.Description : o.Label.Length > 24 ? o.Label[..Math.Min(72, o.Label.Length)] : "")).ToArray();
        return new(greeting.Trim(), choices);
    }

    public object Content() => UsesList
        ? new { body = new { text = Body }, action = (object)new { title = "Escolher atendimento", sections = new[] {
            new { title = SectionTitle, rows = Choices.Select(c => new { id = c.Id, title = c.Title, description = c.Description }).ToArray() } } } }
        : new { body = new { text = Body }, action = (object)new { buttons = Choices.Select(c => new { type = "REPLY", id = c.Id, title = c.Title }).ToArray() } };
}
