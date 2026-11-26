using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// N6: the contextual formatting toolbar of the Notes rich text editors. It appears near a
/// text selection (above it, else below it), and its buttons call the N5 formatting
/// operations of that editor (<see cref="NoteRichTextEditor.ToggleBold"/> and the others),
/// so every change is the editor's own, one undo step each.
///
/// Like the Formula Inspector it lives in the window's adorner layer over its host (the Notes
/// page viewport): outside the FlowDocument and the page's layout, so showing, moving or
/// hiding it never changes the text, its layout or the scroll position. One per host.
///
/// Selection and focus ownership: a click on the strip or on a size or alignment row never
/// moves the keyboard (those buttons are not focusable), so the text keeps its focus and its
/// selection. The link field and the font search take the keyboard, because the user types
/// there; the selection is then held as a snapshot (editor, saved offsets, saved text) and
/// put back exactly before the operation runs, or the operation is refused when the text
/// changed under it. Alt+F10 makes the strip keyboard-reachable (keyboard mode); Esc goes back.
///
/// Visibility: shown while a Notes rich text editor that may be formatted has the keyboard and
/// a selection with prose in it; not while the mouse is still selecting, during an IME
/// composition, while the Formula Inspector is open, or after Esc for that same selection.
/// Hidden (kept, not dismissed) while none of the selection is visible in the page.
/// </summary>
public sealed partial class NoteFormattingToolbar : UserControl
{
    internal enum ToolbarFlyout { None, Link, Size, Font, Alignment, AiMore, AiResult }

    public static readonly DependencyProperty IsKeyboardModeProperty = DependencyProperty.Register(
        nameof(IsKeyboardMode), typeof(bool), typeof(NoteFormattingToolbar), new PropertyMetadata(false));

    private const double FontButtonMaxWidth = 116;
    private const double FontButtonMinWidth = 44;
    private const double SizeListHeight = 264;
    private const double FontListHeight = 216;

    private static readonly ConditionalWeakTable<UIElement, NoteFormattingToolbar> Toolbars = new();

    private static readonly Geometry AutoIcon = Icon("M0,1 H9 M5,5 H14 M0,9 H9");
    private static readonly Geometry LeftIcon = Icon("M0,1 H14 M0,5 H9 M0,9 H12");
    private static readonly Geometry CenterIcon = Icon("M0,1 H14 M2.5,5 H11.5 M1,9 H13");
    private static readonly Geometry RightIcon = Icon("M0,1 H14 M5,5 H14 M2,9 H14");

    private readonly UIElement _host;
    private ToolbarAdorner? _adorner;
    private Window? _window;
    private NoteRichTextEditor? _editor;
    private Snapshot? _target;
    private Snapshot? _dismissed;
    private bool _refreshQueued;
    private double _flyoutHeight; // the open flyout's own height (its list at full height)
    private double _listHeight;   // that list's own height (0: nothing that scrolls)
    private IReadOnlyList<ToolbarOption> _fontOptions = [];

    private NoteFormattingToolbar(UIElement host)
    {
        _host = host;
        InitializeComponent();
        Conceal();
        PreviewKeyDown += OnToolbarPreviewKeyDown;
        MouseWheel += ForwardWheel;
        IsKeyboardFocusWithinChanged += OnKeyboardFocusWithinChanged;
    }

    /// <summary>The host's toolbar (created on first use).</summary>
    internal static NoteFormattingToolbar For(UIElement host) => Toolbars.GetValue(host, key => new NoteFormattingToolbar(key));

    internal static NoteFormattingToolbar? Existing(UIElement host) => Toolbars.TryGetValue(host, out var toolbar) ? toolbar : null;

    /// <summary>True when <paramref name="element"/> is (inside) a formatting toolbar.</summary>
    internal static bool Contains(DependencyObject? element)
    {
        for (var current = element; current is not null; current = ParentOf(current))
            if (current is NoteFormattingToolbar) return true;
        return false;
    }

    /// <summary>Keyboard mode: the strip's buttons (and list rows) are keyboard stops (Alt+F10).</summary>
    public bool IsKeyboardMode
    {
        get => (bool)GetValue(IsKeyboardModeProperty);
        private set => SetValue(IsKeyboardModeProperty, value);
    }

    internal UIElement Host => _host;

    /// <summary>The editor the toolbar formats (null when there is no toolbar).</summary>
    internal NoteRichTextEditor? Editor => _editor;

    internal bool HasSession => _editor is not null;

    /// <summary>Attached and visible (not hidden for a selection scrolled out of view).</summary>
    internal bool IsShown => _adorner is not null && Opacity > 0;

    internal TextFormattingState? State { get; private set; }

    internal ToolbarFlyout OpenFlyout { get; private set; }

    internal ToolbarSide Side { get; private set; }

    /// <summary>Where the strip is, in host coordinates.</summary>
    internal Rect StripBounds { get; private set; } = Rect.Empty;

    /// <summary>Where the open flyout is, in host coordinates.</summary>
    internal Rect FlyoutBounds { get; private set; } = Rect.Empty;

    internal bool IsLinkInvalid => LinkStatus.Visibility == Visibility.Visible;

    /// <summary>The keyboard left the toolbar; true when it went back to the text it formats.</summary>
    internal event EventHandler<bool>? SessionEnded;

    // ------------------------------------------------------------------ session

    private sealed record Snapshot(NoteRichTextEditor Editor, int Start, int Length, string Text)
    {
        public static Snapshot Of(NoteRichTextEditor editor) => new(editor, editor.SelectionStart, editor.SelectionLength, editor.Text);

        public bool Matches(NoteRichTextEditor editor) =>
            ReferenceEquals(Editor, editor) && Start == editor.SelectionStart && Length == editor.SelectionLength && Text == editor.Text;
    }

    /// <summary>Re-evaluates the toolbar after the current input (coalesced: one update per burst).</summary>
    internal void RequestRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshQueued = false;
            Refresh();
        });
    }

    /// <summary>Shows, moves or hides the toolbar for where the keyboard and the selection are now.</summary>
    internal void Refresh()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        if (focused is not null && IsWithin(focused))
        {
            // The keyboard is in the toolbar (link field, font search, keyboard mode): it stays
            // for its editor while the text it formats is unchanged.
            if (_editor is { } current && IsUsable(current) && _target is { } target && current.Text == target.Text)
            {
                UpdateState(current);
                UpdatePlacement();
            }
            else
            {
                Hide();
            }

            return;
        }

        if (focused is null && _editor is not null && (OpenFlyout != ToolbarFlyout.None || Mode != ToolbarMode.Formatting))
        {
            // The app lost the keyboard (Alt+Tab) with a flyout open or AI at work: it waits, hidden.
            Conceal();
            return;
        }

        if (EditorOf(focused) is not { } editor || !ShouldShow(editor))
        {
            Hide();
            return;
        }

        Show(editor);
    }

    private NoteRichTextEditor? EditorOf(DependencyObject? focused)
    {
        for (var current = focused; current is not null; current = ParentOf(current))
            if (current is NoteRichTextEditor editor)
                return ReferenceEquals(editor.ToolbarHost, _host) ? editor : null;
        return null;
    }

    private bool ShouldShow(NoteRichTextEditor editor)
    {
        if (!IsUsable(editor) || !editor.CanFormat || editor.IsMouseSelecting || editor.IsComposing) return false;
        if (FormulaInspector.Existing(_host) is { IsOpen: true }) return false;
        if (_dismissed is { } dismissed)
        {
            if (dismissed.Matches(editor)) return false;
            _dismissed = null; // the selection changed: Esc was for the old one
        }

        return HasProse(editor);
    }

    private static bool IsUsable(NoteRichTextEditor editor) =>
        editor.IsLoaded && editor.IsVisible && PresentationSource.FromVisual(editor) is not null;

    /// <summary>A selection with something to format: at least one character of prose.</summary>
    private static bool HasProse(NoteRichTextEditor editor)
    {
        if (editor.Selection.IsEmpty) return false;
        var (start, end) = editor.SelectionUnits();
        var units = editor.Units;
        for (var unit = start; unit < end; unit++)
            if (units.IsProse(unit)) return true;
        return false;
    }

    private void Show(NoteRichTextEditor editor)
    {
        // Another editor, or another selection (Shift+Arrow while a list was open): what was
        // open described the old one.
        if (!ReferenceEquals(_editor, editor) || _target is { } previous && !previous.Matches(editor))
            CloseFlyout(refocus: false);
        // AI was opened for one selection of one text: anything else ends it (and its request).
        if (Mode != ToolbarMode.Formatting && _ai?.Matches(editor) != true) ResetAi();
        _editor = editor;

        _target = Snapshot.Of(editor);
        UpdateState(editor);
        UpdateAiAvailability();
        Attach();
        NoteFontCatalog.Prepare();
        UpdatePlacement();
    }

    private void Hide()
    {
        if (_editor is null && _adorner is null) return;
        var editor = _editor;
        var hadKeyboard = IsKeyboardFocusWithin;
        CloseFlyout(refocus: false);
        IsKeyboardMode = false;
        _editor = null;
        _target = null;
        State = null;
        StripBounds = FlyoutBounds = Rect.Empty;
        // Never leave the keyboard in a toolbar that is going away.
        if (hadKeyboard && editor is not null && IsUsable(editor)) editor.TakeKeyboardBackFromInspector();
        ResetAi();
        Detach();
    }

    /// <summary>Esc in the text: no toolbar for this selection (it comes back when the selection changes).</summary>
    internal void Dismiss()
    {
        if (_editor is { } editor) _dismissed = Snapshot.Of(editor);
        Hide();
    }

    /// <summary>Ctrl+K: the link field for the editor's selection (which the caller made).</summary>
    internal bool OpenLinkEditor(NoteRichTextEditor editor)
    {
        _dismissed = null;
        if (Mode != ToolbarMode.Formatting) ExitAi(refocus: false); // Ctrl+K is a formatting action
        if (!editor.IsKeyboardFocusWithin && !IsKeyboardFocusWithin) editor.Focus();
        if (!ShouldShow(editor)) return false;
        Show(editor);
        if (OpenFlyout != ToolbarFlyout.Link) Open(ToolbarFlyout.Link);
        return true;
    }

    /// <summary>Alt+F10: the keyboard goes to the toolbar's first button.</summary>
    internal bool EnterKeyboardMode()
    {
        if (!IsShown || _editor is null) return false;
        IsKeyboardMode = true;
        var first = Mode == ToolbarMode.Formatting ? BoldButton : FirstAiControl();
        first.Focus();
        return first.IsKeyboardFocused;
    }

    private void OnKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
        {
            RequestRefresh(); // back from another app into a waiting link field or font search: shown again
            return;
        }

        var focus = Keyboard.FocusedElement as DependencyObject;
        if (focus is null)
        {
            RequestRefresh(); // the app lost the keyboard: what was open waits for it
            return;
        }

        IsKeyboardMode = false;
        var backInText = _editor is { } editor && IsAncestorOrSelf(editor, focus);
        // Back in its text, an open list stays (lists work without the keyboard); anywhere
        // else, what was open is cancelled.
        if (!backInText) CloseFlyout(refocus: false);
        SessionEnded?.Invoke(this, backInText);
        RequestRefresh();
    }

    // ------------------------------------------------------------------ state

    private void UpdateState(NoteRichTextEditor editor)
    {
        var state = editor.GetFormattingState();
        State = state;
        BoldButton.State = Toggle(state.Bold);
        ItalicButton.State = Toggle(state.Italic);
        LinkButton.State = OpenFlyout == ToolbarFlyout.Link ? FormattingButtonState.On
            : state.Link is not null ? FormattingButtonState.On
            : state.HasLink ? FormattingButtonState.Mixed
            : FormattingButtonState.Off;

        // The Notes default reads as the control's name, in muted ink ("Size", "Font"); a value
        // the text has is shown as it is; "–" when the selection has several.
        // "Default" is the Notes default now (N7 settings), read from the one shared source.
        var defaults = NotesTextDefaults.Shared.Value;
        var defaultPoints = NoteFontCatalog.FormatSize(defaults.Points);
        SizeLabel.Text = state.MixedPoints ? "–" : state.Points is { } points ? NoteFontCatalog.FormatSize(points) : "Size";
        SetMuted(SizeLabel, !state.MixedPoints && state.Points is null);
        SizeButton.ToolTip = state.MixedPoints ? "Font size: mixed"
            : state.Points is { } size ? $"Font size: {NoteFontCatalog.FormatSize(size)} pt"
            : $"Font size: Default ({defaultPoints} pt)";
        SizeButton.State = OpenFlyout == ToolbarFlyout.Size ? FormattingButtonState.On
            : state.MixedPoints ? FormattingButtonState.Mixed : FormattingButtonState.Off;

        FontLabel.Text = state.MixedFamily ? "–" : state.Family ?? "Font";
        SetMuted(FontLabel, !state.MixedFamily && state.Family is null);
        FontButton.ToolTip = state.MixedFamily ? "Font: mixed"
            : state.Family is { } family ? $"Font: {family}"
            : $"Font: Default ({defaults.FontFamily})";
        FontButton.State = OpenFlyout == ToolbarFlyout.Font ? FormattingButtonState.On
            : state.MixedFamily ? FormattingButtonState.Mixed : FormattingButtonState.Off;

        // Paragraphs without their own alignment show the Notes default.
        AlignIcon.Data = IconFor(state.Alignment is null or NoteParagraphAlignment.Auto ? defaults.Alignment : state.Alignment.Value);
        AlignButton.ToolTip = state.Alignment switch
        {
            null => "Alignment: mixed",
            NoteParagraphAlignment.Auto => $"Alignment: Default ({DefaultAlignmentLabel(defaults.Alignment)})",
            { } own => $"Alignment: {Label(own)}",
        };
        AlignButton.State = OpenFlyout == ToolbarFlyout.Alignment ? FormattingButtonState.On
            : state.Alignment is null ? FormattingButtonState.Mixed : FormattingButtonState.Off;
    }

    private void SetMuted(TextBlock label, bool muted)
    {
        if (muted) label.Foreground = (Brush)FindResource("NotesPaperMutedInk");
        else label.ClearValue(TextBlock.ForegroundProperty);
    }

    private static FormattingButtonState Toggle(bool? on) => on switch
    {
        true => FormattingButtonState.On,
        false => FormattingButtonState.Off,
        null => FormattingButtonState.Mixed,
    };

    private static string Label(NoteParagraphAlignment alignment) => alignment switch
    {
        NoteParagraphAlignment.Left => "Left",
        NoteParagraphAlignment.Center => "Center",
        NoteParagraphAlignment.Right => "Right",
        _ => "Auto (follows the text direction)",
    };

    private static string DefaultAlignmentLabel(NoteParagraphAlignment alignment) =>
        alignment == NoteParagraphAlignment.Auto ? "Auto" : Label(alignment);

    private static Geometry IconFor(NoteParagraphAlignment alignment) => alignment switch
    {
        NoteParagraphAlignment.Left => LeftIcon,
        NoteParagraphAlignment.Center => CenterIcon,
        NoteParagraphAlignment.Right => RightIcon,
        _ => AutoIcon,
    };

    private static Geometry Icon(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    // ------------------------------------------------------------------ actions

    /// <summary>
    /// Runs an N5 operation on the selection the toolbar was shown for: put back exactly (the
    /// text never loses it to a click on the toolbar), or refused when the text has changed.
    /// </summary>
    private bool Apply(Func<NoteRichTextEditor, bool> operation)
    {
        if (_editor is not { } editor || _target is not { } target || !IsUsable(editor) || editor.Text != target.Text)
        {
            Hide();
            return false;
        }

        if (!target.Matches(editor))
        {
            if (editor.IsKeyboardFocusWithin)
            {
                // The text still has the keyboard: a selection made since the toolbar last
                // looked is what the user means (when it has something to format).
                if (!HasProse(editor))
                {
                    Hide();
                    return false;
                }

                _target = Snapshot.Of(editor);
            }
            else
            {
                // The keyboard is in the toolbar (link field, font search): the selection it
                // was opened for is put back exactly.
                editor.Select(target.Start, target.Length);
            }
        }
        var changed = operation(editor);
        _target = Snapshot.Of(editor);
        UpdateState(editor);
        return changed;
    }

    private void BoldButton_OnClick(object sender, RoutedEventArgs e)
    {
        CloseFlyout(refocus: true);
        Apply(editor => editor.ToggleBold());
    }

    private void ItalicButton_OnClick(object sender, RoutedEventArgs e)
    {
        CloseFlyout(refocus: true);
        Apply(editor => editor.ToggleItalic());
    }

    private void LinkButton_OnClick(object sender, RoutedEventArgs e) => Open(ToolbarFlyout.Link);

    private void SizeButton_OnClick(object sender, RoutedEventArgs e) => Open(ToolbarFlyout.Size);

    private void FontButton_OnClick(object sender, RoutedEventArgs e) => Open(ToolbarFlyout.Font);

    private void AlignButton_OnClick(object sender, RoutedEventArgs e) => Open(ToolbarFlyout.Alignment);

    /// <summary>A font size in points; null is the Notes default.</summary>
    internal bool ApplyFontSize(double? points)
    {
        var changed = Apply(editor => editor.SetFontSize(points));
        CloseFlyout(refocus: true);
        return changed;
    }

    /// <summary>A font family; null is the Notes default.</summary>
    internal bool ApplyFontFamily(string? family)
    {
        var changed = Apply(editor => editor.SetFontFamily(family));
        CloseFlyout(refocus: true);
        return changed;
    }

    internal bool ApplyAlignment(NoteParagraphAlignment alignment)
    {
        var changed = Apply(editor => editor.SetParagraphAlignment(alignment));
        CloseFlyout(refocus: true);
        return changed;
    }

    /// <summary>Enter in the link field: a usable address links the selection; anything else is marked and kept.</summary>
    internal bool CommitLink()
    {
        var url = NoteLinkInput.Normalize(LinkField.Text);
        if (url is null)
        {
            MarkLinkInvalid(true);
            return false;
        }

        Apply(editor => editor.SetLink(url));
        CloseFlyout(refocus: true);
        return true;
    }

    internal bool RemoveLink()
    {
        var changed = Apply(editor => editor.RemoveLink());
        CloseFlyout(refocus: true);
        return changed;
    }

    private void Option_OnClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ToolbarOption option) return;
        switch (OpenFlyout)
        {
            case ToolbarFlyout.Size:
                ApplyFontSize(option.Value as double?);
                break;
            case ToolbarFlyout.Alignment when option.Value is NoteParagraphAlignment alignment:
                ApplyAlignment(alignment);
                break;
            case ToolbarFlyout.AiMore when option.Value is FloatingTools.App.Notes.Ai.NoteAiAction action:
                CloseFlyout(refocus: false);
                RunAiAction(action);
                break;
        }
    }

    private void ApplyLinkButton_OnClick(object sender, RoutedEventArgs e) => CommitLink();

    private void RemoveLinkButton_OnClick(object sender, RoutedEventArgs e) => RemoveLink();

    // ------------------------------------------------------------------ flyouts

    /// <summary>A row of a flyout list.</summary>
    internal sealed record ToolbarOption(string Label, object? Value, bool IsCurrent, Geometry? Icon = null);

    internal IReadOnlyList<ToolbarOption> SizeChoices => (IReadOnlyList<ToolbarOption>?)SizeOptions.ItemsSource ?? [];
    internal IReadOnlyList<ToolbarOption> FontChoices => _fontOptions;
    internal IReadOnlyList<ToolbarOption> AlignmentChoices => (IReadOnlyList<ToolbarOption>?)AlignOptions.ItemsSource ?? [];

    /// <summary>Opens a flyout (or closes it when it is the open one).</summary>
    internal void Open(ToolbarFlyout flyout)
    {
        if (_editor is not { } editor || State is not { } state) return;
        if (OpenFlyout == flyout)
        {
            CloseFlyout(refocus: true);
            return;
        }

        var keyboardWasInFlyout = Flyout.IsKeyboardFocusWithin;
        OpenFlyout = flyout;
        LinkPanel.Visibility = Shown(flyout == ToolbarFlyout.Link);
        SizePanel.Visibility = Shown(flyout == ToolbarFlyout.Size);
        FontPanel.Visibility = Shown(flyout == ToolbarFlyout.Font);
        AlignOptions.Visibility = Shown(flyout == ToolbarFlyout.Alignment);
        AiMoreOptions.Visibility = AiResultPanel.Visibility = Visibility.Collapsed;
        Flyout.Visibility = Visibility.Visible;

        switch (flyout)
        {
            case ToolbarFlyout.Link:
                LinkField.Text = state.Link ?? string.Empty;
                GroupedTextHistory.Reset(LinkField); // the field's own undo starts with this link
                MarkLinkInvalid(false);
                RemoveLinkButton.Visibility = Shown(state.HasLink);
                break;
            case ToolbarFlyout.Size:
                var sizes = NoteFontCatalog.SizesWith(state.MixedPoints ? null : state.Points);
                SizeOptions.ItemsSource = new[] { new ToolbarOption($"Default ({NoteFontCatalog.FormatSize(NotesTextDefaults.Shared.Value.Points)})", null, !state.MixedPoints && state.Points is null) }
                    .Concat(sizes.Select(size => new ToolbarOption(NoteFontCatalog.FormatSize(size), size,
                        !state.MixedPoints && state.Points == size)))
                    .ToList();
                break;
            case ToolbarFlyout.Font:
                FontSearch.Text = string.Empty;
                GroupedTextHistory.Reset(FontSearch);
                ShowFonts(string.Empty);
                break;
            case ToolbarFlyout.Alignment:
                // "Default" removes the paragraphs' own alignment: they follow the Notes default.
                var defaultAlignment = NotesTextDefaults.Shared.Value.Alignment;
                AlignOptions.ItemsSource = new[]
                    {
                        NoteParagraphAlignment.Auto, NoteParagraphAlignment.Left, NoteParagraphAlignment.Center, NoteParagraphAlignment.Right
                    }
                    .Select(alignment => alignment == NoteParagraphAlignment.Auto
                        ? new ToolbarOption($"Default ({DefaultAlignmentLabel(defaultAlignment)})", alignment,
                            state.Alignment == alignment, IconFor(defaultAlignment))
                        : new ToolbarOption(Label(alignment), alignment, state.Alignment == alignment, IconFor(alignment)))
                    .ToList();
                break;
        }

        UpdateState(editor);
        SizePanel.MaxHeight = SizeListHeight;
        FontList.MaxHeight = FontListHeight;
        Flyout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _flyoutHeight = Flyout.DesiredSize.Height;
        _listHeight = flyout switch
        {
            ToolbarFlyout.Size => SizePanel.DesiredSize.Height,
            ToolbarFlyout.Font => FontList.DesiredSize.Height,
            _ => 0,
        };
        UpdatePlacement();

        // The keyboard goes where the user types; a list opened with the mouse leaves it in the text.
        if (flyout == ToolbarFlyout.Link) FocusWhenReady(LinkField, selectAll: true);
        else if (flyout == ToolbarFlyout.Font) FocusWhenReady(FontSearch, selectAll: false);
        else if (IsKeyboardMode) FocusWhenReady(CurrentOption(flyout == ToolbarFlyout.Size ? SizeOptions : AlignOptions), selectAll: false);
        else if (keyboardWasInFlyout) editor.TakeKeyboardBackFromInspector();
    }

    private static Visibility Shown(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private NoteFormattingToolbarButton? TriggerOf(ToolbarFlyout flyout) => flyout switch
    {
        ToolbarFlyout.Link => LinkButton,
        ToolbarFlyout.Size => SizeButton,
        ToolbarFlyout.Font => FontButton,
        ToolbarFlyout.Alignment => AlignButton,
        ToolbarFlyout.AiMore => AiMoreButton,
        ToolbarFlyout.AiResult => AiBackButton,
        _ => null,
    };

    /// <summary>Closes the open flyout; with <paramref name="refocus"/>, the keyboard goes back (to the text, or to its button in keyboard mode).</summary>
    internal void CloseFlyout(bool refocus)
    {
        if (OpenFlyout == ToolbarFlyout.None) return;
        var trigger = TriggerOf(OpenFlyout);
        var hadKeyboard = IsKeyboardFocusWithin;
        var closed = OpenFlyout;
        OpenFlyout = ToolbarFlyout.None;
        Flyout.Visibility = Visibility.Collapsed;
        FlyoutBounds = Rect.Empty;
        MarkLinkInvalid(false);
        if (closed is ToolbarFlyout.AiMore or ToolbarFlyout.AiResult) OnAiFlyoutClosed(closed);
        if (_editor is { } editor && State is not null) UpdateState(editor);
        if (!refocus || !hadKeyboard) return;
        if (IsKeyboardMode && trigger is not null) trigger.Focus();
        else _editor?.TakeKeyboardBackFromInspector();
    }

    private void FocusWhenReady(IInputElement? element, bool selectAll)
    {
        if (element is null) return;
        void Apply()
        {
            if (OpenFlyout == ToolbarFlyout.None) return;
            element.Focus();
            if (selectAll && element is TextBox box) box.SelectAll();
        }

        Apply();
        // An element that has just been shown may not take the keyboard until it is laid out.
        if (!element.IsKeyboardFocused) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Apply);
    }

    private static IInputElement? CurrentOption(ItemsControl options)
    {
        options.UpdateLayout();
        var current = options.Items.OfType<ToolbarOption>().FirstOrDefault(option => option.IsCurrent) ?? options.Items.OfType<ToolbarOption>().FirstOrDefault();
        return current is null ? null : FindChild<NoteFormattingToolbarButton>(options.ItemContainerGenerator.ContainerFromItem(current));
    }

    private static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) return null;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } nested) return nested;
        }

        return null;
    }

    private void MarkLinkInvalid(bool invalid)
    {
        LinkStatus.Visibility = Shown(invalid);
        if (invalid) LinkField.BorderBrush = (Brush)FindResource("NotesPaperWarning");
        else LinkField.ClearValue(Control.BorderBrushProperty);
        if (OpenFlyout == ToolbarFlyout.Link)
        {
            Flyout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _flyoutHeight = Flyout.DesiredSize.Height;
        }
    }

    private void LinkField_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        // Once marked, the mark follows the draft: it clears as soon as the address is usable.
        if (IsLinkInvalid && NoteLinkInput.Normalize(LinkField.Text) is not null) MarkLinkInvalid(false);
    }

    private void LinkField_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
            CommitLink();
        }
    }

    private void ShowFonts(string query)
    {
        if (State is not { } state || _editor is not { } editor) return;
        var installed = NoteFontCatalog.InstalledFamilies;
        var current = state.MixedFamily ? null : state.Family;
        var families = NoteFontCatalog.Filter(installed, query);
        var options = new List<ToolbarOption>();
        if (string.IsNullOrWhiteSpace(query) || "default".StartsWith(query.Trim(), StringComparison.CurrentCultureIgnoreCase))
            options.Add(new ToolbarOption($"Default ({NotesTextDefaults.Shared.Value.FontFamily})", null, !state.MixedFamily && current is null));
        // A font the text has that this computer does not: shown, so the current font is never hidden.
        if (current is not null && !installed.Contains(current, StringComparer.OrdinalIgnoreCase)
            && NoteFontCatalog.Filter([current], query).Count > 0)
            options.Add(new ToolbarOption(current, current, true));
        options.AddRange(families.Select(family => new ToolbarOption(family, family,
            string.Equals(family, current, StringComparison.OrdinalIgnoreCase))));
        _fontOptions = options;
        FontList.ItemsSource = options;
        var selected = options.FirstOrDefault(option => option.IsCurrent && string.IsNullOrWhiteSpace(query)) ?? options.FirstOrDefault();
        FontList.SelectedItem = selected;
        if (selected is not null) FontList.ScrollIntoView(selected);
    }

    private void FontSearch_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (OpenFlyout == ToolbarFlyout.Font) ShowFonts(FontSearch.Text);
    }

    private void FontSearch_OnPreviewKeyDown(object sender, KeyEventArgs e) => HandleFontListKey(e);

    private void FontList_OnPreviewKeyDown(object sender, KeyEventArgs e) => HandleFontListKey(e);

    private void HandleFontListKey(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || _fontOptions.Count == 0) return;
        var index = FontList.SelectedIndex;
        switch (e.Key)
        {
            case Key.Down:
                index = Math.Min(_fontOptions.Count - 1, index + 1);
                break;
            case Key.Up:
                index = Math.Max(0, index - 1);
                break;
            case Key.Enter when FontList.SelectedItem is ToolbarOption option:
                e.Handled = true;
                ApplyFontFamily(option.Value as string);
                return;
            default:
                return;
        }

        e.Handled = true;
        FontList.SelectedIndex = index;
        FontList.ScrollIntoView(FontList.SelectedItem);
    }

    private void FontItem_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ToolbarOption option) return;
        e.Handled = true;
        ApplyFontFamily(option.Value as string);
    }

    /// <summary>Picks a font from the open font list by its label (tests and automation).</summary>
    internal bool ChooseFont(string label)
    {
        if (OpenFlyout != ToolbarFlyout.Font || _fontOptions.FirstOrDefault(option => option.Label == label) is not { } option) return false;
        return ApplyFontFamily(option.Value as string);
    }

    // ------------------------------------------------------------------ keys

    private void OnToolbarPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
        // Esc closes the open flyout first; otherwise the keyboard goes back to the text.
        e.Handled = true;
        if (HandleAiEscape()) return;
        if (OpenFlyout != ToolbarFlyout.None)
        {
            CloseFlyout(refocus: true);
            return;
        }

        IsKeyboardMode = false;
        _editor?.TakeKeyboardBackFromInspector();
    }

    // ------------------------------------------------------------------ hosting

    private void Attach()
    {
        if (_adorner is null && AdornerLayer.GetAdornerLayer(_host) is { } layer)
        {
            _adorner = new ToolbarAdorner(_host, this);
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
    }

    private void Detach()
    {
        _window?.RemoveHandler(PreviewMouseDownEvent, (MouseButtonEventHandler)OnWindowPreviewMouseDown);
        _window = null;
        Conceal();
        if (_adorner is { } adorner)
        {
            _host.LayoutUpdated -= OnHostLayoutUpdated;
            _host.IsVisibleChanged -= OnHostIsVisibleChanged;
            AdornerLayer.GetAdornerLayer(_host)?.Remove(adorner);
            adorner.Release();
            _adorner = null;
        }
    }

    private void OnHostLayoutUpdated(object? sender, EventArgs e) => UpdatePlacement();

    private void OnHostIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_host.IsVisible) RequestRefresh();
        else Conceal(); // another tool, a dock move: hidden with the page, back with it
    }

    /// <summary>A press anywhere else while a flyout is open cancels it (nothing is applied).</summary>
    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (OpenFlyout == ToolbarFlyout.None || Contains(e.OriginalSource as DependencyObject)) return;
        CloseFlyout(refocus: false);
    }

    private void Conceal()
    {
        Opacity = 0;
        IsHitTestVisible = false;
    }

    private void Reveal()
    {
        if (Opacity >= 1) return;
        Opacity = 1;
        IsHitTestVisible = true;
    }

    /// <summary>
    /// Next to the selection (see <see cref="FormattingToolbarPlacement"/>), its open flyout
    /// beside it; hidden while none of the selection is visible. It never scrolls the page.
    /// </summary>
    internal void UpdatePlacement()
    {
        if (_adorner is null || _editor is not { } editor) return;
        if (!_host.IsVisible || !IsUsable(editor) || !_host.IsAncestorOf(editor) || SelectionLines(editor) is not { } lines)
        {
            Conceal();
            return;
        }

        var view = Viewport();
        FitStrip(view);
        var layout = FormattingToolbarPlacement.Calculate(lines.First, lines.Last, lines.Column, Strip.DesiredSize, view);
        if (!layout.Visible)
        {
            Conceal();
            return;
        }

        Side = layout.Side;
        StripBounds = layout.Strip;
        Place(Strip, layout.Strip.TopLeft);
        if (OpenFlyout != ToolbarFlyout.None && TriggerOf(OpenFlyout) is { } trigger)
        {
            var width = Flyout.DesiredSize.Width > 0 ? Flyout.DesiredSize.Width : Flyout.ActualWidth;
            var anchor = OpenFlyout is ToolbarFlyout.AiMore or ToolbarFlyout.AiResult
                ? AiFlyoutAnchor(layout.Strip, width)
                : layout.Strip.Left + trigger.TranslatePoint(new Point(), Strip).X;
            var rect = FormattingToolbarPlacement.PlaceFlyout(layout.Strip, layout.Side, new Size(width, _flyoutHeight), anchor, view);
            LimitList(rect.Height);
            FlyoutBounds = rect;
            Place(Flyout, rect.TopLeft);
        }

        Reveal();
    }

    /// <summary>
    /// A flyout taller than the room it has keeps its field and gives up list height (the list
    /// scrolls); with room again, the list is back to its own height.
    /// </summary>
    private void LimitList(double room)
    {
        if (_listHeight <= 0) return;
        var height = room < _flyoutHeight - 0.5 ? Math.Max(48, _listHeight - (_flyoutHeight - room)) : _listHeight;
        var list = OpenFlyout == ToolbarFlyout.Font ? (FrameworkElement)FontList : OpenFlyout == ToolbarFlyout.AiResult ? AiResultScroll : SizePanel;
        if (Math.Abs(list.MaxHeight - height) >= 0.5) list.MaxHeight = height;
    }

    private static void Place(UIElement element, Point at)
    {
        if (!Canvas.GetLeft(element).Equals(at.X)) Canvas.SetLeft(element, at.X);
        if (!Canvas.GetTop(element).Equals(at.Y)) Canvas.SetTop(element, at.Y);
    }

    // The font button gives way in a narrow page, so the whole strip always fits.
    private void FitStrip(Rect view)
    {
        if (Mode != ToolbarMode.Formatting)
        {
            // AI modes: the size the strip had as the formatting toolbar (only a page that became
            // narrower than it can make it smaller).
            Strip.Width = Math.Min(_aiFootprint.Width, Math.Max(0, view.Width - 2 * FormattingToolbarPlacement.EdgeMargin));
            Strip.Height = _aiFootprint.Height;
            Strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return;
        }

        Strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var others = Strip.DesiredSize.Width - FontButton.DesiredSize.Width;
        var fit = Math.Clamp(view.Width - 2 * FormattingToolbarPlacement.EdgeMargin - others, FontButtonMinWidth, FontButtonMaxWidth);
        if (Math.Abs(FontButton.MaxWidth - fit) < 0.5) return;
        FontButton.MaxWidth = fit;
        Strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    private sealed record Lines(Rect First, Rect Last, Rect Column);

    // The selection's first and last lines and the text column, in host coordinates.
    private Lines? SelectionLines(NoteRichTextEditor editor)
    {
        try
        {
            var first = editor.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
            var last = editor.Selection.End.GetCharacterRect(LogicalDirection.Backward);
            if (first.IsEmpty || last.IsEmpty) return null;
            var toHost = editor.TransformToAncestor(_host);
            var padding = editor.Padding;
            var column = new Rect(padding.Left, 0, Math.Max(0, editor.ActualWidth - padding.Left - padding.Right), editor.ActualHeight);
            return new Lines(toHost.TransformBounds(first), toHost.TransformBounds(last), toHost.TransformBounds(column));
        }
        catch (InvalidOperationException)
        {
            return null; // between layout hosts for a moment
        }
    }

    private Rect Viewport() => _host is ScrollViewer { ViewportWidth: > 0, ViewportHeight: > 0 } scroll
        ? new Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight)
        : new Rect(_host.RenderSize);

    /// <summary>The wheel over the toolbar scrolls the page, as anywhere on it (lists scroll themselves first).</summary>
    private void ForwardWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || _host is not ScrollViewer scroll) return;
        var preview = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = PreviewMouseWheelEvent, Source = scroll };
        scroll.RaiseEvent(preview);
        if (!preview.Handled)
            scroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = scroll });
        e.Handled = true;
    }

    private bool IsWithin(DependencyObject element) => IsAncestorOrSelf(this, element);

    private static bool IsAncestorOrSelf(DependencyObject ancestor, DependencyObject element)
    {
        for (var current = element; current is not null; current = ParentOf(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    // Visual parents first; content elements (Runs in rich text) through their logical parents.
    private static DependencyObject? ParentOf(DependencyObject current) => current switch
    {
        Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current),
        ContentElement content => ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content),
        _ => LogicalTreeHelper.GetParent(current),
    };

    /// <summary>Hosts the toolbar over its host, outside the host's layout: the whole page area, hit-testable only where drawn.</summary>
    private sealed class ToolbarAdorner : Adorner
    {
        private NoteFormattingToolbar? _toolbar;

        public ToolbarAdorner(UIElement host, NoteFormattingToolbar toolbar) : base(host)
        {
            _toolbar = toolbar;
            AddVisualChild(toolbar);
            AddLogicalChild(toolbar);
        }

        public void Release()
        {
            if (_toolbar is not { } toolbar) return;
            RemoveLogicalChild(toolbar);
            RemoveVisualChild(toolbar);
            _toolbar = null;
        }

        protected override int VisualChildrenCount => _toolbar is null ? 0 : 1;

        protected override Visual GetVisualChild(int index) => _toolbar ?? throw new ArgumentOutOfRangeException(nameof(index));

        protected override System.Collections.IEnumerator LogicalChildren =>
            (_toolbar is null ? Enumerable.Empty<object>() : [_toolbar]).GetEnumerator();

        protected override Size MeasureOverride(Size constraint)
        {
            _toolbar?.Measure(AdornedElement.RenderSize);
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _toolbar?.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }
}
