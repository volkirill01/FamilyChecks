using SQLite;

namespace FamilyChecks.Core;

/// <summary>SQLite owns the displayed projection, durable operations and receive checkpoint.</summary>
public sealed class LocalDatabase : IAsyncDisposable
{
    private readonly SQLiteAsyncConnection _db;
    private readonly Task _ready;
    private readonly SemaphoreSlim _iconGate = new(1, 1);
    public IconFiles Files { get; }
    public event EventHandler? Changed;
    // Catalog subscribers never receive queue/checkpoint/status-only changes.
    public event EventHandler<CatalogChangedEventArgs>? CatalogChanged;

    public LocalDatabase(string filename)
    {
        Files = new IconFiles(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(filename))!, "icons"));
        _db = new SQLiteAsyncConnection(filename, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex);
        _ready = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        await _db.EnableWriteAheadLoggingAsync();
        await _db.ExecuteScalarAsync<int>("PRAGMA busy_timeout=5000");
        var version = await _db.ExecuteScalarAsync<int>("PRAGMA user_version");
        if (version > 4) throw new InvalidOperationException("База данных создана более новой версией приложения.");
        if (version == 0)
            await _db.RunInTransactionAsync(db =>
            {
                db.CreateTable<EntityRow>(); db.CreateTable<OutboxOperation>();
                db.CreateTable<InboxRow>(); db.CreateTable<SyncState>();
                db.Execute("PRAGMA user_version=3");
            });
        if (version == 1) await MigrateIconFilesAsync();
        if (version == 2) await MigrateRevisionFilesAsync();
        if (version < 4)
            await _db.RunInTransactionAsync(db =>
            {
                string Convert(EntityKind kind, string json) => string.IsNullOrEmpty(json) ? json : kind == EntityKind.Icon
                    ? DataJson.Write(DataJson.Read<IconDefinition>(json)) : DataJson.Write(DataJson.Read<Product>(json));
                foreach (var row in db.Table<EntityRow>().ToList())
                {
                    row.Json = Convert(row.Kind, row.Json); row.ServerJson = Convert(row.Kind, row.ServerJson);
                    db.Update(row);
                }
                foreach (var operation in db.Table<OutboxOperation>().ToList())
                {
                    operation.Json = Convert(operation.Kind, operation.Json); db.Update(operation);
                }
                db.Execute("PRAGMA user_version=4");
            });
        await _db.RunInTransactionAsync(db =>
        {
            var bundledNames = IconSeed.Items.Select(icon => icon.Filename).ToHashSet(StringComparer.Ordinal);
            foreach (var row in db.Table<EntityRow>().Where(row => row.Scope == IconFiles.BundledScope && row.Kind == EntityKind.Icon).ToList())
            {
                if (bundledNames.Contains(row.Id)) continue;
                // Retain old files for existing products, but hide assets removed from the app package.
                row.Json = DataJson.Write(DataJson.Read<IconDefinition>(row.Json) with { Deleted = true });
                db.Update(row);
            }
            foreach (var icon in IconSeed.Items)
            {
                var key = $"{IconFiles.BundledScope}|{EntityKind.Icon}|{icon.Filename}";
                db.InsertOrReplace(new EntityRow { Key = key, Scope = IconFiles.BundledScope, Kind = EntityKind.Icon, Id = icon.Filename, Json = DataJson.Write(icon) });
            }
        });
    }

    public async Task<IReadOnlyList<Product>> ProductsAsync(string scope)
    {
        await _ready;
        return (await _db.Table<EntityRow>().Where(e => e.Scope == scope && e.Kind == EntityKind.Product).ToListAsync())
            .Select(e => DataJson.Read<Product>(e.Json)).Where(p => !p.Deleted).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<IconDefinition>> IconsAsync(string scope, bool includeDeleted = false)
    {
        await _ready;
        return (await _db.Table<EntityRow>().Where(e => (e.Scope == scope || e.Scope == IconFiles.BundledScope) && e.Kind == EntityKind.Icon).ToListAsync())
            .GroupBy(e => e.Id).Select(group => DataJson.Read<IconDefinition>((group.FirstOrDefault(e => e.Scope == scope) ?? group.First()).Json))
            .Where(icon => includeDeleted || !icon.Deleted).ToArray();
    }

    public Task SaveProductAsync(string scope, Product product) => SaveAsync(scope, EntityKind.Product, product.Id, DataJson.Write(product.Validate()));
    public async Task SaveIconAsync(string scope, IconDefinition icon, string svg, bool isEdit = false)
    {
        await _iconGate.WaitAsync();
        try
        {
            icon = (icon with { IsBundled = false, ContentHash = SvgValidation.Hash(SvgValidation.Validate(svg)) }).Validate();
            await _ready;
            var exists = (await IconsAsync(scope, true)).Any(existing => existing.Filename == icon.Filename);
            if (exists && !isEdit) throw new InvalidOperationException("Иконка с таким именем уже существует.");
            if (!exists && isEdit) throw new InvalidOperationException("Иконка не найдена.");
            await Files.WriteAsync(scope, icon.Filename, svg, icon.ContentHash);
            await SaveAsync(scope, EntityKind.Icon, icon.Filename, DataJson.Write(icon));
        }
        finally { _iconGate.Release(); }
    }

    public async Task<string> ReadIconSvgAsync(string scope, string filename)
    {
        var icon = (await IconsAsync(scope, true)).FirstOrDefault(i => i.Filename == filename)
            ?? throw new FileNotFoundException("Иконка не найдена.");
        var svg = await Files.ReadAsync(icon.IsBundled ? IconFiles.BundledScope : scope, filename, icon.ContentHash);
        if (!icon.IsBundled && SvgValidation.Hash(svg) != icon.ContentHash)
            throw new InvalidDataException("Файл иконки повреждён.");
        return svg;
    }

    public async Task<string> ReadIconRevisionAsync(string scope, string filename, string contentHash)
    {
        var svg = await Files.ReadAsync(scope, filename, contentHash);
        if (SvgValidation.Hash(svg) != contentHash) throw new InvalidDataException("Файл иконки повреждён.");
        return svg;
    }

    private async Task MigrateRevisionFilesAsync()
    {
        var rows = await _db.Table<EntityRow>().Where(e => e.Kind == EntityKind.Icon).ToListAsync();
        var revisions = rows.SelectMany(row => new[] { (row.Scope, row.Json), (row.Scope, row.ServerJson) })
            .Concat((await _db.Table<OutboxOperation>().Where(o => o.Kind == EntityKind.Icon).ToListAsync()).Select(o => (o.Scope, o.Json)));
        foreach (var (scope, json) in revisions)
        {
            if (string.IsNullOrEmpty(json)) continue;
            var icon = DataJson.Read<IconDefinition>(json);
            if (icon.IsBundled || Files.Exists(scope, icon.Filename, icon.ContentHash)) continue;
            var svg = await Files.ReadAsync(scope, icon.Filename);
            await Files.WriteAsync(scope, icon.Filename, svg, icon.ContentHash);
        }
        await _db.ExecuteAsync("PRAGMA user_version=3");
    }

    private async Task MigrateIconFilesAsync()
    {
        // Upgrade the first development schema without leaving SVG strings in any SQLite row.
        async Task<string> ConvertAsync(string scope, string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            using var value = System.Text.Json.JsonDocument.Parse(json);
            var icon = DataJson.Read<IconDefinition>(json);
            if (value.RootElement.TryGetProperty("svg", out var svgValue) && svgValue.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var svg = svgValue.GetString()!;
                icon = icon with { ContentHash = SvgValidation.Hash(svg) };
                await Files.WriteAsync(scope, icon.Filename, svg, icon.ContentHash);
            }
            return DataJson.Write(icon);
        }
        var entities = await _db.Table<EntityRow>().Where(e => e.Kind == EntityKind.Icon).ToListAsync();
        foreach (var entity in entities)
        {
            entity.Json = await ConvertAsync(entity.Scope, entity.Json);
            entity.ServerJson = await ConvertAsync(entity.Scope, entity.ServerJson);
        }
        var operations = await _db.Table<OutboxOperation>().Where(e => e.Kind == EntityKind.Icon).ToListAsync();
        foreach (var operation in operations) operation.Json = await ConvertAsync(operation.Scope, operation.Json);
        await _db.RunInTransactionAsync(db =>
        {
            foreach (var entity in entities) db.Update(entity);
            foreach (var operation in operations) db.Update(operation);
            db.Execute("PRAGMA user_version=3");
        });
        await _db.ExecuteAsync("VACUUM");
    }

    private async Task SaveAsync(string scope, EntityKind kind, string id, string json)
    {
        await _ready;
        var catalogChanged = false;
        await _db.RunInTransactionAsync(db =>
        {
            var key = $"{scope}|{kind}|{id}";
            var entity = db.Find<EntityRow>(key) ?? new EntityRow { Key = key, Scope = scope, Kind = kind, Id = id };
            catalogChanged = entity.Json != json;
            entity.Json = json;
            db.InsertOrReplace(entity);
            db.Insert(new OutboxOperation { Id = Guid.NewGuid().ToString("N"), Scope = scope, Kind = kind, EntityId = id, Json = json });
        });
        if (catalogChanged) CatalogChanged?.Invoke(this, new(scope, kind, id));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Copies local-only data once; operation IDs make interrupted/repeated merges safe.</summary>
    public async Task MergeAsync(string source, string destination)
    {
        if (source == destination) return;
        await _ready;
        var iconOperations = (await OutboxAsync(source)).Where(o => o.Kind == EntityKind.Icon).Select(o => DataJson.Read<IconDefinition>(o.Json));
        foreach (var icon in (await IconsAsync(source, true)).Where(i => !i.IsBundled).Concat(iconOperations))
            if (!Files.Exists(destination, icon.Filename, icon.ContentHash))
                await Files.WriteAsync(destination, icon.Filename, await ReadIconRevisionAsync(source, icon.Filename, icon.ContentHash), icon.ContentHash);
        var catalogChanged = false;
        await _db.RunInTransactionAsync(db =>
        {
            foreach (var entity in db.Table<EntityRow>().Where(e => e.Scope == source).ToList())
            {
                var targetKey = $"{destination}|{entity.Kind}|{entity.Id}";
                if (db.Find<EntityRow>(targetKey) is null)
                {
                    entity.Key = targetKey; entity.Scope = destination;
                    db.Insert(entity);
                    catalogChanged = true;
                }
            }
            foreach (var operation in db.Table<OutboxOperation>().Where(o => o.Scope == source && o.Stage == UploadStage.Pending).ToList())
            {
                operation.Scope = destination;
                db.Update(operation);
            }
            foreach (var operation in db.Table<OutboxOperation>().Where(o => o.Scope == destination && o.Stage == UploadStage.Pending).OrderBy(o => o.LocalSequence).ToList())
            {
                var entity = db.Find<EntityRow>($"{destination}|{operation.Kind}|{operation.EntityId}");
                if (entity is not null && entity.Json != operation.Json)
                {
                    entity.Json = operation.Json; db.Update(entity); catalogChanged = true;
                }
            }
        });
        if (catalogChanged) CatalogChanged?.Invoke(this, new(destination));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<List<OutboxOperation>> OutboxAsync(string scope)
    {
        await _ready;
        return await _db.Table<OutboxOperation>().Where(o => o.Scope == scope && o.Stage != UploadStage.Acknowledged).OrderBy(o => o.LocalSequence).ToListAsync();
    }

    public async Task<SyncState> StateAsync(string scope)
    {
        await _ready;
        return await _db.FindAsync<SyncState>(scope) ?? new SyncState { Scope = scope };
    }

    public async Task MarkUploadedAsync(long localSequence, long remoteSequence)
    {
        await _ready;
        CatalogChangedEventArgs? catalogChange = null;
        await _db.RunInTransactionAsync(db =>
        {
            var operation = db.Find<OutboxOperation>(localSequence) ?? throw new InvalidDataException("Операция не найдена.");
            operation.Stage = UploadStage.Uploaded; operation.RemoteSequence = remoteSequence; operation.LastError = "";
            db.Update(operation);
            var entity = db.Find<EntityRow>($"{operation.Scope}|{operation.Kind}|{operation.EntityId}");
            if (entity is null || entity.ServerSequence == 0) return;
            var newerLocal = db.Table<OutboxOperation>().Any(o => o.Scope == operation.Scope && o.EntityId == operation.EntityId && o.Kind == operation.Kind &&
                (o.Stage == UploadStage.Pending || (o.Stage == UploadStage.Uploaded && o.RemoteSequence > entity.ServerSequence)));
            // A lost upload response may be retried after a newer remote version was already received.
            if (!newerLocal && entity.Json != entity.ServerJson)
            {
                entity.Json = entity.ServerJson; db.Update(entity);
                catalogChange = new(operation.Scope, operation.Kind, operation.EntityId);
            }
        });
        if (catalogChange is not null) CatalogChanged?.Invoke(this, catalogChange);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task ApplyAsync(string scope, string uid, RemoteChange change)
    {
        await _ready;
        if (change.Kind == EntityKind.Product) DataJson.Read<Product>(change.Json).Validate();
        else
        {
            var icon = DataJson.Read<IconDefinition>(change.Json).Validate();
            if (change.Svg is null || icon.IsBundled || SvgValidation.Hash(change.Svg) != icon.ContentHash)
                throw new InvalidDataException("Файл иконки не соответствует метаданным.");
            await Files.WriteAsync(scope, change.EntityId, change.Svg, icon.ContentHash);
        }
        var catalogChanged = false;
        await _db.RunInTransactionAsync(db =>
        {
            var state = db.Find<SyncState>(scope) ?? new SyncState { Scope = scope };
            var inboxKey = $"{scope}|{change.Id}";
            if (change.Sequence <= state.Sequence)
            {
                if (db.Find<InboxRow>(inboxKey) is null)
                    throw new InvalidDataException("Нарушена последовательность синхронизации.");
                return;
            }
            if (change.Sequence != state.Sequence + 1)
                throw new InvalidDataException("В очереди изменений пропущено событие. Повторите синхронизацию.");
            var key = $"{scope}|{change.Kind}|{change.EntityId}";
            var entity = db.Find<EntityRow>(key) ?? new EntityRow { Key = key, Scope = scope, Id = change.EntityId, Kind = change.Kind };
            entity.ServerJson = change.Json;
            entity.ServerSequence = change.Sequence;
            var hasNewerLocal = db.Table<OutboxOperation>().Any(o => o.Scope == scope && o.EntityId == change.EntityId && o.Kind == change.Kind &&
                (o.Stage == UploadStage.Pending || (o.Stage == UploadStage.Uploaded && o.RemoteSequence > change.Sequence)));
            if (!hasNewerLocal && entity.Json != change.Json)
            {
                entity.Json = change.Json; catalogChanged = true;
            }
            db.InsertOrReplace(entity);
            db.Insert(new InboxRow { Key = inboxKey, Scope = scope, EventId = change.Id, Sequence = change.Sequence, NeedsAcknowledgment = change.AuthorUid != uid });
            state.Sequence = change.Sequence;
            db.InsertOrReplace(state);
        });
        if (catalogChanged) CatalogChanged?.Invoke(this, new(scope, change.Kind, change.EntityId));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<List<InboxRow>> AcknowledgmentsAsync(string scope)
    {
        await _ready;
        return await _db.Table<InboxRow>().Where(i => i.Scope == scope && i.NeedsAcknowledgment).OrderBy(i => i.Sequence).ToListAsync();
    }
    public async Task MarkAcknowledgedSentAsync(string key) { await _ready; await _db.ExecuteAsync("UPDATE Inbox SET NeedsAcknowledgment=0 WHERE Key=?", key); }
    public async Task MarkAcknowledgedAsync(long localSequence) { await _ready; await _db.ExecuteAsync("UPDATE Outbox SET Stage=? WHERE LocalSequence=?", UploadStage.Acknowledged, localSequence); }
    public async Task NotificationResultAsync(OutboxOperation operation, bool accepted, string error = "")
    {
        await _ready;
        var retry = DateTimeOffset.UtcNow.AddSeconds(Math.Min(900, 15 * Math.Pow(2, Math.Min(operation.Attempts, 6)))).ToUnixTimeSeconds();
        await _db.ExecuteAsync("UPDATE Outbox SET NotificationAccepted=?, NextNotificationAt=?, Attempts=Attempts+1, LastError=? WHERE LocalSequence=?",
            accepted, accepted ? 0 : retry, error, operation.LocalSequence);
    }
    public async Task RetryNotificationsAsync(string scope) { await _ready; await _db.ExecuteAsync("UPDATE Outbox SET NotificationAccepted=0, NextNotificationAt=0 WHERE Scope=? AND Stage=?", scope, UploadStage.Uploaded); }
    public async Task CompleteAsync(string scope)
    {
        await _ready;
        var state = await StateAsync(scope); state.LastSuccessAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await _db.InsertOrReplaceAsync(state);
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public async ValueTask DisposeAsync() { await _ready; await _db.CloseAsync(); }
}
