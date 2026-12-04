using FamilyChecks.Core;
using Xunit;

namespace FamilyChecks.Core.Tests;

public sealed class AsyncResourceCacheTests
{
    private sealed class Resource : IDisposable
    {
        public int Disposals;
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() { Interlocked.Increment(ref Disposals); Disposed.TrySetResult(); }
    }

    [Fact]
    public async Task ConcurrentCellsAndWarmRecyclingShareOneLoadAndDecodedResource()
    {
        var cache = new AsyncResourceCache<string, Resource>(2);
        var ready = new TaskCompletionSource<Resource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<Resource> Load() { Interlocked.Increment(ref calls); return ready.Task; }
        var pending = Enumerable.Range(0, 20).Select(_ => cache.AcquireAsync("icon", Load)).ToArray();
        var resource = new Resource(); ready.SetResult(resource);
        var leases = await Task.WhenAll(pending);
        Assert.Equal(1, calls);
        foreach (var lease in leases) { Assert.Same(resource, lease.Value); lease.Dispose(); lease.Dispose(); }
        using var recycled = await cache.AcquireAsync("icon", Load);
        Assert.Same(resource, recycled.Value); Assert.Equal(1, calls); Assert.Equal(0, resource.Disposals);
    }

    [Fact]
    public async Task CancellingRecycledCellDoesNotCancelAnotherCellsLoad()
    {
        var cache = new AsyncResourceCache<string, Resource>(2);
        var ready = new TaskCompletionSource<Resource>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var recycled = cache.AcquireAsync("icon", () => ready.Task, cancellation.Token);
        var visible = cache.AcquireAsync("icon", () => throw new InvalidOperationException("Duplicate load"));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recycled);
        var resource = new Resource(); ready.SetResult(resource);
        using var lease = await visible;
        Assert.Same(resource, lease.Value); Assert.Equal(0, resource.Disposals);
    }

    [Fact]
    public async Task LeastRecentlyUsedIdleImageIsDisposedButVisibleImagesStayPinned()
    {
        var cache = new AsyncResourceCache<string, Resource>(2);
        var a = new Resource(); var b = new Resource(); var c = new Resource();
        (await cache.AcquireAsync("a", () => Task.FromResult(a))).Dispose();
        (await cache.AcquireAsync("b", () => Task.FromResult(b))).Dispose();
        using var pinned = await cache.AcquireAsync("a", () => throw new InvalidOperationException("Cache miss"));
        using var newest = await cache.AcquireAsync("c", () => Task.FromResult(c));
        await b.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, b.Disposals); Assert.Equal(0, a.Disposals); Assert.Equal(0, c.Disposals);
    }

    [Fact]
    public async Task OverCapacityVisibleImagesAreReleasedOnlyAfterLastCellDetaches()
    {
        var cache = new AsyncResourceCache<string, Resource>(0);
        var resource = new Resource();
        var first = await cache.AcquireAsync("icon", () => Task.FromResult(resource));
        var second = await cache.AcquireAsync("icon", () => throw new InvalidOperationException("Cache miss"));
        first.Dispose(); first.Dispose();
        Assert.Equal(0, resource.Disposals);
        second.Dispose();
        Assert.Equal(1, resource.Disposals);
    }

    [Fact]
    public async Task AbandonedBackgroundLoadIsDisposedWhenItEventuallyCompletes()
    {
        var cache = new AsyncResourceCache<string, Resource>(0);
        var ready = new TaskCompletionSource<Resource>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var pending = cache.AcquireAsync("icon", () => ready.Task, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        var resource = new Resource(); ready.SetResult(resource);
        await resource.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, resource.Disposals);
    }

    [Fact]
    public async Task FailedLoadsCanBeRetriedAndDifferentRevisionsHaveSeparateImages()
    {
        var cache = new AsyncResourceCache<string, Resource>(3);
        await Assert.ThrowsAsync<IOException>(() => cache.AcquireAsync("icon-v1", () => Task.FromException<Resource>(new IOException())));
        using var first = await cache.AcquireAsync("icon-v1", () => Task.FromResult(new Resource()));
        using var edited = await cache.AcquireAsync("icon-v2", () => Task.FromResult(new Resource()));
        using var dark = await cache.AcquireAsync("icon-v2-dark", () => Task.FromResult(new Resource()));
        Assert.NotSame(first.Value, edited.Value); Assert.NotSame(edited.Value, dark.Value);
    }
}
