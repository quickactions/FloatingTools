namespace FloatingTools.App.Services.History;

/// <summary>
/// An action made of three steps: undo, redo, and finishing (what to do when the action leaves
/// history while it is in effect, such as removing a deleted item's retained files). It tracks
/// whether it is in effect, so finishing runs only for an action that was not undone, and
/// never twice.
/// </summary>
public sealed class ReversibleAction : IReversibleAction
{
    private readonly Func<Task<HistoryResult>> _undo;
    private readonly Func<Task<HistoryResult>> _redo;
    private readonly Func<Task>? _finish;
    private readonly Func<Controller.ControllerStepAuthority, Task<HistoryResult>>? _undoForStep;
    private bool _released;

    public ReversibleAction(
        HistoryContext context,
        string description,
        Func<Task<HistoryResult>> undo,
        Func<Task<HistoryResult>> redo,
        Func<Task>? finish = null,
        Func<Controller.ControllerStepAuthority, Task<HistoryResult>>? undoForStep = null)
    {
        Context = context;
        Description = description;
        _undo = undo ?? throw new ArgumentNullException(nameof(undo));
        _redo = redo ?? throw new ArgumentNullException(nameof(redo));
        _finish = finish;
        _undoForStep = undoForStep;
    }

    public HistoryContext Context { get; }

    public string Description { get; }

    /// <summary>True while the action's effect is in place (it was done, or redone after an undo).</summary>
    public bool IsInEffect { get; private set; } = true;

    public bool IsReleased => _released;

    public async Task<HistoryResult> UndoAsync()
    {
        if (_released || !IsInEffect) return HistoryResult.Nothing();
        var result = await _undo();
        if (result.Succeeded) IsInEffect = false;
        return result;
    }

    public async Task<HistoryResult> UndoForStepAsync(Controller.ControllerStepAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        if (_released || !IsInEffect) return HistoryResult.Nothing();
        authority.ThrowIfRevoked();
        var result = await (_undoForStep is null ? _undo() : _undoForStep(authority));
        if (result.Succeeded) IsInEffect = false;
        return result;
    }

    public async Task<HistoryResult> RedoAsync()
    {
        if (_released || IsInEffect) return HistoryResult.Nothing();
        var result = await _redo();
        if (result.Succeeded) IsInEffect = true;
        return result;
    }

    public async Task ReleaseAsync()
    {
        if (_released) return;
        _released = true;
        if (IsInEffect && _finish is not null) await _finish();
    }

    /// <summary>"Note deleted" / "3 notes deleted".</summary>
    public static string Count(int count, string singular, string plural, string verb) =>
        count == 1 ? $"{singular} {verb}" : $"{count} {plural} {verb}";
}
