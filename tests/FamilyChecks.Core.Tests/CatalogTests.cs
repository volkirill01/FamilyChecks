using System.Collections.ObjectModel;
using System.Collections.Specialized;
using FamilyChecks.Core;
using Xunit;

namespace FamilyChecks.Core.Tests;

public sealed class CatalogEventsTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("familychecks-catalog-").FullName;
    private LocalDatabase _database = null!;
    private readonly List<CatalogChangedEventArgs> _changes = [];
    private static Product Product() => new(Guid.NewGuid().ToString("N"), "Молоко", "square-list-svgrepo-com");
    public Task InitializeAsync()
    {
        _database = new LocalDatabase(Path.Combine(_directory, "catalog.db3"));
        _database.CatalogChanged += (_, change) => _changes.Add(change);
        return Task.CompletedTask;
    }
    public async Task DisposeAsync() { await _database.DisposeAsync(); Directory.Delete(_directory, true); }

    [Fact]
    public async Task SaveReportsScopeAndEntityOnlyWhenProjectionChanges()
    {
        var product = Product();
        await _database.SaveProductAsync("family", product);
        var change = Assert.Single(_changes);
        Assert.Equal("family", change.Scope); Assert.Equal(EntityKind.Product, change.Kind); Assert.Equal(product.Id, change.EntityId);
        await _database.SaveProductAsync("family", product);
        Assert.Single(_changes);
        await _database.SaveProductAsync("family", product with { Tags = ["еда"] });
        Assert.Equal(2, _changes.Count);
        await _database.SaveIconAsync("family", new("test_icon", ["тест"]), SvgTests.Safe);
        Assert.Equal(EntityKind.Icon, _changes[^1].Kind); Assert.Equal("test_icon", _changes[^1].EntityId);
    }

    [Fact]
    public async Task UploadEchoAcknowledgmentAndSyncCompletionDoNotInvalidateCatalog()
    {
        var product = Product();
        await _database.SaveProductAsync("family", product);
        var operation = Assert.Single(await _database.OutboxAsync("family"));
        _changes.Clear();
        var statusChanges = 0;
        _database.Changed += (_, _) => statusChanges++;
        await _database.MarkUploadedAsync(operation.LocalSequence, 1);
        await _database.ApplyAsync("family", "me", new(operation.Id, 1, "me", EntityKind.Product, product.Id, operation.Json));
        await _database.NotificationResultAsync(operation, true);
        await _database.MarkAcknowledgedAsync(operation.LocalSequence);
        await _database.CompleteAsync("family");
        Assert.Empty(_changes);
        Assert.True(statusChanges >= 3);
        Assert.Equal(1, (await _database.StateAsync("family")).Sequence);
        Assert.Empty(await _database.OutboxAsync("family"));
    }

    [Fact]
    public async Task RemoteEditInvalidatesOnceButDuplicateOrIdenticalSnapshotsDoNot()
    {
        var product = Product();
        var change = new RemoteChange(Guid.NewGuid().ToString("N"), 1, "other", EntityKind.Product, product.Id, DataJson.Write(product));
        await _database.ApplyAsync("family", "me", change);
        await _database.ApplyAsync("family", "me", change);
        await _database.ApplyAsync("family", "me", change with { Id = Guid.NewGuid().ToString("N"), Sequence = 2 });
        Assert.Single(_changes);
        await _database.ApplyAsync("family", "me", change with { Id = Guid.NewGuid().ToString("N"), Sequence = 3, Json = DataJson.Write(product with { Name = "Сыр" }) });
        Assert.Equal(2, _changes.Count);
        Assert.Equal("Сыр", Assert.Single(await _database.ProductsAsync("family")).Name);
    }

    [Fact]
    public async Task PendingLocalEditSuppressesRemoteInvalidationUntilProjectionActuallyChanges()
    {
        var product = Product();
        await _database.SaveProductAsync("family", product);
        var operation = Assert.Single(await _database.OutboxAsync("family"));
        _changes.Clear();
        await _database.ApplyAsync("family", "me", new(operation.Id, 1, "me", EntityKind.Product, product.Id, operation.Json));
        await _database.ApplyAsync("family", "me", new(Guid.NewGuid().ToString("N"), 2, "other", EntityKind.Product, product.Id, DataJson.Write(product with { Name = "Сыр" })));
        Assert.Empty(_changes);
        Assert.Equal(product.Name, Assert.Single(await _database.ProductsAsync("family")).Name);
        // A delayed upload response reveals that the received server edit is newer.
        await _database.MarkUploadedAsync(operation.LocalSequence, 1);
        Assert.Single(_changes);
        Assert.Equal("Сыр", Assert.Single(await _database.ProductsAsync("family")).Name);
    }

    [Fact]
    public async Task RepeatedMergeDoesNotInvalidateUnchangedDestination()
    {
        await _database.SaveProductAsync("local", Product());
        _changes.Clear();
        await _database.MergeAsync("local", "family");
        await _database.MergeAsync("local", "family");
        var change = Assert.Single(_changes);
        Assert.Equal("family", change.Scope); Assert.Null(change.Kind); Assert.Null(change.EntityId);
    }
}

public sealed class CatalogListProjectionTests
{
    private static Product Product(string id, string name = "Молоко") => new(id, name, "test_icon") { Tags = ["еда"] };

    [Fact]
    public void IdenticalDeserializedSnapshotsKeepExistingObjectsAndEmitNoCollectionEvents()
    {
        var product = Product("a");
        ObservableCollection<Product> target = [product];
        var notifications = 0;
        target.CollectionChanged += (_, _) => notifications++;
        CatalogListProjection.UpdateProducts(target, [DataJson.Read<Product>(DataJson.Write(product))]);
        Assert.Same(product, target[0]); Assert.Equal(0, notifications);
    }

    [Fact]
    public void EditedTagsReplaceOnlyTheChangedRow()
    {
        var first = Product("a"); var second = Product("b");
        ObservableCollection<Product> target = [first, second];
        var events = new List<NotifyCollectionChangedEventArgs>();
        target.CollectionChanged += (_, e) => events.Add(e);
        CatalogListProjection.UpdateProducts(target, [first with { Tags = ["new"] }, second]);
        Assert.Same(second, target[1]); Assert.Equal("new", target[0].Tags[0]);
        Assert.Equal(NotifyCollectionChangedAction.Replace, Assert.Single(events).Action);
    }

    [Fact]
    public void ReorderAddDeleteAndFilterNeverResetTheCollection()
    {
        var a = Product("a"); var b = Product("b"); var c = Product("c"); var d = Product("d");
        ObservableCollection<Product> target = [a, b, c];
        var actions = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);
        CatalogListProjection.UpdateProducts(target, [c, a, d]);
        Assert.Equal(new[] { "c", "a", "d" }, target.Select(p => p.Id));
        Assert.Same(c, target[0]); Assert.Same(a, target[1]);
        Assert.Contains(NotifyCollectionChangedAction.Move, actions);
        CatalogListProjection.UpdateProducts(target, [a]);
        Assert.Same(a, Assert.Single(target));
        CatalogListProjection.UpdateProducts(target, [a, b, c, d]);
        Assert.Equal(new[] { "a", "b", "c", "d" }, target.Select(p => p.Id));
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, actions);
    }

    [Fact]
    public void IconSnapshotComparesTagsByValueAndReplacesChangedRevision()
    {
        var icon = new IconDefinition("test_icon", ["еда"], ContentHash: "old");
        ObservableCollection<IconDefinition> target = [icon];
        var actions = new List<NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);
        CatalogListProjection.UpdateIcons(target, [icon with { Tags = ["еда"] }]);
        Assert.Same(icon, target[0]); Assert.Empty(actions);
        CatalogListProjection.UpdateIcons(target, [icon with { ContentHash = "new" }]);
        Assert.Equal("new", target[0].ContentHash);
        Assert.Equal(NotifyCollectionChangedAction.Replace, Assert.Single(actions));
    }
}
