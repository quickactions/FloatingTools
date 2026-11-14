namespace FloatingTools.App.Services.Pdf.Pdfium;

/// <summary>How soon queued PDFium work runs; lower first, then in arrival order.</summary>
internal enum PdfWorkPriority
{
    /// <summary>Opening, closing, hit-testing under the pointer: the user is waiting.</summary>
    Interactive = 0,
    /// <summary>A page that is on screen.</summary>
    Visible = 1,
    /// <summary>A page next to the viewport, rendered ahead of scrolling.</summary>
    Prefetch = 2,
    /// <summary>Search indexing and other work nobody watches.</summary>
    Background = 3
}

/// <summary>
/// The one thread on which every PDFium call runs. "None of the PDFium APIs are thread-safe"
/// (fpdfview.h), so FloatingTools serializes them globally: work for every open document goes
/// through this queue, one item at a time, highest priority first. Work whose token is
/// cancelled before it starts never runs. The thread is a background thread, so it never keeps
/// the process alive; <see cref="Dispose"/> lets queued work finish its current item, fails the
/// rest, then runs the shutdown action (FPDF_DestroyLibrary).
/// </summary>
internal sealed class PdfiumThread : IDisposable
{
    private readonly PriorityQueue<WorkItem, (int Priority, long Sequence)> _queue = new();
    private readonly object _gate = new();
    private readonly Thread _thread;
    private readonly Action? _onStart;
    private readonly Action? _onStop;
    private long _sequence;
    private bool _stopping;

    public PdfiumThread(Action? onStart = null, Action? onStop = null)
    {
        _onStart = onStart;
        _onStop = onStop;
        _thread = new Thread(Run) { IsBackground = true, Name = "FloatingTools PDFium" };
        _thread.Start();
    }

    public int ManagedThreadId => _thread.ManagedThreadId;

    public bool IsCurrentThread => Environment.CurrentManagedThreadId == _thread.ManagedThreadId;

    public Task<T> InvokeAsync<T>(Func<T> work, PdfWorkPriority priority, CancellationToken cancellationToken = default)
    {
        var item = new WorkItem<T>(work, cancellationToken);
        lock (_gate)
        {
            if (_stopping) throw new ObjectDisposedException(nameof(PdfiumThread));
            _queue.Enqueue(item, ((int)priority, _sequence++));
            Monitor.Pulse(_gate);
        }

        if (cancellationToken.CanBeCanceled)
            item.Registration = cancellationToken.Register(static state => ((WorkItem)state!).CancelIfPending(), item);
        return item.Task;
    }

    public Task InvokeAsync(Action work, PdfWorkPriority priority, CancellationToken cancellationToken = default) =>
        InvokeAsync<bool>(() => { work(); return true; }, priority, cancellationToken);

    public int PendingCount
    {
        get { lock (_gate) return _queue.Count; }
    }

    private void Run()
    {
        _onStart?.Invoke();
        try
        {
            while (true)
            {
                WorkItem item;
                lock (_gate)
                {
                    while (_queue.Count == 0 && !_stopping) Monitor.Wait(_gate);
                    if (_queue.Count == 0) break;
                    item = _queue.Dequeue();
                }

                item.Execute();
            }
        }
        finally
        {
            try { _onStop?.Invoke(); } catch { /* shutdown never throws out of the thread */ }
        }
    }

    /// <summary>Runs what is queued (the closes of open documents first), then stops the thread.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            Monitor.Pulse(_gate);
        }

        if (!IsCurrentThread) _thread.Join(TimeSpan.FromSeconds(5));
    }

    private abstract class WorkItem
    {
        public CancellationTokenRegistration Registration { get; set; }
        public abstract void Execute();
        public abstract void CancelIfPending();
    }

    private sealed class WorkItem<T>(Func<T> work, CancellationToken token) : WorkItem
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _state; // 0 pending, 1 running/done, 2 cancelled

        public Task<T> Task => _completion.Task;

        public override void Execute()
        {
            if (Interlocked.CompareExchange(ref _state, 1, 0) != 0) return;
            Registration.Dispose();
            if (token.IsCancellationRequested)
            {
                _completion.TrySetCanceled(token);
                return;
            }

            try
            {
                _completion.TrySetResult(work());
            }
            catch (OperationCanceledException exception)
            {
                _completion.TrySetCanceled(exception.CancellationToken);
            }
            catch (Exception exception)
            {
                _completion.TrySetException(exception);
            }
        }

        public override void CancelIfPending()
        {
            if (Interlocked.CompareExchange(ref _state, 2, 0) == 0) _completion.TrySetCanceled(token);
        }
    }
}
