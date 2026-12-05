using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>Application settings: language, appearance, AI (its own view), tool order and shortcuts.</summary>
public partial class ApplicationSettingsView : UserControl
{
    private const string ToolDragFormat = "FloatingTools.ToolOrder";
    private Point? _dragStart;
    private ToolId? _dragTool;

    public ApplicationSettingsView()
    {
        InitializeComponent();
    }

    /// <summary>Scrolls a section of Settings into view (the Controller's page.open settings_*).</summary>
    internal void BringSectionIntoView(Services.Controller.ControllerPage page)
    {
        FrameworkElement section = page switch
        {
            Services.Controller.ControllerPage.SettingsAi => AiSection,
            Services.Controller.ControllerPage.SettingsToolOrder => ToolOrderSection,
            Services.Controller.ControllerPage.SettingsShortcuts => ShortcutsSection,
            Services.Controller.ControllerPage.SettingsController => ControllerSection,
            _ => GeneralSection,
        };
        // The section's top first: a tall section is shown from its heading.
        section.BringIntoView(new Rect(0, 0, Math.Max(1, section.ActualWidth), Math.Min(Math.Max(1, section.ActualHeight), 120)));
    }

    private ToolOrderSettingsViewModel? ToolOrder => ToolOrderSection.DataContext as ToolOrderSettingsViewModel;

    private ShortcutSettingsViewModel? Shortcuts => ShortcutsSection.DataContext as ShortcutSettingsViewModel;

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
        if (modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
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

    // ------------------------------------------------------------------ shortcut recorder

    private void ShortcutRecorderButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (Shortcuts is not { } shortcuts || sender is not FrameworkElement { DataContext: ShortcutSettingItem item }) return;
        if (item.IsRecording) shortcuts.CancelRecording();
        else shortcuts.BeginRecording(item);
    }

    private void ShortcutRecorderButton_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Shortcuts is not { } shortcuts || sender is not FrameworkElement { DataContext: ShortcutSettingItem { IsRecording: true } item }) return;
        // Every key goes to the recorder while it listens (Alt+F4, Tab and the like included).
        e.Handled = true;
        var gesture = ShortcutGesture.FromKeyEvent(e, Keyboard.Modifiers);
        if (gesture.IsModifierKeyOnly) return;
        if (gesture.Modifiers == ModifierKeys.None && gesture.Key == Key.Escape)
        {
            shortcuts.CancelRecording();
            return;
        }

        if (gesture.Modifiers == ModifierKeys.None && gesture.Key == Key.Back)
        {
            shortcuts.Assign(item, null);
            return;
        }

        shortcuts.Assign(item, gesture);
    }

    private void ShortcutRecorderButton_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ShortcutSettingItem { IsRecording: true } }) Shortcuts?.CancelRecording();
    }
}
