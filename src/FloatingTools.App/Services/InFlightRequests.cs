namespace FloatingTools.App.Services;

/// <summary>
/// Joins identical requests while one is running: the second caller waits for the first
/// caller's result instead of sending again. Each caller can still cancel its own wait; the
/// shared request is cancelled only when every caller has stopped waiting.
/// </summary>
internal sealed class InFlightRequests<TKey, TResult> where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, Entry> _entries = [];

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public async Task<TResult> RunAsync(
        TKey key,
        Func<CancellationToken, Task<TResult>> start,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        cancellationToken.ThrowIfCancellationRequested();
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out entry!))
            {
                entry = new Entry();
                _entries[key] = entry;
                entry.Task = StartAsync(key, entry, start);
            }

            entry.Waiters++;
        }

        try
        {
            return await entry.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                entry.Waiters--;
                if (entry.Waiters == 0 && !entry.Task.IsCompleted)
                {
                    // Nobody wants it any more: stop it, and let the next request start afresh.
                    if (_entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                        _entries.Remove(key);
                    entry.Cancellation.Cancel();
                }
            }
        }
    }

    private async Task<TResult> StartAsync(TKey key, Entry entry, Func<CancellationToken, Task<TResult>> start)
    {
        try
        {
            await Task.Yield(); // never run the request under the lock
            return await start(entry.Cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                    _entries.Remove(key);
            }
        }
    }

    private sealed class Entry
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<TResult> Task { get; set; } = null!;
        public int Waiters { get; set; }
    }
}
