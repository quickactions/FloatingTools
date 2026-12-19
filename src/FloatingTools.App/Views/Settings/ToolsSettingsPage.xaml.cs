using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views.Settings;

/// <summary>A row that opens a tool's own settings page (its words follow the app language).</summary>
public sealed partial class ToolSettingsLinkRow(SettingsToolLink link) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public SettingsToolLink Link { get; } = link;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _name = "";

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _automationName = "";

    internal void UseText(SettingsStrings text)
    {
        Name = Link switch
        {
            SettingsToolLink.TranslationSettings => text.TranslationSettings,
            SettingsToolLink.NotesSettings => text.NotesSettings,
            SettingsToolLink.QuickChatSettings => text.QuickChatSettings,
            _ => text.CalendarSettings,
        };
        AutomationName = text.OpenToolSettings(Name);
    }
}

/// <summary>Settings → Tools: the tool order (drag, arrows, Alt+Up/Down) and links to each tool's settings.</summary>
public partial class ToolsSettingsPage : UserControl
{
    private const string ToolDragFormat = "FloatingTools.ToolOrder";
    private Point? _dragStart;
    private ToolId? _dragTool;

    public ToolsSettingsPage()
    {
        InitializeComponent();
        ToolSettingsLinks.ItemsSource = _links;
        UseText(SettingsStrings.English);
        // The rows follow the language of the Settings view that shows this page.
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SettingsViewModel old) old.Navigation.PropertyChanged -= OnNavigationChanged;
            if (e.NewValue is SettingsViewModel settings)
            {
                settings.Navigation.PropertyChanged += OnNavigationChanged;
                UseText(settings.Navigation.Text);
            }
        };
    }

    private readonly ToolSettingsLinkRow[] _links =
    [
        new(SettingsToolLink.TranslationSettings),
        new(SettingsToolLink.NotesSettings),
        new(SettingsToolLink.QuickChatSettings),
        new(SettingsToolLink.CalendarSettings),
    ];

    private void OnNavigationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsNavigationViewModel.Text) && sender is SettingsNavigationViewModel navigation)
            UseText(navigation.Text);
    }

    private void UseText(SettingsStrings text)
    {
        foreach (var row in _links) row.UseText(text);
    }

    private ToolOrderSettingsViewModel? ToolOrder => ToolOrderSection.DataContext as ToolOrderSettingsViewModel;
    // ------------------------------------------------------------------ tool order: drag and drop

    private void ToolOrderRow_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // The row's arrow buttons act on their own; a press elsewhere on the row may start a drag.
        if (IsWithinButton(e.OriginalSource as DependencyObject)) return;
        if (sender is FrameworkElement { DataContext: ToolOrderItem item } row)
        {
            _dragStart = e.GetPosition(this);
            _dragTool = item.Tool;
            row.Focus();
        }
    }

    private void ToolOrderRow_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // The page's ScrollViewer focuses itself on an unhandled press, which took focus away
        // from the row just clicked, so Alt+Up / Alt+Down did nothing after a click.
        if (!IsWithinButton(e.OriginalSource as DependencyObject)) e.Handled = true;
    }

    private void ToolOrderRow_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _dragTool is not { } tool || e.LeftButton != MouseButtonState.Pressed) return;
        var position = e.GetPosition(this);
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _dragStart = null;
        _dragTool = null;
        if (sender is not DependencyObject row) return;
        row.SetValue(OpacityProperty, 0.55);
        try
        {
            DragDrop.DoDragDrop(row, new DataObject(ToolDragFormat, tool), DragDropEffects.Move);
        }
        finally
        {
            row.SetValue(OpacityProperty, 1.0);
            HideDropIndicator();
        }
    }

    private void ToolOrderList_OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ToolDragFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        var (index, y) = DropTarget(e.GetPosition(ToolOrderList));
        ToolOrderDropIndicator.Width = ToolOrderList.ActualWidth;
        Canvas.SetTop(ToolOrderDropIndicator, Math.Max(0, y - 1));
        ToolOrderDropIndicator.Visibility = Visibility.Visible;
        ToolOrderDropIndicator.Tag = index;
        e.Handled = true;
    }

    private void ToolOrderList_OnDragLeave(object sender, DragEventArgs e)
    {
        // Leaving for a child row raises DragLeave too: hide only when the pointer is outside.
        var point = e.GetPosition(ToolOrderList);
        if (point.X < 0 || point.Y < 0 || point.X > ToolOrderList.ActualWidth || point.Y > ToolOrderList.ActualHeight)
            HideDropIndicator();
    }

    private void ToolOrderList_OnDrop(object sender, DragEventArgs e)
    {
        HideDropIndicator();
        if (ToolOrder is not { } order || e.Data.GetData(ToolDragFormat) is not ToolId tool) return;
        var (gap, _) = DropTarget(e.GetPosition(ToolOrderList));
        // A gap index counts the dragged row itself: past its own place, one less.
        var current = order.Find(tool)?.Position - 1 ?? 0;
        var target = gap > current ? gap - 1 : gap;
        order.MoveTo(tool, target);
        e.Handled = true;
        Dispatcher.BeginInvoke(() => FocusToolRow(tool));
    }

    /// <summary>The gap (0…count) nearest the pointer, and its y position in the list.</summary>
    internal (int Index, double Y) DropTarget(Point point)
    {
        var count = ToolOrderList.Items.Count;
        for (var index = 0; index < count; index++)
        {
            if (ToolOrderList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container) continue;
            var top = container.TranslatePoint(new Point(0, 0), ToolOrderList).Y;
            var middle = top + container.ActualHeight / 2;
            if (point.Y < middle) return (index, top);
        }

        return (count, ToolOrderList.ActualHeight);
    }

    private void HideDropIndicator()
    {
        ToolOrderDropIndicator.Visibility = Visibility.Collapsed;
        ToolOrderDropIndicator.Tag = null;
    }

    // ------------------------------------------------------------------ tool order: keyboard

    private void ToolOrderRow_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (ToolOrder is not { } order || sender is not FrameworkElement { DataContext: ToolOrderItem item }) return;
        var key = ShortcutGesture.RealKey(e);
        var modifiers = Keyboard.Modifiers;
        var moveKeys = ShortcutCatalog.Find(ShortcutIds.MoveTool)!.Defaults; // up, down
        if (moveKeys.Contains(new ShortcutGesture(key, modifiers)))
        {
            order.MoveTo(item.Tool, item.Position - 1 + (key == Key.Up ? -1 : 1));
            e.Handled = true;
            Dispatcher.BeginInvoke(() => FocusToolRow(item.Tool));
            return;
        }

        if (modifiers == ModifierKeys.None && key is Key.Up or Key.Down)
        {
            // Up and Down move between the rows.
            var next = item.Position - 1 + (key == Key.Up ? -1 : 1);
            if (next >= 0 && next < order.Items.Count) FocusToolRow(order.Items[next].Tool);
            e.Handled = true;
        }
    }

    internal void FocusToolRow(ToolId tool)
    {
        if (ToolOrder?.Find(tool) is not { } item) return;
        if (ToolOrderList.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject container) return;
        FindRow(container)?.Focus();
    }

    internal static Border? FindRow(DependencyObject root)
    {
        if (root is Border { Name: "ToolOrderRow" } border) return border;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindRow(VisualTreeHelper.GetChild(root, index)) is { } found) return found;
        }

        return null;
    }

    private static bool IsWithinButton(DependencyObject? element)
    {
        for (var current = element; current is not null; current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is Button) return true;
            if (current is Border { Name: "ToolOrderRow" }) return false;
        }

        return false;
    }
}
