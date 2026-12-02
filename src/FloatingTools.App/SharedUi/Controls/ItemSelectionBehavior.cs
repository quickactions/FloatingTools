using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Services.Selection;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>
/// Connects a list to its <see cref="IItemSelection"/>.
/// <list type="bullet">
/// <item><c>Row</c> on a row's surface: Ctrl+Click, Shift+Click and (while selecting) a plain
/// click or Space/Enter select instead of opening. Clicks on the row's own buttons (X, ⋯) are
/// left alone.</item>
/// <item><c>List</c> on the element holding the list (and its selection bar): Ctrl+A selects
/// every shown item (never inside an editable text box, where it selects text), Delete deletes
/// the selection, Esc leaves selecting.</item>
/// </list>
/// </summary>
public static class ItemSelectionBehavior
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.RegisterAttached(
        "Row", typeof(IItemSelection), typeof(ItemSelectionBehavior), new PropertyMetadata(null, OnRowChanged));

    public static IItemSelection? GetRow(DependencyObject element) => (IItemSelection?)element.GetValue(RowProperty);

    public static void SetRow(DependencyObject element, IItemSelection? value) => element.SetValue(RowProperty, value);

    public static readonly DependencyProperty ListProperty = DependencyProperty.RegisterAttached(
        "List", typeof(IItemSelection), typeof(ItemSelectionBehavior), new PropertyMetadata(null, OnListChanged));

    public static IItemSelection? GetList(DependencyObject element) => (IItemSelection?)element.GetValue(ListProperty);

    public static void SetList(DependencyObject element, IItemSelection? value) => element.SetValue(ListProperty, value);

    /// <summary>
    /// On a row's selection check box: a click selects or deselects that item through the
    /// selection (Shift extends a range), never by toggling the box itself, so one click is one
    /// change and the box keeps showing the item's state.
    /// </summary>
    public static readonly DependencyProperty CheckProperty = DependencyProperty.RegisterAttached(
        "Check", typeof(IItemSelection), typeof(ItemSelectionBehavior), new PropertyMetadata(null, OnCheckChanged));

    public static IItemSelection? GetCheck(DependencyObject element) => (IItemSelection?)element.GetValue(CheckProperty);

    public static void SetCheck(DependencyObject element, IItemSelection? value) => element.SetValue(CheckProperty, value);

    private static void OnCheckChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not UIElement check) return;
        check.PreviewMouseLeftButtonDown -= Check_OnPreviewMouseLeftButtonDown;
        if (e.NewValue is not null) check.PreviewMouseLeftButtonDown += Check_OnPreviewMouseLeftButtonDown;
    }

    private static void Check_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement check || GetCheck(check) is not { } selection) return;
        // Handled before the box sees the press: it never toggles (or captures) on its own.
        e.Handled = true;
        var modifiers = Keyboard.Modifiers & ~ModifierKeys.Control; // the box always toggles
        if (!selection.HandleClick(check.DataContext, modifiers)) selection.Toggle(check.DataContext);
        FindList(check)?.Focus();
    }

    private static void OnRowChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not UIElement row) return;
        row.PreviewMouseLeftButtonDown -= Row_OnPreviewMouseLeftButtonDown;
        row.PreviewKeyDown -= Row_OnPreviewKeyDown;
        if (e.NewValue is null) return;
        row.PreviewMouseLeftButtonDown += Row_OnPreviewMouseLeftButtonDown;
        row.PreviewKeyDown += Row_OnPreviewKeyDown;
    }

    private static void OnListChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not UIElement list) return;
        list.PreviewKeyDown -= List_OnPreviewKeyDown;
        if (e.NewValue is not null) list.PreviewKeyDown += List_OnPreviewKeyDown;
    }

    private static void Row_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement row || GetRow(row) is not { } selection) return;
        if (IsWithinInnerButton(e.OriginalSource as DependencyObject, row)) return;
        if (!selection.HandleClick(row.DataContext, Keyboard.Modifiers)) return;
        e.Handled = true;
        // Keyboard focus follows, so Delete, Ctrl+A and Esc reach the list next.
        if (row.Focusable) row.Focus();
        else FindList(row)?.Focus();
    }

    private static void Row_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement row || GetRow(row) is not { IsSelectionMode: true } selection) return;
        if (e.OriginalSource != row || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.Space or Key.Enter && selection.Toggle(row.DataContext)) e.Handled = true;
    }

    private static void List_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not DependencyObject list || GetList(list) is not { } selection) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        var focused = Keyboard.FocusedElement as DependencyObject;
        var editing = focused is TextBoxBase { IsReadOnly: false } || focused is PasswordBox;
        if (key == Key.A && modifiers == ModifierKeys.Control)
        {
            // Text first: an editable box selects its text, and so does read-only text unless
            // the list is already selecting.
            if (editing || (focused is TextBoxBase && !selection.IsSelectionMode)) return;
            selection.SelectAll();
            e.Handled = true;
            return;
        }

        // Esc leaves selecting first, even from the search box (it has no meaning in the text).
        if (key == Key.Escape && modifiers == ModifierKeys.None && selection.IsSelectionMode)
        {
            selection.Exit();
            e.Handled = true;
            return;
        }

        if (editing || modifiers != ModifierKeys.None) return;
        if (key == Key.Delete && selection.HasSelection)
        {
            _ = selection.DeleteSelectedAsync();
            e.Handled = true;
        }
    }

    private static UIElement? FindList(DependencyObject start)
    {
        for (var current = start; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement element && GetList(current) is not null)
            {
                if (element is FrameworkElement { Focusable: false } framework)
                {
                    framework.Focusable = true;
                    framework.FocusVisualStyle = null;
                }

                return element;
            }
        }

        return null;
    }

    private static bool IsWithinInnerButton(DependencyObject? source, DependencyObject row)
    {
        for (var current = source; current is not null && current != row; current = Parent(current))
        {
            if (current is ButtonBase) return true;
        }

        return false;
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);
}
