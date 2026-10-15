using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.Tests.SharedUi.Controls;

/// <summary>
/// A header menu closes on a press outside it, but a dropdown inside the menu belongs to the
/// menu: pressing one of its items (shown in a separate popup window) is inside (N7).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class ToolHeaderOutsideClickTests
{
    [Fact]
    public void APressOnADropdownItemInTheMenu_IsInside_APressElsewhereCloses() => WpfTestApplication.Run(() =>
    {
        var combo = new ComboBox
        {
            Style = (Style)Application.Current.FindResource("SettingsComboBoxStyle"),
            ItemsSource = Enumerable.Range(1, 12).Select(index => $"Choice {index}").ToList(),
            SelectedIndex = 0
        };
        var menu = new Border { Child = new StackPanel { Children = { combo } }, Height = 120 };
        var outside = new Border { Height = 40, Background = Brushes.Gray };
        var header = new ToolHeaderControl
        {
            Title = "Tool",
            Style = (Style)Application.Current.FindResource("FloatingToolsSharedToolHeaderStyle"),
            ExpandedContentRoot = menu
        };
        var layout = new StackPanel { Children = { header, menu, outside } };
        var window = new Window { Content = layout, Width = 300, Height = 300, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            header.IsMenuOpen = true;
            Drain(window);
            combo.IsDropDownOpen = true;
            Drain(window);

            var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(3);
            var windowSaw = 0;
            window.PreviewMouseLeftButtonDown += (_, _) => windowSaw++;
            Press(item);
            Assert.Equal(1, windowSaw);                       // the press reached the outside-click check…
            Assert.True(header.IsMenuOpen, "…and a dropdown item belongs to the menu");
            Press(combo);
            Assert.True(header.IsMenuOpen);

            combo.IsDropDownOpen = false;
            Drain(window);
            Press(outside);
            Assert.False(header.IsMenuOpen, "a press truly outside still closes it");
        }
        finally
        {
            window.Close();
        }
    });

    // PreviewMouseLeftButtonDown is raised element by element along the PreviewMouseDown
    // route, which from a dropdown item runs out of its popup to the window, as a real press.
    private static void Press(UIElement target)
    {
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
    }

    private static void Drain(Window window)
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        window.UpdateLayout();
    }
}
