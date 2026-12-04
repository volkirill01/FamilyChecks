using FamilyChecks.Core;
using Xunit;

namespace FamilyChecks.Core.Tests;

public sealed class StorageAndSyncTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("familychecks-tests-").FullName;
    private readonly List<LocalDatabase> _databases = [];
    private static readonly string Icon = "square-list-svgrepo-com";
    private static Product Product(string name = "Молоко") => new(Guid.NewGuid().ToString("N"), name, Icon);
    private LocalDatabase Database(string name = "local")
    {
        var database = new LocalDatabase(Path.Combine(_directory, name + ".db3"));
        _databases.Add(database); return database;
    }
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        foreach (var database in _databases) await database.DisposeAsync();
        Directory.Delete(_directory, true);
    }

    [Fact]
    public async Task ProductTagsPersistSearchAndSyncAsOneList()
    {
        var first = Database("tag-first"); var second = Database("tag-second"); var cloud = new FakeCloud();
        var a = new SyncIdentity("a", "a", "f"); var b = new SyncIdentity("b", "b", "f");
        var product = Product() with { Tags = IconCatalog.ParseTags("молочное, dairy, DAIRY, для кофе") };
        await first.SaveProductAsync(a.Scope, product);
        await new SyncEngine(first, cloud).RunAsync(a);
        await new SyncEngine(second, cloud).RunAsync(b);
        var received = Assert.Single(await second.ProductsAsync(b.Scope));
        Assert.Equal(new[] { "молочное", "dairy", "для кофе" }, received.Tags);
        Assert.True(IconCatalog.Matches(received, "молочное DAIRY"));
        Assert.False(IconCatalog.Matches(received, "dairy хлеб"));
        await first.SaveProductAsync(a.Scope, product with { Tags = ["новый", "new"] });
        await new SyncEngine(first, cloud).RunAsync(a);
        await new SyncEngine(second, cloud).RunAsync(b);
        Assert.Equal(new[] { "новый", "new" }, Assert.Single(await second.ProductsAsync(b.Scope)).Tags);
    }

    [Fact]
    public async Task ThirdSchemaMigrationUnifiesTagsWithoutLosingQueuedChanges()
    {
        var path = Path.Combine(_directory, "tags-migration.db3");
        var legacyIcon = DataJson.Write(new { filename = "legacy_icon", russianTags = new[] { "тест", "same" }, englishTags = new[] { "test", "SAME" }, isBundled = true });
        var legacyProduct = DataJson.Write(new { id = Guid.NewGuid().ToString("N"), name = "Молоко", icon = "legacy_icon", deleted = false });
        var operationId = Guid.NewGuid().ToString("N");
        using (var connection = new SQLite.SQLiteConnection(path))
        {
            connection.CreateTable<EntityRow>(); connection.CreateTable<OutboxOperation>(); connection.CreateTable<InboxRow>(); connection.CreateTable<SyncState>();
            connection.Insert(new EntityRow { Key = "local|Icon|legacy_icon", Scope = "local", Id = "legacy_icon", Kind = EntityKind.Icon, Json = legacyIcon, ServerJson = legacyIcon });
            connection.Insert(new EntityRow { Key = "local|Product|old", Scope = "local", Id = "old", Kind = EntityKind.Product, Json = legacyProduct });
            connection.Insert(new OutboxOperation { Id = operationId, Scope = "local", EntityId = "legacy_icon", Kind = EntityKind.Icon, Json = legacyIcon });
            connection.Execute("PRAGMA user_version=3");
        }
        var database = Database("tags-migration");
        var icon = (await database.IconsAsync("local")).Single(i => i.Filename == "legacy_icon");
        Assert.Equal(new[] { "тест", "same", "test" }, icon.Tags);
        Assert.Empty(Assert.Single(await database.ProductsAsync("local")).Tags);
        var operation = Assert.Single(await database.OutboxAsync("local"));
        Assert.Equal(operationId, operation.Id);
        Assert.Equal(icon.Tags, DataJson.Read<IconDefinition>(operation.Json).Tags);
        using var check = new SQLite.SQLiteConnection(path);
        Assert.Equal(4, check.ExecuteScalar<int>("PRAGMA user_version"));
        foreach (var row in check.Table<EntityRow>())
        {
            Assert.DoesNotContain("russianTags", row.Json); Assert.DoesNotContain("englishTags", row.ServerJson);
        }
        Assert.DoesNotContain("russianTags", operation.Json);
    }

    [Fact]
    public async Task ProductAndOutboxSurviveReopening()
    {
        var database = Database(); var product = Product();
        await database.SaveProductAsync("local", product);
        await database.DisposeAsync(); _databases.Remove(database);
        database = Database();
        Assert.Equivalent(product, Assert.Single(await database.ProductsAsync("local")));
        var operation = Assert.Single(await database.OutboxAsync("local"));
        Assert.Equivalent(product, DataJson.Read<Product>(operation.Json));
        Assert.Equal(UploadStage.Pending, operation.Stage);
    }
    [Fact]
    public async Task InvalidProductWritesNeitherRecordNorOperation()
    {
        var database = Database();
        await Assert.ThrowsAsync<ArgumentException>(() => database.SaveProductAsync("local", Product(" ")));
        Assert.Empty(await database.OutboxAsync("local")); Assert.Empty(await database.ProductsAsync("local"));
    }
    [Fact]
    public async Task InitialMergePreservesPendingProjectionOverAnExistingFamilyRecord()
    {
        var database = Database(); var product = Product("Серверная версия");
        await database.ApplyAsync("family", "b", new RemoteChange(Guid.NewGuid().ToString("N"), 1, "a", EntityKind.Product, product.Id, DataJson.Write(product)));
        await database.SaveProductAsync("local", product with { Name = "Локальное изменение" });
        await database.MergeAsync("local", "family");
        Assert.Equal("Локальное изменение", Assert.Single(await database.ProductsAsync("family")).Name);
    }
    [Fact]
    public async Task ProfilesDoNotShareProductsOrOperations()
    {
        var database = Database(); await database.SaveProductAsync("first", Product());
        Assert.Empty(await database.ProductsAsync("second")); Assert.Empty(await database.OutboxAsync("second"));
    }
    [Fact]
    public async Task RepeatedInitialMergeKeepsOneIdentityAndOneOperation()
    {
        var database = Database(); var product = Product();
        await database.SaveProductAsync("local", product);
        var original = Assert.Single(await database.OutboxAsync("local"));
        await database.MergeAsync("local", "family"); await database.MergeAsync("local", "family");
        Assert.Equivalent(product, Assert.Single(await database.ProductsAsync("family")));
        Assert.Equal(original.Id, Assert.Single(await database.OutboxAsync("family")).Id);
        Assert.Empty(await database.OutboxAsync("local"));
    }
    [Fact]
    public async Task ReceiveAndAcknowledgmentSurviveRestartWithoutDuplicateApply()
    {
        var database = Database(); var product = Product();
        var change = new RemoteChange(Guid.NewGuid().ToString("N"), 1, "sender", EntityKind.Product, product.Id, DataJson.Write(product));
        await database.ApplyAsync("family", "receiver", change);
        await database.DisposeAsync(); _databases.Remove(database); database = Database();
        await database.ApplyAsync("family", "receiver", change);
        Assert.Single(await database.ProductsAsync("family"));
        Assert.Single(await database.AcknowledgmentsAsync("family"));
        Assert.Equal(1, (await database.StateAsync("family")).Sequence);
    }
    [Fact]
    public async Task SequenceGapDoesNotAdvanceCheckpointOrAcknowledge()
    {
        var database = Database(); var product = Product();
        await Assert.ThrowsAsync<InvalidDataException>(() => database.ApplyAsync("family", "receiver",
            new RemoteChange(Guid.NewGuid().ToString("N"), 2, "sender", EntityKind.Product, product.Id, DataJson.Write(product))));
        Assert.Equal(0, (await database.StateAsync("family")).Sequence);
        Assert.Empty(await database.ProductsAsync("family")); Assert.Empty(await database.AcknowledgmentsAsync("family"));
    }
    [Fact]
    public async Task IncomingHistoryPreservesANewerPendingLocalEdit()
    {
        var database = Database(); var remote = Product("Старое название"); var local = remote with { Name = "Новое название" };
        await database.SaveProductAsync("family", local);
        await database.ApplyAsync("family", "receiver", new RemoteChange(Guid.NewGuid().ToString("N"), 1, "sender", EntityKind.Product, remote.Id, DataJson.Write(remote)));
        Assert.Equivalent(local, Assert.Single(await database.ProductsAsync("family")));
    }
    [Fact]
    public async Task NotificationAcceptanceDoesNotAcknowledgeRecipient()
    {
        var database = Database(); var cloud = new FakeCloud(); var identity = new SyncIdentity("family", "sender", "f");
        await database.SaveProductAsync(identity.Scope, Product());
        await new SyncEngine(database, cloud).RunAsync(identity);
        var operation = Assert.Single(await database.OutboxAsync(identity.Scope));
        Assert.Equal(UploadStage.Uploaded, operation.Stage); Assert.True(operation.NotificationAccepted);
        Assert.Equal(1, cloud.NotificationCount);
    }
    [Fact]
    public async Task RetryAfterLostUploadResponseReusesTheSameEvent()
    {
        var database = Database(); var cloud = new FakeCloud { LoseResponseOnce = true };
        var identity = new SyncIdentity("family", "sender", "f");
        await database.SaveProductAsync(identity.Scope, Product());
        var engine = new SyncEngine(database, cloud);
        await Assert.ThrowsAsync<IOException>(() => engine.RunAsync(identity));
        Assert.Equal(UploadStage.Pending, Assert.Single(await database.OutboxAsync(identity.Scope)).Stage);
        await engine.RunAsync(identity);
        Assert.Single(cloud.Events); Assert.Equal(UploadStage.Uploaded, Assert.Single(await database.OutboxAsync(identity.Scope)).Stage);
    }
    [Fact]
    public async Task LostResponseThenNewerRemoteEditStillConverges()
    {
        var first = Database("first"); var second = Database("second"); var cloud = new FakeCloud { LoseResponseOnce = true };
        var a = new SyncIdentity("a", "a", "f"); var b = new SyncIdentity("b", "b", "f");
        var product = Product(); var engineA = new SyncEngine(first, cloud); var engineB = new SyncEngine(second, cloud);
        await first.SaveProductAsync(a.Scope, product);
        await Assert.ThrowsAsync<IOException>(() => engineA.RunAsync(a));
        await engineB.RunAsync(b);
        await second.SaveProductAsync(b.Scope, product with { Name = "Более поздняя версия" });
        await engineB.RunAsync(b); await engineA.RunAsync(a);
        Assert.Equal("Более поздняя версия", Assert.Single(await first.ProductsAsync(a.Scope)).Name);
        Assert.Equal(2, cloud.Events.Count);
    }
    [Fact]
    public async Task TwoPhonesConvergeAndAcknowledgeOnlyAfterLocalCommit()
    {
        var first = Database("first"); var second = Database("second"); var cloud = new FakeCloud();
        var a = new SyncIdentity("family-a", "a", "f"); var b = new SyncIdentity("family-b", "b", "f");
        var product = Product(); await first.SaveProductAsync(a.Scope, product);
        await new SyncEngine(first, cloud).RunAsync(a);
        Assert.False(cloud.Acknowledgments.ContainsKey("b"));
        await new SyncEngine(second, cloud).RunAsync(b);
        Assert.Equivalent(product, Assert.Single(await second.ProductsAsync(b.Scope)));
        await new SyncEngine(first, cloud).RunAsync(a);
        Assert.Empty(await first.OutboxAsync(a.Scope));
    }
    [Fact]
    public async Task ConcurrentEditsAndDeletionFollowServerUploadOrder()
    {
        var first = Database("first"); var second = Database("second"); var cloud = new FakeCloud();
        var a = new SyncIdentity("a", "a", "f"); var b = new SyncIdentity("b", "b", "f");
        var product = Product(); var engineA = new SyncEngine(first, cloud); var engineB = new SyncEngine(second, cloud);
        await first.SaveProductAsync(a.Scope, product); await engineA.RunAsync(a); await engineB.RunAsync(b);
        await first.SaveProductAsync(a.Scope, product with { Name = "Первое изменение", Deleted = true });
        await second.SaveProductAsync(b.Scope, product with { Name = "Последнее изменение" });
        await engineA.RunAsync(a); await engineB.RunAsync(b); await engineA.RunAsync(a);
        Assert.Equal("Последнее изменение", Assert.Single(await first.ProductsAsync(a.Scope)).Name);
        Assert.Equal(await first.ProductsAsync(a.Scope), await second.ProductsAsync(b.Scope));
    }
    [Fact]
    public async Task FailedAcknowledgmentIsRetriedAfterAppliedDataIsDurable()
    {
        var database = Database(); var cloud = new FakeCloud { FailAcknowledgmentOnce = true }; var product = Product();
        cloud.Events.Add(new RemoteChange(Guid.NewGuid().ToString("N"), 1, "a", EntityKind.Product, product.Id, DataJson.Write(product)));
        var identity = new SyncIdentity("b", "b", "f"); var engine = new SyncEngine(database, cloud);
        await Assert.ThrowsAsync<IOException>(() => engine.RunAsync(identity));
        Assert.Single(await database.ProductsAsync(identity.Scope)); Assert.Single(await database.AcknowledgmentsAsync(identity.Scope));
        await engine.RunAsync(identity); Assert.Empty(await database.AcknowledgmentsAsync(identity.Scope));
    }
    [Fact]
    public async Task ImportedIconArrivesBeforeItsProductAndRemainsImmutable()
    {
        var database = Database(); var cloud = new FakeCloud(); var identity = new SyncIdentity("a", "a", "f");
        var icon = new IconDefinition("custom_icon", ["молоко", "milk"]);
        cloud.IconContents[icon.Filename] = SvgTests.Safe;
        await database.SaveIconAsync(identity.Scope, icon, SvgTests.Safe);
        await database.SaveProductAsync(identity.Scope, Product() with { Icon = icon.Filename });
        await new SyncEngine(database, cloud).RunAsync(identity);
        Assert.Equal(EntityKind.Icon, cloud.Events[0].Kind); Assert.Equal(EntityKind.Product, cloud.Events[1].Kind);
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.SaveIconAsync(identity.Scope, icon, SvgTests.Safe));
        var receiver = Database("receiver"); await new SyncEngine(receiver, cloud).RunAsync(new SyncIdentity("b", "b", "f"));
        Assert.Equal(SvgTests.Safe, await receiver.ReadIconSvgAsync("b", icon.Filename));
        Assert.True(File.Exists(receiver.Files.PathFor("b", icon.Filename, SvgValidation.Hash(SvgTests.Safe))));
        var metadata = DataJson.Write((await receiver.IconsAsync("b")).Single(i => i.Filename == icon.Filename));
        Assert.DoesNotContain("<svg", metadata);
        Assert.DoesNotContain("svg", metadata);
    }
    [Fact]
    public async Task IconFilesFollowTheResumableInitialMerge()
    {
        var database = Database(); var icon = new IconDefinition("private_icon", ["тест", "test"]);
        await database.SaveIconAsync("local", icon, SvgTests.Safe);
        await database.MergeAsync("local", "family"); await database.MergeAsync("local", "family");
        Assert.Equal(SvgTests.Safe, await database.ReadIconSvgAsync("family", icon.Filename));
        Assert.Single(await database.OutboxAsync("family"));
        Assert.DoesNotContain("svg", Assert.Single(await database.OutboxAsync("family")).Json);
    }
    [Fact]
    public async Task FirstSchemaMigrationMovesSvgOutOfEveryDatabaseRow()
    {
        var path = Path.Combine(_directory, "migration.db3");
        var legacy = DataJson.Write(new { filename = "legacy_icon", russianTags = new[] { "тест" }, englishTags = new[] { "test" }, svg = SvgTests.Safe });
        using (var connection = new SQLite.SQLiteConnection(path))
        {
            connection.CreateTable<EntityRow>(); connection.CreateTable<OutboxOperation>(); connection.CreateTable<InboxRow>(); connection.CreateTable<SyncState>();
            connection.Insert(new EntityRow { Key = "local|Icon|legacy_icon", Scope = "local", Id = "legacy_icon", Kind = EntityKind.Icon, Json = legacy, ServerJson = legacy });
            connection.Insert(new OutboxOperation { Id = Guid.NewGuid().ToString("N"), Scope = "local", EntityId = "legacy_icon", Kind = EntityKind.Icon, Json = legacy });
            connection.Execute("PRAGMA user_version=1");
        }
        var database = Database("migration");
        Assert.Equal(SvgTests.Safe, await database.ReadIconSvgAsync("local", "legacy_icon"));
        Assert.DoesNotContain("svg", Assert.Single(await database.OutboxAsync("local")).Json);
        using var check = new SQLite.SQLiteConnection(path);
        foreach (var row in check.Table<EntityRow>()) { Assert.DoesNotContain("<svg", row.Json); Assert.DoesNotContain("<svg", row.ServerJson); }
        Assert.Equal(4, check.ExecuteScalar<int>("PRAGMA user_version"));
    }
    [Fact]
    public async Task QueuedIconEditsKeepEachSvgRevisionAsASeparateFile()
    {
        var database = Database(); var icon = new IconDefinition("editable_icon", ["тест", "test"]);
        var secondSvg = SvgTests.Safe.Replace("M0 0L24 24", "M0 24L24 0");
        await database.SaveIconAsync("local", icon, SvgTests.Safe);
        await database.SaveIconAsync("local", icon with { Tags = ["новый тег"] }, secondSvg, true);
        var queued = await database.OutboxAsync("local");
        Assert.Equal(2, queued.Count);
        Assert.Equal(SvgTests.Safe, await database.ReadIconRevisionAsync("local", icon.Filename, DataJson.Read<IconDefinition>(queued[0].Json).ContentHash));
        Assert.Equal(secondSvg, await database.ReadIconRevisionAsync("local", icon.Filename, DataJson.Read<IconDefinition>(queued[1].Json).ContentHash));
        await database.MergeAsync("local", "family");
        Assert.Equal(SvgTests.Safe, await database.ReadIconRevisionAsync("family", icon.Filename, DataJson.Read<IconDefinition>(queued[0].Json).ContentHash));
    }
    [Fact]
    public async Task DeletedIconIsHiddenButItsFileRemainsAvailableToExistingProducts()
    {
        var database = Database(); var icon = new IconDefinition("kept_icon", ["тест", "test"]);
        await database.SaveIconAsync("local", icon, SvgTests.Safe);
        await database.SaveProductAsync("local", Product() with { Icon = icon.Filename });
        await database.SaveIconAsync("local", icon with { Deleted = true }, SvgTests.Safe, true);
        Assert.DoesNotContain(await database.IconsAsync("local"), item => item.Filename == icon.Filename);
        Assert.Equal(SvgTests.Safe, await database.ReadIconSvgAsync("local", icon.Filename));
        Assert.Single(await database.ProductsAsync("local"));
    }
    [Fact]
    public async Task EditingABundledIconCreatesAnAccountScopedOverride()
    {
        var database = Database(); var builtin = (await database.IconsAsync("a")).First();
        await database.Files.WriteAsync(IconFiles.BundledScope, builtin.Filename, SvgTests.Safe);
        await database.SaveIconAsync("a", builtin with { Tags = ["мой тег"] }, SvgTests.Safe, true);
        var changed = (await database.IconsAsync("a")).Single(i => i.Filename == builtin.Filename);
        Assert.False(changed.IsBundled); Assert.Equal("мой тег", changed.Tags[0]);
        Assert.True((await database.IconsAsync("b")).Single(i => i.Filename == builtin.Filename).IsBundled);
        Assert.Equal((await database.IconsAsync("b")).Count, (await database.IconsAsync("a")).Count);
    }
    [Fact]
    public async Task IconEditsAndDeletionConvergeAcrossPhones()
    {
        var first = Database("first"); var second = Database("second"); var cloud = new FakeCloud();
        var a = new SyncIdentity("a", "a", "f"); var b = new SyncIdentity("b", "b", "f");
        var icon = new IconDefinition("shared_editable", ["первый тег", "first"]);
        var replacement = SvgTests.Safe.Replace("M0 0L24 24", "M0 24L24 0");
        cloud.IconContents[icon.Filename] = SvgTests.Safe;
        cloud.IconContents[SvgValidation.Hash(SvgTests.Safe)] = SvgTests.Safe;
        cloud.IconContents[SvgValidation.Hash(replacement)] = replacement;
        await first.SaveIconAsync(a.Scope, icon, SvgTests.Safe);
        await new SyncEngine(first, cloud).RunAsync(a); await new SyncEngine(second, cloud).RunAsync(b);
        await first.SaveIconAsync(a.Scope, icon with { Tags = ["изменённый тег"] }, replacement, true);
        await new SyncEngine(first, cloud).RunAsync(a); await new SyncEngine(second, cloud).RunAsync(b);
        Assert.Equal(replacement, await second.ReadIconSvgAsync(b.Scope, icon.Filename));
        await first.SaveIconAsync(a.Scope, icon with { Deleted = true }, replacement, true);
        await new SyncEngine(first, cloud).RunAsync(a); await new SyncEngine(second, cloud).RunAsync(b);
        Assert.DoesNotContain(await second.IconsAsync(b.Scope), item => item.Filename == icon.Filename);
        Assert.Equal(replacement, await second.ReadIconSvgAsync(b.Scope, icon.Filename));
    }
    [Fact]
    public async Task CancellationLeavesLocalChangesPending()
    {
        var database = Database(); await database.SaveProductAsync("a", Product());
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SyncEngine(database, new FakeCloud()).RunAsync(new SyncIdentity("a", "a", "f"), cancellation.Token));
        Assert.Equal(UploadStage.Pending, Assert.Single(await database.OutboxAsync("a")).Stage);
    }
}

internal sealed class FakeCloud : ICloudSync
{
    public List<RemoteChange> Events { get; } = [];
    public Dictionary<string, long> Acknowledgments { get; } = [];
    public int NotificationCount { get; private set; }
    public bool LoseResponseOnce { get; set; }
    public bool FailAcknowledgmentOnce { get; set; }
    public Dictionary<string, string> IconContents { get; } = [];
    public Task<long> UploadAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken)
    {
        var existing = Events.FirstOrDefault(e => e.Id == operation.Id);
        if (existing is not null) return Task.FromResult(existing.Sequence);
        var sequence = Events.Count + 1;
        Events.Add(new RemoteChange(operation.Id, sequence, identity.Uid, operation.Kind, operation.EntityId, operation.Json,
            operation.Kind == EntityKind.Icon ? IconContents.GetValueOrDefault(DataJson.Read<IconDefinition>(operation.Json).ContentHash, IconContents[operation.EntityId]) : null));
        if (LoseResponseOnce) { LoseResponseOnce = false; throw new IOException("Lost response"); }
        return Task.FromResult((long)sequence);
    }
    public Task<IReadOnlyList<RemoteChange>> ReadChangesAsync(SyncIdentity identity, long after, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RemoteChange>>(Events.Where(e => e.Sequence > after).Take(100).ToArray());
    public Task AcknowledgeAsync(SyncIdentity identity, InboxRow inbox, CancellationToken cancellationToken)
    {
        if (FailAcknowledgmentOnce) { FailAcknowledgmentOnce = false; throw new IOException("Retry acknowledgment"); }
        Acknowledgments[identity.Uid] = Math.Max(Acknowledgments.GetValueOrDefault(identity.Uid), inbox.Sequence); return Task.CompletedTask;
    }
    public Task<bool> IsAcknowledgedAsync(SyncIdentity identity, OutboxOperation operation, CancellationToken cancellationToken) =>
        Task.FromResult(Acknowledgments.Any(pair => pair.Key != identity.Uid && pair.Value >= operation.RemoteSequence));
    public Task<bool> NotifyAsync(SyncIdentity identity, string eventId, CancellationToken cancellationToken) { NotificationCount++; return Task.FromResult(true); }
}
