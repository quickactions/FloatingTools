using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// N6: the editor's side of the formatting toolbar (<see cref="NoteFormattingToolbar"/>), the
/// formatting shortcuts, and inline links.
///
/// Ctrl+B and Ctrl+I toggle bold and italic through the N5 operations (with nothing selected:
/// for the text typed next); Ctrl+K opens the link field for the selection, or for the link
/// the caret is in. All three are one undo step, and work with or without the toolbar. Esc
/// hides the toolbar for the current selection; Alt+F10 moves the keyboard to it.
///
/// Links are text while editing: a click places the caret in them as anywhere else. Ctrl+Click
/// opens one in the user's browser (<see cref="NoteLinks"/>); hovering one shows how.
/// </summary>
public sealed partial class NoteRichTextEditor
{
    /// <summary>Ctrl+K: link the selection (or edit the link at the caret).</summary>
    public static readonly RoutedUICommand EditLinkCommand = new("Link", nameof(EditLinkCommand), typeof(NoteRichTextEditor),
        [new KeyGesture(Key.K, ModifierKeys.Control)]);

    private bool _toolbarReady;
    private bool _mouseSelecting;
    private string? _hoverLink;

    /// <summary>The formatting toolbar these editors share (one per Notes view, over the page like the Inspector).</summary>
    internal NoteFormattingToolbar FormattingToolbar => NoteFormattingToolbar.For(InspectorHost);

    internal UIElement ToolbarHost => InspectorHost;

    /// <summary>The left button is still down after a press in the text: the selection is not final yet.</summary>
    internal bool IsMouseSelecting => _mouseSelecting && LeftButton() == MouseButtonState.Pressed;

    /// <summary>The mouse's left button now (tests stand in for a held button).</summary>
    internal static Func<MouseButtonState> LeftButton { get; set; } = () => Mouse.LeftButton;

    /// <summary>The link under the pointer, as its tooltip says (null when not over a link).</summary>
    internal string? HoveredLink => _hoverLink;

    private void InitializeFormattingToolbar()
    {
        CommandBindings.Add(new CommandBinding(EditingCommands.ToggleBold, (_, e) => { ToggleBold(); e.Handled = true; }, CanExecuteFormatting));
        CommandBindings.Add(new CommandBinding(EditingCommands.ToggleItalic, (_, e) => { ToggleItalic(); e.Handled = true; }, CanExecuteFormatting));
        CommandBindings.Add(new CommandBinding(EditLinkCommand, (_, e) => { EditLink(); e.Handled = true; }, CanExecuteFormatting));

        SelectionChanged += (_, _) => NotifyFormattingToolbar();
        IsKeyboardFocusWithinChanged += (_, _) => NotifyFormattingToolbar();
        // The selection a drag makes is final on release: no toolbar chasing the pointer.
        AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) =>
        {
            _mouseSelecting = true;
            NotifyFormattingToolbar();
        }), true);
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => EndMouseSelection()), true);
        AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, _) =>
        {
            if (LeftButton() == MouseButtonState.Released) EndMouseSelection();
        }), true);
        AddHandler(MouseMoveEvent, new MouseEventHandler((_, e) => UpdateLinkHover(e.GetPosition(this))), true);
        MouseLeave += (_, _) => SetHoverLink(null);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) => { if (IsControlKey(e)) UpdateLinkCursor(); }), true);
        AddHandler(PreviewKeyUpEvent, new KeyEventHandler((_, e) => { if (IsControlKey(e)) UpdateLinkCursor(); }), true);
        Unloaded += (_, _) => NoteFormattingToolbar.Existing(InspectorHost)?.RequestRefresh();
        _toolbarReady = true;
    }

    private void CanExecuteFormatting(object sender, CanExecuteRoutedEventArgs e)
    {
        // Handled either way: RichTextBox's own formatting never touches a Notes document.
        e.CanExecute = CanFormat;
        e.Handled = true;
    }

    private void EndMouseSelection()
    {
        if (!_mouseSelecting) return;
        _mouseSelecting = false;
        NotifyFormattingToolbar();
    }

    private void NotifyFormattingToolbar()
    {
        // The common case costs nothing: a caret moving with no toolbar anywhere.
        var toolbar = NoteFormattingToolbar.Existing(InspectorHost);
        if (Selection.IsEmpty && toolbar is not { HasSession: true }) return;
        (toolbar ?? FormattingToolbar).RequestRefresh();
    }

    /// <summary>Esc hides the toolbar for this selection; Alt+F10 moves the keyboard to it.</summary>
    private bool HandleToolbarKey(KeyEventArgs e)
    {
        if (NoteFormattingToolbar.Existing(InspectorHost) is not { IsShown: true } toolbar || !ReferenceEquals(toolbar.Editor, this)) return false;
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            // In an AI state Esc steps back out of it first (result, request, AI), then hides the toolbar.
            if (toolbar.HandleAiEscape()) return true;
            toolbar.Dismiss();
            return true;
        }

        return e.Key == Key.System && e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Alt && toolbar.EnterKeyboardMode();
    }

    /// <summary>
    /// Ctrl+K: the link field for a selection with prose in it; with nothing selected inside a
    /// link, that whole link is selected and edited. Anything else does nothing (no empty link
    /// text is ever added).
    /// </summary>
    internal bool EditLink()
    {
        if (!CanFormat) return false;
        if (Selection.IsEmpty)
        {
            if (TextFormattingEdits.LinkContaining(_formatting, Map.UnitOf(CaretPosition)) is not { } link) return false;
            var map = Map.Units;
            var start = map.ToSaved(link.Start);
            Select(start, map.ToSaved(link.End) - start);
        }

        return FormattingToolbar.OpenLinkEditor(this);
    }

    // ------------------------------------------------------------------ links

    /// <summary>Ctrl+Click on a link opens it; the click does nothing else.</summary>
    internal bool TryOpenLinkAt(Point point, int clickCount, ModifierKeys modifiers)
    {
        if (clickCount != 1 || modifiers != ModifierKeys.Control || LinkAt(point) is not { } url) return false;
        NoteLinks.TryOpen(url);
        return true;
    }

    /// <summary>The link of the character under <paramref name="point"/> (editor coordinates), if any.</summary>
    internal string? LinkAt(Point point)
    {
        if (_formatting.Marks.Count == 0 || GetPositionFromPoint(point, snapToText: false) is not { } position) return null;
        var unit = Map.UnitOf(position);
        var units = Units;
        // The position is at a character edge: the character is the one on either side that the point is over.
        foreach (var candidate in new[] { unit, unit - 1 })
        {
            if (!units.IsProse(candidate) || _formatting.StyleAt(candidate).Link is not { } link) continue;
            if (CharacterBounds(candidate) is { } bounds && bounds.Contains(point)) return link;
        }

        return null;
    }

    private Rect? CharacterBounds(int unit)
    {
        var map = Map.Units;
        var from = Map.PointerAt(map.ToSaved(unit), Document);
        var to = Map.PointerAt(map.ToSaved(unit + 1), Document);
        var start = from.GetCharacterRect(LogicalDirection.Forward);
        var end = to.GetCharacterRect(LogicalDirection.Backward);
        if (start.IsEmpty || end.IsEmpty || Math.Abs(start.Top - end.Top) > 1) return null;
        return new Rect(new Point(Math.Min(start.Left, end.Left), start.Top), new Point(Math.Max(start.Left, end.Left), Math.Max(start.Bottom, end.Bottom)));
    }

    /// <summary>The pointer moved to <paramref name="point"/> (editor coordinates): a link under it shows how to open it.</summary>
    internal void UpdateLinkHover(Point point) => SetHoverLink(_formatting.Marks.Count == 0 ? null : LinkAt(point));

    private void SetHoverLink(string? link)
    {
        if (link != _hoverLink)
        {
            _hoverLink = link;
            ToolTip = link is null ? null : $"Ctrl+Click to open link\n{link}";
        }

        UpdateLinkCursor();
    }

    private void UpdateLinkCursor()
    {
        var cursor = _hoverLink is not null && Keyboard.Modifiers == ModifierKeys.Control ? Cursors.Hand : null;
        if (!ReferenceEquals(Cursor, cursor)) Cursor = cursor;
    }

    private static bool IsControlKey(KeyEventArgs e) => e.Key is Key.LeftCtrl or Key.RightCtrl;
}
