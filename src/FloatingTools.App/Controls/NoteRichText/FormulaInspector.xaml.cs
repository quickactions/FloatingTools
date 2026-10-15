using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>Where an open Inspector's formula is relative to the visible page.</summary>
internal enum FormulaOffscreen { None, Above, Below }

/// <summary>
/// The Formula Inspector: one small piece of Notes paper, anchored next to the formula it
/// edits, holding that formula's source (what the user typed, else its LaTeX). The formula
/// stays rendered in the document and the document is never changed until a commit.
///
/// It lives in the window's adorner layer over its host (the Notes page viewport, or a
/// standalone editor): the same window and focus scope as the page, so keyboard input,
/// Alt+Tab focus restore, DPI and docking need nothing special, while the FlowDocument and
/// the page's scrolling never see it. There is one per host: opening another formula
/// resolves the current one first (a valid draft commits, a draft that is not understood
/// is cancelled) and never refuses.
///
/// Enter commits a valid draft and closes; Esc cancels and closes. A press elsewhere commits
/// a valid draft. A draft that is not understood is marked and kept through the first
/// stray press inside the page; the next press elsewhere (or one outside the page) cancels.
/// "Convert to text" turns the formula into the draft as ordinary prose.
///
/// The Inspector belongs to its formula: while any of the formula is visible it stays next to
/// it; when the page scrolls the formula out of view it hides (the draft and the keyboard
/// stay) and a small chip at that edge leads back. Typing reveals the formula first.
/// </summary>
public sealed partial class FormulaInspector : UserControl
{
    private const double EdgeMargin = 6;
    private const double AnchorGap = 4;

    /// <summary>Widths an edit can have: it starts at the step its source needs and only grows.</summary>
    internal static readonly double[] WidthSteps = [168, 200, 232];

    private static readonly ConditionalWeakTable<UIElement, FormulaInspector> Inspectors = new();

    private readonly UIElement _host;
    private InspectorAdorner? _adorner;
    private Window? _window;
    private NoteRichTextEditor? _editor;
    private InlineFormulaElement? _formula;
    private bool _parked;
    private bool _settingText;
    private int _step;
    private (string Draft, bool Invalid)? _validity;
    private HwndSource? _hookedSource;
    private double? _pendingSourceOffset;

    private FormulaInspector(UIElement host)
    {
        _host = host;
        InitializeComponent();
        SourceField.TextChanged += OnSourceFieldTextChanged;
        SourceField.GotKeyboardFocus += (_, _) => _parked = false;
        // The line has its final width only once the Inspector is placed: show the caret then.
        SourceField.SizeChanged += (_, _) => KeepCaretVisible();
        SourceField.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => _pendingSourceOffset = null));
        PreviewKeyDown += OnInspectorPreviewKeyDown;
        PreviewTextInput += (_, _) => RevealIfHidden();
        TextCompositionManager.AddPreviewTextInputStartHandler(this, (_, _) => RevealIfHidden());
        PreviewMouseWheel += ForwardWheel;
    }

    /// <summary>The host's Inspector (created on first use).</summary>
    internal static FormulaInspector For(UIElement host) => Inspectors.GetValue(host, key => new FormulaInspector(key));

    internal static FormulaInspector? Existing(UIElement host) => Inspectors.TryGetValue(host, out var inspector) ? inspector : null;

    /// <summary>True when <paramref name="element"/> is (inside) a Formula Inspector or its return chip.</summary>
    internal static bool Contains(DependencyObject? element) =>
        Within(element, current => current is FormulaInspector or FormulaReturnChip);

    // Rich text reports Runs and Paragraphs (content elements) as sources: walk through them too.
    private static bool Within(DependencyObject? element, Func<DependencyObject, bool> match)
    {
        for (var current = element; current is not null; current = current switch
             {
                 Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current),
                 ContentElement content => ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content),
                 _ => LogicalTreeHelper.GetParent(current),
             })
        {
            if (match(current)) return true;
        }

        return false;
    }

    internal UIElement Host => _host;
    internal NoteRichTextEditor? Editor => _editor;
    internal InlineFormulaElement? Formula => _formula;
    internal TextBox Field => SourceField;
    internal TextBlock Status => StatusText;
    internal Button ConvertButton => ConvertToTextButton;

    /// <summary>The source line's scroller and its thin horizontal bar (once the field is templated).</summary>
    internal ScrollViewer? SourceLine => SourceField.Template?.FindName("PART_ContentHost", SourceField) as ScrollViewer;
    internal ScrollBar? SourceScrollBar => SourceLine?.Template?.FindName("PART_HorizontalScrollBar", SourceLine) as ScrollBar;
    internal FormulaReturnChip? Chip => _adorner?.Chip;
    public bool IsOpen => _formula is not null;
    public bool IsInvalid { get; private set; }

    /// <summary>Where the formula is while the Inspector is open; not None means the Inspector is hidden.</summary>
    internal FormulaOffscreen Offscreen { get; private set; }

    /// <summary>The width step of this edit (the Inspector is narrower only in a narrow page).</summary>
    internal double StepWidth => WidthSteps[_step];

    /// <summary>Where the Inspector sits, in host coordinates (tests and placement checks).</summary>
    internal Rect Placement => _adorner is { } adorner ? new Rect(adorner.Offset, RenderSize) : Rect.Empty;

    /// <summary>Changes whenever a session ends: a press sequence knows the layout under it may have moved.</summary>
    internal long Version { get; private set; }

    /// <summary>A session ended; true when the keyboard went back to the formula's editor.</summary>
    internal event EventHandler<bool>? Closed;

    // ------------------------------------------------------------------ sessions

    internal void Open(NoteRichTextEditor editor, InlineFormulaElement formula)
    {
        if (ReferenceEquals(formula, _formula))
        {
            FocusField(caretToEnd: false);
            return;
        }

        // One formula at a time, and never trapped: the open one is resolved, not kept.
        if (IsOpen) HandOver();
        if (!IsInDocument(editor, formula))
        {
            if (_adorner is not null) Close(refocus: false);
            return;
        }

        _editor = editor;
        _formula = formula;
        _parked = false;
        Offscreen = FormulaOffscreen.None;
        formula.IsActive = true;
        Configure(formula, editor);
        Attach();
        UpdatePlacement();
        FocusField(caretToEnd: true);
    }

    /// <summary>Enter: a valid draft is applied and closes; one not understood stays open, marked.</summary>
    internal bool Commit(bool refocus)
    {
        if (_editor is not { } editor || _formula is not { } formula) return true;
        var commit = editor.EvaluateFormulaSource(formula, SourceField.Text);
        if (commit is InlineFormulaCommit.Invalid)
        {
            MarkInvalid(true);
            return false;
        }

        End(refocus);
        editor.ApplyFormulaSource(formula, commit, refocus);
        Close(refocus);
        return true;
    }

    /// <summary>Esc: the formula stays exactly as it was; nothing is recorded.</summary>
    internal void Cancel(bool refocus)
    {
        if (_editor is not { } editor || _formula is not { } formula) return;
        End(refocus);
        if (refocus) editor.ReturnFromFormula(formula);
        Close(refocus);
    }

    /// <summary>
    /// The formula becomes the draft, as ordinary text (understood or not, LaTeX without its
    /// delimiters), in one undo step; the caret follows it. Nothing marks that text: typing a
    /// Space after it may turn it into a formula again, as for any typed word.
    /// </summary>
    internal void ConvertToText()
    {
        if (_editor is not { } editor || _formula is not { } formula) return;
        var text = SourceField.Text.Trim();
        if (text.Length == 0) return;
        End(refocus: true);
        editor.ConvertToText(formula, text);
        Close(refocus: true);
    }

    /// <summary>A rebuild or unload of the formula's editor: the draft is dropped, the saved text is untouched.</summary>
    internal void Abandon(NoteRichTextEditor editor)
    {
        if (ReferenceEquals(_editor, editor)) Cancel(refocus: false);
    }

    // Opening another formula: a valid draft commits, one that is not understood is cancelled;
    // the Inspector itself stays, for the next formula.
    private void HandOver()
    {
        var (editor, formula) = (_editor!, _formula!);
        var commit = editor.EvaluateFormulaSource(formula, SourceField.Text);
        End(refocus: false, keepOpen: true);
        if (commit is not InlineFormulaCommit.Invalid) editor.ApplyFormulaSource(formula, commit, refocus: false);
    }

    private void End(bool refocus, bool keepOpen = false)
    {
        var editor = _editor;
        if (_formula is { } formula) formula.IsActive = false;
        _editor = null;
        _formula = null;
        _parked = false;
        Offscreen = FormulaOffscreen.None;
        MarkInvalid(false);
        Version++;
        // The editor takes the keyboard while the field is still in the tree, so focus never
        // falls through to the window (and nothing asks the page to scroll).
        if (!keepOpen && refocus) editor?.TakeKeyboardBackFromInspector();
    }

    // Only after the document holds the result: listeners may rebuild blocks.
    private void Close(bool refocus)
    {
        Detach();
        Closed?.Invoke(this, refocus);
    }

    private static bool IsInDocument(NoteRichTextEditor editor, InlineFormulaElement formula) =>
        formula.Parent is InlineUIContainer container && container.ContentStart.IsInSameDocument(editor.Document.ContentStart);

    // ------------------------------------------------------------------ content

    private void Configure(InlineFormulaElement formula, NoteRichTextEditor editor)
    {
        var span = formula.Span;
        var latex = span.Kind == MathInputKind.Latex;
        // LaTeX reads left to right in a code face; shorthand is prose, Hebrew right to left.
        SourceField.FontFamily = latex
            ? TryFindResource("FloatingToolsFontFamilyCode") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas")
            : editor.FontFamily;
        SourceField.FontSize = latex ? editor.FormulaFontSize * 0.9 : editor.FormulaFontSize;
        SourceField.FlowDirection = !latex && span.EditableSource.Any(MathVocabulary.IsHebrewLetter)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        _settingText = true;
        SourceField.Text = span.EditableSource;
        _settingText = false;
        // The field's own (grouped) undo starts with this formula, never with the previous draft.
        GroupedTextHistory.Reset(SourceField);
        StatusText.Text = latex
            ? "This LaTeX can't be rendered. Esc keeps the formula as it was."
            : "Not understood. Esc keeps the formula as it was.";
        _validity = null;
        _step = StepFor(RequiredWidth());
        ConvertToTextButton.IsEnabled = SourceField.Text.Trim().Length > 0;
        MarkInvalid(false);
    }

    private void MarkInvalid(bool invalid)
    {
        IsInvalid = invalid;
        StatusText.Visibility = invalid ? Visibility.Visible : Visibility.Collapsed;
        if (invalid)
        {
            SourceField.BorderBrush = (Brush)Resources["FormulaInspectorWarning"];
            SourceField.BorderThickness = new Thickness(0, 0, 0, 1.5);
        }
        else
        {
            SourceField.ClearValue(Control.BorderBrushProperty);
            SourceField.ClearValue(Control.BorderThicknessProperty);
        }
    }

    /// <summary>Whether the current draft would be refused (cached per draft: layout asks often).</summary>
    private bool IsDraftInvalid()
    {
        if (_editor is not { } editor || _formula is not { } formula) return false;
        var draft = SourceField.Text;
        if (_validity is { } known && known.Draft == draft) return known.Invalid;
        var invalid = editor.EvaluateFormulaSource(formula, draft) is InlineFormulaCommit.Invalid;
        _validity = (draft, invalid);
        return invalid;
    }

    private void OnSourceFieldTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingText || !IsOpen) return;
        ConvertToTextButton.IsEnabled = SourceField.Text.Trim().Length > 0;
        // Once marked, the mark follows the draft: it clears as soon as the draft is understood.
        if (IsInvalid && !IsDraftInvalid()) MarkInvalid(false);
        // Grow-only: the next step when the source no longer fits, never smaller during an edit.
        _step = Math.Max(_step, StepFor(RequiredWidth()));
        UpdatePlacement();
    }

    private void OnInspectorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsOpen) return;
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            // Hidden or not: the formula stays as it was, and the page does not move.
            e.Handled = true;
            Cancel(refocus: true);
            return;
        }

        if (e.Key == Key.Enter && modifiers is ModifierKeys.None or ModifierKeys.Shift && ReferenceEquals(e.OriginalSource, SourceField))
        {
            e.Handled = true;
            Commit(refocus: true);
            return;
        }

        // Any other key edits (or moves in) a draft the user cannot see: show it first.
        if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin or Key.System or Key.CapsLock or Key.NumLock or Key.Scroll))
            RevealIfHidden();
    }

    private void ConvertToTextButton_OnClick(object sender, RoutedEventArgs e) => ConvertToText();

    // A press on the paper around the field keeps the caret in the field.
    private void InspectorSurface_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, SourceField) || SourceField.IsAncestorOf(e.OriginalSource as DependencyObject ?? this)) return;
        e.Handled = true;
        FocusField(caretToEnd: false);
    }

    private void FocusField(bool caretToEnd)
    {
        void Apply()
        {
            if (!IsOpen) return;
            SourceField.Focus();
            if (caretToEnd) SourceField.Select(SourceField.Text.Length, 0);
        }

        Apply();
        // A field that has just joined the adorner layer may not take focus until it is laid out.
        if (!SourceField.IsKeyboardFocused) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Apply);
        // Once laid out, the line shows its caret (the end of a long source, on either side for RTL).
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, KeepCaretVisible);
    }

    /// <summary>Scrolls the single-line field sideways so its caret is inside it.</summary>
    internal void KeepCaretVisible()
    {
        if (!IsOpen || SourceField.Template?.FindName("PART_ContentHost", SourceField) is not ScrollViewer line
            || line.ViewportWidth <= 0) return;
        // In the field's own box (its text has a small inner margin past the line's viewport).
        var caret = SourceField.GetRectFromCharacterIndex(SourceField.CaretIndex);
        if (caret.IsEmpty) return;
        var width = SourceField.ActualWidth;
        if (caret.X < 1) line.ScrollToHorizontalOffset(line.HorizontalOffset + caret.X - 3);
        else if (caret.X > width - 1) line.ScrollToHorizontalOffset(line.HorizontalOffset + caret.X - width + 3);
    }

    // ------------------------------------------------------------------ hosting

    private void Attach()
    {
        if (_adorner is null && AdornerLayer.GetAdornerLayer(_host) is { } layer)
        {
            _adorner = new InspectorAdorner(_host, this, new FormulaReturnChip(this));
            layer.Add(_adorner);
            _host.LayoutUpdated += OnHostLayoutUpdated;
            _host.IsVisibleChanged += OnHostIsVisibleChanged;
        }

        var window = Window.GetWindow(_host);
        if (!ReferenceEquals(window, _window))
        {
            _window?.RemoveHandler(PreviewMouseDownEvent, (MouseButtonEventHandler)OnWindowPreviewMouseDown);
            _window = window;
            _window?.AddHandler(PreviewMouseDownEvent, (MouseButtonEventHandler)OnWindowPreviewMouseDown, true);
        }

        // WPF has no routed event for WM_MOUSEHWHEEL (tilt wheels, two-finger horizontal
        // touchpad scrolling): it reaches the window and stops there unless something listens.
        var source = PresentationSource.FromVisual(_host) as HwndSource;
        if (!ReferenceEquals(source, _hookedSource))
        {
            _hookedSource?.RemoveHook(OnWindowMessage);
            _hookedSource = source;
            _hookedSource?.AddHook(OnWindowMessage);
        }
    }

    private void Detach()
    {
        _window?.RemoveHandler(PreviewMouseDownEvent, (MouseButtonEventHandler)OnWindowPreviewMouseDown);
        _window = null;
        _hookedSource?.RemoveHook(OnWindowMessage);
        _hookedSource = null;
        if (_adorner is { } adorner)
        {
            _host.LayoutUpdated -= OnHostLayoutUpdated;
            _host.IsVisibleChanged -= OnHostIsVisibleChanged;
            AdornerLayer.GetAdornerLayer(_host)?.Remove(adorner);
            adorner.Release();
            _adorner = null;
        }
    }

    private void OnHostIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // A hidden page (another tool, a dock move) hides the Inspector with it; the draft stays.
        if (_adorner is { } adorner) adorner.Visibility = _host.IsVisible ? Visibility.Visible : Visibility.Hidden;
        if (_host.IsVisible) UpdatePlacement();
    }

    private void OnHostLayoutUpdated(object? sender, EventArgs e) => UpdatePlacement();

    /// <summary>
    /// Next to its formula, below when it fits in the visible page, else above; hidden (with
    /// the chip at that edge) while none of the formula is visible. It never scrolls the page.
    /// Start edges line up in the formula's reading direction.
    /// </summary>
    internal void UpdatePlacement()
    {
        if (_adorner is not { } adorner || _formula is not { } formula || _editor is not { } editor) return;
        if (!IsInDocument(editor, formula))
        {
            // The formula left the document (deleted, undone): nothing to apply a draft to.
            Dispatcher.BeginInvoke(DispatcherPriority.Send, () => { if (ReferenceEquals(_formula, formula)) Cancel(refocus: false); });
            return;
        }

        if (!_host.IsAncestorOf(formula) || formula.RenderSize.Width <= 0
            || TryAnchor(formula) is not { } anchor)
        {
            adorner.Hide(); // between layout hosts for a moment
            return;
        }

        var view = Viewport();
        var width = Math.Max(0, Math.Min(StepWidth, view.Width - 2 * EdgeMargin));
        if (!adorner.SetWidth(width)) return; // re-measured; placed on the next layout pass
        var paragraphDirection = (formula.Parent as InlineUIContainer)?.Parent is Block block ? block.FlowDirection : editor.FlowDirection;
        var alignRight = paragraphDirection != ((FrameworkElement)_host).FlowDirection;

        if (anchor.Bottom <= view.Top || anchor.Top >= view.Bottom)
        {
            // None of the formula is visible: no Inspector floating away from it.
            Offscreen = anchor.Bottom <= view.Top ? FormulaOffscreen.Above : FormulaOffscreen.Below;
            adorner.Hide();
            var chip = adorner.Chip!;
            chip.Show(pointsUp: Offscreen == FormulaOffscreen.Above, warning: IsInvalid || IsDraftInvalid());
            var chipSize = chip.DesiredSize;
            var chipTop = Offscreen == FormulaOffscreen.Above ? view.Top + EdgeMargin : view.Bottom - EdgeMargin - chipSize.Height;
            var chipLeft = Clamp(alignRight ? anchor.Right - chipSize.Width : anchor.Left, view.Left + EdgeMargin, view.Right - EdgeMargin - chipSize.Width);
            adorner.PlaceChip(new Point(Math.Round(chipLeft), Math.Round(chipTop)));
            return;
        }

        Offscreen = FormulaOffscreen.None;
        adorner.HideChip();
        var height = DesiredSize.Height;
        var below = anchor.Bottom + AnchorGap;
        var above = anchor.Top - AnchorGap - height;
        double top;
        if (below + height <= view.Bottom - EdgeMargin) top = below;
        else if (above >= view.Top + EdgeMargin) top = above;
        // A page too short for either side: the roomier side, kept inside the page.
        else top = Clamp(view.Bottom - anchor.Bottom >= anchor.Top - view.Top ? below : above,
            view.Top + EdgeMargin, view.Bottom - EdgeMargin - height);

        var left = alignRight ? anchor.Right - width : anchor.Left;
        left = Clamp(left, view.Left + EdgeMargin, view.Right - EdgeMargin - width);
        adorner.Place(new Point(Math.Round(left), Math.Round(top)));
    }

    private Rect? TryAnchor(InlineFormulaElement formula)
    {
        try
        {
            return formula.TransformToAncestor(_host).TransformBounds(new Rect(formula.RenderSize));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private Rect Viewport() => _host is ScrollViewer { ViewportWidth: > 0, ViewportHeight: > 0 } scroll
        ? new Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight)
        : new Rect(_host.RenderSize);

    /// <summary>The Inspector width the current source needs to show whole on one line.</summary>
    private double RequiredWidth()
    {
        var text = new FormattedText(SourceField.Text.Length == 0 ? " " : SourceField.Text, CultureInfo.CurrentUICulture,
            SourceField.FlowDirection, new Typeface(SourceField.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            SourceField.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        // Paper padding, its 1 px border on both sides, and room for the caret.
        var chrome = InspectorSurface.Padding.Left + InspectorSurface.Padding.Right + 2 + 4;
        return text.WidthIncludingTrailingWhitespace + chrome;
    }

    private static int StepFor(double required)
    {
        for (var step = 0; step < WidthSteps.Length; step++)
            if (required <= WidthSteps[step]) return step;
        return WidthSteps.Length - 1; // longer sources scroll inside the field
    }

    private static double Clamp(double value, double min, double max) => max < min ? min : Math.Clamp(value, min, max);

    // ------------------------------------------------------------------ hidden: returning

    private void RevealIfHidden()
    {
        if (IsOpen && Offscreen != FormulaOffscreen.None) RevealFormula();
    }

    /// <summary>
    /// Scrolls the page by the least that shows the formula and the Inspector next to it
    /// (below a formula that was above the page, above one that was below it).
    /// </summary>
    internal void RevealFormula()
    {
        if (_host is not ScrollViewer scroll || _formula is not { } formula || Offscreen == FormulaOffscreen.None
            || TryAnchor(formula) is not { } anchor) return;
        var view = Viewport();
        var height = DesiredSize.Height;
        var top = Offscreen == FormulaOffscreen.Above ? anchor.Top : anchor.Top - AnchorGap - height;
        var bottom = Offscreen == FormulaOffscreen.Above ? anchor.Bottom + AnchorGap + height : anchor.Bottom;
        var delta = Offscreen == FormulaOffscreen.Above
            ? top - (view.Top + EdgeMargin)
            : bottom - (view.Bottom - EdgeMargin);
        // Never past the formula itself when the page is shorter than formula + Inspector.
        if (bottom - top > view.Height - 2 * EdgeMargin)
            delta = Offscreen == FormulaOffscreen.Above ? anchor.Top - (view.Top + EdgeMargin) : anchor.Bottom - (view.Bottom - EdgeMargin);
        scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset + delta, 0, scroll.ScrollableHeight));
    }

    /// <summary>The chip: back to the formula, and the keyboard back in its source where it was.</summary>
    internal void ReturnToFormula()
    {
        RevealFormula();
        FocusField(caretToEnd: false);
    }

    /// <summary>
    /// The wheel over the Inspector (or its chip) scrolls the page, as it would anywhere on it.
    /// Shift+wheel over a source that overflows scrolls the source sideways instead (mice
    /// without a tilt wheel, and touchpad drivers that send horizontal scrolling that way).
    /// </summary>
    internal void ForwardWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        if (Keyboard.Modifiers == ModifierKeys.Shift
            && new Rect(SourceField.RenderSize).Contains(e.GetPosition(SourceField))
            && ScrollSourceSideways(-e.Delta))
        {
            e.Handled = true;
            return;
        }

        if (_host is not ScrollViewer scroll) return;
        var preview = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = PreviewMouseWheelEvent, Source = scroll };
        scroll.RaiseEvent(preview);
        if (!preview.Handled)
            scroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = scroll });
        e.Handled = true;
    }

    // ------------------------------------------------------------------ horizontal scrolling

    private const int WmMouseHWheel = 0x020E;

    /// <summary>
    /// WM_MOUSEHWHEEL over the visible source field: a tilt wheel, or two-finger horizontal
    /// scrolling on a precision touchpad (Windows sends it as this message to windows that do
    /// not take touchpad input directly, which WPF does not). Elsewhere it is left alone.
    /// </summary>
    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmMouseHWheel || !IsOpen || Offscreen != FormulaOffscreen.None || !SourceField.IsVisible) return IntPtr.Zero;
        var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        var screen = new Point((short)(lParam.ToInt64() & 0xFFFF), (short)((lParam.ToInt64() >> 16) & 0xFFFF));
        Point point;
        try
        {
            point = SourceField.PointFromScreen(screen);
        }
        catch (InvalidOperationException)
        {
            return IntPtr.Zero; // not connected to a window at the moment
        }

        if (new Rect(SourceField.RenderSize).Contains(point) && ScrollSourceSideways(delta)) handled = true;
        return IntPtr.Zero;
    }

    /// <summary>
    /// Scrolls the source line sideways; a positive <paramref name="delta"/> (WM_MOUSEHWHEEL
    /// units, 120 a notch) shows what lies further RIGHT on screen, in either direction of text.
    /// False when the source fits (nothing to scroll).
    /// </summary>
    internal bool ScrollSourceSideways(double delta)
    {
        if (SourceLine is not { ScrollableWidth: > 0 } line) return false;
        var step = delta / 120.0 * Math.Max(48, SourceField.FontSize * 3);
        // A right-to-left line is mirrored: its offset grows toward the left edge.
        if (line.FlowDirection == FlowDirection.RightToLeft) step = -step;
        var from = _pendingSourceOffset ?? line.HorizontalOffset;
        var to = Math.Clamp(from + step, 0, line.ScrollableWidth);
        _pendingSourceOffset = to; // several notches can arrive before the line scrolls
        line.ScrollToHorizontalOffset(to);
        return true;
    }

    // ------------------------------------------------------------------ click-away

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsOpen || Contains(e.OriginalSource as DependencyObject)) return;
        var formula = _formula!;
        if (IsDraftInvalid())
        {
            var inPage = Within(e.OriginalSource as DependencyObject, current => ReferenceEquals(current, _host));
            if (!_parked && inPage)
            {
                // A stray press never loses the draft: it stays, marked, until Esc, another
                // formula, or a second press elsewhere.
                _parked = true;
                MarkInvalid(true);
                return;
            }

            Cancel(refocus: false); // the document is unchanged: nothing moves under the press
            return;
        }

        // The press first lands on the layout the user aimed at; applying the draft redraws the
        // formula (a different width) and would move what is under the pointer. So the commit
        // runs right after the press.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (ReferenceEquals(_formula, formula)) Commit(refocus: false);
        });
    }

    // ------------------------------------------------------------------ adorner

    /// <summary>Hosts the Inspector and its return chip above the host, outside the host's layout.</summary>
    private sealed class InspectorAdorner : Adorner
    {
        private FormulaInspector? _inspector;
        private double _width = double.NaN;

        public InspectorAdorner(UIElement host, FormulaInspector inspector, FormulaReturnChip chip) : base(host)
        {
            _inspector = inspector;
            Chip = chip;
            AddVisualChild(inspector);
            AddLogicalChild(inspector);
            AddVisualChild(chip);
            AddLogicalChild(chip);
            Conceal(inspector); // until placed
        }

        public FormulaReturnChip? Chip { get; private set; }
        public Point Offset { get; private set; }
        public Point ChipOffset { get; private set; }

        /// <summary>False when the width changed: the Inspector is measured again first.</summary>
        public bool SetWidth(double width)
        {
            if (_width.Equals(width) && _inspector is { IsMeasureValid: true }) return true;
            _width = width;
            InvalidateMeasure();
            return false;
        }

        public void Place(Point offset)
        {
            if (_inspector is not { } inspector) return;
            if (inspector.Opacity < 1)
            {
                inspector.Opacity = 1;
                inspector.IsHitTestVisible = true;
            }

            if (offset == Offset) return;
            Offset = offset;
            InvalidateArrange();
        }

        public void Hide()
        {
            if (_inspector is { } inspector) Conceal(inspector);
        }

        public void PlaceChip(Point offset)
        {
            if (offset == ChipOffset) return;
            ChipOffset = offset;
            InvalidateArrange();
        }

        public void HideChip() => Chip?.Conceal();

        // Transparent, not hidden: the field keeps (and can take) the keyboard and its draft.
        private static void Conceal(FormulaInspector inspector)
        {
            inspector.Opacity = 0;
            inspector.IsHitTestVisible = false;
        }

        public void Release()
        {
            if (_inspector is { } inspector)
            {
                RemoveLogicalChild(inspector);
                RemoveVisualChild(inspector);
                _inspector = null;
            }

            if (Chip is { } chip)
            {
                RemoveLogicalChild(chip);
                RemoveVisualChild(chip);
                Chip = null;
            }
        }

        private IEnumerable<FrameworkElement> Children()
        {
            if (_inspector is not null) yield return _inspector;
            if (Chip is not null) yield return Chip;
        }

        protected override int VisualChildrenCount => Children().Count();

        protected override Visual GetVisualChild(int index) => Children().ElementAt(index);

        protected override System.Collections.IEnumerator LogicalChildren => Children().ToList().GetEnumerator();

        protected override Size MeasureOverride(Size constraint)
        {
            if (_inspector is { } inspector && !double.IsNaN(_width))
            {
                inspector.Width = _width;
                inspector.Measure(new Size(_width, double.PositiveInfinity));
            }

            Chip?.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _inspector?.Arrange(new Rect(Offset, _inspector.DesiredSize));
            Chip?.Arrange(new Rect(ChipOffset, Chip.DesiredSize));
            return finalSize;
        }
    }
}

/// <summary>
/// "↑ Formula" / "↓ Formula": shown at the page edge while the formula being edited is
/// scrolled out of view (amber when its draft is not understood). A press scrolls back to it.
/// </summary>
internal sealed class FormulaReturnChip : Border
{
    private readonly FormulaInspector _owner;
    private readonly TextBlock _label;

    public FormulaReturnChip(FormulaInspector owner)
    {
        _owner = owner;
        _label = new TextBlock { FontSize = 11.5, FontFamily = owner.FontFamily };
        Child = _label;
        FlowDirection = FlowDirection.LeftToRight;
        Background = Brush("FormulaInspectorPaper");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(9);
        Padding = new Thickness(8, 1, 8, 2);
        Cursor = Cursors.Hand;
        Focusable = false;
        SnapsToDevicePixels = true;
        ToolTip = "Show the formula you are editing";
        AutomationProperties.SetName(this, "Return to the formula being edited");
        Conceal();
        MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _owner.ReturnToFormula();
        };
        PreviewMouseWheel += owner.ForwardWheel;
    }

    public bool IsShown => Visibility == Visibility.Visible;
    public bool PointsUp { get; private set; }
    public bool IsWarning { get; private set; }
    public string Text => _label.Text;

    public void Show(bool pointsUp, bool warning)
    {
        PointsUp = pointsUp;
        IsWarning = warning;
        _label.Text = pointsUp ? "↑ Formula" : "↓ Formula";
        _label.Foreground = Brush(warning ? "FormulaInspectorWarningText" : "FormulaInspectorMutedInk");
        BorderBrush = Brush(warning ? "FormulaInspectorWarning" : "FormulaInspectorBorder");
        Visibility = Visibility.Visible;
    }

    public void Conceal() => Visibility = Visibility.Collapsed;

    private Brush Brush(string key) => (Brush)_owner.Resources[key];
}
