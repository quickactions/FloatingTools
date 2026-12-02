using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;

namespace FloatingTools.App.Views;

/// <summary>
/// One text selection for the whole note page. Every paragraph block and every table cell is
/// its own editor, and a WPF editor keeps its selection when the keyboard leaves it (Notes
/// shows that inactive selection on purpose, so the formatting toolbar, the Formula Inspector,
/// a context menu or the window losing focus never hide what they act on). Without an owner,
/// each editor the user had selected in kept its selection: several highlighted, still
/// actionable selections, and an old one coming back on returning to that editor.
///
/// The page therefore has at most one owner of a selection: the note editor the keyboard went
/// into last, or the one a selection was made in last. When another editor becomes the owner,
/// or a press lands elsewhere on the Notes page, the previous owner's selection collapses to its
/// caret. The selection itself is unchanged by surfaces that act on it: the formatting and AI
/// toolbar, the Formula Inspector, menus (popups), the page's scroll bar, the window losing
/// focus, and the keyboard moving to the find bar.
/// </summary>
internal sealed class NotesSelectionOwnership
{
    private readonly FrameworkElement _page;
    private WeakReference<TextBoxBase>? _owner;

    /// <param name="view">The Notes view: a press anywhere in it outside the owner releases the selection.</param>
    /// <param name="page">The element holding the note's blocks (paragraph editors and tables).</param>
    public NotesSelectionOwnership(UIElement view, FrameworkElement page)
    {
        _page = page;
        page.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), true);
        page.AddHandler(TextBoxBase.SelectionChangedEvent, new RoutedEventHandler(OnSelectionChanged), true);
        view.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(OnPreviewMouseDown), true);
    }

    /// <summary>The editor whose selection is the page's selection, or null.</summary>
    public TextBoxBase? Owner => _owner?.TryGetTarget(out var owner) == true ? owner : null;

    private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (AsNoteEditor(e.NewFocus) is { } editor) Claim(editor);
    }

    private void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        // A selection made in an editor that does not have the keyboard (set by a command) is
        // still the one selection.
        // Runs on every caret move: the cheap checks first.
        if (e.OriginalSource is not TextBoxBase source || ReferenceEquals(source, Owner) || !HasSelection(source)) return;
        if (AsNoteEditor(source) is { } editor) Claim(editor);
    }

    private static bool HasSelection(TextBoxBase editor) => editor switch
    {
        RichTextBox rich => !rich.Selection.IsEmpty,
        TextBox plain => plain.SelectionLength > 0,
        _ => false
    };

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Owner is not { } owner || e.OriginalSource is not DependencyObject target) return;
        if (IsWithin(owner, target) || ActsOnTheSelection(sender as Visual, target)) return;
        _owner = null;
        Collapse(owner);
    }

    private void Claim(TextBoxBase editor)
    {
        var previous = Owner;
        if (ReferenceEquals(previous, editor)) return;
        _owner = new WeakReference<TextBoxBase>(editor);
        if (previous is not null) Collapse(previous);
    }

    // The caret stays where the selection's moving end was; nothing else of the editor changes
    // (no history step, no text change).
    private static void Collapse(TextBoxBase editor)
    {
        if (!HasSelection(editor)) return;
        var text = (INoteTextEditor)editor;
        text.Select(text.CaretIndex, 0);
    }

    private TextBoxBase? AsNoteEditor(object? element) =>
        element is TextBoxBase editor and INoteTextEditor && _page.IsAncestorOf(editor) ? editor : null;

    // A press inside the owner, including its inline formulas (content elements, not visuals).
    private static bool IsWithin(TextBoxBase owner, DependencyObject target)
    {
        for (var current = target; current is not null; current = Parent(current))
        {
            if (ReferenceEquals(current, owner)) return true;
        }

        return false;
    }

    private static bool ActsOnTheSelection(Visual? view, DependencyObject target)
    {
        if (NoteFormattingToolbar.Contains(target) || FormulaInspector.Contains(target)) return true;
        // A menu or other popup (a different presentation source) opened over the page.
        if (view is not null && target is Visual or System.Windows.Media.Media3D.Visual3D
            && !ReferenceEquals(PresentationSource.FromDependencyObject(target), PresentationSource.FromVisual(view)))
        {
            return true;
        }

        // Scrolling the page to see more of the text keeps what is selected.
        for (var current = target; current is not null; current = Parent(current))
        {
            if (current is ScrollBar) return true;
        }

        return false;
    }

    private static DependencyObject? Parent(DependencyObject element) => element switch
    {
        Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element),
        ContentElement content => ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content),
        _ => LogicalTreeHelper.GetParent(element)
    };
}
