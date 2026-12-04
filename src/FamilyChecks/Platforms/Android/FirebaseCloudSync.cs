using System.Net.Http.Headers;
using System.Net.Http.Json;
using FamilyChecks.Core;
using Plugin.Firebase.Auth;
using Plugin.Firebase.Firestore;

namespace FamilyChecks.Services;

internal sealed class FirebaseCloudSync(LocalDatabase database) : ICloudSync
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly Dictionary<string, string> _recipients = [];
    private static string Family(SyncIdentity identity) => $"families/{identity.FamilyId}";
    private static void EnsureUser(SyncIdentity identity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CrossFirebaseAuth.Current.CurrentUser?.Uid != identity.Uid)
            throw new OperationCanceledException("Аккаунт изменился.");
    }

    public async Task<long> UploadAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken)
    {
        EnsureUser(identity, cancellationToken);
        var firestore = CrossFirebaseFirestore.Current;
        var root = Family(identity);
        var eventReference = firestore.GetDocument($"{root}/events/{operation.Id}");
        var stateReference = firestore.GetDocument($"{root}/sync/state");
        var product = operation.Kind == EntityKind.Product ? DataJson.Read<Product>(operation.Json).Validate() : null;
        var icon = operation.Kind == EntityKind.Icon ? DataJson.Read<IconDefinition>(operation.Json).Validate() : null;
        var svg = icon is not null ? await database.ReadIconRevisionAsync(identity.Scope, icon.Filename, icon.ContentHash) : null;
        var assetReference = icon is null ? null : firestore.GetDocument($"{root}/iconAssets/{icon.ContentHash}");
        return await firestore.RunTransactionAsync<long>(transaction =>
        {
            var existing = transaction.GetDocument<CloudEvent>(eventReference).Data;
            if (existing is not null)
            {
                if (existing.AuthorUid != identity.Uid || existing.EntityId != operation.EntityId || existing.Kind != (icon is null ? "product" : "icon"))
                    throw new InvalidDataException("Идентификатор операции уже занят другим изменением.");
                return existing.Sequence;
            }
            var head = transaction.GetDocument<CloudHead>(stateReference).Data;
            var existingAsset = assetReference is null ? null : transaction.GetDocument<CloudIconAsset>(assetReference).Data;
            var sequence = checked((head?.Sequence ?? 0) + 1);
            var eventData = new Dictionary<object, object>
            {
                ["sequence"] = sequence, ["authorUid"] = identity.Uid,
                ["kind"] = icon is null ? "product" : "icon", ["entityId"] = operation.EntityId,
                ["createdAt"] = FieldValue.ServerTimestamp()
            };
            var entityData = new Dictionary<object, object>
            {
                ["sequence"] = sequence, ["eventId"] = operation.Id, ["authorUid"] = identity.Uid
            };
            if (product is not null)
            {
                entityData["id"] = product.Id; entityData["name"] = product.Name;
                entityData["icon"] = product.Icon; entityData["deleted"] = product.Deleted;
                eventData["name"] = product.Name; eventData["icon"] = product.Icon; eventData["deleted"] = product.Deleted;
                entityData["tags"] = product.Tags; eventData["tags"] = product.Tags;
            }
            else
            {
                entityData["filename"] = icon!.Filename;
                entityData["tags"] = icon.Tags;
                entityData["hash"] = icon.ContentHash;
                entityData["deleted"] = icon.Deleted;
                eventData["tags"] = icon.Tags;
                eventData["hash"] = icon.ContentHash; eventData["deleted"] = icon.Deleted;
                if (existingAsset is null)
                    transaction.SetData(assetReference!, new Dictionary<object, object> { ["hash"] = icon.ContentHash, ["svg"] = svg! });
            }
            transaction.SetData(stateReference, new Dictionary<object, object> { ["sequence"] = sequence, ["eventId"] = operation.Id });
            transaction.SetData(eventReference, eventData);
            transaction.SetData(firestore.GetDocument($"{root}/{(icon is null ? "products" : "icons")}/{operation.EntityId}"), entityData);
            return sequence;
        }).WaitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RemoteChange>> ReadChangesAsync(SyncIdentity identity, long after, CancellationToken cancellationToken)
    {
        EnsureUser(identity, cancellationToken);
        var firestore = CrossFirebaseFirestore.Current;
        var events = await firestore.GetCollection($"{Family(identity)}/events").WhereGreaterThan("sequence", after)
            .OrderBy("sequence").LimitedTo(100).GetDocumentsAsync<CloudEvent>(Source.Server).WaitAsync(cancellationToken);
        var result = new List<RemoteChange>();
        foreach (var snapshot in events.Documents)
        {
            var change = snapshot.Data ?? throw new InvalidDataException("Получено пустое событие синхронизации.");
            var kind = change.Kind == "icon" ? EntityKind.Icon : change.Kind == "product" ? EntityKind.Product
                : throw new InvalidDataException("Обновите приложение для обработки нового типа данных.");
            var json = DataJson.Write(new Product(change.EntityId, change.Name, change.Icon, change.Deleted) { Tags = change.Tags.ToArray() });
            string? svg = null;
            if (kind == EntityKind.Icon)
            {
                var icon = (await firestore.GetDocument($"{Family(identity)}/iconAssets/{change.Hash}")
                    .GetDocumentSnapshotAsync<CloudIconAsset>(Source.Server).WaitAsync(cancellationToken)).Data
                    ?? throw new InvalidDataException("Файл иконки пока недоступен.");
                if (SvgValidation.Hash(icon.Svg) != icon.Hash) throw new InvalidDataException("Файл иконки повреждён.");
                svg = icon.Svg;
                var tags = change.Tags.Count > 0 ? change.Tags : change.LegacyRussianTags.Concat(change.LegacyEnglishTags);
                json = DataJson.Write(new IconDefinition(change.EntityId, tags.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), ContentHash: icon.Hash, Deleted: change.Deleted).Validate());
            }
            else if (DataJson.Read<Product>(json).Id != change.EntityId)
                throw new InvalidDataException("Идентификатор продукта не совпадает с событием.");
            result.Add(new RemoteChange(change.Id, change.Sequence, change.AuthorUid, kind, change.EntityId, json, svg));
        }
        return result;
    }

    public async Task AcknowledgeAsync(SyncIdentity identity, InboxRow inbox, CancellationToken cancellationToken)
    {
        EnsureUser(identity, cancellationToken);
        var reference = CrossFirebaseFirestore.Current.GetDocument($"{Family(identity)}/acknowledgments/{identity.Uid}");
        await CrossFirebaseFirestore.Current.RunTransactionAsync<bool>(transaction =>
        {
            var current = transaction.GetDocument<CloudHead>(reference).Data;
            if ((current?.Sequence ?? 0) < inbox.Sequence)
                transaction.SetData(reference, new Dictionary<object, object> { ["sequence"] = inbox.Sequence, ["updatedAt"] = FieldValue.ServerTimestamp() });
            return true;
        }).WaitAsync(cancellationToken);
    }

    public async Task<bool> IsAcknowledgedAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken)
    {
        EnsureUser(identity, cancellationToken);
        if (!_recipients.TryGetValue(identity.FamilyId, out var recipient))
        {
            var family = (await CrossFirebaseFirestore.Current.GetDocument(Family(identity))
                .GetDocumentSnapshotAsync<CloudFamily>(Source.Server).WaitAsync(cancellationToken)).Data;
            recipient = family?.Members.SingleOrDefault(member => member != identity.Uid)
                ?? throw new InvalidOperationException("В семье не найден второй участник.");
            _recipients[identity.FamilyId] = recipient;
        }
        var ack = (await CrossFirebaseFirestore.Current.GetDocument($"{Family(identity)}/acknowledgments/{recipient}")
            .GetDocumentSnapshotAsync<CloudHead>(Source.Server).WaitAsync(cancellationToken)).Data;
        return (ack?.Sequence ?? 0) >= operation.RemoteSequence;
    }

    public async Task<bool> NotifyAsync(SyncIdentity identity, string eventId, CancellationToken cancellationToken)
    {
        EnsureUser(identity, cancellationToken);
        var endpoint = Preferences.Default.Get("notification-service-url", "");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var baseUri) || baseUri.Scheme != "https") return false;
        var token = await CrossFirebaseAuth.Current.CurrentUser!.GetIdTokenResultAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/notify"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Content = JsonContent.Create(new { familyId = identity.FamilyId, eventId });
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return false;
        var result = await response.Content.ReadFromJsonAsync<NotificationResponse>(cancellationToken);
        return result?.Accepted == true;
    }
    private sealed record NotificationResponse(bool Accepted);
}

internal sealed class CloudHead : IFirestoreObject
{
    [FirestoreProperty("sequence")] public long Sequence { get; set; }
}
internal sealed class CloudFamily : IFirestoreObject
{
    [FirestoreProperty("members")] public IList<string> Members { get; set; } = new List<string>();
}
internal sealed class CloudEvent : IFirestoreObject
{
    [FirestoreDocumentId] public string Id { get; set; } = "";
    [FirestoreProperty("sequence")] public long Sequence { get; set; }
    [FirestoreProperty("authorUid")] public string AuthorUid { get; set; } = "";
    [FirestoreProperty("kind")] public string Kind { get; set; } = "";
    [FirestoreProperty("entityId")] public string EntityId { get; set; } = "";
    [FirestoreProperty("name")] public string Name { get; set; } = "";
    [FirestoreProperty("icon")] public string Icon { get; set; } = "";
    [FirestoreProperty("deleted")] public bool Deleted { get; set; }
    [FirestoreProperty("hash")] public string Hash { get; set; } = "";
    [FirestoreProperty("tags")] public IList<string> Tags { get; set; } = new List<string>();
    // Read old immutable events; all new writes use only tags.
    [FirestoreProperty("russianTags")] public IList<string> LegacyRussianTags { get; set; } = new List<string>();
    [FirestoreProperty("englishTags")] public IList<string> LegacyEnglishTags { get; set; } = new List<string>();
}
internal sealed class CloudIconAsset : IFirestoreObject
{
    [FirestoreProperty("svg")] public string Svg { get; set; } = "";
    [FirestoreProperty("hash")] public string Hash { get; set; } = "";
}
