namespace FloatingTools.App.Services;

/// <summary>
/// Runs a release action once an engine has been idle for a while. Every use pushes the
/// deadline back (<see cref="Restart"/>); <see cref="Cancel"/> keeps the engine. The action
/// itself must re-check, under the engine's own lock, that nothing started meanwhile: the
/// timer only says "it has been quiet", never "it is safe". A callback that was already
/// queued when the countdown was cancelled or restarted is ignored (generation check).
/// </summary>
internal sealed class IdleReleaseTimer : IDisposable
{
    private readonly TimeProvider _time;
    private readonly Action _release;
    private readonly object _gate = new();
    private ITimer? _timer;
    private long _generation;
    private bool _disposed;

    public IdleReleaseTimer(TimeSpan idleDelay, Action release, TimeProvider? time = null)
    {
        if (idleDelay <= TimeSpan.Zero && idleDelay != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(idleDelay));
        IdleDelay = idleDelay;
        _release = release ?? throw new ArgumentNullException(nameof(release));
        _time = time ?? TimeProvider.System;
    }

    public TimeSpan IdleDelay { get; }

    public bool IsScheduled
    {
        get { lock (_gate) return _timer is not null; }
    }

    /// <summary>Starts (or restarts) the idle countdown.</summary>
    public void Restart()
    {
        if (IdleDelay == Timeout.InfiniteTimeSpan) return;
        lock (_gate)
        {
            if (_disposed) return;
            _timer?.Dispose();
            var generation = ++_generation;
            _timer = _time.CreateTimer(
                state => Elapsed((long)state!),
                generation,
                IdleDelay,
                Timeout.InfiniteTimeSpan);
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _generation++;
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Elapsed(long generation)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation) return;
            _timer?.Dispose();
            _timer = null;
        }

        try
        {
            _release();
        }
        catch
        {
            // A failed idle release only means the engine stays loaded.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _generation++;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
