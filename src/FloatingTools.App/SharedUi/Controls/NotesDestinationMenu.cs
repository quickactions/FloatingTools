using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>
/// "Add to Notes": one small menu shared by Quick Chat, Translation and recognized text, with
/// two choices — the note opened last (by its title; disabled when there is none) and a new
/// note. The last note is looked up each time the menu opens, so a renamed or deleted note is
/// never offered stale. Nothing is added until a choice is made; closing the menu changes nothing.
/// </summary>
public static class NotesDestinationMenu
{
    public const string NewNoteHeader = "New note";
    public const string NoLastNoteHeader = "Last opened note";
    private const int MaximumTitleLength = 40;

    /// <summary>
    /// On a <see cref="MenuItem"/>: its submenu becomes the two choices for this source (set
    /// from XAML; the items are rebuilt whenever the submenu opens).
    /// </summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(INotesDestinationSource), typeof(NotesDestinationMenu),
        new PropertyMetadata(null, OnSourceChanged));

    public static INotesDestinationSource? GetSource(DependencyObject element) =>
        (INotesDestinationSource?)element.GetValue(SourceProperty);

    public static void SetSource(DependencyObject element, INotesDestinationSource? value) =>
        element.SetValue(SourceProperty, value);

    /// <summary>The header of the last-note choice: its title, shortened.</summary>
    public static string LastNoteHeader(NoteHandoffTarget target)
    {
        var title = string.IsNullOrWhiteSpace(target.Title) ? "Untitled" : target.Title.Trim();
        if (title.Length > MaximumTitleLength) title = title[..(MaximumTitleLength - 1)].TrimEnd() + "…";
        return "Add to “" + title + "”";
    }

    /// <summary>Replaces <paramref name="menu"/>'s items with the two choices.</summary>
    public static void Fill(ItemsControl menu, INotesDestinationSource source)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(source);
        menu.Items.Clear();
        var last = source.LastOpenedNote;
        var lastItem = Item(last is null ? NoLastNoteHeader : LastNoteHeader(last), () => source.AddToNotesAsync(last!.Id));
        lastItem.IsEnabled = last is not null;
        lastItem.ToolTip = last is null ? "There is no saved note to add to" : "Add to the end of the note you opened last";
        System.Windows.Automation.AutomationProperties.SetName(lastItem,
            last is null ? "Last opened note (none)" : "Add to the last opened note, " + last.Title);
        menu.Items.Add(lastItem);
        var newItem = Item(NewNoteHeader, () => source.AddToNotesAsync(null));
        newItem.ToolTip = "Add as a new note";
        menu.Items.Add(newItem);
    }

    /// <summary>Opens the choices as a small menu under <paramref name="placementTarget"/> (a button).</summary>
    public static ContextMenu Open(FrameworkElement placementTarget, INotesDestinationSource source)
    {
        ArgumentNullException.ThrowIfNull(placementTarget);
        var menu = new ContextMenu();
        menu.SetResourceReference(FrameworkElement.StyleProperty, "FloatingToolsSharedContextMenuStyle");
        Fill(menu, source);
        AnchoredMenu.Open(menu, placementTarget);
        return menu;
    }

    private static MenuItem Item(string header, Func<Task> choose)
    {
        // An underscore in a title is a character, not an access key.
        var item = new MenuItem { Header = header.Replace("_", "__", StringComparison.Ordinal) };
        item.SetResourceReference(FrameworkElement.StyleProperty, "FloatingToolsSharedMenuItemStyle");
        item.Click += async (_, e) =>
        {
            e.Handled = true;
            await choose();
        };
        return item;
    }

    private static void OnSourceChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not MenuItem item) return;
        item.SubmenuOpened -= OnSubmenuOpened;
        item.Items.Clear();
        if (e.NewValue is not INotesDestinationSource) return;
        // A submenu needs an item to open at all; the real ones are built when it opens.
        item.Items.Add(new MenuItem { Header = NewNoteHeader });
        item.SubmenuOpened += OnSubmenuOpened;
    }

    private static void OnSubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.OriginalSource) || sender is not MenuItem item || GetSource(item) is not { } source) return;
        Fill(item, source);
    }
}
