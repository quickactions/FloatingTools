using System.Diagnostics;

namespace FloatingTools.App.Services.History;

/// <summary>Whose history an action belongs to. Undo in one tool never reaches another's actions.</summary>
public enum HistoryContext
{
    Notes,
    QuickChat,
    Translation,
    Calendar,

    /// <summary>The tool order (Settings).</summary>
    ToolOrder
}

public enum HistoryOutcome
{
    Succeeded,

    /// <summary>There was nothing to undo or redo, or another history step is still running.</summary>
    NothingToDo,

    /// <summary>The step could not be completed; the item stays as it was and the step stays in history.</summary>
    Failed,

    /// <summary>The step would overwrite something that exists now (an item with the same identity, a full day); nothing changed.</summary>
    Conflict
}

public sealed record HistoryResult(HistoryOutcome Outcome, string Message)
{
    public bool Succeeded => Outcome == HistoryOutcome.Succeeded;

    public static HistoryResult Done(string message) => new(HistoryOutcome.Succeeded, message);

    public static HistoryResult Nothing(string message = "") => new(HistoryOutcome.NothingToDo, message);

    public static HistoryResult Failed(string message) => new(HistoryOutcome.Failed, message);

    public static HistoryResult Conflict(string message) => new(HistoryOutcome.Conflict, message);
}

/// <summary>
/// One user action that can be undone and redone: a deletion (one item or many, always one
/// action), a cleared history, a new tool order.
/// </summary>
public interface IReversibleAction
{
    HistoryContext Context { get; }

    /// <summary>What was done, for the notice: "Note deleted", "3 chats deleted".</summary>
    string Description { get; }

    /// <summary>Puts things back. Must not report success before the restored state is saved.</summary>
    Task<HistoryResult> UndoAsync();

    /// <summary>
    /// <see cref="UndoAsync"/> for a Controller step (its receipt's Undo): an action that waits before
    /// its effect asks <paramref name="authority"/> again right before it.
    /// </summary>
    Task<HistoryResult> UndoForStepAsync(Controller.ControllerStepAuthority authority)
    {
        authority.ThrowIfRevoked();
        return UndoAsync();
    }

    /// <summary>Does the action again after an undo.</summary>
    Task<HistoryResult> RedoAsync();

    /// <summary>
    /// The action leaves history for good (pushed out by newer actions, or the app exits).
    /// Called once. When the action is in effect, this finishes it: a deleted item's retained
    /// files are removed. When it was undone, nothing is left to do.
    /// </summary>
    Task ReleaseAsync();
}

public enum HistoryChangeKind { Recorded, Undone, Redone, Failed }

public sealed record HistoryChange(HistoryContext Context, HistoryChangeKind Kind, string Message);

/// <summary>
/// The undo history of item actions (deleting notes, chats, translation entries, calendar
/// events; changing the tool order), one bounded stack per <see cref="HistoryContext"/>.
///
/// Lifetime: in memory for this session only. At most <see cref="MaximumEntriesPerContext"/>
/// actions per context are kept; the oldest is released (finished for good) when a newer one
/// pushes it out, and every action is released when the app exits. Nothing is restorable after
/// a restart. A new action clears that context's redo steps. Text editing and the Notes
/// document history are separate and unchanged; see docs/item-history.md for how Ctrl+Z picks
/// between them.
/// </summary>
public sealed class ApplicationHistory
{
    public const int MaximumEntriesPerContext = 20;

    private readonly Dictionary<HistoryContext, (List<IReversibleAction> Undo, List<IReversibleAction> Redo)> _stacks = [];
    private readonly List<Task> _releases = [];
    private bool _running;
    private bool _closed;

    public event EventHandler<HistoryChange>? Changed;

    public bool IsClosed => _closed;

    public bool CanUndo(HistoryContext context) => !_running && Stacks(context).Undo.Count > 0;

    public bool CanRedo(HistoryContext context) => !_running && Stacks(context).Redo.Count > 0;

    public string? UndoDescription(HistoryContext context) => Stacks(context).Undo.LastOrDefault()?.Description;

    public int UndoCount(HistoryContext context) => Stacks(context).Undo.Count;

    public int RedoCount(HistoryContext context) => Stacks(context).Redo.Count;

    /// <summary>Adds a completed action. Its context's redo steps are released.</summary>
    public void Record(IReversibleAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_closed)
        {
            // After exit began nothing can be undone: the action is final at once.
            Release(action);
            return;
        }

        var (undo, redo) = Stacks(action.Context);
        foreach (var step in redo) Release(step);
        redo.Clear();
        undo.Add(action);
        while (undo.Count > MaximumEntriesPerContext)
        {
            var oldest = undo[0];
            undo.RemoveAt(0);
            Release(oldest);
        }

        Changed?.Invoke(this, new(action.Context, HistoryChangeKind.Recorded, action.Description));
    }

    /// <summary>Tells the user an action could not be done (shown like the undo notice, without Undo).</summary>
    public void ReportFailure(HistoryContext context, string message) =>
        Changed?.Invoke(this, new(context, HistoryChangeKind.Failed, message));

    public Task<HistoryResult> UndoAsync(HistoryContext context) => StepAsync(context, undo: true, expected: null);

    public Task<HistoryResult> RedoAsync(HistoryContext context) => StepAsync(context, undo: false, expected: null);

    /// <summary>The action the next Undo in a context would take back (null: none).</summary>
    public IReversibleAction? LatestUndo(HistoryContext context)
    {
        var undo = Stacks(context).Undo;
        return undo.Count > 0 ? undo[^1] : null;
    }

    /// <summary>
    /// Undoes <paramref name="action"/> only while it is still the latest step of its context's
    /// history: once anything was recorded, undone or redone there since, nothing changes (Conflict).
    /// </summary>
    /// <param name="authority">A Controller step's authority (null: none). Revoked meanwhile: throws, and history stays as it was.</param>
    public Task<HistoryResult> UndoExactAsync(HistoryContext context, IReversibleAction action, Controller.ControllerStepAuthority? authority = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        return StepAsync(context, undo: true, expected: action, authority);
    }

    private async Task<HistoryResult> StepAsync(HistoryContext context, bool undo, IReversibleAction? expected, Controller.ControllerStepAuthority? authority = null)
    {
        if (_running) return HistoryResult.Nothing("Another undo is still running.");
        var (undoStack, redoStack) = Stacks(context);
        var from = undo ? undoStack : redoStack;
        if (expected is not null && (from.Count == 0 || !ReferenceEquals(from[^1], expected)))
            return HistoryResult.Conflict("That change is no longer the latest one in its history. Nothing was changed.");
        if (from.Count == 0) return HistoryResult.Nothing(undo ? "Nothing to undo." : "Nothing to redo.");
        var action = from[^1];

        _running = true;
        HistoryResult result;
        try
        {
            result = undo
                ? authority is null ? await action.UndoAsync() : await action.UndoForStepAsync(authority)
                : await action.RedoAsync();
        }
        catch (OperationCanceledException) when (authority is { Token.IsCancellationRequested: true })
        {
            // The Controller's step may no longer act: nothing was undone, and the step stays in history.
            throw;
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools history step failed: {exception}");
            result = HistoryResult.Failed(undo ? "Could not undo. Nothing was changed." : "Could not redo. Nothing was changed.");
        }
        finally
        {
            _running = false;
        }

        if (result.Succeeded)
        {
            // The step may have been released meanwhile (exit): leave the stacks alone then.
            if (from.Count > 0 && ReferenceEquals(from[^1], action))
            {
                from.RemoveAt(from.Count - 1);
                (undo ? redoStack : undoStack).Add(action);
            }

            Changed?.Invoke(this, new(context, undo ? HistoryChangeKind.Undone : HistoryChangeKind.Redone, result.Message));
        }
        else if (result.Outcome != HistoryOutcome.NothingToDo)
        {
            Changed?.Invoke(this, new(context, HistoryChangeKind.Failed, result.Message));
        }

        return result;
    }

    /// <summary>
    /// Exit: finishes every action (retained files of deleted items are removed) and accepts
    /// no more. Waits for releases already started.
    /// </summary>
    public async Task ReleaseAllAsync()
    {
        _closed = true;
        foreach (var (undo, redo) in _stacks.Values)
        {
            foreach (var action in undo.Concat(redo)) Release(action);
            undo.Clear();
            redo.Clear();
        }

        Task[] pending;
        lock (_releases) pending = [.. _releases];
        await Task.WhenAll(pending);
    }

    /// <summary>Drops a context's history (used when the items it refers to were replaced as a whole).</summary>
    public void Clear(HistoryContext context)
    {
        var (undo, redo) = Stacks(context);
        foreach (var action in undo.Concat(redo)) Release(action);
        undo.Clear();
        redo.Clear();
    }

    private void Release(IReversibleAction action)
    {
        var task = ReleaseSafelyAsync(action);
        if (task.IsCompleted) return;
        lock (_releases) _releases.Add(task);
        _ = task.ContinueWith(done =>
        {
            lock (_releases) _releases.Remove(done);
        }, TaskScheduler.Default);
    }

    private static async Task ReleaseSafelyAsync(IReversibleAction action)
    {
        try
        {
            await action.ReleaseAsync();
        }
        catch (Exception exception)
        {
            // A file that could not be removed is only disk space; the item itself is gone.
            Trace.TraceWarning($"FloatingTools history release failed: {exception}");
        }
    }

    private (List<IReversibleAction> Undo, List<IReversibleAction> Redo) Stacks(HistoryContext context)
    {
        if (!_stacks.TryGetValue(context, out var stacks)) _stacks[context] = stacks = ([], []);
        return stacks;
    }
}
