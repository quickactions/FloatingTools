using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Operations;

/// <summary>
/// The window facts and actions the operations need, implemented by <see cref="WindowCoordinator"/>
/// (the only owner of the windows). Every action uses the same path as the GUI; none reports
/// anything: the operations check the result afterwards.
/// </summary>
public interface IWindowControl
{
    /// <summary>The app is exiting.</summary>
    bool IsStopping { get; }

    /// <summary>A screen-text capture is selecting a region (the windows are out of the way).</summary>
    bool IsCaptureActive { get; }

    /// <summary>The toolbar is being dragged to a new place.</summary>
    bool IsDragActive { get; }

    /// <summary>The Show/Hide shortcut (or an operation) has hidden the whole app.</summary>
    bool IsApplicationHidden { get; }

    /// <summary>The toolbar can be placed normally (shown, not minimized or in a visibility change).</summary>
    bool IsToolbarReady { get; }

    bool IsPanelVisible { get; }

    /// <summary>The saved dock side (null before the first placement).</summary>
    DockSide? CurrentDockSide { get; }

    void ShowApplication();

    void HideApplication();

    /// <summary>Docks the toolbar (and panel) to a side, like the dock shortcut clicks do.</summary>
    void DockTo(DockSide side);

    /// <summary>Saves the settings now (instead of at the next idle moment). False when the file could not be written.</summary>
    bool SaveSettingsNow();
}

/// <summary>Why the windows cannot do something now. The codes are part of the Controller protocol.</summary>
public static class WindowBlockers
{
    public const string Stopping = "stopping";
    public const string CaptureActive = "capture-active";
    public const string DragActive = "drag-active";
    public const string AppHidden = "app-hidden";
    public const string NotReady = "not-ready";

    /// <summary>The change was made but the windows did not show it in time.</summary>
    public const string NotShown = "not-shown";

    public static bool IsBusy(string? code) => code is CaptureActive or DragActive;
}

/// <summary>What the windows look like now. No tool content.</summary>
public sealed record WindowStateSnapshot(
    bool IsApplicationHidden,
    bool IsPanelVisible,
    DockSide? DockSide,
    PanelSizePreset PanelSize,
    double ZoomPercentage,
    double ZoomMinimum,
    double ZoomMaximum,
    string? Blocker);

public enum PanelZoomChange { In, Out, Reset }

/// <summary>
/// Showing, hiding, docking and sizing the windows, as operations with checked results: each
/// one refuses up front when the windows cannot do it (hidden, capturing, being dragged), and
/// after acting it looks at the windows again, so it never reports a change that did not
/// happen. The value of a success says whether anything changed.
/// </summary>
public sealed class WindowOperations
{
    private readonly IWindowControl _window;
    private readonly FloatingToolbarViewModel _toolbar;

    public WindowOperations(IWindowControl window, FloatingToolbarViewModel toolbar)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _toolbar = toolbar ?? throw new ArgumentNullException(nameof(toolbar));
    }

    /// <summary>How long an operation waits for the windows to show its change.</summary>
    public TimeSpan SettleTimeout { get; init; } = TimeSpan.FromSeconds(3);

    public bool IsPanelShown => _window.IsPanelVisible && !_window.IsApplicationHidden;

    /// <summary>
    /// Why the windows cannot act now (see <see cref="WindowBlockers"/>), or null.
    /// With <paramref name="allowHidden"/>, a hidden app is not a reason (showing it is the action).
    /// </summary>
    public string? Blocker(bool allowHidden = false)
    {
        if (_window.IsStopping) return WindowBlockers.Stopping;
        if (_window.IsCaptureActive) return WindowBlockers.CaptureActive;
        if (_window.IsDragActive) return WindowBlockers.DragActive;
        if (_window.IsApplicationHidden) return allowHidden ? null : WindowBlockers.AppHidden;
        if (!_window.IsToolbarReady) return allowHidden ? null : WindowBlockers.NotReady;
        return null;
    }

    public WindowStateSnapshot Read() => new(
        _window.IsApplicationHidden,
        IsPanelShown,
        _window.CurrentDockSide,
        _toolbar.ActiveToolPanelSize,
        _toolbar.PanelZoomPercentage,
        PanelZoomCalculator.MinimumPercentage,
        PanelZoomCalculator.GetMaximumPercentage(_toolbar.ActiveToolPanelSize),
        Blocker(allowHidden: true));

    /// <summary>Shows the active tool's panel.</summary>
    public async Task<OperationResult<bool>> OpenPanelAsync()
    {
        if (Refuse() is { } refused) return refused;
        if (_toolbar.PanelState == PanelState.ActiveTool && IsPanelShown) return OperationResult<bool>.Success(false);
        _toolbar.SelectToolCommand.Execute(_toolbar.ActiveTool);
        return await SettledAsync(() => _toolbar.PanelState == PanelState.ActiveTool && IsPanelShown);
    }

    /// <summary>Closes the panel (a tool, the tool menu or Settings).</summary>
    public async Task<OperationResult<bool>> ClosePanelAsync()
    {
        if (Refuse() is { } refused) return refused;
        if (_toolbar.PanelState == PanelState.Closed && !_window.IsPanelVisible) return OperationResult<bool>.Success(false);
        _toolbar.ClosePanelCommand.Execute(null);
        return await SettledAsync(() => _toolbar.PanelState == PanelState.Closed && !_window.IsPanelVisible);
    }

    /// <summary>Shows or hides the whole app, like the Show/Hide shortcut.</summary>
    public async Task<OperationResult<bool>> SetApplicationVisibleAsync(bool visible)
    {
        if (Refuse(allowHidden: true) is { } refused) return refused;
        if (visible)
        {
            if (!_window.IsApplicationHidden && _window.IsToolbarReady) return OperationResult<bool>.Success(false);
            _window.ShowApplication();
            return await SettledAsync(() => !_window.IsApplicationHidden && _window.IsToolbarReady);
        }

        if (_window.IsApplicationHidden) return OperationResult<bool>.Success(false);
        _window.HideApplication();
        return await SettledAsync(() => _window.IsApplicationHidden);
    }

    /// <summary>Docks the toolbar and panel to a side of the current screen (centred there, like the dock shortcut).</summary>
    public async Task<OperationResult<bool>> DockAsync(DockSide side)
    {
        if (!Enum.IsDefined(side))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such side.");
        if (Refuse() is { } refused) return refused;
        if (_window.CurrentDockSide == side) return OperationResult<bool>.Success(false);
        _window.DockTo(side);
        return await SettledAsync(() => _window.CurrentDockSide == side);
    }

    /// <summary>Chooses the Standard or Large panel size.</summary>
    public OperationResult<bool> SetPanelSize(PanelSizePreset size)
    {
        if (!Enum.IsDefined(size))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such size.");
        if (Refuse() is { } refused) return refused;
        if (_toolbar.ActiveToolPanelSize == size) return OperationResult<bool>.Success(false);
        _toolbar.SelectPanelSizeCommand.Execute(size);
        return _toolbar.ActiveToolPanelSize == size
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Failed, "The panel size did not change.", "not-applied");
    }

    /// <summary>Zooms the panel one step in or out, or back to 100 %. At a limit nothing changes.</summary>
    public OperationResult<bool> Zoom(PanelZoomChange change)
    {
        if (!Enum.IsDefined(change))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such zoom change.");
        if (Refuse() is { } refused) return refused;
        var before = _toolbar.PanelZoomPercentage;
        switch (change)
        {
            case PanelZoomChange.In: _toolbar.ZoomInCommand.Execute(null); break;
            case PanelZoomChange.Out: _toolbar.ZoomOutCommand.Execute(null); break;
            default: _toolbar.ResetZoomCommand.Execute(null); break;
        }

        return OperationResult<bool>.Success(_toolbar.PanelZoomPercentage != before);
    }

    /// <summary>Sets one zoom step (80–140 %, 80–100 % for Large), as an Undo puts a zoom back.</summary>
    public OperationResult<bool> SetZoom(double percentage)
    {
        var normalized = PanelZoomCalculator.NormalizePercentage(_toolbar.ActiveToolPanelSize, percentage);
        if (!double.IsFinite(percentage) || Math.Abs(normalized - percentage) > 1e-9)
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput,
                $"Choose a zoom from {PanelZoomCalculator.MinimumPercentage} to {PanelZoomCalculator.GetMaximumPercentage(_toolbar.ActiveToolPanelSize)} % in steps of {PanelZoomCalculator.StepPercentage}.");
        if (Refuse() is { } refused) return refused;
        if (_toolbar.PanelZoomPercentage == normalized) return OperationResult<bool>.Success(false);
        _toolbar.TrySetPanelZoomPercentage(normalized);
        return _toolbar.PanelZoomPercentage == normalized
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Unavailable, "That zoom does not fit on this screen.", "does-not-fit");
    }

    /// <summary>Saves settings now; false when they could not be written (they are saved again later).</summary>
    public bool SaveSettingsNow() => _window.SaveSettingsNow();

    /// <summary>Waits (without blocking the UI thread) until the windows show a change.</summary>
    public async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var deadline = DateTime.UtcNow + SettleTimeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(15);
        }

        return true;
    }

    private OperationResult<bool>? Refuse(bool allowHidden = false) =>
        Blocker(allowHidden) is { } code
            ? OperationResult<bool>.Failure(OperationStatus.Unavailable, BlockerMessage(code), code)
            : null;

    private async Task<OperationResult<bool>> SettledAsync(Func<bool> condition) =>
        await WaitUntilAsync(condition)
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Failed, "FloatingTools did not show the change in time.", WindowBlockers.NotShown);

    public static string BlockerMessage(string code) => code switch
    {
        WindowBlockers.Stopping => "FloatingTools is closing.",
        WindowBlockers.CaptureActive => "A screen capture is in progress.",
        WindowBlockers.DragActive => "The toolbar is being moved.",
        WindowBlockers.AppHidden => "FloatingTools is hidden. Show it first.",
        WindowBlockers.NotReady => "FloatingTools is minimized or still appearing.",
        _ => "FloatingTools cannot do that now."
    };
}
