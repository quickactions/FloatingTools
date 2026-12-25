using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// A composer taken out of the panel (Quick Chat's or the Controller's): a small always-on-top window
/// with up to five drafts. Drag its title bar to move it and its edges to resize it (long messages); double-click the
/// title bar, press Esc or use the chevron to fold it into a slim bar and back — the expanded size is
/// kept. Return brings the composer back into the panel. Closing it any other way (Alt+F4) is the same
/// as Return, so no text is lost. Ctrl+V pastes an image into the draft on screen; a touchpad pinch makes
/// the draft's text larger or smaller.
/// </summary>
public partial class QuickChatFloatingComposerWindow : Window
{
    /// <summary>Title bar (30) + outline (2) + the transparent margin that holds the shadow (20).</summary>
    internal const double SlimHeight = 52;

    /// <summary>Room for the whole action row: five tabs, +, the menu, the image count and its X, Send all and Send.</summary>
    internal const double ExpandedMinWidth = 400;
    internal const double DefaultWidth = 420;

    /// <summary>What the default height is before the first layout has measured it (the real one is measured).</summary>
    private const double ProvisionalHeight = 128;

    /// <summary>The tallest the window grows by itself for a long draft (or the screen's work area, if smaller).</summary>
    internal const double AutoGrowLimit = 420;
    private const double ScreenMargin = 24;

    private readonly QuickChatDetachedComposerViewModel _composer;
    private readonly WindowPlacementService _placement = new();
    // The size the user chose (manual resize, or the default). Text-driven growth is temporary and kept apart.
    private Size _expandedSize = new(DefaultWidth, ProvisionalHeight);
    private double _defaultHeight = ProvisionalHeight;   // title + action row + exactly one line of the editor
    private double _heightWithoutText;                   // the same without the line, measured
    private double _noteRoom;             // the height added for the messages under the editor
    private bool _geometryChosen;         // the user moved or resized it (or it opened from what they chose)
    private bool _gripDragging;
    private bool _userSizing;             // inside Windows' own size/move loop (edge or title-bar drag)
    private Point _gripStart;
    private PixelRect _resizeStart;       // the window when a resize began, and where it may grow to (device pixels)
    private PixelRect _resizeArea;
    private Size? _expectedSize;          // a size this code just set, so that SizeChanged is not read as the user's
    private bool _autoGrowSuspended;      // after Reset size: no auto-grow until the next edit
    private bool _autoGrowQueued;
    private int _sizing;                  // > 0 while this code changes the window's size or its limits
    private bool _closeForReal;

    /// <param name="bounds">What the user chose earlier in the session (place and size); null for a first open.</param>
    /// <param name="launcher">Where the launcher cube is, for the first open of the session.</param>
    /// <param name="textSize">The text size the user chose earlier in the session; null for the default.</param>
    public QuickChatFloatingComposerWindow(
        QuickChatDetachedComposerViewModel composer, Rect? bounds, FloatingComposerLauncher? launcher = null, double? textSize = null)
    {
        _composer = composer ?? throw new ArgumentNullException(nameof(composer));
        InitializeComponent();
        DataContext = composer;
        MinWidth = ExpandedMinWidth;
        _defaultTextSize = DraftTextBox.FontSize;
        if (textSize is { } chosen) ApplyTextSize(Math.Clamp(chosen, MinimumTextSize, MaximumTextSize));
        Notes.Visibility = Visibility.Collapsed;          // the default is measured without any message
        _defaultHeight = MeasureDefaultHeight();
        Notes.ClearValue(VisibilityProperty);
        MinHeight = _defaultHeight;
        _expandedSize = new Size(DefaultWidth, _defaultHeight);
        if (bounds is { } previous)
        {
            _geometryChosen = true;
            _expandedSize = new Size(Math.Max(previous.Width, ExpandedMinWidth), Math.Max(previous.Height, _defaultHeight));
            SetSize(_expandedSize.Width, _expandedSize.Height);
            Left = previous.Left;
            Top = previous.Top;
        }
        else
        {
            SetSize(DefaultWidth, _defaultHeight);
            var size = new Size(DefaultWidth, _defaultHeight);
            var place = launcher is { } cube
                ? FloatingComposerPlacement.FirstOpen(size, cube.Cube, cube.WorkArea, cube.Side)
                : FloatingComposerPlacement.Centered(size, SystemParameters.WorkArea);
            Left = place.Left;
            Top = place.Top;
        }

        _expectedSize = new Size(Width, Height);         // the first layout is not a resize by the user
        _composer.FocusRequested += OnFocusRequested;
        _composer.OwnImageRemovalFinished += OnOwnImageRemovalFinished;
        _composer.PropertyChanged += OnComposerPropertyChanged;
        SizeChanged += OnSizeChanged;
        Loaded += (_, _) =>
        {
            RefitDefaultHeight();
            QueueAutoGrow();
        };
        SourceInitialized += (_, _) =>
        {
            ApplyUsableArea();
            (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(WindowProc);
        };
        Loaded += (_, _) => FocusDraft();
        DataContextChanged += (_, _) => UpdateGripCursor();
        Loaded += (_, _) => UpdateGripCursor();
    }

    /// <summary>
    /// The first layout of the shown window is the real measurement: if the estimate made before it was
    /// off, the default (and, unless the user chose a size, the window) is corrected to it.
    /// </summary>
    private void RefitDefaultHeight()
    {
        if (!_composer.IsExpanded || DraftTextBox.ViewportHeight <= 0) return;
        _heightWithoutText = ActualHeight - DraftTextBox.ViewportHeight - Notes.ActualHeight;
        var measured = Math.Ceiling(_heightWithoutText + TextLineHeight);
        if (Math.Abs(measured - _defaultHeight) < 0.5) return;
        var wasDefault = Math.Abs(_expandedSize.Height - _defaultHeight) < 0.5;
        _defaultHeight = measured;
        var grow = wasDefault || _expandedSize.Height < measured;
        if (grow) _expandedSize = new Size(_expandedSize.Width, measured);
        _expectedSize = new Size(ActualWidth > 0 ? ActualWidth : Width, grow ? measured : ActualHeight);
        _sizing++;
        try
        {
            MinHeight = measured;                 // this can raise SizeChanged by itself: it is ours
            if (grow) SetSize(_expectedSize.Value.Width, measured);
            UpdateLayout();
        }
        finally
        {
            _sizing--;
        }
    }

    /// <summary>The compact default: 420 wide, tall enough for the title, the action row and one editor line.</summary>
    internal Size DefaultSize => new(DefaultWidth, _defaultHeight);

    /// <summary>The user placed or sized the window: it is remembered for the rest of the session.</summary>
    public bool GeometryChosen => _geometryChosen;

    /// <summary>
    /// Lays the window out before it is shown and measures what everything but the editor's text area takes;
    /// one line of the editor's font is added to that. Falls back to an estimate if no layout was possible.
    /// </summary>
    private double MeasureDefaultHeight()
    {
        _heightWithoutText = ProvisionalHeight - TextLineHeight;
        try
        {
            Width = DefaultWidth;
            Height = ProvisionalHeight;
            Measure(new Size(DefaultWidth, ProvisionalHeight));
            Arrange(new Rect(0, 0, DefaultWidth, ProvisionalHeight));
            UpdateLayout();
            var viewport = DraftTextBox.ViewportHeight;
            if (viewport <= 0) return ProvisionalHeight;
            _heightWithoutText = ProvisionalHeight - viewport;
            return Math.Ceiling(_heightWithoutText + TextLineHeight);
        }
        catch (InvalidOperationException)
        {
            return ProvisionalHeight;
        }
    }

    /// <summary>Tests keep their windows off screen; the application always keeps the window on screen.</summary>
    internal bool KeepOnScreen { get; set; } = true;

    /// <summary>The usable screen area, when something other than the screen the window is on is meant (tests).</summary>
    internal Rect? UsableAreaOverride { get; set; }

    /// <summary>Position and expanded size, for the next time the composer is taken out.</summary>
    public Rect Bounds => new(Left, Top, _expandedSize.Width, _expandedSize.Height);

    /// <summary>Closes the window without the Return behaviour (the composer is already closed).</summary>
    public void CloseForReal()
    {
        _closeForReal = true;
        _composer.FocusRequested -= OnFocusRequested;
        _composer.OwnImageRemovalFinished -= OnOwnImageRemovalFinished;
        _composer.PropertyChanged -= OnComposerPropertyChanged;
        Close();
    }

    /// <summary>Brings the window forward with the keyboard in the draft (after the panel stepped aside).</summary>
    internal void FocusComposer()
    {
        FocusDraft();
        // The panel is closing at the same moment and may hand the keyboard on once more: ask again if so.
        var retry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        retry.Tick += (_, _) =>
        {
            retry.Stop();
            if (IsVisible && !IsKeyboardFocusWithin) FocusDraft();
        };
        retry.Start();
    }

    private void Window_OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closeForReal || Dispatcher.HasShutdownStarted) return;
        // Alt+F4 or the system menu: keep the text by returning the composer instead of discarding it.
        e.Cancel = true;
        // After this close has been cancelled: returning closes the window for real.
        Dispatcher.BeginInvoke(() =>
        {
            if (_composer.ReturnCommand.CanExecute(null)) _composer.ReturnCommand.Execute(null);
        });
    }

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleShortcut(e.Key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
    }

    /// <summary>
    /// The window's own shortcuts. Ctrl+0 is the same Reset size as the menu's (the panel's Ctrl+0, panel zoom,
    /// is handled by the panel window and is not affected); it leaves the text size alone. Esc answers "Keep editing" while the discard question
    /// is up; otherwise each distinct press folds the composer or unfolds it, and a held key does nothing more.
    /// Esc never discards anything.
    /// </summary>
    internal bool HandleShortcut(Key key, ModifierKeys modifiers, bool isRepeat = false)
    {
        if ((key == Key.D0 || key == Key.NumPad0) && modifiers == ModifierKeys.Control)
        {
            ResetSize();
            return true;
        }

        if (key == Key.Escape && modifiers == ModifierKeys.None)
        {
            if (!isRepeat)
            {
                if (_composer.IsConfirmingDestination) _composer.CancelDestinationCommand.Execute(null);
                else if (_composer.IsConfirmingDiscard) _composer.KeepEditingCommand.Execute(null);
                else _composer.ToggleCollapsedCommand.Execute(null);
            }

            return true;
        }

        return false;
    }

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _composer.ToggleCollapsedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var (left, top) = (Left, Top);
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The button was released before the move began.
        }

        if (Math.Abs(Left - left) > 0.5 || Math.Abs(Top - top) > 0.5) _geometryChosen = true;
        KeepWithinArea();
    }

    private void DraftTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // While "Send to…" asks, Enter in the text under the question sends nothing.
        if (e.Key == Key.Enter && _composer.IsConfirmingDestination)
        {
            e.Handled = true;
            return;
        }

        var modifiers = ModifierKeysProvider();
        // Where images are not taken, a clipboard that also holds text pastes its text.
        if (e.Key == Key.V && modifiers == ModifierKeys.Control
            && ClipboardHasImage() && (_composer.TakesImages || !ClipboardHasText())
            && _composer.AttachClipboardImageCommand.CanExecute(null))
        {
            _composer.AttachClipboardImageCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter || (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) return;

        GroupedTextHistory.CloseGroup(DraftTextBox);
        e.Handled = true;
        // Enter sends the draft on screen. Ctrl+Enter sends every draft with content as one message, under
        // the same rule as the button: nothing happens unless two or more drafts have content.
        var command = (modifiers & ModifierKeys.Control) == ModifierKeys.Control
            ? (ICommand)_composer.SendAllCommand
            : _composer.SendActiveCommand;
        if (command.CanExecute(null)) command.Execute(null);
    }

    /// <summary>What the clipboard holds; tests answer for it instead of writing to it.</summary>
    internal Func<bool> ClipboardHasImage { get; set; } = ClipboardContainsImage;

    internal Func<bool> ClipboardHasText { get; set; } = ClipboardContainsText;

    private static bool ClipboardContainsImage()
    {
        try
        {
            return Clipboard.ContainsImage();
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    private static bool ClipboardContainsText()
    {
        try
        {
            return Clipboard.ContainsText();
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    private void OnFocusRequested(object? sender, EventArgs e) => FocusDraft();

    /// <summary>
    /// Back to the text as it was left: the caret and selection stay (the X may be gone by now). Only after
    /// a removal asked for here; one made in the panel's preview must not pull the keyboard from the panel.
    /// </summary>
    private void OnOwnImageRemovalFinished(object? sender, EventArgs e)
    {
        if (_composer.IsConfirmingDestination) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { if (IsVisible) DraftTextBox.Focus(); });
    }

    private void OnComposerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Each draft is its own text: switching must not undo into another draft's typing.
        if (e.PropertyName == nameof(QuickChatDetachedComposerViewModel.ActiveDraft))
        {
            GroupedTextHistory.Reset(DraftTextBox);
            QueueAutoGrow();                      // the size follows the draft now on screen
        }
        else if (e.PropertyName == nameof(QuickChatDetachedComposerViewModel.IsCollapsed))
            ApplyCollapsed(_composer.IsCollapsed);
        else if (e.PropertyName == nameof(QuickChatDetachedComposerViewModel.PendingDestination))
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, FitDestinationQuestion);
    }

    private void FocusDraft() => Dispatcher.BeginInvoke(
        System.Windows.Threading.DispatcherPriority.Input,
        () =>
        {
            if (!IsVisible || !_composer.IsExpanded) return;
            if (ShowActivated) Activate();
            DraftTextBox.Focus();
            Keyboard.Focus(DraftTextBox);
            DraftTextBox.CaretIndex = DraftTextBox.Text.Length;
        });

    // ---------------------------------------------------------------- size and place

    private void UpdateGripCursor() =>
        ResizeGrip.Cursor = FlowDirection == FlowDirection.RightToLeft ? Cursors.SizeNESW : Cursors.SizeNWSE;

    private async void MenuButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (Resources["FloatingComposerMenu"] is not ContextMenu menu || sender is not FrameworkElement origin) return;
        await FillSendToAsync(menu);
        if (IsVisible) AnchoredMenu.Open(menu, origin);
    }

    /// <summary>The destinations "Send to…" offers for the draft on screen, as they are now.</summary>
    internal async Task FillSendToAsync(ContextMenu menu)
    {
        var sendTo = menu.Items.OfType<MenuItem>().First(item => Equals(item.Tag, "SendTo"));
        sendTo.Items.Clear();
        sendTo.Visibility = _composer.OffersSendTo ? Visibility.Visible : Visibility.Collapsed;
        sendTo.IsEnabled = _composer.CanSendTo;
        if (!_composer.CanSendTo) return;

        foreach (var destination in await _composer.LoadDestinationsAsync())
            sendTo.Items.Add(DestinationItem(destination.Title, destination));
        if (sendTo.Items.Count == 0)
        {
            var none = DestinationItem(FloatingTools.App.Notes.NotesTextSource.Instance.Text.FloatingNoOtherChats, null);
            none.IsEnabled = false;
            sendTo.Items.Add(none);
        }
    }

    private MenuItem DestinationItem(string title, ComposerDestination? destination)
    {
        // A TextBlock header: a chat title's underscore is text, not an access key.
        var item = new MenuItem
        {
            Header = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 },
            Command = destination is null ? null : _composer.ChooseDestinationCommand,
            CommandParameter = destination,
        };
        item.SetResourceReference(StyleProperty, "FloatingToolsSharedMenuItemStyle");
        System.Windows.Automation.AutomationProperties.SetName(item, title);
        return item;
    }

    private double? _heightBeforeQuestion;

    /// <summary>The window grows enough for the question and gives the room back once it is answered.</summary>
    private void FitDestinationQuestion()
    {
        if (!_composer.IsExpanded)
        {
            _heightBeforeQuestion = null;       // folding sets its own size
            return;
        }

        if (!_composer.IsConfirmingDestination)
        {
            QueueNotesFit();                    // a message may have come or gone while the question was up
            if (_heightBeforeQuestion is not { } height) return;
            _heightBeforeQuestion = null;
            SetSize(ActualWidth, height);
            UpdateLayout();
            KeepWithinArea();
            QueueAutoGrow();
            return;
        }

        UpdateLayout();
        DestinationContent.Measure(new Size(DestinationContent.ActualWidth, double.PositiveInfinity));
        var missing = Math.Ceiling(DestinationContent.DesiredSize.Height
            + DestinationConfirmation.Padding.Top + DestinationConfirmation.Padding.Bottom - DestinationConfirmation.ActualHeight);
        DestinationContent.InvalidateMeasure();
        if (missing > 0)
        {
            _heightBeforeQuestion ??= ActualHeight;
            SetSize(ActualWidth, Math.Min(ActualHeight + missing, UsableArea().Height));
            UpdateLayout();
            KeepWithinArea();
        }

        (ConfirmDestinationButton.IsEnabled ? ConfirmDestinationButton : CancelDestinationButton).Focus();
    }

    private void RemoveImagesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!_composer.CanRemoveImages || _composer.ActiveDraft is not { } draft || sender is not FrameworkElement origin) return;
        if (draft.AttachmentCount == 1) _composer.RemoveImageCommand.Execute(draft.Attachments[0]);
        // Anchored to the whole group, which stays revealed while the menu is open.
        else AnchoredMenu.Open(RemoveImagesMenu(draft), AttachmentGroup);
    }

    /// <summary>Each image of the draft, with its picture, and all of them.</summary>
    internal ContextMenu RemoveImagesMenu(QuickChatDraftViewModel draft)
    {
        var words = FloatingTools.App.Notes.NotesTextSource.Instance.Text;
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        menu.SetResourceReference(StyleProperty, "FloatingToolsSharedContextMenuStyle");
        for (var index = 0; index < draft.Attachments.Count; index++)
        {
            var title = string.Format(words.FloatingRemoveImageNumber, index + 1);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            if (Thumbnail(draft.Attachments[index].RuntimePath) is { } picture)
                header.Children.Add(new Image { Source = picture, Width = 32, Height = 24, Margin = new Thickness(0, 0, 8, 0) });
            header.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            menu.Items.Add(MenuEntry(header, title, _composer.RemoveImageCommand, draft.Attachments[index]));
        }

        menu.Items.Add(MenuEntry(words.FloatingRemoveAllImages, words.FloatingRemoveAllImages, _composer.RemoveAllImagesCommand, null));
        return menu;
    }

    private static MenuItem MenuEntry(object header, string name, ICommand command, object? parameter)
    {
        var item = new MenuItem { Header = header, Command = command, CommandParameter = parameter };
        item.SetResourceReference(StyleProperty, "FloatingToolsSharedMenuItemStyle");
        System.Windows.Automation.AutomationProperties.SetName(item, name);
        return item;
    }

    /// <summary>Read at once and let go, so that removing the image can delete its file.</summary>
    private static System.Windows.Media.ImageSource? Thumbnail(string path)
    {
        if (!System.IO.File.Exists(path)) return null;
        try
        {
            var picture = new System.Windows.Media.Imaging.BitmapImage();
            picture.BeginInit();
            picture.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            picture.DecodePixelHeight = 48;
            picture.UriSource = new Uri(path, UriKind.Absolute);
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
            or NotSupportedException or System.IO.FileFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// After the images are gone the keyboard goes to Cancel, never to Send: the Enter that removed them,
    /// still held, must not send.
    /// </summary>
    private void RemoveDestinationImagesButton_OnClick(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (_composer.IsConfirmingDestination) CancelDestinationButton.Focus();
        });

    private void ResetSizeMenuItem_OnClick(object sender, RoutedEventArgs e) => ResetSize();

    private Rect UsableArea() => UsableAreaOverride ?? FloatingComposerPlacement.UsableArea(this);

    /// <summary>Sets the window size from code; the resulting SizeChanged is not the user's doing.</summary>
    private void SetSize(double width, double height)
    {
        _expectedSize = new Size(width, height);
        _sizing++;
        try
        {
            Width = width;
            Height = height;
        }
        finally
        {
            _sizing--;
        }
    }

    private void ApplyUsableArea()
    {
        var area = UsableArea();
        if (_composer.IsExpanded)
        {
            _sizing++;
            try
            {
                MaxWidth = area.Width;
                MaxHeight = area.Height;
            }
            finally
            {
                _sizing--;
            }
        }

        KeepWithinArea();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // A Window raises SizeChanged synchronously while its size, minimum or maximum is being set, so what
        // this code does itself is recognised by being inside it (and, for layout that follows, by its size).
        if (_sizing > 0 || !_composer.IsExpanded) return;
        if (_expectedSize is { } expected
            && Math.Abs(e.NewSize.Width - expected.Width) < 1.5 && Math.Abs(e.NewSize.Height - expected.Height) < 1.5)
        {
            _expectedSize = null;                 // ours (folding, reset, auto-grow, clamping)
            return;
        }

        // The user dragged an edge: that is the size they chose, and it stands until the next edit.
        _autoGrowSuspended = true;
        _geometryChosen = true;
        _expandedSize = new Size(
            e.WidthChanged ? e.NewSize.Width : _expandedSize.Width,
            e.HeightChanged ? e.NewSize.Height - _noteRoom : _expandedSize.Height);
        // Never inside Windows' own loop: it would put its rectangle back at the next mouse move and the window
        // would jump between the two. WM_SIZING limits the drag instead (WindowProc).
        if (!_userSizing) KeepWithinArea();
    }

    // The grip is dragged with the mouse captured, from absolute screen positions: the size is the size at the
    // start plus how far the pointer has moved since, never a sum of increments, so it cannot drift or compete
    // with layout. Each movement is one native change of place and size together: set one after the other, the
    // edge that must stay still (the right one in Hebrew) jumps out and back at every step. Automatic growth
    // stays off from the first movement until the next edit.

    private void ResizeGrip_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_composer.IsExpanded) return;
        BeginGripDrag(CursorInDips());
        ResizeGrip.CaptureMouse();
        e.Handled = true;
    }

    private void ResizeGrip_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_gripDragging && e.LeftButton == MouseButtonState.Pressed) UpdateGripDrag(CursorInDips());
    }

    private void ResizeGrip_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_gripDragging) return;
        EndGripDrag();
        ResizeGrip.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void ResizeGrip_OnLostMouseCapture(object sender, MouseEventArgs e) => EndGripDrag();

    private double DeviceScale =>
        PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 is { } scale and > 0 ? scale : 1;

    private Point CursorInDips()
    {
        var cursor = _placement.GetCursorPosition();
        var scale = DeviceScale;
        return new Point(cursor.X / scale, cursor.Y / scale);
    }

    private bool IsKeptInArea => KeepOnScreen || UsableAreaOverride is not null;

    /// <summary>Remembers the window's place and how far each edge may go, for the resize that is starting.</summary>
    private void RememberResizeStart()
    {
        _resizeStart = _placement.GetWindowBounds(new WindowInteropHelper(this).Handle);
        if (!IsKeptInArea)
        {
            _resizeArea = new PixelRect(int.MinValue / 2, int.MinValue / 2, int.MaxValue / 2, int.MaxValue / 2);
            return;
        }

        var area = UsableArea();
        var scale = DeviceScale;
        // An edge already past the area (never by this code) may stay where it is, not go further.
        _resizeArea = new PixelRect(
            Math.Min(_resizeStart.Left, (int)Math.Ceiling(area.Left * scale)),
            Math.Min(_resizeStart.Top, (int)Math.Ceiling(area.Top * scale)),
            Math.Max(_resizeStart.Right, (int)Math.Floor(area.Right * scale)),
            Math.Max(_resizeStart.Bottom, (int)Math.Floor(area.Bottom * scale)));
    }

    internal void BeginGripDrag(Point cursor)
    {
        if (new WindowInteropHelper(this).Handle == IntPtr.Zero) return;
        RememberResizeStart();
        _gripDragging = true;
        _gripStart = cursor;
        _autoGrowSuspended = true;
        _geometryChosen = true;
    }

    /// <summary>
    /// One diagonal drag changes width and height together. The grip is at the end corner, so in Hebrew
    /// (mirrored) it is at the bottom-left: dragging it outward moves the left edge, the right edge stays.
    /// The minimum size and the screen's usable area limit the result; the automatic growth limit does not.
    /// </summary>
    internal void UpdateGripDrag(Point cursor)
    {
        if (!_gripDragging || !_composer.IsExpanded) return;
        var scale = DeviceScale;
        var rightToLeft = FlowDirection == FlowDirection.RightToLeft;
        var outward = rightToLeft ? _gripStart.X - cursor.X : cursor.X - _gripStart.X;
        var room = rightToLeft ? _resizeStart.Right - _resizeArea.Left : _resizeArea.Right - _resizeStart.Left;
        var width = Limit(_resizeStart.Width + outward * scale, MinWidth * scale, Math.Min(MaxWidth * scale, room));
        var height = Limit(_resizeStart.Height + (cursor.Y - _gripStart.Y) * scale, MinHeight * scale,
            Math.Min(MaxHeight * scale, _resizeArea.Bottom - _resizeStart.Top));
        var left = rightToLeft ? _resizeStart.Right - width : _resizeStart.Left;
        PlaceInOneStep(new PixelRect(left, _resizeStart.Top, left + width, _resizeStart.Top + height));

        static int Limit(double wanted, double minimum, double maximum) =>
            (int)Math.Max(Math.Ceiling(minimum), Math.Min(Math.Round(wanted), Math.Floor(maximum)));
    }

    /// <summary>Applies place and size as one native change; it becomes the size the user chose.</summary>
    private void PlaceInOneStep(PixelRect bounds)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (_placement.GetWindowBounds(handle) == bounds) return;
        var scale = DeviceScale;
        _expectedSize = new Size(bounds.Width / scale, bounds.Height / scale);
        _expandedSize = new Size(bounds.Width / scale, bounds.Height / scale - _noteRoom);
        _sizing++;
        try
        {
            _placement.PlaceWindow(handle, bounds);
        }
        finally
        {
            _sizing--;
        }
    }

    internal void EndGripDrag()
    {
        if (!_gripDragging) return;
        _gripDragging = false;
        KeepWithinArea();
        QueueNotesFit();
        if (!_autoGrowSuspended) QueueAutoGrow();       // an edit during the drag is honoured once, after it
    }

    /// <summary>
    /// Back to the default size at once; the position stays where it still fits. Automatic
    /// growth waits for the next edit, so the reset is visible even for a long draft.
    /// </summary>
    internal void ResetSize()
    {
        var area = UsableArea();
        var size = new Size(Math.Min(DefaultWidth, area.Width), Math.Min(_defaultHeight, area.Height));
        _expandedSize = size;
        _autoGrowSuspended = true;
        if (!_composer.IsExpanded) return;        // folded: the next unfold uses the default size

        SetSize(size.Width, Math.Min(size.Height + _noteRoom, area.Height));
        UpdateLayout();
        KeepWithinArea();
    }

    /// <summary>Folds to the slim bar or unfolds to the size the user chose; that size is never lost.</summary>
    private void ApplyCollapsed(bool collapsed)
    {
        _sizing++;
        try
        {
            ApplyCollapsedCore(collapsed);
        }
        finally
        {
            _sizing--;
        }

        KeepWithinArea();
    }

    private void ApplyCollapsedCore(bool collapsed)
    {
        if (collapsed)
        {
            // The editor is hidden: keep the keyboard in the window, so Esc can unfold it.
            if (IsKeyboardFocusWithin) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { if (_composer.IsCollapsed) Focus(); });
            var width = ActualWidth > 0 ? ActualWidth : Width;
            MinHeight = SlimHeight;
            MaxHeight = SlimHeight;
            MinWidth = width;
            MaxWidth = width;
            SetSize(width, SlimHeight);
        }
        else
        {
            var area = UsableArea();
            MinWidth = ExpandedMinWidth;
            MinHeight = _defaultHeight + _noteRoom;
            MaxWidth = area.Width;
            MaxHeight = area.Height;
            SetSize(Math.Min(_expandedSize.Width, area.Width), Math.Min(_expandedSize.Height + _noteRoom, area.Height));
            QueueNotesFit();
            QueueAutoGrow();
        }
    }

    // ---------------------------------------------------------------- growing with the draft

    private void DraftTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        _autoGrowSuspended = false;               // the next edit resumes it
        QueueAutoGrow();
    }

    private const int WmSizing = 0x0214;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    /// <summary>
    /// Dragging an edge or the title bar runs Windows' own size/move loop. Automatic growth stays out of
    /// it from the first moment, so the drag and the growth never compete; a pending growth then runs once.
    /// </summary>
    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmEnterSizeMove)
        {
            RememberResizeStart();
            _userSizing = true;
        }
        else if (message == WmSizing && _userSizing && _composer.IsExpanded)
        {
            // The edge being dragged stops at the usable area; the others stay where they were.
            var wanted = Marshal.PtrToStructure<PixelRect>(lParam);
            var limited = new PixelRect(
                Math.Max(wanted.Left, _resizeArea.Left), Math.Max(wanted.Top, _resizeArea.Top),
                Math.Min(wanted.Right, _resizeArea.Right), Math.Min(wanted.Bottom, _resizeArea.Bottom));
            if (limited == wanted) return IntPtr.Zero;
            Marshal.StructureToPtr(limited, lParam, fDeleteOld: false);
            handled = true;
            return new IntPtr(1);
        }
        else if (message == WmExitSizeMove)
        {
            _userSizing = false;
            KeepWithinArea();
            QueueNotesFit();
            if (!_autoGrowSuspended) QueueAutoGrow();
        }

        return IntPtr.Zero;
    }

    private void DraftTextBox_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // A different width wraps the text differently.
        if (e.WidthChanged && !_autoGrowSuspended) QueueAutoGrow();
    }

    private void Notes_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged) QueueNotesFit();
    }

    private void QueueNotesFit() =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, FitNotes);

    /// <summary>
    /// A message under the editor ("Controller takes text only…", a refused send) gets its own room: the
    /// window grows by its height and gives it back when it goes, so the editor is never squeezed. This is
    /// not the text growing, so it also happens after Reset size or a resize by hand.
    /// </summary>
    private void FitNotes()
    {
        // While "Send to…" asks, the question covers this place and sizes the window itself.
        if (!IsLoaded || !_composer.IsExpanded || _composer.IsConfirmingDestination || _gripDragging || _userSizing) return;
        UpdateLayout();
        var room = Notes.ActualHeight;
        var change = room - _noteRoom;
        if (Math.Abs(change) < 0.5) return;

        _noteRoom = room;
        var height = Math.Min(Math.Max(ActualHeight + change, _defaultHeight + room), UsableArea().Height);
        _sizing++;
        try
        {
            MinHeight = _defaultHeight + room;
            SetSize(ActualWidth, height);
            UpdateLayout();
        }
        finally
        {
            _sizing--;
        }

        KeepWithinArea();
        QueueAutoGrow();
    }

    private void QueueAutoGrow()
    {
        if (_autoGrowQueued) return;
        _autoGrowQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            _autoGrowQueued = false;
            AutoGrow();
        });
    }

    /// <summary>
    /// Makes the window as tall as the open draft needs, never below the size the user chose and, for the
    /// automatic part, never above <see cref="AutoGrowLimit"/> or the usable height. Past that the editor
    /// scrolls. A taller size the user chose by hand is kept as it is.
    /// </summary>
    internal void AutoGrow()
    {
        if (!IsLoaded || !_composer.IsExpanded || _composer.IsConfirmingDestination
            || _autoGrowSuspended || _gripDragging || _userSizing) return;
        DraftTextBox.UpdateLayout();
        var missing = DraftTextBox.ExtentHeight - DraftTextBox.ViewportHeight;   // > 0: the text does not fit
        // A fraction of a pixel over still makes the editor show a scroll bar: grow by whole pixels.
        if (missing > 0.01) missing = Math.Ceiling(missing);
        var area = UsableArea();
        var cap = Math.Min(AutoGrowLimit, area.Height);
        var wanted = Math.Min(ActualHeight + missing, cap);
        // (The minimum is one line, which a larger text size can raise above the size the user chose.)
        var height = Math.Max(Math.Min(Math.Max(_expandedSize.Height + _noteRoom, MinHeight), area.Height), wanted);
        if (Math.Abs(height - ActualHeight) < 0.5) return;

        SetSize(ActualWidth, height);
        UpdateLayout();
        KeepWithinArea();
    }

    /// <summary>Folding, unfolding, resizing and moving must not leave the window off the usable screen.</summary>
    internal void KeepWithinArea()
    {
        if (!IsKeptInArea) return;
        var area = UsableArea();
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        var fitted = FloatingComposerPlacement.Clamp(
            new Rect(Left, Top, width, height), area, new Size(MinWidth, MinHeight));
        if (Math.Abs(fitted.Left - Left) > 0.01) Left = fitted.Left;
        if (Math.Abs(fitted.Top - Top) > 0.01) Top = fitted.Top;
        if (_composer.IsExpanded && (Math.Abs(fitted.Width - width) > 0.5 || Math.Abs(fitted.Height - height) > 0.5))
        {
            SetSize(fitted.Width, fitted.Height);
            _expandedSize = new Size(Math.Min(_expandedSize.Width, fitted.Width), Math.Min(_expandedSize.Height, fitted.Height));
        }
    }
}
