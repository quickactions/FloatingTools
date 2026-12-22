using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.App.Views;

public partial class ToolbarWindow : Window
{
    private const int DwmWindowCornerPreference = 33;
    private const int DwmCornerDefault = 0;
    private const int DwmCornerDoNotRound = 1;
    private const int WmQueryOpen = 0x0013;
    private const int WmActivate = 0x0006;
    private const int WmSysCommand = 0x0112;
    private const long SystemCommandMask = 0xFFF0;
    private const long ScMinimize = 0xF020;
    private const long ScRestore = 0xF120;
    private static readonly TimeSpan TransientStatusDuration = TimeSpan.FromSeconds(3);
    private readonly WindowPlacementService _placementService;
    private readonly Effect _toolbarShadow;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly ToolTip _transientStatusToolTip;
    private readonly TextBlock _transientStatusText;
    private DispatcherTimer? _transientStatusTimer;
    private readonly MainClickSequence _mainClickSequence;
    private long _transientStatusGeneration;

    private IntPtr _windowHandle;
    private PixelPoint _pointerAtDragStart;
    private PixelRect _windowAtDragStart;
    private bool _pointerIsDown;
    private bool _suppressNextMainClick;
    private bool _isDragging;
    private bool _sourceInitialized;
    private BlockEdge? _panelConnectedEdge;
    private ToolStripLayout? _layout;
    private DockSide _layoutDock;
    private TopOpeningDirection _layoutOpening;
    private bool _layoutExpanded;
    private ToolbarDockTarget? _pendingDockTarget;
    private bool _connectorPresent;
    private bool _connectorKeyboardDiscovered;
    private ConnectorStateWatcher? _connectorWatcher;
    private bool _visibilityTransition;
    private bool _applicationMinimizeInProgress;
    private bool _closed;
    private HwndSource? _source;
    // The window that had the keyboard when the toolbar was last activated (zero once it is left).
    private IntPtr _keyboardTakenFrom;
    private bool _restoreRequestQueued;
    private bool _captureRestorePending;
    private bool _shutdownStarted;
    private FloatingTools.App.ViewModels.FloatingToolbarViewModel? _observedViewModel;
    private bool _isToolStripExpanded;
    private PixelPoint? _collapsedPosition;

    internal int? DwmCornerPreferenceHResult { get; private set; }

    internal bool DeferRestoreForCapture { get; set; }
    internal event EventHandler? CaptureRestoreRequested;

    /// <summary>
    /// Schedules a deferred settings save. When unset, the drop path saves immediately.
    /// </summary>
    internal Action? SettingsSaveScheduler { get; set; }

    internal bool TakePendingCaptureRestore()
    {
        var pending = _captureRestorePending;
        _captureRestorePending = false;
        return pending;
    }

    internal void StopUiRestoration() => _shutdownStarted = true;

    public event EventHandler? NormalPlacementReady;

    public bool CanUseNormalPlacement => _sourceInitialized && !_closed
        && !_visibilityTransition && WindowState == WindowState.Normal
        && !IsIconic(_windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr window, int attribute, ref int value, int valueSize);

    public void CompletePendingDrag() => CompleteDrag(releaseMouseCapture: true);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape
            || DataContext is not FloatingTools.App.ViewModels.FloatingToolbarViewModel viewModel)
            return;

        // One press, one step: a held Escape neither closes nor reopens anything further.
        if (e.IsRepeat)
        {
            e.Handled = true;
        }
        else if (ShortcutRouter?.DismissGuide?.Invoke() == true)
        {
            e.Handled = true;
        }
        else if (viewModel.PanelState != PanelState.Closed)
        {
            var closing = viewModel.PanelState;
            viewModel.ClosePanelCommand.Execute(null);
            if (closing is PanelState.ActiveTool or PanelState.ApplicationSettings) ArmEscapeReopen(closing);
            e.Handled = true;
        }
        else if (_escapeReopen is { } closed)
        {
            DisarmEscapeReopen();
            if (closed == PanelState.ApplicationSettings) viewModel.OpenApplicationSettingsCommand.Execute(null);
            else viewModel.SelectToolCommand.Execute(viewModel.ActiveTool);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ Escape, then Escape again

    // What Escape last closed, while the toolbar keeps the keyboard.
    private PanelState? _escapeReopen;
    private System.ComponentModel.INotifyPropertyChanged? _escapeReopenSource;

    internal bool IsEscapeReopenArmed => _escapeReopen is not null;

    /// <summary>After Escape closed the panel from inside it: the toolbar takes the keyboard.</summary>
    internal void TakeKeyboardAfterEscape(PanelState closed)
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        Activate();
        if (!IsKeyboardFocusWithin) MainTileButton.Focus();
        ArmEscapeReopen(closed);
    }

    private void ArmEscapeReopen(PanelState closed)
    {
        DisarmEscapeReopen();
        if (!IsActive || DataContext is not FloatingTools.App.ViewModels.FloatingToolbarViewModel viewModel) return;
        _escapeReopen = closed;
        // Anything that opens something again (a click, a shortcut, an operation) ends the offer.
        _escapeReopenSource = viewModel;
        viewModel.PropertyChanged += OnPanelStateWhileArmed;
    }

    private void DisarmEscapeReopen()
    {
        _escapeReopen = null;
        if (_escapeReopenSource is not null) _escapeReopenSource.PropertyChanged -= OnPanelStateWhileArmed;
        _escapeReopenSource = null;
    }

    private void OnPanelStateWhileArmed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FloatingTools.App.ViewModels.FloatingToolbarViewModel.PanelState)
            or nameof(FloatingTools.App.ViewModels.FloatingToolbarViewModel.LastUsedTool))
            DisarmEscapeReopen();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        DisarmEscapeReopen();
    }

    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (e.NewValue is false) DisarmEscapeReopen();
    }

    public void MinimizeUi()
    {
        if (_closed || WindowState == WindowState.Minimized) return;
        CancelPendingMainClick();
        DismissTransientStatus();
        CompletePendingDrag();
        _visibilityTransition = true;
        _applicationMinimizeInProgress = true;
        try { WindowState = WindowState.Minimized; }
        finally { _applicationMinimizeInProgress = false; }
    }

    public void RestoreUi()
    {
        if (_closed || _shutdownStarted || WindowState == WindowState.Normal) return;
        _visibilityTransition = true;
        WindowState = WindowState.Normal;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        _visibilityTransition = true;
        base.OnStateChanged(e);
        if (WindowState == WindowState.Normal)
        {
            // Let native restore finish before reading or persisting geometry.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_closed || _shutdownStarted || WindowState != WindowState.Normal || IsIconic(_windowHandle)) return;
                _visibilityTransition = false;
                NormalPlacementReady?.Invoke(this, EventArgs.Empty);
            }));
        }
    }

    /// <summary>
    /// Whether the toolbar has the keyboard only because it took it from <paramref name="window"/>:
    /// a press on the cube activates the toolbar before its gesture is known.
    /// </summary>
    internal bool TookKeyboardFrom(Window window) =>
        IsActive && _keyboardTakenFrom != IntPtr.Zero
        && _keyboardTakenFrom == new WindowInteropHelper(window).Handle;

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmActivate)
            _keyboardTakenFrom = (wParam.ToInt64() & 0xFFFF) != 0 ? lParam : IntPtr.Zero;
        if ((DeferRestoreForCapture || _shutdownStarted) && WindowState == WindowState.Minimized
            && (message == WmQueryOpen || (message == WmSysCommand && (wParam.ToInt64() & SystemCommandMask) == ScRestore)))
        {
            // WM_QUERYOPEN/SC_RESTORE: finish capture cleanup before opening.
            // Never close an overlay or change focus inside the native callback.
            handled = true;
            if (_shutdownStarted) return IntPtr.Zero;
            _captureRestorePending = true;
            if (!_restoreRequestQueued)
            {
                _restoreRequestQueued = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _restoreRequestQueued = false;
                    if (!_closed && !_shutdownStarted && TakePendingCaptureRestore())
                        CaptureRestoreRequested?.Invoke(this, EventArgs.Empty);
                }));
            }
            return IntPtr.Zero;
        }
        if (message == WmSysCommand && (wParam.ToInt64() & SystemCommandMask) == ScMinimize
            && WindowState != WindowState.Minimized && !_applicationMinimizeInProgress)
        {
            // Block system minimize before it can flash the UI. Intentional
            // application minimization uses MinimizeUi, not SC_MINIMIZE.
            handled = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closed && !_shutdownStarted && !DeferRestoreForCapture && WindowState == WindowState.Normal) Activate();
            }));
        }
        return IntPtr.Zero;
    }

    public event EventHandler? TranslationRequested;

    public event EventHandler? ToolMenuRequested;

    public event Action<ToolId>? ToolSelected;

    public event EventHandler? SettingsRequested;

    public event EventHandler? ExitRequested;

    public event EventHandler? DragStarted;

    public event EventHandler? DragCompleted;

    public event EventHandler? DefaultPlacementReset;

    internal event Action<DockShortcutClick>? DockShortcutRequested;

    internal void RefreshTopOpeningDirection(TopOpeningDirection previousOpening)
    {
        if (_settings.WindowPlacement?.DockSide != DockSide.Top) return;
        var previousLayout = ToolStripLayoutCalculator.Calculate(
            DockSide.Top, previousOpening, _isToolStripExpanded, StripToolCount);
        var bounds = CanUseNormalPlacement
            ? _placementService.GetWindowBounds(_windowHandle) : default;
        ApplyDockVisuals(DockSide.Top);
        if (!_isToolStripExpanded || !CanUseNormalPlacement) return;

        var currentLayout = ToolStripLayoutCalculator.Calculate(DockSide.Top,
            _settings.WindowPlacement.TopOpeningDirection, true, StripToolCount);
        var monitor = WindowPlacementCalculator.SelectMonitor(bounds,
            _placementService.GetMonitors());
        var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1;
        var width = (int)Math.Ceiling(currentLayout.Width * scale);
        var left = Math.Clamp(bounds.Left + (int)Math.Round(
                (previousLayout.MainCell.X - currentLayout.MainCell.X) * scale),
            monitor.WorkArea.Left,
            Math.Max(monitor.WorkArea.Left, monitor.WorkArea.Right - width));
        _placementService.MoveWindow(_windowHandle, left, bounds.Top);
    }

    internal bool IsToolStripExpanded => _isToolStripExpanded;

    internal void SetToolPanelVisible(bool visible) =>
        SetToolStripExpanded(visible, notifyPlacement: false);

    public ToolbarWindow(
        WindowPlacementService placementService,
        SettingsService settingsService,
        AppSettings settings)
    {
        InitializeComponent();
        _toolbarShadow = ShellRoot.Effect;

        _placementService = placementService
            ?? throw new ArgumentNullException(nameof(placementService));
        _settingsService = settingsService
            ?? throw new ArgumentNullException(nameof(settingsService));
        _settings = settings
            ?? throw new ArgumentNullException(nameof(settings));
        _mainClickSequence = new MainClickSequence(
            new DispatcherMainClickTimer(Dispatcher),
            TimeSpan.FromMilliseconds(GetDoubleClickTime()),
            action =>
            {
                if (_closed || _shutdownStarted) return;
                if (action == MainClickAction.Single)
                    TranslationRequested?.Invoke(this, EventArgs.Empty);
                else if (CanUseNormalPlacement && !_isDragging)
                    RequestDockShortcut(action == MainClickAction.Double
                        ? DockShortcutClick.Double : DockShortcutClick.Triple);
            });
        DataContextChanged += OnToolbarDataContextChanged;
        ObserveConnectorState();

        _transientStatusText = new TextBlock
        {
            FontWeight = FontWeights.SemiBold
        };
        _transientStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            "FloatingToolsBrushStatusWarning");
        _transientStatusToolTip = new ToolTip
        {
            Content = _transientStatusText,
            PlacementTarget = ToolbarBlock,
            StaysOpen = true
        };
        _transientStatusToolTip.SetResourceReference(
            FrameworkElement.StyleProperty,
            "FloatingToolsSharedToolTipStyle");

        ApplyDockVisuals(_settings.WindowPlacement?.DockSide ?? DockSide.Right);
        SourceInitialized += OnSourceInitialized;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    /// <summary>The toolbar edge the visible panel is attached to, or null when none is.</summary>
    internal void UpdatePanelConnection(BlockEdge? connectedEdge)
    {
        _panelConnectedEdge = connectedEdge;

        if (_settings.WindowPlacement is not { } placement)
        {
            return;
        }

        // A connection change only reshapes corners. Re-apply the dock visuals only
        // when the strip layout no longer matches the current placement.
        if (_layout is null
            || _layoutDock != placement.DockSide
            || _layoutOpening != placement.TopOpeningDirection
            || _layoutExpanded != _isToolStripExpanded)
        {
            ApplyDockVisuals(placement.DockSide);
        }
        else
        {
            ApplyCorners();
        }
    }

    internal bool IsTransientStatusVisible => _transientStatusToolTip.IsOpen;

    internal string? TransientStatusText => _transientStatusText.Text;

    internal void ShowTransientStatus(string message)
    {
        if (_closed || _shutdownStarted || string.IsNullOrWhiteSpace(message)) return;

        _transientStatusText.Text = message;
        _transientStatusToolTip.Placement = _settings.WindowPlacement?.DockSide switch
        {
            DockSide.Right => PlacementMode.Left,
            DockSide.Top => PlacementMode.Bottom,
            _ => PlacementMode.Right
        };
        _transientStatusToolTip.IsOpen = true;
        _transientStatusTimer?.Stop();
        var generation = ++_transientStatusGeneration;
        var timer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TransientStatusDuration
        };
        timer.Tick += (_, _) => DismissTransientStatus(generation);
        _transientStatusTimer = timer;
        timer.Start();
    }

    private void DismissTransientStatus(long generation)
    {
        if (generation == _transientStatusGeneration)
        {
            DismissTransientStatus();
        }
    }

    private void DismissTransientStatus()
    {
        _transientStatusGeneration++;
        _transientStatusTimer?.Stop();
        _transientStatusTimer = null;
        _transientStatusToolTip.IsOpen = false;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _windowHandle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_windowHandle);
        _source?.AddHook(OnWindowMessage);
        if (_settings.WindowPlacement is { DockSide: DockSide.Top } savedTop
            && !_placementService.GetMonitors().Any(monitor =>
                string.Equals(monitor.MonitorId, savedTop.MonitorId,
                    StringComparison.OrdinalIgnoreCase)))
        {
            // Restore will choose the primary right edge. Use its native size first.
            ApplyDockVisuals(DockSide.Right);
        }
        _settings.WindowPlacement = _placementService.Restore(
            _windowHandle,
            _settings.WindowPlacement);
        _sourceInitialized = true;
        ApplyDockVisuals(_settings.WindowPlacement.DockSide);
        _settingsService.Save(_settings);
    }

    private void MainTileButton_OnPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2 && e.ChangedButton == MouseButton.Left && !_isDragging)
        {
            if (e.ClickCount == 2)
            {
                HandleMainDoubleClick();
                _suppressNextMainClick = true;
                if (CanUseNormalPlacement)
                {
                    _pointerIsDown = true;
                    _pointerAtDragStart = _placementService.GetCursorPosition();
                    _windowAtDragStart = _placementService.GetWindowBounds(_windowHandle);
                }
                // Let ButtonBase capture the mouse so a drag begun on press #2
                // continues after the pointer leaves the tile.
                return;
            }
            else if (e.ClickCount == 3)
            {
                _pointerIsDown = false;
                _mainClickSequence.ThirdPress();
            }
            e.Handled = true;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed || !CanUseNormalPlacement)
        {
            return;
        }

        _pointerIsDown = true;
        _isDragging = false;
        _pointerAtDragStart = _placementService.GetCursorPosition();
        _windowAtDragStart = _placementService.GetWindowBounds(_windowHandle);
    }

    private void MainTileButton_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pointerIsDown)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CompleteDrag(releaseMouseCapture: false);
            return;
        }

        var pointer = _placementService.GetCursorPosition();
        var horizontalMovement = pointer.X - _pointerAtDragStart.X;
        var verticalMovement = pointer.Y - _pointerAtDragStart.Y;

        if (!_isDragging
            && Math.Abs(horizontalMovement) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(verticalMovement) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (!_isDragging)
        {
            BeginToolbarDrag();
        }

        try
        {
            _placementService.MoveWindow(
                _windowHandle,
                _windowAtDragStart.Left + horizontalMovement,
                _windowAtDragStart.Top + verticalMovement);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException)
        {
            CompleteDrag(releaseMouseCapture: false);
        }

        e.Handled = true;
    }

    private void BeginToolbarDrag()
    {
        CancelPendingMainClick();
        _suppressNextMainClick = false;
        SetToolStripExpanded(false, notifyPlacement: false);
        _windowAtDragStart = _placementService.GetWindowBounds(_windowHandle);
        _isDragging = true;
        DismissTransientStatus();
        DragStarted?.Invoke(this, EventArgs.Empty);
    }

    private void MainTileButton_OnPreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (!_pointerIsDown)
        {
            return;
        }

        if (!_isDragging)
        {
            _pointerIsDown = false;
            return;
        }

        CompleteDrag(releaseMouseCapture: true);
        e.Handled = true;
    }

    private void MainTileButton_OnLostMouseCapture(
        object sender,
        MouseEventArgs e)
    {
        if (_isDragging)
        {
            CompleteDrag(releaseMouseCapture: false);
            return;
        }

        _pointerIsDown = false;
    }

    private void CompleteDrag(bool releaseMouseCapture)
    {
        if (!_isDragging)
        {
            _pointerIsDown = false;
            return;
        }

        _pointerIsDown = false;
        _isDragging = false;

        if (releaseMouseCapture && MainTileButton.IsMouseCaptured)
        {
            MainTileButton.ReleaseMouseCapture();
        }

        try
        {
            if (!CanUseNormalPlacement) return;
            // Decide the snap only. A coordinator restoring the panel claims it and
            // places toolbar and panel together; otherwise it is applied below.
            PlanSnapToNearestDock();
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException)
        {
            // The coordinator still receives completion and restores any
            // temporarily hidden panel without starting a second drag cycle.
        }
        finally
        {
            try
            {
                DragCompleted?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                ApplyUnclaimedDockTarget();
            }
        }
    }

    internal WindowPlacement SnapToNearestDock()
    {
        PlanSnapToNearestDock();
        ApplyPendingDockTarget();
        return _settings.WindowPlacement!;
    }

    internal void PlanDockShortcut(DockShortcutPlacement shortcut)
    {
        _settings.WindowPlacement = shortcut.Placement;
        _pendingDockTarget = new ToolbarDockTarget(
            shortcut.Placement, shortcut.Placement, shortcut.ToolbarBounds);
    }

    internal void RequestDockShortcut(DockShortcutClick click) =>
        DockShortcutRequested?.Invoke(click);

    /// <summary>
    /// Resolves the nearest dock and its final native bounds for the destination dock
    /// size, without moving or resizing the window.
    /// </summary>
    private ToolbarDockTarget PlanSnapToNearestDock()
    {
        var bounds = _placementService.GetWindowBounds(_windowHandle);
        var monitors = _placementService.GetMonitors();
        var nearest = _placementService.CalculateNearestDockPlacement(bounds, monitors);
        var layout = ToolStripLayoutCalculator.Calculate(nearest.DockSide,
            nearest.TopOpeningDirection, _isToolStripExpanded, StripToolCount);
        // The scale WPF applies when ApplyDockVisuals sets Width/Height.
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = ToWindowPixels(layout.Width, scale);
        var height = ToWindowPixels(layout.Height, scale);
        var resolved = _placementService.ResolvePlacement(nearest, monitors, width, height);
        var target = new ToolbarDockTarget(nearest, resolved.Placement, new PixelRect(
            resolved.Left, resolved.Top, resolved.Left + width, resolved.Top + height));
        _settings.WindowPlacement = target.Placement;
        _pendingDockTarget = target;
        return target;
    }

    // WPF rounds a Window's logical Width/Height to the nearest device pixel.
    private static int ToWindowPixels(double logical, double scale) =>
        Math.Max(1, (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero));

    /// <summary>The planned dock snap the caller now owns, or null when none is pending.</summary>
    internal ToolbarDockTarget? TakePendingDockTarget()
    {
        var target = _pendingDockTarget;
        _pendingDockTarget = null;
        return target;
    }

    /// <summary>Applies a pending dock snap on its own, in one native operation.</summary>
    internal void ApplyPendingDockTarget()
    {
        if (TakePendingDockTarget() is not { } target) return;
        _placementService.PlaceWindow(_windowHandle, target.Bounds);
        if (!CompleteDockPlacement(target, target.Bounds))
        {
            // WPF sized the window differently (DPI change); resolve against the real size.
            _settings.WindowPlacement = _placementService.Restore(_windowHandle, target.Requested);
        }
    }

    /// <summary>
    /// Applies the dock visuals after the native placement of a dock snap. Returns
    /// false when the window did not keep the placed bounds.
    /// </summary>
    internal bool CompleteDockPlacement(ToolbarDockTarget target, PixelRect placedBounds)
    {
        // The HWND already has the destination size, so Width/Height do not resize it.
        ApplyDockVisuals(target.Placement.DockSide);
        if (SettingsSaveScheduler is { } schedule) schedule();
        else _settingsService.Save(_settings);
        return _placementService.GetWindowBounds(_windowHandle) == placedBounds;
    }

    private void ApplyUnclaimedDockTarget()
    {
        if (_pendingDockTarget is null) return;
        if (_closed)
        {
            _pendingDockTarget = null;
            return;
        }

        try
        {
            ApplyPendingDockTarget();
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException)
        {
            // Keep the planned placement; the next normal placement restores it.
        }
    }

    private void MainTileButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_suppressNextMainClick)
        {
            _suppressNextMainClick = false;
            return;
        }
        _mainClickSequence.FirstClick();
    }

    internal void CompletePendingMainClick() => _mainClickSequence.Expire();

    internal void HandleMainDoubleClick()
    {
        _mainClickSequence.SecondPress();
    }

    private void CancelPendingMainClick()
    {
        _mainClickSequence.Cancel();
        _suppressNextMainClick = false;
    }

    private sealed class DispatcherMainClickTimer(Dispatcher dispatcher) : IMainClickTimer
    {
        private DispatcherTimer? _timer;

        public void Start(TimeSpan interval, Action onElapsed)
        {
            Cancel();
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = interval
            };
            timer.Tick += (_, _) => onElapsed();
            _timer = timer;
            timer.Start();
        }

        public void Cancel()
        {
            _timer?.Stop();
            _timer = null;
        }
    }

    internal WindowPlacement? ResetToLanguageDefaultDock()
    {
        if (!CanUseNormalPlacement || _isDragging) return null;
        var placement = _placementService.GetLanguageDefaultPlacement(_windowHandle);
        _settings.WindowPlacement = placement;
        ApplyDockVisuals(placement.DockSide);
        _settings.WindowPlacement = _placementService.Restore(_windowHandle, placement);
        _settingsService.Save(_settings);
        DefaultPlacementReset?.Invoke(this, EventArgs.Empty);
        return _settings.WindowPlacement;
    }

    private void ToolsMenuButton_OnClick(object sender, RoutedEventArgs e)
    {
        CancelPendingMainClick();
        ToolMenuRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ToolTileButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ToolId tool }) return;
        CancelPendingMainClick();
        ToolSelected?.Invoke(tool);
    }

    private void SetToolStripExpanded(bool expanded, bool notifyPlacement = true)
    {
        if (_isToolStripExpanded == expanded) return;
        var dockSide = _settings.WindowPlacement?.DockSide ?? DockSide.Right;
        var opening = _settings.WindowPlacement?.TopOpeningDirection ?? TopOpeningDirection.Right;
        var previousBounds = _windowHandle != IntPtr.Zero
            ? _placementService.GetWindowBounds(_windowHandle) : default;
        var previousLayout = ToolStripLayoutCalculator.Calculate(
            dockSide, opening, _isToolStripExpanded, StripToolCount);
        var currentLayout = ToolStripLayoutCalculator.Calculate(
            dockSide, opening, expanded, StripToolCount);
        MonitorWorkArea? monitor = null;
        if (_windowHandle != IntPtr.Zero && CanUseNormalPlacement)
        {
            monitor = WindowPlacementCalculator.SelectMonitor(
                previousBounds, _placementService.GetMonitors());
            var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1;
            if (expanded && (Math.Ceiling(currentLayout.Width * scale) > monitor.WorkArea.Width
                || Math.Ceiling(currentLayout.Height * scale) > monitor.WorkArea.Height))
            {
                ShowTransientStatus("Not enough space to expand tools.");
                return;
            }
        }
        if (expanded && _windowHandle != IntPtr.Zero)
            _collapsedPosition = new PixelPoint(previousBounds.Left, previousBounds.Top);

        _isToolStripExpanded = expanded;
        InteractionState.SetIsSelected(ToolsMenuButton, expanded);
        ApplyDockVisuals(_settings.WindowPlacement?.DockSide ?? DockSide.Right);
        ToolsMenuButton.ToolTip = expanded ? "Close tools menu" : "Open tools menu";
        System.Windows.Automation.AutomationProperties.SetName(
            ToolsMenuButton, expanded ? "Close tools menu" : "Open tools menu");

        if (_windowHandle != IntPtr.Zero && CanUseNormalPlacement)
        {
            monitor ??= WindowPlacementCalculator.SelectMonitor(
                previousBounds, _placementService.GetMonitors());
            var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1;
            // WPF rounds fractional DPI pixels upward for the HWND bounds.
            var width = (int)Math.Ceiling(currentLayout.Width * scale);
            var height = (int)Math.Ceiling(currentLayout.Height * scale);
            var left = !expanded && _collapsedPosition is { } original
                ? original.X
                : previousBounds.Left + (int)Math.Round(
                    (previousLayout.MainCell.X - currentLayout.MainCell.X) * scale);
            var top = !expanded && _collapsedPosition is { } originalTop
                ? originalTop.Y : previousBounds.Top + (int)Math.Round(
                    (previousLayout.MainCell.Y - currentLayout.MainCell.Y) * scale);
            left = Math.Clamp(left, monitor.WorkArea.Left,
                Math.Max(monitor.WorkArea.Left, monitor.WorkArea.Right - width));
            top = Math.Clamp(top, monitor.WorkArea.Top,
                Math.Max(monitor.WorkArea.Top, monitor.WorkArea.Bottom - height));
            _placementService.MoveWindow(_windowHandle, left, top);
            if (!expanded) _collapsedPosition = null;
            if (notifyPlacement)
                NormalPlacementReady?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyDockVisuals(DockSide dockSide)
    {
        var topDocked = dockSide == DockSide.Top;
        if (_windowHandle != IntPtr.Zero)
        {
            var preference = topDocked ? DwmCornerDoNotRound : DwmCornerDefault;
            DwmCornerPreferenceHResult = DwmSetWindowAttribute(
                _windowHandle, DwmWindowCornerPreference, ref preference, sizeof(int));
        }
        CubeShadowClip.ClipToBounds = topDocked;
        ShellRoot.Effect = topDocked ? null : _toolbarShadow;
        MainTileButton.Effect = topDocked ? _toolbarShadow : null;
        var layout = ToolStripLayoutCalculator.Calculate(dockSide,
            _settings.WindowPlacement?.TopOpeningDirection ?? TopOpeningDirection.Right,
            _isToolStripExpanded, StripToolCount, CurrentToolOrder);
        Width = ShellRoot.Width = ToolbarBlock.Width = layout.Width;
        Height = ShellRoot.Height = ToolbarBlock.Height = layout.Height;
        PlaceStripElement(CubeShadowClip, layout.MainCell);
        PlaceStripElement(ToolsMenuButton, layout.ChevronCell);
        PlaceStripElement(ChevronHitSurface, layout.ChevronCell);
        ToolsMenuButton.Width = ChevronHitSurface.Width = layout.ChevronCell.Width;
        ToolsMenuButton.Height = ChevronHitSurface.Height = layout.ChevronCell.Height;
        ToolsMenuGlyph.Visibility = topDocked ? Visibility.Collapsed : Visibility.Visible;
        TopDockDots.Visibility = topDocked ? Visibility.Visible : Visibility.Collapsed;
        _layout = layout;
        if (DataContext is ViewModels.FloatingToolbarViewModel toolbarViewModel)
            toolbarViewModel.IsToolStripRightToLeft = ToolStripLayoutCalculator.ToolsRunRightToLeft(dockSide,
                _settings.WindowPlacement?.TopOpeningDirection ?? TopOpeningDirection.Right);
        _layoutDock = dockSide;
        _layoutOpening = _settings.WindowPlacement?.TopOpeningDirection ?? TopOpeningDirection.Right;
        _layoutExpanded = _isToolStripExpanded;
        _connectorPresent = ComputeConnectorPresent();
        InteractionState.SetIsPresent(ToolsMenuButton, _connectorPresent);
        var buttons = ToolTileButtons;
        foreach (var button in buttons)
        {
            button.Visibility = _isToolStripExpanded ? Visibility.Visible : Visibility.Collapsed;
            // The selected edge sits on the side away from the panel: the screen edge in a side
            // dock, the top edge in the top dock.
            InteractionState.SetAccentEdge(button, dockSide switch
            {
                DockSide.Top => Dock.Top,
                DockSide.Right => Dock.Right,
                _ => Dock.Left
            });
            if (_isToolStripExpanded)
            {
                var cellIndex = IndexOfTool(layout, (ToolId)button.Tag);
                PlaceStripElement(button, layout.ToolCells[cellIndex].Cell);
                // Tab follows the order on screen (Canvas children keep their XAML order).
                KeyboardNavigation.SetTabIndex(button, cellIndex + 1);
            }
        }
        ApplyCorners();
        RefreshSelectedTiles();
    }

    // The connector is a neighbour of MAIN only while it is visibly filled: hovered,
    // pressed, open, or reached by keyboard. Interaction decides presence; the corner
    // calculator then decides the shapes.
    private bool ComputeConnectorPresent() =>
        (bool)ToolsMenuButton.GetValue(UIElement.IsMouseOverProperty)
        || (bool)ToolsMenuButton.GetValue(ButtonBase.IsPressedProperty)
        || InteractionState.GetIsSelected(ToolsMenuButton)
        || _connectorKeyboardDiscovered;

    private void OnConnectorStateChanged()
    {
        var present = ComputeConnectorPresent();
        if (present == _connectorPresent) return;

        _connectorPresent = present;
        InteractionState.SetIsPresent(ToolsMenuButton, present);
        ApplyCorners();
    }

    private void ObserveConnectorState()
    {
        _connectorWatcher = new ConnectorStateWatcher(ToolsMenuButton, OnConnectorStateChanged);

        // Focus caused by a mouse click is not discovery; only keyboard focus is.
        ToolsMenuButton.GotKeyboardFocus += (_, _) => NoteConnectorKeyboardFocus(
            focused: true, byKeyboard: InputManager.Current.MostRecentInputDevice is KeyboardDevice);
        ToolsMenuButton.LostKeyboardFocus += (_, _) => NoteConnectorKeyboardFocus(
            focused: false, byKeyboard: false);
    }

    internal void NoteConnectorKeyboardFocus(bool focused, bool byKeyboard)
    {
        _connectorKeyboardDiscovered = focused && byKeyboard;
        OnConnectorStateChanged();
    }

    private void ApplyCorners()
    {
        if (_layout is not { } layout) return;
        var corners = ToolStripCornerCalculator.Calculate(_layoutDock, layout,
            DesignRadius.Outer(this), _connectorPresent, _panelConnectedEdge);
        if (layout.ToolCells.Count > 0)
        {
            foreach (var button in ToolTileButtons)
            {
                SetButtonCornerRadius(button, corners.Tools[IndexOfTool(layout, (ToolId)button.Tag)]);
            }
        }
        SetButtonCornerRadius(MainTileButton, corners.Main);
        SetButtonCornerRadius(ToolsMenuButton, corners.Chevron);
    }

    // Every tool has a strip tile: size, clamping and drawing all use this one count.
    private static int StripToolCount => Services.Navigation.ToolOrder.All.Count;

    // Every tool's strip tile (their order on screen comes from the layout, not from this list).
    private Button[] ToolTileButtons =>
        [ControllerTileButton, TranslationTileButton, NotesTileButton, QuickChatTileButton, CalendarTileButton];

    // The user's tool order (the view model owns it); the default order before a view model is set.
    private IReadOnlyList<ToolId> CurrentToolOrder =>
        (DataContext as ViewModels.FloatingToolbarViewModel)?.OrderedTools ?? Services.Navigation.ToolOrder.Default;

    /// <summary>Places the strip's tiles in the current tool order (after a change in Settings).</summary>
    internal void RefreshToolOrder()
    {
        if (_layout is null) return;
        ApplyDockVisuals(_layoutDock);
    }

    /// <summary>Application shortcuts (next/previous tool, Ctrl+1…9, F1…) while the toolbar has the keyboard.</summary>
    internal Services.Shortcuts.ApplicationShortcutRouter? ShortcutRouter { get; set; }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (ShortcutRouter is null && DataContext is ViewModels.FloatingToolbarViewModel toolbar)
            ShortcutRouter = new Services.Shortcuts.ApplicationShortcutRouter(new Services.Shortcuts.ShortcutRegistry(), toolbar);
        ShortcutRouter?.TryHandle(e);
    }

    private static int IndexOfTool(ToolStripLayout layout, ToolId tool)
    {
        for (var index = 0; index < layout.ToolCells.Count; index++)
        {
            if (layout.ToolCells[index].Tool == tool) return index;
        }

        throw new InvalidOperationException($"No cell for {tool}.");
    }

    private static void PlaceStripElement(FrameworkElement element, ToolStripCell cell)
    {
        Canvas.SetLeft(element, cell.X);
        Canvas.SetTop(element, cell.Y);
    }

    private void RefreshSelectedTiles()
    {
        if (DataContext is not FloatingTools.App.ViewModels.FloatingToolbarViewModel viewModel) return;
        foreach (var button in ToolTileButtons)
            InteractionState.SetIsSelected(button,
                (ToolId)button.Tag == viewModel.ActiveTool);
    }

    private void OnToolbarDataContextChanged(object sender,
        DependencyPropertyChangedEventArgs e)
    {
        if (_observedViewModel is not null)
            _observedViewModel.PropertyChanged -= OnToolbarViewModelPropertyChanged;
        _observedViewModel = e.NewValue as FloatingTools.App.ViewModels.FloatingToolbarViewModel;
        if (_observedViewModel is not null)
            _observedViewModel.PropertyChanged += OnToolbarViewModelPropertyChanged;
        RefreshSelectedTiles();
    }

    private void OnToolbarViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FloatingTools.App.ViewModels.FloatingToolbarViewModel.LastUsedTool)
            or nameof(FloatingTools.App.ViewModels.FloatingToolbarViewModel.PanelState))
            RefreshSelectedTiles();
    }

    private static void SetButtonCornerRadius(
        Button button,
        CornerRadius cornerRadius)
    {
        button.ApplyTemplate();

        if (button.Template.FindName("ButtonBorder", button) is Border border)
        {
            border.CornerRadius = cornerRadius;
        }
    }

    private void ExitMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        CancelPendingMainClick();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SettingsMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        CancelPendingMainClick();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isToolStripExpanded) SetToolStripExpanded(false, notifyPlacement: false);
        if (!CanUseNormalPlacement)
        {
            return;
        }

        if (_settings.WindowPlacement?.DockSide != DockSide.Top)
        {
            _settings.WindowPlacement = _placementService.DockToNearestSide(_windowHandle);
        }
        _settingsService.Save(_settings);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _closed = true;
        CancelPendingMainClick();
        if (_observedViewModel is not null)
            _observedViewModel.PropertyChanged -= OnToolbarViewModelPropertyChanged;
        DataContextChanged -= OnToolbarDataContextChanged;
        DismissTransientStatus();
        _source?.RemoveHook(OnWindowMessage);
        _source = null;
        SourceInitialized -= OnSourceInitialized;
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;
    }
}
