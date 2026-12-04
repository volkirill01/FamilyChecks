namespace FamilyChecks.Core;

/// <summary>Shares background loads and retains a bounded LRU of unused disposable resources.</summary>
public sealed class AsyncResourceCache<TKey, TValue>(int capacity) where TKey : notnull where TValue : class, IDisposable
{
    private sealed class Entry(Lazy<Task<TValue>> value)
    {
        public Lazy<Task<TValue>> Value { get; } = value;
        public int Users;
        public long LastUse;
    }
    private readonly object _gate = new();
    private readonly Dictionary<TKey, Entry> _entries = [];
    private long _clock;

    public async Task<Lease> AcquireAsync(TKey key, Func<Task<TValue>> load, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out entry!))
            {
                entry = new(new Lazy<Task<TValue>>(() => StartLoad(load)));
                _entries.Add(key, entry);
            }
            entry.Users++;
            entry.LastUse = ++_clock;
        }
        try
        {
            var value = await entry.Value.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Lease(value, () => Release(entry));
        }
        catch { Release(entry); throw; }
    }

    private Task<TValue> StartLoad(Func<Task<TValue>> load)
    {
        var task = Task.Run(load);
        _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception; // Observe failures even when every caller cancelled its wait.
            Trim(scanFailures: !completed.IsCompletedSuccessfully);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private void Release(Entry entry)
    {
        lock (_gate) { entry.Users--; entry.LastUse = ++_clock; }
        Trim(scanFailures: entry.Value.IsValueCreated && entry.Value.Value.IsCompleted && !entry.Value.Value.IsCompletedSuccessfully);
    }

    private void Trim(bool scanFailures = false)
    {
        List<TValue>? removed = null;
        lock (_gate)
        {
            if (scanFailures)
                foreach (var pair in _entries.Where(pair => pair.Value.Users == 0 && pair.Value.Value.IsValueCreated &&
                    pair.Value.Value.Value.IsCompleted && !pair.Value.Value.Value.IsCompletedSuccessfully).ToArray())
                    _entries.Remove(pair.Key);
            while (_entries.Count > Math.Max(0, capacity))
            {
                var unused = _entries.Where(pair => pair.Value.Users == 0 && pair.Value.Value.IsValueCreated &&
                    pair.Value.Value.Value.IsCompletedSuccessfully).OrderBy(pair => pair.Value.LastUse).Take(1).ToArray();
                if (unused.Length == 0) break; // Visible cells pin their images until detached/recycled.
                var pair = unused[0];
                _entries.Remove(pair.Key);
                (removed ??= []).Add(pair.Value.Value.Value.Result);
            }
        }
        if (removed is not null) foreach (var resource in removed) resource.Dispose();
    }

    public sealed class Lease(TValue value, Action release) : IDisposable
    {
        private Action? _release = release;
        public TValue Value { get; } = value;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
