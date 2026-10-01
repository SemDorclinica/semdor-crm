using System.Globalization;
using Clinica.Crm.Contracts;
using Microsoft.Data.Sqlite;

namespace Clinica.Crm;

public sealed record SpecialtyLabel(string Code, string Name, bool Custom);
public sealed class SpecialtyLabels : WorkspaceItem
{
    public SpecialtyLabel[] Items { get; set; } = [];
}
public sealed record SpecialtyCatalog(int Version, Specialty[] Items);
public sealed record SpecialtyEdit(int Version, string? Code, string Name);
public sealed record SpecialtyEditResult(int Version, Specialty[] Items, string EditedCode);

public sealed partial class Store
{
    static readonly Specialty[] DefaultSpecialties = [new("Psiquiatria", "Psiquiatria"), new("Geriatria", "Geriatria"),
        new("Ginecologia", "Ginecologia"), new("Acupuntura", "Acupuntura"), new("ClinicaDaDor", "Clínica da Dor"), new("Endocrinologia", "Endocrinologia")];

    SpecialtyLabels Labels(SqliteConnection db) => FlowRead<SpecialtyLabels>(db, "specialty-labels", "main") ?? new() { Id = "main" };

    Specialty[] CatalogItems(SqliteConnection db, SpecialtyLabels labels)
    {
        var source = FlowRead<ClinicSnapshot>(db, "clinic", "snapshot")?.Specialties ?? DefaultSpecialties;
        var names = labels.Items.ToDictionary(x => x.Code, x => x.Name);
        // Keep provider codes and activity intact; local names survive synchronization.
        return source.Select(s => names.TryGetValue(s.Code, out var name) ? s with { Name = name } : s)
            .Concat(labels.Items.Where(x => x.Custom && !source.Any(s => s.Code == x.Code)).Select(x => new Specialty(x.Code, x.Name)))
            .ToArray();
    }

    public SpecialtyCatalog SpecialtyCatalog()
    {
        using var db = Open();
        var labels = Labels(db);
        return new(labels.Version, CatalogItems(db, labels));
    }

    public SpecialtyEditResult SaveSpecialty(SpecialtyEdit input, string actor, WorkspaceStore workspace)
    {
        workspace.RequireManager(actor);
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(char.IsControl))
            throw new CrmException(400, "Informe um nome de especialidade com até 80 caracteres.");
        return Write(db =>
        {
            var labels = Labels(db);
            if (labels.Version != input.Version) throw new CrmException(409, "As especialidades mudaram. Reabra a edição para atualizar.");
            var items = CatalogItems(db, labels);
            var creating = input.Code is null;
            if (!creating && !items.Any(s => s.Code == input.Code)) throw new CrmException(400, "Escolha uma especialidade cadastrada.");
            if (items.Any(s => s.Code != input.Code && CultureInfo.InvariantCulture.CompareInfo.Compare(s.Name, name,
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0))
                throw new CrmException(400, "Já existe uma especialidade com esse nome.");
            var code = input.Code ?? "local-" + Guid.NewGuid().ToString("N");
            var custom = creating || labels.Items.Any(s => s.Code == code && s.Custom);
            labels.Items = labels.Items.Where(s => s.Code != code).Append(new(code, name, custom)).ToArray();
            labels.Version++;
            labels.UpdatedAt = DateTimeOffset.UtcNow;
            labels.Audit.Add(new(labels.UpdatedAt, settings.Agents.Single(a => a.Id == actor).Name,
                (creating ? "Criou especialidade: " : "Renomeou especialidade: ") + name));
            FlowPut(db, "specialty-labels", "main", labels);
            return new SpecialtyEditResult(labels.Version, CatalogItems(db, labels), code);
        });
    }
}
