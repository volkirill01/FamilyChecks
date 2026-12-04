using System.Text.Json;
using SQLite;

namespace FamilyChecks.Core;

public sealed record Product(string Id, string Name, string Icon, bool Deleted = false)
{
    public string[] Tags { get; init; } = [];
    public Product Validate()
    {
        if (!Guid.TryParseExact(Id, "N", out _) || string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 160)
            throw new ArgumentException("Введите название продукта длиной от 1 до 160 символов.");
        IconDefinition.ValidateFilename(Icon);
        return this with { Name = Name.Trim(), Tags = IconCatalog.ValidateTags(Tags, required: false) };
    }
}

public sealed record IconDefinition(string Filename, string[] Tags, bool IsBundled = false, string ContentHash = "", bool Deleted = false)
{
    public string Title => Tags.FirstOrDefault() ?? Filename;
    public static void ValidateFilename(string filename)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(filename, "^[a-z0-9][a-z0-9_-]{0,159}$"))
            throw new ArgumentException("Недопустимое имя файла иконки.");
    }
    public IconDefinition Validate()
    {
        ValidateFilename(Filename);
        if (ContentHash.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(ContentHash, "^[a-f0-9]{64}$"))
            throw new ArgumentException("Неверная контрольная сумма иконки.");
        return this with { Tags = IconCatalog.ValidateTags(Tags, required: true) };
    }
}

public static class DataJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string value)
    {
        // Older app versions stored icon tags in two language-specific arrays.
        if (typeof(T) == typeof(IconDefinition))
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(value)!.AsObject();
            if (!node.ContainsKey("tags"))
            {
                var tags = new[] { "russianTags", "englishTags" }.SelectMany(key =>
                    node[key]?.Deserialize<string[]>(Options) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                node["tags"] = JsonSerializer.SerializeToNode(tags, Options);
                value = node.ToJsonString();
            }
        }
        return JsonSerializer.Deserialize<T>(value, Options)
            ?? throw new InvalidDataException("Данные не удалось прочитать.");
    }
}

public enum EntityKind { Icon, Product }
public sealed class CatalogChangedEventArgs(string scope, EntityKind? kind = null, string? entityId = null) : EventArgs
{
    public string Scope { get; } = scope;
    public EntityKind? Kind { get; } = kind;
    public string? EntityId { get; } = entityId;
}
public enum UploadStage { Pending, Uploaded, Acknowledged }
public sealed record RemoteChange(string Id, long Sequence, string AuthorUid, EntityKind Kind, string EntityId, string Json, string? Svg = null);
public sealed record SyncIdentity(string Scope, string Uid, string FamilyId);

[Table("Entities")]
public sealed class EntityRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string Scope { get; set; } = "";
    public string Id { get; set; } = "";
    public EntityKind Kind { get; set; }
    public string Json { get; set; } = "";
    public string ServerJson { get; set; } = "";
    public long ServerSequence { get; set; }
}

[Table("Outbox")]
public sealed class OutboxOperation
{
    [PrimaryKey, AutoIncrement] public long LocalSequence { get; set; }
    [Indexed(Unique = true)] public string Id { get; set; } = "";
    [Indexed] public string Scope { get; set; } = "";
    public EntityKind Kind { get; set; }
    public string EntityId { get; set; } = "";
    public string Json { get; set; } = "";
    public UploadStage Stage { get; set; }
    public long RemoteSequence { get; set; }
    public bool NotificationAccepted { get; set; }
    public long NextNotificationAt { get; set; }
    public int Attempts { get; set; }
    public string LastError { get; set; } = "";
}

[Table("Inbox")]
public sealed class InboxRow
{
    [PrimaryKey] public string Key { get; set; } = "";
    [Indexed] public string Scope { get; set; } = "";
    public string EventId { get; set; } = "";
    public long Sequence { get; set; }
    public bool NeedsAcknowledgment { get; set; }
}

[Table("SyncState")]
public sealed class SyncState
{
    [PrimaryKey] public string Scope { get; set; } = "";
    public long Sequence { get; set; }
    public long LastSuccessAt { get; set; }
}

public interface ICloudSync
{
    Task<long> UploadAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken);
    Task<IReadOnlyList<RemoteChange>> ReadChangesAsync(SyncIdentity identity, long after, CancellationToken cancellationToken);
    Task AcknowledgeAsync(SyncIdentity identity, InboxRow inbox, CancellationToken cancellationToken);
    Task<bool> IsAcknowledgedAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken);
    Task<bool> NotifyAsync(SyncIdentity identity, string eventId, CancellationToken cancellationToken);
}
