using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.App.Services;

public sealed class WindowCoordinator : FloatingTools.App.Services.Operations.IWindowControl
{
    internal const int ShowHideHotkeyId = 1;
    internal const int ExtractTextHotkeyId = 2;
    internal const int CaptureOnlyHotkeyId = 3;
    internal const int OpenControllerHotkeyId = 4;
    internal const int OpenCurrentToolHotkeyId = 5;

    private readonly FloatingToolbarViewModel _viewModel;
    private readonly WindowPlacementService _placementService;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly NotesToolViewModel _notesToolViewModel;
    private readonly IActiveQuickChatConversation _activeQuickChatConversation;
    private readonly QuickChatViewModel _quickChatViewModel;
    private readonly CalendarToolViewModel _calendarToolViewModel;
    private readonly TranslationToolViewModel _translationToolViewModel;
    private readonly GlobalHotkeyService _globalHotkeyService;
    private readonly ThemeService _themeService;
    private readonly ExitWorkflow _exitWorkflow;
    private readonly PanelDragVisibilitySession _panelDragSession = new();
    private bool _returnKeyboardToPanel;
    private readonly ApplicationVisibilitySession _visibilitySession = new();
    private bool _isClosing;
    private bool _globalHotkeysRegistered;
    private bool _themeWatcherStarted;
    private ToolId _observedTool;
    private readonly ScreenTextCaptureService? _screenTextCaptureService;
    private bool _captureSuspended;
    private bool _capturePanelWasVisible;
    private WindowState _captureToolbarState;
    private bool _restoreAfterCapture;
    private bool _restoreCapturePanelOnNormal;
    private bool _exitRequested;
    private string? _pendingCaptureStatus;
    private bool _openTranslationAfterHiddenCapture;
    // An "open" shortcut pressed while the toolbar was away, finished once it is back.
    private (bool Requested, ToolId? Tool) _pendingOpen;
    private DispatcherOperation? _pendingSettingsSave;
    private bool _skipPresetZoomLayoutRefresh;
    private bool IsStopping => _isClosing || _exitRequested;

    public WindowCoordinator(
        ToolbarWindow toolbarWindow,
        PanelWindow panelWindow,
        FloatingToolbarViewModel viewModel,
        WindowPlacementService placementService,
        SettingsService settingsService,
        AppSettings settings,
        NotesToolViewModel notesToolViewModel,
        IActiveQuickChatConversation activeQuickChatConversation,
        QuickChatViewModel quickChatViewModel,
        CalendarToolViewModel calendarToolViewModel,
        TranslationToolViewModel translationToolViewModel,
        GlobalHotkeyService globalHotkeyService,
        ThemeService themeService,
        ScreenTextCaptureService? screenTextCaptureService = null)
    {
        ToolbarWindow = toolbarWindow
            ?? throw new ArgumentNullException(nameof(toolbarWindow));
        PanelWindow = panelWindow
            ?? throw new ArgumentNullException(nameof(panelWindow));
        _viewModel = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));
        _placementService = placementService
            ?? throw new ArgumentNullException(nameof(placementService));
        _settingsService = settingsService
            ?? throw new ArgumentNullException(nameof(settingsService));
        _settings = settings
            ?? throw new ArgumentNullException(nameof(settings));
        _notesToolViewModel = notesToolViewModel
            ?? throw new ArgumentNullException(nameof(notesToolViewModel));
        _activeQuickChatConversation = activeQuickChatConversation
            ?? throw new ArgumentNullException(nameof(activeQuickChatConversation));
        _quickChatViewModel = quickChatViewModel
            ?? throw new ArgumentNullException(nameof(quickChatViewModel));
        _calendarToolViewModel = calendarToolViewModel
            ?? throw new ArgumentNullException(nameof(calendarToolViewModel));
        _translationToolViewModel = translationToolViewModel
            ?? throw new ArgumentNullException(nameof(translationToolViewModel));
        _globalHotkeyService = globalHotkeyService
            ?? throw new ArgumentNullException(nameof(globalHotkeyService));
        _themeService = themeService
            ?? throw new ArgumentNullException(nameof(themeService));
        _screenTextCaptureService = screenTextCaptureService;
        if (_screenTextCaptureService is not null)
        {
            _screenTextCaptureService.CaptureStarting += OnCaptureStarting;
            _screenTextCaptureService.CaptureFinished += OnCaptureFinished;
        }
        _exitWorkflow = new ExitWorkflow(
            [
                // No controller request starts once exit has begun.
                new("Controller endpoint", () =>
                    StopExternalControl?.Invoke() ?? Task.CompletedTask),
                // Deletions still undoable become final first: retained files are removed while
                // every store is still open.
                new("Item history cleanup", () =>
                    History?.ReleaseAllAsync() ?? Task.CompletedTask),
                new("Notes preparation", () =>
                    _notesToolViewModel.PrepareForExitAsync()),
                new("Quick Chat preparation", () =>
                    _activeQuickChatConversation.PrepareForExitAsync()),
                new("Quick Chat view disposal", () =>
                    _quickChatViewModel.DisposeAsync().AsTask()),
                new("Calendar preparation", () =>
                    _calendarToolViewModel.PrepareForExitAsync()),
                new("Global hotkey cleanup", () =>
                {
                    _globalHotkeyService.Dispose();
                    return Task.CompletedTask;
                }),
                new("Theme watcher cleanup", () =>
                {
                    _themeService.Dispose();
                    return Task.CompletedTask;
                })
            ],
            CloseAll,
            static () => Application.Current?.Shutdown(),
            ReportExitFailure);
        _observedTool = _viewModel.LastUsedTool;
        ToolbarWindow.DataContext = _viewModel;

        ToolbarWindow.TranslationRequested += OnTranslationRequested;
        ToolbarWindow.ToolMenuRequested += OnToolMenuRequested;
        ToolbarWindow.ToolSelected += OnToolSelected;
        ToolbarWindow.SettingsRequested += OnSettingsRequested;
        ToolbarWindow.ExitRequested += OnExitRequested;
        ToolbarWindow.DragStarted += OnToolbarDragStarted;
        ToolbarWindow.DragCompleted += OnToolbarDragCompleted;
        ToolbarWindow.DefaultPlacementReset += OnToolbarDefaultPlacementReset;
        ToolbarWindow.DockShortcutRequested += OnDockShortcutRequested;
        ToolbarWindow.Closing += OnToolbarWindowClosing;
        ToolbarWindow.Closed += OnToolbarWindowClosed;
        ToolbarWindow.NormalPlacementReady += OnToolbarNormalPlacementReady;
        ToolbarWindow.CaptureRestoreRequested += OnCaptureRestoreRequested;
        ToolbarWindow.SettingsSaveScheduler = ScheduleSettingsSave;
        PanelWindow.CloseRequested += OnPanelCloseRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public void RefreshTopOpeningDirection()
    {
        if (IsStopping || _settings.WindowPlacement is not { } placement) return;
        var opening = _placementService.ResolveTopOpeningDirection();
        if (placement.TopOpeningDirection == opening) return;

        var recenter = placement.DockSide == DockSide.Top
            && IsAtShortcutPosition(placement.TopOpeningDirection,
                _viewModel.ActiveToolPanelSize, _viewModel.PanelZoomPercentage);
        _settings.WindowPlacement = placement with { TopOpeningDirection = opening };
        ScheduleSettingsSave();
        if (placement.DockSide != DockSide.Top || _panelDragSession.IsDragActive
            || _captureSuspended || _visibilitySession.IsHidden
            || !ToolbarWindow.CanUseNormalPlacement)
            return;

        if (recenter)
        {
            ApplyShortcutPlacement(DockSide.Top, opening,
                _viewModel.ActiveToolPanelSize, _viewModel.PanelZoomPercentage);
            return;
        }
        ToolbarWindow.RefreshTopOpeningDirection(placement.TopOpeningDirection);
        if (_viewModel.PanelState != PanelState.Closed) ShowPanel();
    }

    public ToolbarWindow ToolbarWindow { get; }

    /// <summary>The shared item history; its undoable deletions become final at exit.</summary>
    public ApplicationHistory? History { get; set; }

    /// <summary>Stops the Controller endpoint (the first exit step).</summary>
    public Func<Task>? StopExternalControl { get; set; }

    /// <summary>The shortcut registry (global shortcuts are registered with its current keys).</summary>
    public ShortcutRegistry? Shortcuts { get; set; }

    /// <summary>Saves the settings when the app is next idle (and at exit at the latest).</summary>
    public void RequestSettingsSave() => ScheduleSettingsSave();

    // ------------------------------------------------------------------ window control (operations)

    bool FloatingTools.App.Services.Operations.IWindowControl.IsStopping => IsStopping;

    public bool IsCaptureActive => _captureSuspended;

    public bool IsDragActive => _panelDragSession.IsDragActive;

    public bool IsApplicationHidden => _visibilitySession.IsHidden;

    public bool IsToolbarReady => ToolbarWindow.CanUseNormalPlacement;

    public bool IsPanelVisible => PanelWindow.IsVisible;

    /// <summary>The launcher cube's place and dock, in device-independent units, for the floating composer's first open.</summary>
    internal FloatingComposerLauncher? GetFloatingComposerLauncher()
    {
        var handle = new WindowInteropHelper(ToolbarWindow).Handle;
        if (handle == IntPtr.Zero) return null;
        var bounds = _placementService.GetWindowBounds(handle);
        var monitors = _placementService.GetMonitors();
        if (monitors.Count == 0) return null;
        var monitor = WindowPlacementCalculator.SelectMonitor(bounds, monitors);
        var side = _settings.WindowPlacement?.DockSide
            ?? WindowPlacementCalculator.ChooseNearestDockSide(bounds, monitor.WorkArea);
        var scale = double.IsFinite(monitor.DpiScale) && monitor.DpiScale > 0 ? monitor.DpiScale : 1;
        static System.Windows.Rect ToDips(PixelRect rect, double scale) => new(
            rect.Left / scale, rect.Top / scale, rect.Width / scale, rect.Height / scale);
        return new FloatingComposerLauncher(ToDips(bounds, scale), ToDips(monitor.WorkArea, scale), side);
    }

    public DockSide? CurrentDockSide => _settings.WindowPlacement?.DockSide;

    /// <summary>Shows the app the way the Show/Hide shortcut does (also restores a minimized toolbar).</summary>
    public void ShowApplication()
    {
        if (IsStopping) return;
        if (_visibilitySession.IsHidden || !ToolbarWindow.CanUseNormalPlacement) RestoreApplicationVisibility();
    }

    /// <summary>Hides the app the way the Show/Hide shortcut does.</summary>
    public void HideApplication()
    {
        if (IsStopping || _visibilitySession.IsHidden) return;
        HideApplicationVisibility();
    }

    /// <summary>Docks to a side through the same placement as the dock shortcut clicks.</summary>
    public void DockTo(DockSide side)
    {
        if (!CanPlaceAtDock) return;
        PlaceAtDock(side, _placementService.ResolveTopOpeningDirection());
    }

    /// <summary>Writes the settings now (a pending idle save is replaced). False when the file could not be written.</summary>
    public bool SaveSettingsNow()
    {
        if (_pendingSettingsSave?.Status == DispatcherOperationStatus.Pending) _pendingSettingsSave.Abort();
        _pendingSettingsSave = null;
        return _settingsService.Save(_settings);
    }

    /// <summary>A second launch asked this instance to show itself.</summary>
    public void ShowForSecondLaunch()
    {
        if (IsStopping) return;
        ShowApplication();
        if (ToolbarWindow.IsVisible) ToolbarWindow.Activate();
    }

    public PanelWindow PanelWindow { get; }

    /// <summary>
    /// The "Open Controller" and "Open current tool" shortcuts: shows the app, the panel and the
    /// tool (<paramref name="tool"/> null: the current one), brings the panel forward and puts
    /// the keyboard in its input. It only navigates; nothing is sent, saved over or answered.
    /// </summary>
    public void OpenTool(ToolId? tool)
    {
        if (IsStopping || _captureSuspended || _panelDragSession.IsDragActive) return;
        if (_visibilitySession.IsHidden || !ToolbarWindow.CanUseNormalPlacement)
        {
            _pendingOpen = (true, tool);
            ShowApplication();
            return;
        }

        ShowAndFocusTool(tool);
    }

    private bool CompletePendingOpen()
    {
        if (!_pendingOpen.Requested || _visibilitySession.IsHidden || !ToolbarWindow.CanUseNormalPlacement)
            return false;
        var tool = _pendingOpen.Tool;
        _pendingOpen = default;
        ShowAndFocusTool(tool);
        return true;
    }

    private void ShowAndFocusTool(ToolId? tool)
    {
        PanelWindow.HideShortcutGuide();
        _viewModel.SelectToolCommand.Execute(tool ?? _viewModel.ActiveTool);
        ShowPanel();
        if (!PanelWindow.IsVisible) return;
        // Now, not after an await: Windows lets the hotkey's receiver take the foreground.
        PanelWindow.Activate();
        PanelWindow.FocusPrimaryInput();
    }

    public void ShowToolbar()
    {
        if (IsStopping || _visibilitySession.IsHidden || _captureSuspended) return;
        if (!ToolbarWindow.IsVisible)
        {
            ToolbarWindow.Show();
        }
        ToolbarWindow.RestoreUi();

        EnsureOwnership();
        EnsureGlobalHotkeysRegistered();
        EnsureThemeWatcherStarted();
    }

    public void ShowPanel()
    {
        if (_viewModel.PanelState == PanelState.Closed
            || _visibilitySession.IsHidden
            || _captureSuspended
            || _panelDragSession.IsDragActive
            || IsStopping)
        {
            return;
        }

        ShowToolbar();
        if (!ToolbarWindow.CanUseNormalPlacement) return;
        EnsureOwnership();
        if (_viewModel.PanelState == PanelState.ToolMenu)
        {
            // The tool panel uses the toolbar's connected buttons, while the
            // existing ToolMenu state remains mutually exclusive with tools.
            // The strip expands from the docked toolbar, so land a dock drop first.
            ToolbarWindow.ApplyPendingDockTarget();
            if (PanelWindow.IsVisible) PanelWindow.Hide();
            ToolbarWindow.UpdatePanelConnection(null);
            ToolbarWindow.SetToolPanelVisible(true);
            return;
        }

        ToolbarWindow.SetToolPanelVisible(false);
        AlignPanelToToolbar();
        ToolbarWindow.UpdatePanelConnection(CurrentPanelContactEdge());

        if (!PanelWindow.IsVisible)
        {
            PanelWindow.ShowPanelSurface(CurrentPanelContactEdge());
        }
    }

    private BlockEdge CurrentPanelContactEdge()
    {
        var placement = _settings.WindowPlacement;
        return DockChromeFrame.PanelContactEdge(
            placement?.DockSide ?? DockSide.Right,
            placement?.TopOpeningDirection ?? TopOpeningDirection.Right);
    }

    public void HidePanel()
    {
        _panelDragSession.PanelClosed();
        ToolbarWindow.SetToolPanelVisible(false);
        ToolbarWindow.UpdatePanelConnection(null);

        if (PanelWindow.IsVisible)
        {
            PanelWindow.Hide();
        }
    }

    public void CloseAll()
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        ToolbarWindow.StopUiRestoration();
        _screenTextCaptureService?.StopForShutdown();
        _panelDragSession.Cancel();
        FlushPendingSettingsSave();
        Unsubscribe();
        CloseWindow(PanelWindow, "panel window close");
        CloseWindow(ToolbarWindow, "toolbar window close");
    }

    private void AlignPanelToToolbar()
    {
        if (!ToolbarWindow.CanUseNormalPlacement
            || _visibilitySession.IsHidden
            || IsStopping
            || _captureSuspended)
        {
            return;
        }

        var toolbarHandle = new WindowInteropHelper(ToolbarWindow).Handle;
        // A dock drop has decided the toolbar's final bounds but not applied them, so
        // toolbar and panel can be placed together in one native transaction.
        var dockTarget = ToolbarWindow.TakePendingDockTarget();
        var toolbarBounds = dockTarget?.Bounds
            ?? _placementService.GetWindowBounds(toolbarHandle);
        var monitors = _placementService.GetMonitors();
        var monitor = WindowPlacementCalculator.SelectMonitor(
            toolbarBounds,
            monitors);
        var dockSide = _settings.WindowPlacement?.DockSide
            ?? WindowPlacementCalculator.ChooseNearestDockSide(
                toolbarBounds,
                monitor.WorkArea);
        var size = PanelVisibleSizeCalculator.Calculate(
            _viewModel.ActiveToolPanelSize,
            _viewModel.PanelZoomPercentage,
            monitor,
            dockSide,
            toolbarBounds.Width,
            toolbarBounds.Height);
        var scale = double.IsFinite(monitor.DpiScale) && monitor.DpiScale > 0
            ? monitor.DpiScale : 1;
        var availableWidthDip = size.AvailableWidthDip;
        var maximumPanelHeightDip = size.AvailableHeightDip;
        var fixedHostLayout = size.FixedHostLayout;
        var zoomLayout = fixedHostLayout.VisibleLayout;

        _viewModel.UpdateZoomContext(
            zoomLayout.EffectivePercentage,
            candidatePercentage =>
            {
                var candidate = PanelZoomCalculator.CalculateLayout(
                    _viewModel.ActiveToolPanelSize,
                    candidatePercentage,
                    availableWidthDip,
                    maximumPanelHeightDip,
                    dockSide);
                return PanelZoomCalculator.ToPhysicalPixels(
                           candidate.WindowSize.Width,
                           scale)
                       != PanelZoomCalculator.ToPhysicalPixels(
                           zoomLayout.WindowSize.Width,
                           scale)
                    || PanelZoomCalculator.ToPhysicalPixels(
                           candidate.WindowSize.Height,
                           scale)
                       != PanelZoomCalculator.ToPhysicalPixels(
                           zoomLayout.WindowSize.Height,
                           scale);
            });
        var requestedToolMenuHeight = PanelSizeCalculator.GetToolMenuHeight(
            Enum.GetValues<ToolId>().Length);
        var toolMenuSize = dockSide == DockSide.Top
            ? new ToolSize(
                Math.Min(PanelSizeCalculator.ToolMenuWidth, availableWidthDip),
                Math.Min(requestedToolMenuHeight, maximumPanelHeightDip))
            : new ToolSize(PanelSizeCalculator.ToolMenuWidth, requestedToolMenuHeight);
        var visiblePanelSize = _viewModel.PanelState == PanelState.ToolMenu
            ? toolMenuSize
            : zoomLayout.WindowSize;
        var hostSize = _viewModel.PanelState == PanelState.ToolMenu
            ? toolMenuSize
            : fixedHostLayout.HostLayout.WindowSize;
        var visiblePanelWidthPixels = _viewModel.PanelState == PanelState.ToolMenu
            ? Math.Min(size.MaximumWidthPixels,
                PanelZoomCalculator.ToPhysicalPixels(visiblePanelSize.Width, scale))
            : size.VisibleWidthPixels;
        var visiblePanelHeightPixels = _viewModel.PanelState == PanelState.ToolMenu
            ? Math.Min(size.MaximumHeightPixels,
                PanelZoomCalculator.ToPhysicalPixels(visiblePanelSize.Height, scale))
            : size.VisibleHeightPixels;
        var hostWidthPixels = _viewModel.PanelState == PanelState.ToolMenu
            ? Math.Min(size.MaximumWidthPixels,
                PanelZoomCalculator.ToPhysicalPixels(hostSize.Width, scale))
            : size.HostWidthPixels;
        var hostHeightPixels = _viewModel.PanelState == PanelState.ToolMenu
            ? Math.Min(size.MaximumHeightPixels,
                PanelZoomCalculator.ToPhysicalPixels(hostSize.Height, scale))
            : size.HostHeightPixels;

        var topOpeningDirection = _settings.WindowPlacement?.TopOpeningDirection
            ?? TopOpeningDirection.Right;
        var visiblePlacement = PanelWindowPlacementCalculator.Calculate(
            toolbarBounds,
            visiblePanelWidthPixels,
            monitor,
            dockSide,
            visiblePanelHeightPixels,
            topOpeningDirection);
        var hostPlacement = PanelWindowPlacementCalculator.CalculateHostPlacement(
            visiblePlacement,
            visiblePanelWidthPixels,
            visiblePanelHeightPixels,
            hostWidthPixels,
            hostHeightPixels,
            monitor,
            dockSide,
            topOpeningDirection);
        PanelWindow.PrepareVisibleLayout(
            _viewModel.PanelState,
            zoomLayout,
            dockSide,
            hostPlacement.VisiblePanelOffset.Y / scale,
            topOpeningDirection,
            toolMenuSize);

        if (!PanelWindow.IsVisible)
        {
            PanelWindow.SetHostSize(hostSize);
        }

        var panelHandle = new WindowInteropHelper(PanelWindow).EnsureHandle();
        var panelHostBounds = _placementService.GetWindowBounds(panelHandle);
        if (dockTarget is not null)
        {
            var placedToolbarBounds = new PixelRect(
                visiblePlacement.ToolbarPosition.X,
                visiblePlacement.ToolbarPosition.Y,
                visiblePlacement.ToolbarPosition.X + toolbarBounds.Width,
                visiblePlacement.ToolbarPosition.Y + toolbarBounds.Height);
            _placementService.PlaceConnectedWindows(
                toolbarHandle,
                placedToolbarBounds,
                panelHandle,
                hostPlacement.HostPosition,
                hostWidthPixels,
                hostHeightPixels);
            if (!ToolbarWindow.CompleteDockPlacement(dockTarget, placedToolbarBounds))
            {
                // WPF sized the toolbar differently (DPI change); align to its real bounds.
                AlignPanelToToolbar();
                return;
            }
        }
        else if (WindowPlacementService.RequiresConnectedPlacement(
                toolbarBounds,
                visiblePlacement.ToolbarPosition,
                panelHostBounds,
                hostPlacement.HostPosition,
                hostWidthPixels,
                hostHeightPixels))
        {
            _placementService.PlaceConnectedWindows(
                toolbarHandle,
                visiblePlacement.ToolbarPosition,
                panelHandle,
                hostPlacement.HostPosition,
                hostWidthPixels,
                hostHeightPixels);
        }

        var persistedPlacement = new WindowPlacement(
            monitor.MonitorId,
            dockSide,
            (visiblePlacement.ToolbarPosition.Y - monitor.WorkArea.Top) / scale)
        {
            HorizontalOffset = dockSide == DockSide.Top
                ? (visiblePlacement.ToolbarPosition.X - monitor.WorkArea.Left) / scale
                : 0,
            TopOpeningDirection = topOpeningDirection
        };
        if (!ToolbarWindow.IsToolStripExpanded
            && _settings.WindowPlacement != persistedPlacement)
        {
            _settings.WindowPlacement = persistedPlacement;
            ScheduleSettingsSave();
        }
    }

    private void ScheduleSettingsSave()
    {
        if (_pendingSettingsSave?.Status == DispatcherOperationStatus.Pending)
        {
            return;
        }

        _pendingSettingsSave = ToolbarWindow.Dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new Action(() =>
            {
                _pendingSettingsSave = null;
                _settingsService.Save(_settings);
            }));
    }

    private void FlushPendingSettingsSave()
    {
        if (_pendingSettingsSave?.Status != DispatcherOperationStatus.Pending)
        {
            _pendingSettingsSave = null;
            return;
        }

        _pendingSettingsSave.Abort();
        _pendingSettingsSave = null;
        _settingsService.Save(_settings);
    }

    private void EnsureOwnership()
    {
        if (PanelWindow.Owner is null)
        {
            PanelWindow.Owner = ToolbarWindow;
        }
    }

    private void EnsureGlobalHotkeysRegistered()
    {
        if (_globalHotkeysRegistered)
        {
            return;
        }

        var handle = new WindowInteropHelper(ToolbarWindow).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _globalHotkeysRegistered = true;
        RegisterGlobalHotkeys(handle);
    }

    /// <summary>The global shortcuts with their current keys (Settings may change them).</summary>
    private IEnumerable<(int Id, string ShortcutId, Action Callback)> GlobalHotkeys =>
    [
        (ShowHideHotkeyId, ShortcutIds.ToggleVisibility, ToggleApplicationVisibility),
        (ExtractTextHotkeyId, ShortcutIds.CaptureAndTranslate, TriggerCaptureAndTranslateFromScreen),
        (CaptureOnlyHotkeyId, ShortcutIds.CaptureText, TriggerExtractTextFromScreen),
        (OpenControllerHotkeyId, ShortcutIds.OpenController, () => OpenTool(ToolId.Controller)),
        (OpenCurrentToolHotkeyId, ShortcutIds.OpenCurrentTool, () => OpenTool(null)),
    ];

    private void RegisterGlobalHotkeys(IntPtr handle)
    {
        var registry = Shortcuts ?? new ShortcutRegistry();
        var unavailable = new List<(string Id, string Gesture)>();
        foreach (var (id, shortcutId, callback) in GlobalHotkeys)
        {
            var gestures = registry.GesturesFor(shortcutId);
            if (gestures.Count == 0) continue; // turned off by the user
            var gesture = gestures[0];
            if (!_globalHotkeyService.TryRegister(handle, id, gesture.Modifiers, gesture.Key, callback))
                unavailable.Add((shortcutId, gesture.ToString()!));
        }

        UpdateGlobalShortcutsStatus(unavailable);
    }

    /// <summary>
    /// Registers the global shortcuts again after a change in Settings. A combination another
    /// program holds is reported in Settings; the other shortcuts keep working.
    /// </summary>
    public void RefreshGlobalHotkeys()
    {
        if (!_globalHotkeysRegistered || IsStopping) return;
        var handle = new WindowInteropHelper(ToolbarWindow).Handle;
        if (handle == IntPtr.Zero) return;
        foreach (var (id, _, _) in GlobalHotkeys) _globalHotkeyService.Unregister(id);
        RegisterGlobalHotkeys(handle);
    }

    private void EnsureThemeWatcherStarted()
    {
        if (_themeWatcherStarted)
        {
            return;
        }

        var handle = new WindowInteropHelper(ToolbarWindow).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _themeWatcherStarted = true;
        _themeService.StartLiveWatcher(handle);
    }

    private void UpdateGlobalShortcutsStatus(IReadOnlyList<(string Id, string Gesture)> unavailable)
    {
        // Settings words it in the app's language (and again when the language changes).
        _translationToolViewModel.Settings.ShowUnavailableGlobalShortcuts(unavailable);
        if (unavailable.Count == 0)
        {
            return;
        }

        var message = SettingsStrings.English.GlobalShortcutsUnavailable(unavailable);
        Trace.TraceWarning($"FloatingTools global hotkey registration failed: {message}");
    }

    private void ToggleApplicationVisibility()
    {
        if (IsStopping)
        {
            return;
        }

        if (_visibilitySession.IsHidden)
        {
            RestoreApplicationVisibility();
        }
        else
        {
            HideApplicationVisibility();
        }
    }

    private void HideApplicationVisibility()
    {
        _restoreAfterCapture = false;
        _restoreCapturePanelOnNormal = false;
        _openTranslationAfterHiddenCapture = false;
        _pendingOpen = default;
        if (_captureSuspended)
        {
            _visibilitySession.Hide(_capturePanelWasVisible);
            return;
        }
        ToolbarWindow.CompletePendingDrag();
        if (!_visibilitySession.Hide(PanelWindow.IsVisible))
        {
            return;
        }

        ToolbarWindow.MinimizeUi();
    }

    private void RestoreApplicationVisibility()
    {
        if (IsStopping) return;
        if (_captureSuspended)
        {
            _restoreAfterCapture = true;
            _screenTextCaptureService?.CancelActiveCapture();
            return;
        }
        if (!ToolbarWindow.CanUseNormalPlacement)
        {
            ToolbarWindow.RestoreUi();
            return;
        }
        if (!_visibilitySession.Show())
        {
            return;
        }

        var openCapturedTranslation = _openTranslationAfterHiddenCapture;
        _openTranslationAfterHiddenCapture = false;
        // Restoring to open a tool: go straight to it rather than to what was shown before.
        if (CompletePendingOpen())
        {
            TryShowPendingCaptureStatus();
            return;
        }

        if (_visibilitySession.PanelWasVisibleBeforeHide || openCapturedTranslation)
        {
            ShowPanel();
        }
        else
        {
            if (PanelWindow.IsVisible) PanelWindow.Hide();
            ShowToolbar();
        }
        ToolbarWindow.Activate();
        TryShowPendingCaptureStatus();
    }

    private void OnToolbarNormalPlacementReady(object? sender, EventArgs e)
    {
        if (IsStopping || _captureSuspended) return;
        if (_visibilitySession.IsHidden) RestoreApplicationVisibility();
        else if (_restoreCapturePanelOnNormal)
        {
            _restoreCapturePanelOnNormal = false;
            if (_capturePanelWasVisible) ShowPanel(); else HidePanel();
        }
        else if (_viewModel.PanelState != PanelState.Closed) ShowPanel();
        CompletePendingOpen();
        TryShowPendingCaptureStatus();
    }

    private void OnCaptureStarting(object? sender, EventArgs e)
    {
        if (IsStopping) throw new OperationCanceledException();
        ToolbarWindow.CompletePendingDrag();
        _capturePanelWasVisible = PanelWindow.IsVisible && !_visibilitySession.IsHidden;
        _captureToolbarState = ToolbarWindow.WindowState;
        _restoreAfterCapture = false;
        _pendingCaptureStatus = null;
        _openTranslationAfterHiddenCapture = false;
        _captureSuspended = true;
        ToolbarWindow.DeferRestoreForCapture = true;
        ToolbarWindow.MinimizeUi();
    }

    private void OnCaptureRestoreRequested(object? sender, EventArgs e) => RestoreApplicationVisibility();

    private void OnCaptureFinished(object? sender, CaptureFinishedEventArgs e)
    {
        // A native restore may be queued just as capture completes. Preserve
        // that intent even if its dispatcher callback has not run yet.
        _restoreAfterCapture |= ToolbarWindow.TakePendingCaptureRestore();
        _captureSuspended = false;
        ToolbarWindow.DeferRestoreForCapture = false;
        if (IsStopping) return;
        if (_restoreAfterCapture && _visibilitySession.IsHidden)
        {
            RestoreApplicationVisibility();
            return;
        }
        if (_visibilitySession.IsHidden)
        {
            if (e.SelectionCompleted) RestoreApplicationVisibility();
            return;
        }
        if (!_restoreAfterCapture && _captureToolbarState == WindowState.Minimized) return;
        _restoreCapturePanelOnNormal = true;
        if (ToolbarWindow.CanUseNormalPlacement) OnToolbarNormalPlacementReady(this, EventArgs.Empty);
        else ToolbarWindow.RestoreUi();
    }

    private async void TriggerExtractTextFromScreen()
    {
        await CaptureFromHotkeyAsync(translate: false);
    }

    private async void TriggerCaptureAndTranslateFromScreen()
    {
        await CaptureFromHotkeyAsync(translate: true);
    }

    private async Task CaptureFromHotkeyAsync(bool translate)
    {
        if (IsStopping || _translationToolViewModel.IsCapturingText)
        {
            return;
        }

        var wasHidden = _visibilitySession.IsHidden;
        var outcome = await _translationToolViewModel.CaptureTextForShortcutAsync();
        if (IsStopping || !outcome.Started)
        {
            return;
        }

        if (outcome.AppliedText is null)
        {
            if (outcome.SelectionCompleted && (wasHidden || !_visibilitySession.IsHidden))
            {
                if (outcome.Status is ScreenTextCaptureStatus.NoText
                    || outcome.Status is ScreenTextCaptureStatus.Success)
                {
                    if (wasHidden || !_capturePanelWasVisible)
                        ShowCaptureStatus("No text detected.", wasHidden);
                }
                else if (outcome.Status == ScreenTextCaptureStatus.Failed
                    && (wasHidden || !PanelWindow.IsVisible
                        || _viewModel.ActiveTool != ToolId.Translation))
                {
                    ShowCaptureStatus(
                        "Could not read text from the selected area.", wasHidden);
                }
            }

            return;
        }

        _viewModel.SelectToolCommand.Execute(ToolId.Translation);
        if (_visibilitySession.IsHidden)
        {
            if (outcome.SelectionCompleted && wasHidden)
                _openTranslationAfterHiddenCapture = true;
        }
        else
        {
            _capturePanelWasVisible = true;
            if (!_restoreCapturePanelOnNormal)
            {
                ShowPanel();
            }
        }

        // Ctrl+Alt+T always translates; Ctrl+Alt+C only when the user turned on automatic
        // translation of captured text (off by default: nothing is sent without it).
        if (!(translate || _translationToolViewModel.TranslateCapturedText) || IsStopping)
        {
            return;
        }

        // Send snapshots InputText before its first await. Restore this invocation's
        // OCR text if an earlier translation or user edit changed the composer.
        await _translationToolViewModel.TranslateCapturedTextAsync(outcome.AppliedText);
    }

    private void ShowCaptureStatus(string message, bool afterHiddenRestore)
    {
        if (!afterHiddenRestore)
        {
            ToolbarWindow.ShowTransientStatus(message);
            return;
        }

        // A minimized toolbar dismisses status during restoration. Show the
        // pending result after its existing normal-placement path finishes.
        _pendingCaptureStatus = message;
        TryShowPendingCaptureStatus();
    }

    private void TryShowPendingCaptureStatus()
    {
        if (_pendingCaptureStatus is null || IsStopping || _captureSuspended
            || _visibilitySession.IsHidden || !ToolbarWindow.CanUseNormalPlacement)
        {
            return;
        }

        var message = _pendingCaptureStatus;
        _pendingCaptureStatus = null;
        ToolbarWindow.ShowTransientStatus(message);
    }

    private void OnTranslationRequested(object? sender, EventArgs e)
    {
        _viewModel.ToggleActiveToolPanelCommand.Execute(null);
    }

    private void OnToolMenuRequested(object? sender, EventArgs e)
    {
        _viewModel.ToggleToolMenuCommand.Execute(null);
    }

    private void OnToolSelected(ToolId tool)
    {
        _viewModel.SelectToolCommand.Execute(tool);
        ShowPanel();
    }

    private async void OnSettingsRequested(object? sender, EventArgs e) => await OpenSettingsAsync(null);

    /// <summary>
    /// A message's link: opens Settings at the setting that fixes it (Notes is saved and left
    /// first, as for the toolbar's Settings button). It only shows the place; nothing is changed.
    /// </summary>
    public async void OpenSettings(SettingsLocation location) => await OpenSettingsAsync(location);

    private async Task OpenSettingsAsync(SettingsLocation? location)
    {
        if (_isClosing)
        {
            return;
        }

        if (_viewModel.PanelState == PanelState.ActiveTool
            && _viewModel.ActiveTool == ToolId.Notes)
        {
            await _notesToolViewModel.LeaveAsync();
        }

        _viewModel.OpenApplicationSettingsCommand.Execute(null);
        // Before the panel shows, so Settings opens straight at the place (a direct link always wins).
        if (location is not null) _translationToolViewModel.Settings.Navigation.Reveal(location);
        ShowPanel();
    }

    private async void OnExitRequested(object? sender, EventArgs e)
    {
        await RequestExitAsync();
    }

    private async void OnPanelCloseRequested(object? sender, EventArgs e)
    {
        var closing = _viewModel.PanelState;
        if (_viewModel.PanelState == PanelState.ActiveTool
            && _viewModel.ActiveTool == ToolId.Notes)
        {
            await _notesToolViewModel.LeaveAsync();
        }

        // Escape takes the keyboard back to the toolbar, where a second press reopens the
        // panel. Not when the user has left for another program meanwhile.
        var returnToToolbar = e is PanelCloseRequestedEventArgs { FromEscape: true }
            && closing is PanelState.ActiveTool or PanelState.ApplicationSettings
            && (PanelWindow.IsActive || ToolbarWindow.IsActive);
        _viewModel.ClosePanelCommand.Execute(null);
        if (returnToToolbar) ToolbarWindow.TakeKeyboardAfterEscape(closing);
    }

    private void OnToolbarDragStarted(object? sender, EventArgs e)
    {
        if (_isClosing
            || !_panelDragSession.Begin(_viewModel.PanelState))
        {
            return;
        }

        ToolbarWindow.UpdatePanelConnection(null);

        // Asked before the panel is hidden, which itself moves the keyboard away.
        _returnKeyboardToPanel = PanelWindow.IsVisible
            && (PanelWindow.IsActive || ToolbarWindow.TookKeyboardFrom(PanelWindow));

        if (PanelWindow.IsVisible)
        {
            PanelWindow.BeginDockTransition();
            PanelWindow.Hide();
        }
    }

    private void OnToolbarDragCompleted(object? sender, EventArgs e)
    {
        var shouldRestore = _panelDragSession.Complete(
            _viewModel.PanelState,
            _isClosing);
        var returnKeyboard = _returnKeyboardToPanel;
        _returnKeyboardToPanel = false;

        try
        {
            if (shouldRestore)
            {
                if (_viewModel.PanelState == PanelState.ActiveTool
                    && _viewModel.ActiveTool == ToolId.Notes
                    && PanelWindow.ExistingNotesView is { } notesView)
                {
                    notesView.RestoreAfterToolbarDrag(ShowPanel);
                }
                else
                {
                    ShowPanel();
                }
            }
        }
        finally
        {
            PanelWindow.EndDockTransition();
        }

        // Only while FloatingTools still has the keyboard: never pull it back from another app.
        if (returnKeyboard && shouldRestore && PanelWindow.IsVisible
            && (ToolbarWindow.IsActive || PanelWindow.IsActive))
        {
            PanelWindow.ReturnKeyboard();
        }
    }

    private void OnToolbarDefaultPlacementReset(object? sender, EventArgs e)
    {
        if (_viewModel.PanelState != PanelState.Closed && !_panelDragSession.IsDragActive)
            ShowPanel();
    }

    private bool CanPlaceAtDock => !IsStopping && !_panelDragSession.IsDragActive && !_captureSuspended
        && !_visibilitySession.IsHidden && ToolbarWindow.CanUseNormalPlacement;

    private void OnDockShortcutRequested(DockShortcutClick click)
    {
        if (!CanPlaceAtDock) return;
        var current = _settings.WindowPlacement?.DockSide ?? DockSide.Right;
        var opening = _placementService.ResolveTopOpeningDirection();
        PlaceAtDock(DockShortcutPlacementCalculator.Destination(current, click, opening), opening);
    }

    private void PlaceAtDock(DockSide destination, TopOpeningDirection opening) =>
        ApplyShortcutPlacement(destination, opening,
            _viewModel.ActiveToolPanelSize, _viewModel.PanelZoomPercentage);

    private void ApplyShortcutPlacement(
        DockSide destination,
        TopOpeningDirection opening,
        PanelSizePreset preset,
        double zoomPercentage)
    {
        var toolbarHandle = new WindowInteropHelper(ToolbarWindow).Handle;
        var before = _placementService.GetWindowBounds(toolbarHandle);
        var monitor = WindowPlacementCalculator.SelectMonitor(
            before, _placementService.GetMonitors());
        OnToolbarDragStarted(this, EventArgs.Empty);
        try
        {
            ToolbarWindow.SetToolPanelVisible(false);
            var shortcut = DockShortcutPlacementCalculator.Calculate(
                destination, opening, monitor, preset, zoomPercentage);
            ToolbarWindow.PlanDockShortcut(shortcut);
            if (_viewModel.PanelState == PanelState.Closed)
                ToolbarWindow.ApplyPendingDockTarget();
        }
        finally
        {
            OnToolbarDragCompleted(this, EventArgs.Empty);
        }
    }

    private bool IsAtShortcutPosition(
        TopOpeningDirection opening,
        PanelSizePreset preset,
        double zoomPercentage)
    {
        if (!ToolbarWindow.CanUseNormalPlacement || ToolbarWindow.IsToolStripExpanded
            || _settings.WindowPlacement is not { } placement)
            return false;
        var toolbarHandle = new WindowInteropHelper(ToolbarWindow).Handle;
        var bounds = _placementService.GetWindowBounds(toolbarHandle);
        var monitor = WindowPlacementCalculator.SelectMonitor(
            bounds, _placementService.GetMonitors());
        return string.Equals(placement.MonitorId, monitor.MonitorId,
                   StringComparison.OrdinalIgnoreCase)
               && DockShortcutPlacementCalculator.Matches(
                   bounds, placement.DockSide, opening, monitor,
                   preset, zoomPercentage);
    }

    private async void OnViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FloatingToolbarViewModel.OrderedTools))
        {
            ToolbarWindow.RefreshToolOrder();
            return;
        }

        if (e.PropertyName == nameof(FloatingToolbarViewModel.LastUsedTool))
        {
            if (_observedTool == ToolId.Notes
                && _viewModel.LastUsedTool != ToolId.Notes)
            {
                await _notesToolViewModel.LeaveAsync();
            }

            _observedTool = _viewModel.LastUsedTool;
            _settings.LastUsedTool = _viewModel.LastUsedTool;
            // Saved when the app is idle (and on exit): a synchronous write on every switch
            // delayed showing the next tool.
            ScheduleSettingsSave();

            if (_viewModel.PanelState == PanelState.ActiveTool
                && !_panelDragSession.IsDragActive)
            {
                ShowPanel();
            }

            return;
        }

        if (e.PropertyName == nameof(FloatingToolbarViewModel.ActiveToolPanelSize))
        {
            var oldPreset = _settings.ActiveToolPanelSize;
            var oldZoom = oldPreset == PanelSizePreset.Large
                ? _viewModel.LargePanelZoomPercentage
                : _viewModel.StandardPanelZoomPercentage;
            var recenter = IsAtShortcutPosition(
                _settings.WindowPlacement?.TopOpeningDirection ?? TopOpeningDirection.Right,
                oldPreset, oldZoom);
            _settings.ActiveToolPanelSize = _viewModel.ActiveToolPanelSize;
            _skipPresetZoomLayoutRefresh = true;
            if (recenter && _settings.WindowPlacement is { } placement
                && !_panelDragSession.IsDragActive && !_captureSuspended
                && !_visibilitySession.IsHidden && !IsStopping)
            {
                ApplyShortcutPlacement(placement.DockSide,
                    placement.TopOpeningDirection,
                    _viewModel.ActiveToolPanelSize,
                    _viewModel.PanelZoomPercentage);
            }
            else if (_viewModel.PanelState is
                         PanelState.ActiveTool or PanelState.ApplicationSettings
                     && !_panelDragSession.IsDragActive)
            {
                ShowPanel();
            }

            ScheduleSettingsSave();
            return;
        }

        if (e.PropertyName == nameof(FloatingToolbarViewModel.PanelZoomPercentage))
        {
            _settings.StandardPanelZoomPercentage =
                _viewModel.StandardPanelZoomPercentage;
            _settings.LargePanelZoomPercentage =
                _viewModel.LargePanelZoomPercentage;

            var skipRefresh = _skipPresetZoomLayoutRefresh;
            _skipPresetZoomLayoutRefresh = false;
            if (!skipRefresh && _viewModel.PanelState is
                    PanelState.ActiveTool or PanelState.ApplicationSettings
                && !_panelDragSession.IsDragActive)
            {
                ShowPanel();
            }

            ScheduleSettingsSave();
            return;
        }

        if (e.PropertyName != nameof(FloatingToolbarViewModel.PanelState))
        {
            return;
        }

        if (_viewModel.PanelState == PanelState.Closed)
        {
            // A close ends an unfinished title even when a drag already hid the panel (no
            // visibility change is left to do it); a completed dock move never reaches here.
            PanelWindow.ExistingNotesView?.CancelUnfinishedRenames();
            if (_viewModel.ActiveTool == ToolId.Notes)
            {
                await _notesToolViewModel.LeaveAsync();
            }

            HidePanel();
        }
        else if (_panelDragSession.IsDragActive)
        {
            return;
        }
        else
        {
            ShowPanel();
        }
    }

    private async void OnToolbarWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isClosing)
        {
            return;
        }

        e.Cancel = true;
        await RequestExitAsync();
    }

    internal Task RequestExitAsync()
    {
        _exitRequested = true;
        ToolbarWindow.StopUiRestoration();
        _screenTextCaptureService?.StopForShutdown();
        return _exitWorkflow.ExecuteAsync();
    }

    private void OnToolbarWindowClosed(object? sender, EventArgs e)
    {
        if (!_isClosing)
        {
            _isClosing = true;
            _screenTextCaptureService?.StopForShutdown();
            _panelDragSession.Cancel();
            CloseWindow(PanelWindow, "panel window close");
        }

        FlushPendingSettingsSave();
        Unsubscribe();
    }

    private void Unsubscribe()
    {
        ToolbarWindow.TranslationRequested -= OnTranslationRequested;
        ToolbarWindow.ToolMenuRequested -= OnToolMenuRequested;
        ToolbarWindow.ToolSelected -= OnToolSelected;
        ToolbarWindow.SettingsRequested -= OnSettingsRequested;
        ToolbarWindow.ExitRequested -= OnExitRequested;
        ToolbarWindow.DragStarted -= OnToolbarDragStarted;
        ToolbarWindow.DragCompleted -= OnToolbarDragCompleted;
        ToolbarWindow.DefaultPlacementReset -= OnToolbarDefaultPlacementReset;
        ToolbarWindow.DockShortcutRequested -= OnDockShortcutRequested;
        ToolbarWindow.Closing -= OnToolbarWindowClosing;
        ToolbarWindow.Closed -= OnToolbarWindowClosed;
        ToolbarWindow.NormalPlacementReady -= OnToolbarNormalPlacementReady;
        ToolbarWindow.CaptureRestoreRequested -= OnCaptureRestoreRequested;
        ToolbarWindow.SettingsSaveScheduler = null;
        if (_screenTextCaptureService is not null)
        {
            _screenTextCaptureService.CaptureStarting -= OnCaptureStarting;
            _screenTextCaptureService.CaptureFinished -= OnCaptureFinished;
        }
        PanelWindow.CloseRequested -= OnPanelCloseRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private static void CloseWindow(Window window, string stage)
    {
        try
        {
            window.Close();
        }
        catch (Exception exception)
        {
            ReportExitFailure(stage, exception);
        }
    }

    private static void ReportExitFailure(string stage, Exception exception) =>
        Trace.TraceError(
            $"FloatingTools exit {stage} failed: {exception.GetType().Name}: {exception.Message}");
}
