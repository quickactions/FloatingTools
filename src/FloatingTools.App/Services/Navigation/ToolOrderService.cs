using FloatingTools.App.Models;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Navigation;

/// <summary>
/// Changes the tool order: validates it, applies it to the toolbar (strip, arrows, shortcuts
/// all follow), saves it in settings, and records it in the item history so Undo puts the
/// previous order back. Reordering never activates a tool and never touches a tool's data.
/// </summary>
public sealed class ToolOrderService
{
    private readonly FloatingToolbarViewModel _toolbar;
    private readonly AppSettings _settings;
    private readonly Action _scheduleSave;

    public ToolOrderService(FloatingToolbarViewModel toolbar, AppSettings settings, Action scheduleSave)
    {
        _toolbar = toolbar ?? throw new ArgumentNullException(nameof(toolbar));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _scheduleSave = scheduleSave ?? throw new ArgumentNullException(nameof(scheduleSave));
    }

    public ApplicationHistory? History { get; set; }

    public IReadOnlyList<ToolId> Order => _toolbar.OrderedTools;

    public bool IsDefault => ToolOrder.IsDefault(Order);

    public event EventHandler? Changed;

    /// <summary>
    /// Sets a new order. It must name every tool exactly once (a partial or repeated list is
    /// refused, so a caller can never lose a tool from the strip).
    /// </summary>
    public OperationResult<IReadOnlyList<ToolId>> SetOrder(IReadOnlyList<ToolId> order)
    {
        if (order is null || order.Count != ToolOrder.All.Count || order.Distinct().Count() != order.Count
            || order.Any(tool => !ToolOrder.All.Contains(tool)))
        {
            return OperationResult<IReadOnlyList<ToolId>>.Failure(OperationStatus.InvalidInput,
                $"The order must list each tool once: {string.Join(", ", ToolOrder.All)}.");
        }

        return Apply(order, record: true);
    }

    /// <summary>Moves one tool to a 0-based position (clamped).</summary>
    public OperationResult<IReadOnlyList<ToolId>> Move(ToolId tool, int newIndex) =>
        ToolOrder.All.Contains(tool)
            ? Apply(ToolOrder.Move(Order, tool, newIndex), record: true)
            : OperationResult<IReadOnlyList<ToolId>>.Failure(OperationStatus.InvalidInput, "There is no such tool.");

    public OperationResult<IReadOnlyList<ToolId>> ResetToDefault() => Apply(ToolOrder.Default, record: true);

    private OperationResult<IReadOnlyList<ToolId>> Apply(IReadOnlyList<ToolId> order, bool record)
    {
        var previous = Order;
        if (!_toolbar.SetToolOrder(order)) return OperationResult<IReadOnlyList<ToolId>>.Success(Order);
        Save();
        if (record)
        {
            var next = Order;
            History?.Record(new ReversibleAction(
                HistoryContext.ToolOrder,
                "Tool order changed",
                () => Task.FromResult(Restore(previous, "Tool order restored")),
                () => Task.FromResult(Restore(next, "Tool order changed"))));
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return OperationResult<IReadOnlyList<ToolId>>.Success(Order);
    }

    private HistoryResult Restore(IReadOnlyList<ToolId> order, string message)
    {
        if (_toolbar.SetToolOrder(order))
        {
            Save();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return HistoryResult.Done(message);
    }

    private void Save()
    {
        _settings.ToolOrder = ToolOrder.IsDefault(Order) && _settings.ToolOrder is null
            ? null
            : ToolOrder.ToSaved(Order, _settings.ToolOrder);
        _scheduleSave();
    }
}
