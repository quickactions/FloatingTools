using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FloatingTools.App.Services.History;

/// <summary>
/// The single undo notice ("Note deleted — Undo", "3 notes deleted — Undo"). A new message
/// replaces the one showing (notices never stack). It hides by itself after a few seconds,
/// waits while the pointer or the keyboard is on it, and can be dismissed. Its Undo acts on
/// the context of the action it describes, never on another tool. Ctrl+Z keeps working after
/// the notice is gone: the notice only shows the history, it does not hold it.
/// </summary>
public sealed partial class UndoNoticeModel : ObservableObject
{
    public static readonly TimeSpan ActionDuration = TimeSpan.FromSeconds(7);
    public static readonly TimeSpan InformationDuration = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan FailureDuration = TimeSpan.FromSeconds(9);

    private readonly ApplicationHistory _history;
    private readonly DispatcherTimer _timer;
    private bool _held;
    private bool _expired;

    [ObservableProperty] private string _message = string.Empty;
    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _isFailure;
    [ObservableProperty] private HistoryContext _context;

    public UndoNoticeModel(ApplicationHistory history, Dispatcher? dispatcher = null)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher ?? Dispatcher.CurrentDispatcher);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _expired = true;
            if (!_held) Dismiss();
        };
        _history.Changed += OnHistoryChanged;
    }

    /// <summary>Durations can be shortened by tests.</summary>
    internal Func<HistoryChangeKind, TimeSpan> DurationFor { get; set; } = kind => kind switch
    {
        HistoryChangeKind.Recorded or HistoryChangeKind.Redone => ActionDuration,
        HistoryChangeKind.Failed => FailureDuration,
        _ => InformationDuration
    };

    public void Dismiss()
    {
        _timer.Stop();
        IsVisible = false;
        CanUndo = false;
    }

    /// <summary>While the pointer is over the notice or the keyboard is on it, it stays.</summary>
    public void SetHeld(bool held)
    {
        _held = held;
        if (!held && _expired && IsVisible) Dismiss();
    }

    /// <summary>The notice's Undo: undoes the action it shows, in that action's own context.</summary>
    public async Task<HistoryResult> UndoAsync()
    {
        if (!IsVisible || !CanUndo) return HistoryResult.Nothing();
        CanUndo = false;
        return await _history.UndoAsync(Context);
    }

    private void OnHistoryChanged(object? sender, HistoryChange change)
    {
        Context = change.Context;
        Message = change.Message;
        IsFailure = change.Kind == HistoryChangeKind.Failed;
        CanUndo = change.Kind is HistoryChangeKind.Recorded or HistoryChangeKind.Redone && _history.CanUndo(change.Context);
        IsVisible = Message.Length > 0;
        _expired = false;
        _timer.Stop();
        if (!IsVisible) return;
        _timer.Interval = DurationFor(change.Kind);
        _timer.Start();
    }
}
