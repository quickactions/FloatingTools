using System.Threading;

namespace FloatingTools.App.Services;

/// <summary>
/// One FloatingTools per user and data folder. Two copies would load the same notes, chats and
/// settings and overwrite each other's saves, and a controller could not tell which one it
/// addressed. A second launch asks the running copy to show itself, then exits before it reads
/// or writes anything.
///
/// The names derive from <see cref="AppDataLocation.InstanceHash(string?)"/>, so a test copy with
/// its own data folder is a separate instance and never touches the user's.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activation;
    private RegisteredWaitHandle? _registration;
    private bool _owned;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle activation, bool owned)
    {
        _mutex = mutex;
        _activation = activation;
        _owned = owned;
    }

    /// <summary>True when this process is the instance (the first one).</summary>
    public bool IsFirstInstance => _owned;

    public static string MutexName(string hash) => $@"Local\FloatingTools.Instance-{hash}";

    public static string ActivationEventName(string hash) => $@"Local\FloatingTools.Activate-{hash}";

    public static SingleInstanceGuard Acquire(string? scope) => AcquireByHash(AppDataLocation.InstanceHash(scope));

    internal static SingleInstanceGuard AcquireByHash(string hash)
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName(hash));
        bool owned;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous instance ended without releasing it (a crash): this one owns it now.
            owned = true;
        }

        var activation = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName(hash));
        return new SingleInstanceGuard(mutex, activation, owned);
    }

    /// <summary>Asks the running instance to show itself (a second launch does this, then exits).</summary>
    public void SignalFirstInstance()
    {
        if (!_owned) _activation.Set();
    }

    /// <summary>
    /// Calls <paramref name="onActivationRequested"/> (on a thread-pool thread) whenever a second
    /// launch asks this instance to show itself.
    /// </summary>
    public void ListenForActivation(Action onActivationRequested)
    {
        ArgumentNullException.ThrowIfNull(onActivationRequested);
        if (!_owned || _registration is not null) return;
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _activation,
            (_, _) => onActivationRequested(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _registration = null;
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { /* released by another thread's exit already */ }
            _owned = false;
        }

        _mutex.Dispose();
        _activation.Dispose();
    }
}
