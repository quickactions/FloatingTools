using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.Services.Controller;

/// <summary>What a controller request did, for the Controller section of Settings (no content, no arguments).</summary>
public sealed record ControllerActivity(DateTimeOffset At, string Operation, ControllerStatus Status, bool Changed);

/// <summary>
/// Runs parsed Controller requests through the application operations, on the UI thread, one at
/// a time. For a change it reads the state before, checks the caller's expected current value
/// against it (in the same UI-thread step as the change, so nothing can change in between),
/// runs the operation, reads the state again and reports what really changed, whether it was
/// saved, and the request that would put it back.
///
/// Refused here whatever the caller says: everything while Controller access is off; redoing a
/// deletion (an item history's redo deletes again); and every operation outside the table
/// (deleting, sending to an AI provider, reading content, credentials, files, shortcuts).
/// </summary>
public sealed class ControllerDispatcher
{
    private readonly ApplicationOperations _operations;
    private readonly Func<ApplicationLanguageMode> _applicationLanguage;
    private readonly Func<bool> _isEnabled;
    private readonly string _appVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ControllerDispatcher(
        ApplicationOperations operations,
        Func<ApplicationLanguageMode> applicationLanguage,
        Func<bool> isEnabled,
        string appVersion)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _applicationLanguage = applicationLanguage ?? throw new ArgumentNullException(nameof(applicationLanguage));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _appVersion = appVersion ?? throw new ArgumentNullException(nameof(appVersion));
    }

    /// <summary>Raised (on the UI thread) after every request that reached an operation.</summary>
    public event Action<ControllerActivity>? Activity;

    public TimeSpan QueueTimeout { get; init; } = ControllerProtocol.QueueTimeout;

    /// <summary>Runs a request. Call on the UI thread.</summary>
    public async Task<ControllerResponse> ExecuteAsync(ParsedControllerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_isEnabled())
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, "controller_disabled",
                "AI Menu control is turned off in FloatingTools Settings.");
        if (!await _gate.WaitAsync(QueueTimeout))
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Busy, "controller_busy",
                "FloatingTools is still finishing an earlier request.");
        try
        {
            // Turned off while this request waited.
            if (!_isEnabled())
                return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, "controller_disabled",
                    "AI Menu control is turned off in FloatingTools Settings.");
            var response = await RunAsync(request);
            Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, response.Status, response.Changed));
            return response;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ControllerResponse> RunAsync(ParsedControllerRequest request)
    {
        if (_operations.Navigation is null || _operations.Window is null || _operations.Appearance is null || _operations.Items is null)
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Unavailable, "starting", "FloatingTools is still starting.");

        var before = Capture();
        if (request.Operation == ControllerOperations.Hello)
            return Respond(request, ControllerStatus.Succeeded, null, null, before, before, null) with
            {
                Before = null,
                Hello = new ControllerHello("FloatingTools", _appVersion, ControllerProtocol.SupportedVersions, ControllerOperations.All)
            };
        if (request.Operation == ControllerOperations.StateRead)
            return Respond(request, ControllerStatus.Succeeded, null, null, before, before, null) with { Before = null };

        if (Conflict(request.Arguments, before) is { } conflict)
            return Respond(request, ControllerStatus.Conflict, "state_changed", conflict, before, before, null);
        if (request.Arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder } item
            && request.Operation == ControllerOperations.HistoryRedo)
            return Respond(request, ControllerStatus.Denied, "redo_not_allowed",
                $"Redo in {item.Context} would delete again; redo it in FloatingTools itself.", before, before, null);

        var result = await PerformAsync(request);
        var after = Capture();
        var changed = !SameState(before, after);
        var persistence = changed ? Persist(request.Operation, request.Arguments) : ControllerPersistence.NotApplicable;
        if (!result.Succeeded)
        {
            var (status, code) = Map(result);
            return Respond(request, status, code, result.Message, before, after, null, changed, persistence);
        }

        var inverse = changed ? Inverse(request, before, after) : null;
        return Respond(request, ControllerStatus.Succeeded, changed ? null : "no_change", null, before, after, inverse, changed, persistence);
    }

    private async Task<OperationResult<bool>> PerformAsync(ParsedControllerRequest request)
    {
        var navigation = _operations.Navigation!;
        var window = _operations.Window!;
        var items = _operations.Items!;
        switch (request.Operation, request.Arguments)
        {
            case (ControllerOperations.Activate, ActivateArguments a):
                return Changed(await navigation.ActivateAsync(ToTool(a.Tool)));
            case (ControllerOperations.Next, _):
                return Changed(await navigation.NextAsync());
            case (ControllerOperations.Previous, _):
                return Changed(await navigation.PreviousAsync());
            case (ControllerOperations.ReturnToPrevious, _):
                return Changed(await navigation.ReturnToPreviousAsync());
            case (ControllerOperations.PanelOpen, _):
                return await window.OpenPanelAsync();
            case (ControllerOperations.PanelClose, _):
                return await window.ClosePanelAsync();
            case (ControllerOperations.AppShow, _):
                return await window.SetApplicationVisibleAsync(true);
            case (ControllerOperations.AppHide, _):
                return await window.SetApplicationVisibleAsync(false);
            case (ControllerOperations.Dock, DockArguments a):
                return await window.DockAsync(ToDockSide(a.Side));
            case (ControllerOperations.AppearanceSet, AppearanceArguments a):
                return _operations.Appearance!.Set(ToAppearance(a.Mode));
            case (ControllerOperations.PanelSetSize, PanelSizeArguments a):
                return window.SetPanelSize(a.Size == ControllerPanelSize.Large ? PanelSizePreset.Large : PanelSizePreset.Standard);
            case (ControllerOperations.PanelZoom, ZoomArguments { Percent: { } percent }):
                return window.SetZoom(percent);
            case (ControllerOperations.PanelZoom, ZoomArguments { Change: { } change }):
                return window.Zoom(change switch
                {
                    ControllerZoomChange.In => PanelZoomChange.In,
                    ControllerZoomChange.Out => PanelZoomChange.Out,
                    _ => PanelZoomChange.Reset
                });
            case (ControllerOperations.OrderMove, MoveToolArguments a):
                return Changed(navigation.Move(ToTool(a.Tool), a.Position));
            case (ControllerOperations.OrderReset, _):
                return Changed(navigation.ResetOrder());
            case (ControllerOperations.HistoryUndo, HistoryArguments a):
                return Changed(await items.UndoAsync(ToContext(a.Context)));
            case (ControllerOperations.HistoryRedo, HistoryArguments a):
                return Changed(await items.RedoAsync(ToContext(a.Context)));
            default:
                return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "Unsupported operation.");
        }
    }

    /// <summary>The caller's expected current value, checked against the state read in this same step.</summary>
    private static string? Conflict(object arguments, ControllerState now) => arguments switch
    {
        ExpectedToolArguments { ExpectedTool: { } tool } when tool != now.ActiveTool => "The active tool changed since.",
        ActivateArguments { ExpectedTool: { } tool } when tool != now.ActiveTool => "The active tool changed since.",
        DockArguments { ExpectedSide: { } side } when side != now.DockSide => "FloatingTools was docked elsewhere since.",
        AppearanceArguments { ExpectedMode: { } mode } when mode != now.Appearance => "The appearance changed since.",
        PanelSizeArguments { ExpectedSize: { } size } when size != now.PanelSize => "The panel size changed since.",
        ZoomArguments { ExpectedPercent: { } percent } when percent != now.ZoomPercent => "The zoom changed since.",
        MoveToolArguments { ExpectedOrder: { } order } when !order.SequenceEqual(now.ToolOrder) => "The tool order changed since.",
        OrderArguments { ExpectedOrder: { } order } when !order.SequenceEqual(now.ToolOrder) => "The tool order changed since.",
        HistoryArguments { ExpectedOrder: { } order } when !order.SequenceEqual(now.ToolOrder) => "The tool order changed since.",
        HistoryArguments { ExpectedUndoCount: { } count } h
            when count != now.History.Single(entry => entry.Context == h.Context).Undo => "The tool order history changed since.",
        _ => null
    };

    private ControllerPersistence Persist(string operation, object arguments)
    {
        switch (operation)
        {
            case ControllerOperations.AppearanceSet:
                return ControllerPersistence.Saved; // saved before it was applied
            case ControllerOperations.AppShow or ControllerOperations.AppHide
                or ControllerOperations.PanelOpen or ControllerOperations.PanelClose:
                return ControllerPersistence.NotApplicable; // whether the panel is open is not kept
            case ControllerOperations.HistoryUndo or ControllerOperations.HistoryRedo
                when arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder }:
                return ControllerPersistence.Saved; // an item history step reports success only once saved
            default:
                return _operations.Window!.SaveSettingsNow() ? ControllerPersistence.Saved : ControllerPersistence.NotSaved;
        }
    }

    /// <summary>The request that puts a change back, guarded by the state this change left.</summary>
    private static ControllerInverse? Inverse(ParsedControllerRequest request, ControllerState before, ControllerState after)
    {
        switch (request.Operation)
        {
            case ControllerOperations.Activate or ControllerOperations.Next or ControllerOperations.Previous
                or ControllerOperations.ReturnToPrevious:
                return before.Panel == ControllerPanel.ActiveTool && before.PanelVisible
                    ? Build(ControllerOperations.Activate, new ActivateArguments(before.ActiveTool, after.ActiveTool))
                    : Build(ControllerOperations.PanelClose, new ExpectedToolArguments(after.ActiveTool));
            case ControllerOperations.PanelOpen:
                return Build(ControllerOperations.PanelClose, new ExpectedToolArguments(after.ActiveTool));
            case ControllerOperations.PanelClose:
                return before.Panel == ControllerPanel.ActiveTool
                    ? Build(ControllerOperations.PanelOpen, new ExpectedToolArguments(after.ActiveTool))
                    : null;
            case ControllerOperations.AppShow:
                return Build(ControllerOperations.AppHide, new EmptyArguments());
            case ControllerOperations.AppHide:
                return Build(ControllerOperations.AppShow, new EmptyArguments());
            case ControllerOperations.Dock:
                return before.DockSide is { } side && after.DockSide is { } now
                    ? Build(ControllerOperations.Dock, new DockArguments(side, now))
                    : null;
            case ControllerOperations.AppearanceSet:
                return Build(ControllerOperations.AppearanceSet, new AppearanceArguments(before.Appearance, after.Appearance));
            case ControllerOperations.PanelSetSize:
                return Build(ControllerOperations.PanelSetSize, new PanelSizeArguments(before.PanelSize, after.PanelSize));
            case ControllerOperations.PanelZoom:
                return Build(ControllerOperations.PanelZoom, new ZoomArguments(null, before.ZoomPercent, after.ZoomPercent));
            case ControllerOperations.OrderMove or ControllerOperations.OrderReset:
                return Build(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.ToolOrder,
                    after.ToolOrder, UndoCount(after, ControllerHistoryContext.ToolOrder)));
            case ControllerOperations.HistoryUndo when request.Arguments is HistoryArguments { Context: ControllerHistoryContext.ToolOrder }:
                return Build(ControllerOperations.HistoryRedo, new HistoryArguments(ControllerHistoryContext.ToolOrder, after.ToolOrder, null));
            case ControllerOperations.HistoryRedo when request.Arguments is HistoryArguments { Context: ControllerHistoryContext.ToolOrder }:
                return Build(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.ToolOrder,
                    after.ToolOrder, UndoCount(after, ControllerHistoryContext.ToolOrder)));
            default:
                // An item history Undo is put back with Redo in FloatingTools itself (a controller
                // redo would delete again, which is refused).
                return null;
        }
    }

    private static int UndoCount(ControllerState state, ControllerHistoryContext context) =>
        state.History.Single(entry => entry.Context == context).Undo;

    private static ControllerInverse Build(string operation, object arguments) =>
        new(operation, JsonSerializer.SerializeToElement(arguments, arguments.GetType(), ControllerProtocol.Json));

    /// <summary>Reads the whole controller-visible state. No tool content.</summary>
    public ControllerState Capture()
    {
        var navigation = _operations.Navigation!.ReadState();
        var window = _operations.Window!.Read();
        return new ControllerState(
            FromTool(navigation.ActiveTool),
            navigation.PreviouslyActiveTool is { } previous ? FromTool(previous) : null,
            navigation.Panel switch
            {
                PanelState.ToolMenu => ControllerPanel.ToolMenu,
                PanelState.ActiveTool => ControllerPanel.ActiveTool,
                PanelState.ApplicationSettings => ControllerPanel.ApplicationSettings,
                _ => ControllerPanel.Closed
            },
            window.IsPanelVisible,
            !window.IsApplicationHidden,
            window.Blocker switch
            {
                WindowBlockers.Stopping => ControllerBusy.Stopping,
                WindowBlockers.CaptureActive => ControllerBusy.CaptureActive,
                WindowBlockers.DragActive => ControllerBusy.DragActive,
                WindowBlockers.NotReady => ControllerBusy.NotReady,
                _ => null
            },
            navigation.Order.Select(FromTool).ToArray(),
            navigation.IsDefaultOrder,
            window.DockSide switch
            {
                DockSide.Left => ControllerDockSide.Left,
                DockSide.Top => ControllerDockSide.Top,
                DockSide.Right => ControllerDockSide.Right,
                _ => null
            },
            _operations.Appearance!.Mode switch
            {
                AppAppearanceMode.Dark => ControllerAppearance.Dark,
                AppAppearanceMode.Light => ControllerAppearance.Light,
                _ => ControllerAppearance.System
            },
            _operations.Appearance.AppliedTheme switch
            {
                AppTheme.Dark => ControllerTheme.Dark,
                AppTheme.Light => ControllerTheme.Light,
                _ => null
            },
            window.PanelSize == PanelSizePreset.Large ? ControllerPanelSize.Large : ControllerPanelSize.Standard,
            (int)Math.Round(window.ZoomPercentage),
            (int)Math.Round(window.ZoomMinimum),
            (int)Math.Round(window.ZoomMaximum),
            _applicationLanguage() switch
            {
                ApplicationLanguageMode.English => ControllerLanguage.English,
                ApplicationLanguageMode.Hebrew => ControllerLanguage.Hebrew,
                _ => ControllerLanguage.System
            },
            _operations.Items!.ReadHistory()
                .Select(entry => new ControllerHistoryCount(FromContext(entry.Context), entry.UndoCount, entry.RedoCount))
                .ToArray());
    }

    private static bool SameState(ControllerState a, ControllerState b) =>
        a with { ToolOrder = [], History = [] } == b with { ToolOrder = [], History = [] }
        && a.ToolOrder.SequenceEqual(b.ToolOrder)
        && a.History.SequenceEqual(b.History);

    private static OperationResult<bool> Changed<T>(OperationResult<T> result) =>
        result.Succeeded
            ? OperationResult<bool>.Success(true) // the state comparison decides whether anything changed
            : OperationResult<bool>.Failure(result.Status, result.Message ?? "The operation failed.", result.FailureCode);

    private static (ControllerStatus Status, string Code) Map(OperationResult<bool> result)
    {
        var code = (result.FailureCode ?? result.Status.ToString()).Replace('-', '_').ToLowerInvariant();
        var status = result.FailureCode switch
        {
            WindowBlockers.CaptureActive or WindowBlockers.DragActive => ControllerStatus.Busy,
            "conflict" => ControllerStatus.Conflict,
            _ => result.Status switch
            {
                OperationStatus.InvalidInput => ControllerStatus.InvalidInput,
                OperationStatus.NothingFound => ControllerStatus.NothingToDo,
                OperationStatus.Unavailable or OperationStatus.NotConfigured => ControllerStatus.Unavailable,
                _ => ControllerStatus.Failed
            }
        };
        return (status, result.Status == OperationStatus.NothingFound && result.FailureCode is null ? "nothing_to_do" : code);
    }

    private static ControllerResponse Respond(
        ParsedControllerRequest request,
        ControllerStatus status,
        string? code,
        string? message,
        ControllerState before,
        ControllerState after,
        ControllerInverse? inverse,
        bool changed = false,
        ControllerPersistence persistence = ControllerPersistence.NotApplicable) =>
        new(ControllerProtocol.Name, ControllerProtocol.Version, request.RequestId, status, code, message,
            changed, persistence, before, after, inverse, null);

    public static ToolId ToTool(ControllerTool tool) => tool switch
    {
        ControllerTool.Notes => ToolId.Notes,
        ControllerTool.QuickChat => ToolId.QuickChat,
        ControllerTool.Calendar => ToolId.Calendar,
        _ => ToolId.Translation
    };

    public static ControllerTool FromTool(ToolId tool) => tool switch
    {
        ToolId.Notes => ControllerTool.Notes,
        ToolId.QuickChat => ControllerTool.QuickChat,
        ToolId.Calendar => ControllerTool.Calendar,
        _ => ControllerTool.Translation
    };

    private static DockSide ToDockSide(ControllerDockSide side) => side switch
    {
        ControllerDockSide.Left => DockSide.Left,
        ControllerDockSide.Top => DockSide.Top,
        _ => DockSide.Right
    };

    private static AppAppearanceMode ToAppearance(ControllerAppearance mode) => mode switch
    {
        ControllerAppearance.Dark => AppAppearanceMode.Dark,
        ControllerAppearance.Light => AppAppearanceMode.Light,
        _ => AppAppearanceMode.System
    };

    private static HistoryContext ToContext(ControllerHistoryContext context) => context switch
    {
        ControllerHistoryContext.Notes => HistoryContext.Notes,
        ControllerHistoryContext.QuickChat => HistoryContext.QuickChat,
        ControllerHistoryContext.Translation => HistoryContext.Translation,
        ControllerHistoryContext.Calendar => HistoryContext.Calendar,
        _ => HistoryContext.ToolOrder
    };

    private static ControllerHistoryContext FromContext(HistoryContext context) => context switch
    {
        HistoryContext.Notes => ControllerHistoryContext.Notes,
        HistoryContext.QuickChat => ControllerHistoryContext.QuickChat,
        HistoryContext.Translation => ControllerHistoryContext.Translation,
        HistoryContext.Calendar => ControllerHistoryContext.Calendar,
        _ => ControllerHistoryContext.ToolOrder
    };
}
