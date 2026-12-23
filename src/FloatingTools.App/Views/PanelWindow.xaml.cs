using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

public partial class PanelWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private static readonly IntPtr HtTransparent = new(-1);

    internal NotesToolView? ExistingNotesView => NotesTool.Content as NotesToolView;
    internal TranslationToolView? ExistingTranslationView => TranslationTool.Content as TranslationToolView;
    internal QuickChatToolView? ExistingQuickChatView => QuickChatTool.Content as QuickChatToolView;
    internal CalendarToolView? ExistingCalendarView => CalendarTool.Content as CalendarToolView;
    internal ControllerToolView? ExistingControllerView => ControllerTool.Content as ControllerToolView;
    private readonly ControllerToolViewModel _controllerToolViewModel;
    private readonly TranslationToolViewModel _translationToolViewModel;
    private readonly NotesToolViewModel _notesToolViewModel;
    private readonly QuickChatViewModel _quickChatViewModel;
    private readonly CalendarToolViewModel _calendarToolViewModel;
    private readonly SettingsViewModel _applicationSettingsViewModel;
    private CornerRadius _activeContentCornerRadius;
    private DockSide _currentDockSide = DockSide.Right;
    private HwndSource? _windowSource;
    private readonly PanelRevealController _reveal;
    private bool _dockRevealPending;

    public event EventHandler? CloseRequested;

    private void PanelWindow_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Non-focusable panel chrome does not take keyboard focus on click. Release
        // a focused input when the click is outside it, before the target handles it.
        if (e.OriginalSource is DependencyObject target)
        {
            ReleaseInputFocusOnOutsideClick(this, target);
        }
    }

    internal static void ReleaseInputFocusOnOutsideClick(Window panel, DependencyObject target)
    {
        // A press on the Notes formatting toolbar acts on the focused text's selection: the
        // text keeps the keyboard (N6).
        if (Keyboard.FocusedElement is TextBoxBase input
            && panel.IsAncestorOf(input)
            && HostingVisual(target) is { } clicked
            && !ReferenceEquals(input, clicked)
            && !input.IsAncestorOf(clicked)
            && !NoteFormattingToolbar.Contains(clicked))
        {
            Keyboard.ClearFocus();
        }
    }

    // A click in rich text reports a Run, Paragraph or FlowDocument: content elements, not
    // visuals. Such a click belongs to the visual that hosts the content (its RichTextBox).
    private static DependencyObject? HostingVisual(DependencyObject target)
    {
        var current = target;
        while (current is not (Visual or System.Windows.Media.Media3D.Visual3D))
        {
            current = current is ContentElement content
                ? ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content)
                : null;
            if (current is null) return null;
        }

        return current;
    }

    internal double EffectiveZoomPercentage { get; private set; } =
        PanelZoomCalculator.DefaultPercentage;

    public PanelWindow(
        FloatingToolbarViewModel viewModel,
        TranslationToolViewModel translationToolViewModel,
        NotesToolViewModel notesToolViewModel,
        QuickChatViewModel quickChatViewModel,
        CalendarToolViewModel calendarToolViewModel,
        SettingsViewModel applicationSettingsViewModel,
        ControllerToolViewModel? controllerToolViewModel = null)
    {
        InitializeComponent();
        // Without the app's view model (tests that build a bare panel), the Controller is a
        // disconnected client: it shows the recovery path and never reaches AI Menu.
        _controllerToolViewModel = controllerToolViewModel
            ?? new ControllerToolViewModel(DisconnectedAiMenuAssistant.Instance, () => false);
        DataContext = viewModel
            ?? throw new ArgumentNullException(nameof(viewModel));

        // View models stay eagerly owned (they hold the tools' live state and
        // are shared with the coordinator); only their views are deferred.
        _translationToolViewModel = translationToolViewModel
            ?? throw new ArgumentNullException(nameof(translationToolViewModel));
        _notesToolViewModel = notesToolViewModel
            ?? throw new ArgumentNullException(nameof(notesToolViewModel));
        _quickChatViewModel = quickChatViewModel
            ?? throw new ArgumentNullException(nameof(quickChatViewModel));
        _calendarToolViewModel = calendarToolViewModel
            ?? throw new ArgumentNullException(nameof(calendarToolViewModel));
        _applicationSettingsViewModel = applicationSettingsViewModel
            ?? throw new ArgumentNullException(nameof(applicationSettingsViewModel));
        _reveal = new PanelRevealController(VisiblePanelHost);
        _toolInUse = viewModel.ActiveTool;
        viewModel.PropertyChanged += OnToolbarActiveToolChanged;
        IsVisibleChanged += OnPanelIsVisibleChanged;
        PreviewMouseWheel += OnPanelPreviewMouseWheel;
    }

    private ToolId _toolInUse;

    // Choosing another tool leaves Calendar with its day details closed, so the next visit starts closed.
    // Only the choice counts, not what is on screen: hiding FloatingTools, closing the panel and a dock
    // move also take Calendar off the screen, and they keep the details as the user left them.
    private void OnToolbarActiveToolChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FloatingToolbarViewModel.ActiveTool)
            || sender is not FloatingToolbarViewModel toolbar || toolbar.ActiveTool == _toolInUse) return;
        var left = _toolInUse;
        _toolInUse = toolbar.ActiveTool;
        if (left == ToolId.Calendar) _calendarToolViewModel.CollapseDayPanelForNextVisit();
    }

    /// <summary>The modifier keys held now; replaceable in tests, which cannot press a key.</summary>
    internal Func<ModifierKeys> ModifierKeysProvider { get; set; } = () => Keyboard.Modifiers;

    private readonly PinchSteps _pinch = new();

    /// <summary>
    /// A touchpad pinch reaches the app as Ctrl + mouse wheel (±120 a step, with nothing to tell it
    /// from the real keys: the N3 finding). It zooms the panel through the same commands as Ctrl+Plus
    /// and Ctrl+Minus and the zoom controls. A wheel without Ctrl scrolls as before, and the PDF
    /// reader keeps its own Ctrl+wheel zoom of the page.
    /// </summary>
    private void OnPanelPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || DataContext is not FloatingToolbarViewModel toolbar
            || IsWithinPdfReader(e.OriginalSource as DependencyObject))
        {
            _pinch.Reset();
            return;
        }

        if (!_pinch.TryRead(e.Delta, ModifierKeysProvider(), out var steps)) return;
        e.Handled = true;
        var command = steps > 0 ? toolbar.ZoomInCommand : toolbar.ZoomOutCommand;
        for (var step = 0; step < Math.Abs(steps); step++)
        {
            if (command.CanExecute(null)) command.Execute(null);
        }
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        (element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : null)
        ?? LogicalTreeHelper.GetParent(element);

    private static bool IsWithinPdfReader(DependencyObject? source)
    {
        for (var current = source; current is not null; current = Parent(current))
        {
            if (current is NotePdfReaderView) return true;
        }

        return false;
    }

    /// <summary>
    /// Records view state that a dock change must carry across the panel's
    /// temporary hide, before the destination layout is applied.
    /// </summary>
    internal void BeginDockTransition()
    {
        // A new transition supersedes any reveal still running.
        _reveal.Cancel();
        _dockRevealPending = true;
        ExistingNotesView?.CaptureDockTransitionScroll();
        ExistingTranslationView?.CaptureDockTransitionScroll();
        ExistingQuickChatView?.CaptureDockTransitionScroll();
        ExistingCalendarView?.CaptureDockTransitionScroll();
        ExistingControllerView?.BeginDockTransition();
    }

    /// <summary>Discards transition state the restored panel did not use.</summary>
    internal void EndDockTransition()
    {
        _dockRevealPending = false;
        ExistingNotesView?.ClearDockTransitionScroll();
        ExistingTranslationView?.ClearDockTransitionScroll();
        ExistingQuickChatView?.ClearDockTransitionScroll();
        ExistingCalendarView?.ClearDockTransitionScroll();
        ExistingControllerView?.EndDockTransition();
    }

    /// <summary>Gives the keyboard back to what had it before the panel moved to another dock.</summary>
    internal void ReturnKeyboard()
    {
        Activate();
        if (FocusManager.GetFocusedElement(this) is UIElement { IsVisible: true } element) element.Focus();
    }

    internal PanelRevealController Reveal => _reveal;

    /// <summary>Hides the window's previously presented frame; replaceable in tests.</summary>
    internal Func<IntPtr, bool> HideLastPresentedFrame { get; set; } =
        LayeredWindowSurface.HideLastPresentedFrame;

    /// <summary>
    /// Shows the panel. When it is being restored after a dock change, it is first put
    /// in the reveal's hidden initial state so no frame shows it fully opaque.
    /// </summary>
    internal void ShowPanelSurface(BlockEdge toolbarContactEdge)
    {
        var dockTransition = _dockRevealPending;
        _dockRevealPending = false;
        var animate = dockTransition && _reveal.Prepare(toolbarContactEdge);
        if (dockTransition)
        {
            // The hidden window still holds the frame presented before the drag: the
            // previous dock's layout at full opacity. Showing it again would expose that
            // frame, in the new window bounds, until WPF presents the new layout.
            HideLastPresentedFrame(new WindowInteropHelper(this).Handle);
        }

        // A dock move comes back without taking the foreground: the user may have gone to another
        // window since the move began, and activation cannot be undone once Show has run. The
        // coordinator hands the keyboard back, only if FloatingTools still has it. An explicit
        // open keeps the window's own ShowActivated.
        var activatesOnShow = ShowActivated;
        if (dockTransition) ShowActivated = false;
        try
        {
            Show();
        }
        catch
        {
            _reveal.Cancel();
            throw;
        }
        finally
        {
            ShowActivated = activatesOnShow;
        }

        if (animate) _reveal.StartAfterFirstFrame();
    }

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Any hide ends a reveal, so a stale completion can never touch the next show.
        if (e.NewValue is false) _reveal.Cancel();
    }

    /// <summary>
    /// Builds a hosted surface the first time it is shown and leaves it in place
    /// afterwards, so a tool is constructed at most once per session and keeps
    /// its state when the user switches away and back.
    /// </summary>
    private void ToolHost_OnIsVisibleChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        if (sender is ContentControl { IsVisible: true } host)
        {
            EnsureHostContent(host);
        }
    }

    private void EnsureHostContent(ContentControl host)
    {
        if (host.Content is not null)
        {
            return;
        }

        host.Content = host.Name switch
        {
            nameof(ControllerTool) =>
                new ControllerToolView { DataContext = _controllerToolViewModel },
            nameof(TranslationTool) =>
                CreateTranslationView(),
            nameof(NotesTool) =>
                CreateNotesView(),
            nameof(QuickChatTool) =>
                CreateQuickChatView(),
            nameof(CalendarTool) =>
                CreateCalendarView(),
            nameof(ApplicationSettings) =>
                new ApplicationSettingsView { DataContext = _applicationSettingsViewModel },
            _ => host.Content
        };
    }

    private NotesToolView CreateNotesView()
    {
        var view = new NotesToolView { DataContext = _notesToolViewModel };
        view.SetTopDocked(_currentDockSide == DockSide.Top);
        return view;
    }

    private TranslationToolView CreateTranslationView()
    {
        var view = new TranslationToolView { DataContext = _translationToolViewModel };
        view.SetTopDocked(_currentDockSide == DockSide.Top);
        return view;
    }

    private QuickChatToolView CreateQuickChatView()
    {
        var view = new QuickChatToolView { DataContext = _quickChatViewModel };
        view.SetTopDocked(_currentDockSide == DockSide.Top);
        return view;
    }

    private CalendarToolView CreateCalendarView()
    {
        var view = new CalendarToolView { DataContext = _calendarToolViewModel };
        if (DataContext is FloatingToolbarViewModel toolbarViewModel)
        {
            view.SetTopDocked(_currentDockSide == DockSide.Top,
                toolbarViewModel.ActiveToolPanelSize);
        }
        return view;
    }

    private T GetOrCreateToolView<T>(ContentControl host)
        where T : class
    {
        EnsureHostContent(host);
        return (T)host.Content;
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Bubble only: child editors and popups get the first opportunity to
        // cancel their own UI. Reuse the close button's Notes-save lifecycle.
        if (!e.Handled && e.Key == Key.Escape
            && DataContext is FloatingToolbarViewModel { PanelState: not PanelState.Closed })
        {
            // A held Escape that just left an editor must not go on to close the panel.
            if (!e.IsRepeat) CloseRequested?.Invoke(this, new PanelCloseRequestedEventArgs(FromEscape: true));
            e.Handled = true;
        }
    }

    private void FindCommand_OnCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = DataContext is FloatingToolbarViewModel viewModel
            && viewModel.PanelState == PanelState.ActiveTool
            && ToolSupportsSearch(viewModel.ActiveTool);
    }

    private void FindCommand_OnExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (DataContext is not FloatingToolbarViewModel viewModel)
        {
            return;
        }

        switch (viewModel.ActiveTool)
        {
            // Ctrl+F can arrive before the host's visibility change has been
            // processed, so resolve through the same create-once path rather
            // than assuming the view already exists.
            case ToolId.Translation:
                GetOrCreateToolView<TranslationToolView>(TranslationTool).FocusSearch();
                break;
            case ToolId.Notes:
                GetOrCreateToolView<NotesToolView>(NotesTool).FocusSearch();
                break;
            case ToolId.Calendar:
                GetOrCreateToolView<CalendarToolView>(CalendarTool).FocusSearch();
                break;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _windowSource = PresentationSource.FromVisual(this) as HwndSource;
        _windowSource?.AddHook(WindowMessageHook);
    }

    protected override void OnClosed(EventArgs e)
    {
        _reveal.Cancel();
        _windowSource?.RemoveHook(WindowMessageHook);
        _windowSource = null;
        base.OnClosed(e);
    }

    internal bool IsInsideVisiblePanel(Point windowPoint)
    {
        if (!VisiblePanelHost.IsVisible
            || VisiblePanelHost.ActualWidth <= 0
            || VisiblePanelHost.ActualHeight <= 0)
        {
            return false;
        }

        var origin = VisiblePanelHost.TranslatePoint(new Point(), this);
        return new Rect(
            origin,
            new Size(
                VisiblePanelHost.ActualWidth,
                VisiblePanelHost.ActualHeight)).Contains(windowPoint);
    }

    private IntPtr WindowMessageHook(
        IntPtr windowHandle,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmNcHitTest)
        {
            return IntPtr.Zero;
        }

        var screenPoint = GetScreenPoint(lParam);
        if (IsInsideVisiblePanel(PointFromScreen(screenPoint)))
        {
            return IntPtr.Zero;
        }

        handled = true;
        return HtTransparent;
    }
    private static Point GetScreenPoint(IntPtr packedPoint)
    {
        var value = packedPoint.ToInt64();
        return new Point(
            unchecked((short)(value & 0xFFFF)),
            unchecked((short)((value >> 16) & 0xFFFF)));
    }

    internal static bool ToolSupportsSearch(ToolId tool) =>
        tool is ToolId.Translation or ToolId.Notes or ToolId.Calendar;

    public ToolSize PrepareVisibleLayout(
        PanelState panelState,
        PanelZoomLayout activeToolLayout,
        DockSide dockSide,
        double visibleTopOffsetDip,
        TopOpeningDirection topOpeningDirection = TopOpeningDirection.Right,
        ToolSize? toolMenuSize = null)
    {
        var notesView = ExistingNotesView;
        if (notesView is not null && panelState == PanelState.ActiveTool
            && (Math.Abs(VisiblePanelHost.Width - activeToolLayout.WindowSize.Width) > 0.1
                || Math.Abs(VisiblePanelHost.Height - activeToolLayout.WindowSize.Height) > 0.1
                || Math.Abs(EffectiveZoomPercentage - activeToolLayout.EffectivePercentage) > 0.1
                || notesView.IsTopDocked != (dockSide == DockSide.Top)))
            notesView.CaptureLayoutChange();
        var translationView = ExistingTranslationView;
        translationView?.CaptureLayoutChange();
        var quickChatView = ExistingQuickChatView;
        quickChatView?.CaptureLayoutChange();
        var calendarView = ExistingCalendarView;
        calendarView?.CaptureLayoutChange();
        _currentDockSide = dockSide;
        ToolSize visibleSize;
        if (panelState == PanelState.ToolMenu)
        {
            visibleSize = toolMenuSize ?? new ToolSize(
                PanelSizeCalculator.ToolMenuWidth,
                PanelSizeCalculator.GetToolMenuHeight(
                    Enum.GetValues<ToolId>().Length));
        }
        else
        {
            visibleSize = activeToolLayout.WindowSize;
            EffectiveZoomPercentage = activeToolLayout.EffectivePercentage;
            var scale = activeToolLayout.EffectivePercentage / 100d;
            ActiveToolScaleTransform.ScaleX = scale;
            ActiveToolScaleTransform.ScaleY = scale;
        }

        if (notesView is not null)
        {
            notesView.SetTopDocked(dockSide == DockSide.Top);
        }

        translationView?.SetTopDocked(dockSide == DockSide.Top);

        quickChatView?.SetTopDocked(dockSide == DockSide.Top);

        if (calendarView is not null
            && DataContext is FloatingToolbarViewModel toolbarViewModel)
        {
            calendarView.SetTopDocked(dockSide == DockSide.Top,
                toolbarViewModel.ActiveToolPanelSize);
        }

        VisiblePanelHost.Width = visibleSize.Width;
        VisiblePanelHost.Height = visibleSize.Height;
        VisiblePanelHost.HorizontalAlignment = dockSide == DockSide.Left
            || (dockSide == DockSide.Top && topOpeningDirection == TopOpeningDirection.Right)
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;
        VisiblePanelHost.Margin = new Thickness(
            0,
            Math.Max(0, visibleTopOffsetDip),
            0,
            0);
        ApplyCornerRadii(dockSide, topOpeningDirection, visibleSize);
        notesView?.RestoreLayoutChange();
        translationView?.RestoreLayoutChange();
        quickChatView?.RestoreLayoutChange();
        calendarView?.RestoreLayoutChange();
        return visibleSize;
    }

    public void SetHostSize(ToolSize hostSize)
    {
        ArgumentNullException.ThrowIfNull(hostSize);
        Width = hostSize.Width;
        Height = hostSize.Height;
    }

    private void PanelSizeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not FloatingToolbarViewModel viewModel) return;
        var next = viewModel.ActiveToolPanelSize == PanelSizePreset.Standard
            ? PanelSizePreset.Large : PanelSizePreset.Standard;
        viewModel.SelectPanelSizeCommand.Execute(next);
    }

    private void ApplyCornerRadii(DockSide dockSide, TopOpeningDirection opening, ToolSize visibleSize)
    {
        var radii = PanelChromeCornerRadiusCalculator.Calculate(
            dockSide, opening, DesignRadius.Outer(this), visibleSize);

        ToolMenuPanel.CornerRadius = radii.Panel;
        ActiveToolPanel.CornerRadius = radii.Panel;
        ToolMenuHeader.CornerRadius = radii.Header;
        ActiveToolHeader.CornerRadius = radii.Header;
        _activeContentCornerRadius = radii.ActiveContent;
        UpdateActiveToolContentClip();
    }

    private void ActiveToolContent_OnSizeChanged(
        object sender,
        SizeChangedEventArgs e) =>
        UpdateActiveToolContentClip();

    private void UpdateActiveToolContentClip()
    {
        var width = ActiveToolContent.ActualWidth;
        var height = ActiveToolContent.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            ActiveToolContent.Clip = null;
            return;
        }

        var maximumRadius = Math.Min(width, height);
        var bottomRight = Math.Min(_activeContentCornerRadius.BottomRight, maximumRadius);
        var bottomLeft = Math.Min(_activeContentCornerRadius.BottomLeft, maximumRadius);
        var geometry = new StreamGeometry();

        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);
            context.LineTo(new Point(width, 0), isStroked: true, isSmoothJoin: false);
            context.LineTo(new Point(width, height - bottomRight), isStroked: true, isSmoothJoin: false);

            if (bottomRight > 0)
            {
                context.ArcTo(
                    new Point(width - bottomRight, height),
                    new Size(bottomRight, bottomRight),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: false);
            }

            context.LineTo(new Point(bottomLeft, height), isStroked: true, isSmoothJoin: false);

            if (bottomLeft > 0)
            {
                context.ArcTo(
                    new Point(0, height - bottomLeft),
                    new Size(bottomLeft, bottomLeft),
                    rotationAngle: 0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        ActiveToolContent.Clip = geometry;
    }
}
