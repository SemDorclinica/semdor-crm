using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net.Mail;

namespace Clinica.Crm;

public abstract class WorkspaceItem
{
    public string Id { get; set; } = "";
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<Audit> Audit { get; set; } = [];
}
public sealed class ContactCard : WorkspaceItem
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Source { get; set; } = "WhatsApp";
    public string[] Tags { get; set; } = [];
    public string Campaign { get; set; } = "";
    public string? OwnerId { get; set; }
}
public sealed class CrmTask : WorkspaceItem
{
    public string Title { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string? ConversationId { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public bool Done { get; set; }
    public string Priority { get; set; } = "Normal";
    public string Description { get; set; } = "";
}
public sealed class QuickReply : WorkspaceItem
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Archived { get; set; }
}
public sealed class RoutingRule : WorkspaceItem
{
    public string Name { get; set; } = "";
    public string[] Keywords { get; set; } = [];
    public string Queue { get; set; } = "Recepção";
    public string Assignment { get; set; } = "queue";
    public string? AgentId { get; set; }
    public bool Enabled { get; set; }
    public int Order { get; set; } = 10;
}

public sealed class TeamProfile : WorkspaceItem
{
    public string Role { get; set; } = "attendant";
    public bool Available { get; set; } = true;
    // A Retenção fica fora do padrão: a recepção não vê as conversas dela. A gestão marca a fila na tela
    // Equipe para quem cuida da retenção (admin e supervisor já veem tudo).
    public string[] Queues { get; set; } = Settings.Queues.Where(q => q != Settings.RetentionQueue).ToArray();
    public int MaxOpenConversations { get; set; }
    public DateOnly[] DaysOff { get; set; } = [];
}
public sealed record Availability(bool Available);

// Team-shared CRM records. Each update is version checked inside an immediate
// transaction and audited. No record in this store can trigger a provider send.
public sealed partial class WorkspaceStore(Settings settings)
{
    readonly object teamLock = new();
    public List<TeamProfile> Team()
    {
        using var db = Open(); return Team(db);
    }
    List<TeamProfile> Team(SqliteConnection db)
    {
        using var cmd=db.CreateCommand();cmd.CommandText="SELECT data FROM workspace WHERE kind='team'";
        var saved=new List<TeamProfile>();using(var rows=cmd.ExecuteReader())while(rows.Read())saved.Add(JsonSerializer.Deserialize<TeamProfile>(rows.GetString(0))!);
        return settings.Agents.Select((a, i) => saved.FirstOrDefault(t => t.Id == a.Id) ?? new TeamProfile { Id = a.Id, Role = (settings.ClinicLogin ? a.Admin : i == 0) ? "admin" : "attendant" }).ToList();
    }
    public bool Manager(string actor) => Team().Any(t => t.Id == actor && t.Role is "admin" or "supervisor");
    public void RequireManager(string actor)
    { if (!Manager(actor)) throw new CrmException(403, "Esta função está disponível para supervisores e administradores."); }
    public TeamProfile SaveTeam(TeamProfile input, string actor)
    {
        lock (teamLock)
        {
            if (!settings.Agents.Any(a => a.Id == input.Id) || input.Role is not ("admin" or "supervisor" or "attendant")
                || input.MaxOpenConversations is < 0 or > 200 || input.Queues is null || input.Queues.Length == 0 || input.Queues.Any(q => !Settings.Queues.Contains(q))) throw new CrmException(400, "Perfil, filas ou limite de atendimentos inválidos (0 a 200; zero sem limite).");
            if (input.DaysOff is null || input.DaysOff.Length > 120 || input.DaysOff.Distinct().Count() != input.DaysOff.Length
                || input.DaysOff.Any(d => d.Year is < 2020 or > 2100)) throw new CrmException(400, "Informe até 120 datas únicas de folga ou ausência (AAAA-MM-DD).");
            input.Queues = input.Queues.Distinct().ToArray();
            return Save("team", input, actor,db=>{
                var team=Team(db);
                if (!team.Any(t => t.Id == actor && t.Role == "admin")) throw new CrmException(403, "Somente administradores podem alterar a equipe.");
                if (input.Role != "admin" && !team.Any(t => t.Id != input.Id && t.Role == "admin")) throw new CrmException(409, "Mantenha pelo menos um administrador na equipe.");
            });
        }
    }
    public TeamProfile SetAvailability(string actor, bool available)
    {
        lock (teamLock) { var profile = Team().Single(t => t.Id == actor); profile.Available = available; return Save("team", profile, actor); }
    }
    /// <summary>As marcas do sino desta atendente (visto e lido). Sem versão nem auditoria: é estado de
    /// leitura de uma pessoa, não um registro da clínica, e duas abas marcando ao mesmo tempo só somam.</summary>
    public NoticeMarks NoticeMarks(string actor)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM workspace WHERE kind='notice-marks' AND id=$id"; cmd.Parameters.AddWithValue("$id", actor);
        return cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<NoticeMarks>(json) ?? Clinica.Crm.NoticeMarks.Empty : Clinica.Crm.NoticeMarks.Empty;
    }
    public NoticeMarks UpdateNoticeMarks(string actor, Func<NoticeMarks, NoticeMarks> change)
    {
        if (!settings.Agents.Any(a => a.Id == actor)) throw new CrmException(403, "Atendente inválido.");
        lock (marksLock)
        {
            var next = change(NoticeMarks(actor));
            using var db = Open(); using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO workspace VALUES('notice-marks',$id,$data) ON CONFLICT(kind,id) DO UPDATE SET data=$data";
            cmd.Parameters.AddWithValue("$id", actor); cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(next));
            cmd.ExecuteNonQuery(); return next;
        }
    }
    readonly object marksLock = new();
    SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = settings.Database, DefaultTimeout = 10 }.ToString());
        db.Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS workspace(kind TEXT NOT NULL,id TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(kind,id))";
        cmd.ExecuteNonQuery(); return db;
    }
    public List<T> List<T>(string kind) where T : WorkspaceItem
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT data FROM workspace WHERE kind=$kind"; cmd.Parameters.AddWithValue("$kind", kind);
        using var rows = cmd.ExecuteReader(); var result = new List<T>();
        while (rows.Read()) result.Add(JsonSerializer.Deserialize<T>(rows.GetString(0))!);
        return result.OrderByDescending(x => x.UpdatedAt).ToList();
    }
    public static string ContactId(string phone) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(phone))).ToLowerInvariant();
    public List<ContactCard> Contacts(IEnumerable<Conversation> conversations)
    {
        var cards = List<ContactCard>("contact");
        var known = cards.Select(c => c.Phone).ToHashSet();
        foreach (var group in conversations.GroupBy(c => c.Contact))
            if (known.Add(group.Key)) cards.Add(new() { Id = ContactId(group.Key), Name = group.First().Name, Phone = group.Key, UpdatedAt = group.Max(c => c.UpdatedAt) });
        return cards.OrderBy(c => c.Name).ToList();
    }
    static string Required(string? value, int max, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max) throw new CrmException(400, $"{label}: preencha até {max} caracteres.");
        return value.Trim();
    }
    /// <summary>
    /// Contato novo digitado pela recepção passa por <see cref="Store.BrazilianPhone"/> (tira o 0
    /// de discagem e põe o 55). O que já existe — conversa ou cadastro — fica como está: o telefone
    /// é a chave do contato e mudá-lo criaria outro.
    /// </summary>
    public string ContactPhone(ContactCard item, IEnumerable<Conversation> conversations)
    {
        var phone = item.Phone ?? "";
        if (conversations.Any(c => c.Contact == phone) || !string.IsNullOrEmpty(item.Id) && item.Id == ContactId(phone)
            || List<ContactCard>("contact").Any(c => c.Phone == phone)) return phone;
        return Store.BrazilianPhone(phone) is { Length: > 0 } normalizado ? normalizado : phone;
    }
    public ContactCard SaveContact(ContactCard item, string actor, IEnumerable<Conversation> conversations)
    {
        conversations = conversations.ToList();
        item.Phone = ContactPhone(item, conversations);
        item.Name = Required(item.Name, 120, "Nome"); item.Phone = Required(item.Phone, 100, "Contato");
        var imported = conversations.Any(c => c.Contact == item.Phone);
        if (!imported && (item.Phone.Length is < 10 or > 15 || item.Phone.Any(c => !char.IsAsciiDigit(c))))
            throw new CrmException(400, "Use o telefone com DDI e DDD, somente números.");
        if (!imported && Store.ComZeroNaFrente(item.Phone)) throw new CrmException(400, Store.ZeroNaFrente);
        var id = ContactId(item.Phone);
        if (!string.IsNullOrEmpty(item.Id) && item.Id != id) throw new CrmException(400, "O telefone identifica o contato e não pode ser alterado. Cadastre outro contato.");
        item.Id = id;
        item.Email = (item.Email ?? "").Trim();
        if (item.Email.Length > 200 || item.Email.Length > 0 && (!MailAddress.TryCreate(item.Email, out var address) || address.Address != item.Email))
            throw new CrmException(400, "E-mail inválido.");
        item.Source = Required(item.Source, 100, "Origem");
        item.Campaign = (item.Campaign ?? "").Trim();
        if (item.Campaign.Length > 150) throw new CrmException(400, "Campanha: limite de 150 caracteres.");
        if (item.OwnerId is not null && !settings.Agents.Any(a => a.Id == item.OwnerId)) throw new CrmException(400, "Responsável da carteira inválido.");
        if (item.Tags is null || item.Tags.Length > 10 || item.Tags.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 30))
            throw new CrmException(400, "Use até 10 etiquetas de 30 caracteres.");
        item.Tags = item.Tags.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Save("contact", item, actor);
    }
    public CrmTask SaveTask(CrmTask item, string actor, Store store)
    {
        item.Title = Required(item.Title, 200, "Tarefa");
        if (!Store.Priorities.Contains(item.Priority)) throw new CrmException(400, "Prioridade inválida.");
        item.Description = (item.Description ?? "").Trim();
        if (item.Description.Length > 2000) throw new CrmException(400, "Descrição: limite de 2.000 caracteres.");
        if (!settings.Agents.Any(a => a.Id == item.AgentId)) throw new CrmException(400, "Escolha um responsável válido.");
        if (item.DueAt.Year < 2020 || item.DueAt > DateTimeOffset.UtcNow.AddYears(5)) throw new CrmException(400, "Escolha uma data válida.");
        if (item.ConversationId is not null) _ = store.Get(item.ConversationId);
        ValidateId(item); return Save("task", item, actor);
    }
    public QuickReply SaveQuickReply(QuickReply item, string actor)
    {
        item.Title = Required(item.Title, 80, "Título"); item.Text = Required(item.Text, 4096, "Resposta");
        ValidateId(item); return Save("quick", item, actor);
    }
    public RoutingRule SaveRule(RoutingRule item, string actor)
    {
        item.Name = Required(item.Name, 80, "Nome da regra");
        if (!Settings.Queues.Contains(item.Queue) || item.Assignment is not ("queue" or "agent" or "balanced") || item.Order is < 1 or > 100)
            throw new CrmException(400, "Fila, distribuição ou ordem inválida.");
        if (item.Assignment == "agent" && !settings.Agents.Any(a => a.Id == item.AgentId)) throw new CrmException(400, "Selecione o atendente da regra.");
        if (item.Keywords is null || item.Keywords.Length > 15 || item.Keywords.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > 60))
            throw new CrmException(400, "Use até 15 palavras-chave de 60 caracteres.");
        item.Keywords = item.Keywords.Select(k => k.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (item.Assignment != "agent") item.AgentId = null;
        ValidateId(item); return Save("rule", item, actor);
    }
    static void ValidateId(WorkspaceItem item)
    {
        if (!Guid.TryParseExact(item.Id, "D", out _)) throw new CrmException(400, "Identificador inválido.");
    }
    T Save<T>(string kind, T item, string actor, Action<SqliteConnection>? validate = null) where T : WorkspaceItem
    {
        var name = settings.Agents.FirstOrDefault(a => a.Id == actor)?.Name ?? throw new CrmException(403, "Atendente inválido.");
        using var db = Open(); using var tx = db.BeginTransaction(deferred: false); using var cmd = db.CreateCommand();
        validate?.Invoke(db);
        cmd.CommandText = "SELECT data FROM workspace WHERE kind=$kind AND id=$id";
        cmd.Parameters.AddWithValue("$kind", kind); cmd.Parameters.AddWithValue("$id", item.Id);
        var old = cmd.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json) : null;
        if (item.Version != (old?.Version ?? 0)) throw new CrmException(409, "Outra pessoa alterou este registro. Atualize antes de salvar.");
        item.UpdatedAt = DateTimeOffset.UtcNow; item.Version++;
        item.Audit = old?.Audit ?? []; item.Audit.Add(new(item.UpdatedAt, name, old is null ? "Criou o registro" : "Atualizou o registro"));
        cmd.CommandText = "INSERT INTO workspace VALUES($kind,$id,$data) ON CONFLICT(kind,id) DO UPDATE SET data=$data";
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(item)); cmd.ExecuteNonQuery(); tx.Commit(); return item;
    }
}
