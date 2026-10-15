using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace FloatingTools.Tests.SharedUi.Controls;

/// <summary>
/// N7C: the shared settings dropdowns (global Settings, Translation, Quick Chat, Calendar,
/// Notes) show about five rows, then scroll; the template honours MaxDropDownHeight instead of
/// a fixed 220. Compact form selects fill a narrow column and stop at the shared form width.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class SettingsComboBoxSizingTests
{
    [Theory]
    [InlineData("SettingsComboBoxStyle")]
    [InlineData("CompactFormComboBoxStyle")]
    public void ALongList_ShowsFiveRows_ThenScrolls_AShortOneJustFits(string style) => WpfTestApplication.Run(() =>
    {
        var (window, longList) = Host(style, 40);
        try
        {
            Assert.Equal(148, longList.MaxDropDownHeight);
            longList.IsDropDownOpen = true;
            Drain(window);
            var (popup, scroller) = Parts(longList);
            Assert.True(popup.ActualHeight <= 148.5, $"{popup.ActualHeight}");
            Assert.Equal(5, Visible(longList, scroller));
            Assert.True(scroller.ScrollableHeight > 0);
            Assert.All(Containers(longList).Where(item => item.IsVisible), item => Assert.Equal(28, item.ActualHeight, 1));
            longList.IsDropDownOpen = false;
        }
        finally
        {
            window.Close();
        }

        var (shortWindow, shortList) = Host(style, 3);
        try
        {
            shortList.IsDropDownOpen = true;
            Drain(shortWindow);
            var (_, scroller) = Parts(shortList);
            Assert.Equal(0, scroller.ScrollableHeight);           // three choices: no scrollbar, no empty space
            Assert.Equal(3, Visible(shortList, scroller));
        }
        finally
        {
            shortWindow.Close();
        }
    });

    [Fact]
    public void AComboMayAskForMore_TheTemplateHonoursItsMaxDropDownHeight() => WpfTestApplication.Run(() =>
    {
        var (window, combo) = Host("SettingsComboBoxStyle", 40);
        try
        {
            combo.MaxDropDownHeight = 300;
            combo.IsDropDownOpen = true;
            Drain(window);
            var (popup, scroller) = Parts(combo);
            Assert.True(popup.ActualHeight > 220, $"{popup.ActualHeight}");
            Assert.True(Visible(combo, scroller) >= 10);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(260, 260)]   // a narrow column: the select fills it
    [InlineData(700, 300)]   // a wide one: it stops at the shared form width
    public void ACompactFormSelect_FillsANarrowColumn_AndStopsAtTheFormWidth(double column, double expected) => WpfTestApplication.Run(() =>
    {
        var combo = new ComboBox { Style = (Style)Application.Current.FindResource("CompactFormComboBoxStyle") };
        var form = new StackPanel { Width = column, Children = { combo } };
        var window = new Window { Content = form, Width = column + 40, Height = 200, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            Drain(window);
            Assert.Equal(expected, combo.ActualWidth, 1);
            Assert.Equal(HorizontalAlignment.Left, combo.HorizontalAlignment);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void TheSharedStyle_HasNoFixedDropDownHeight_AndUsesNamedSizes()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "FloatingTools.sln"))) root = Path.GetDirectoryName(root)!;
        var styles = File.ReadAllText(Path.Combine(root, "src", "FloatingTools.App", "SharedUi", "Styles", "SettingsComboBoxes.xaml"));
        Assert.DoesNotContain("MaxHeight=\"220\"", styles, StringComparison.Ordinal);
        Assert.Contains("RelativeSource={RelativeSource TemplatedParent}}", styles, StringComparison.Ordinal);
        Assert.Contains("{StaticResource FloatingToolsSizeDropDownMaxHeight}", styles, StringComparison.Ordinal);
        Assert.Contains("{StaticResource FloatingToolsSizeDropDownItemHeight}", styles, StringComparison.Ordinal);
        Assert.Contains("{StaticResource FloatingToolsSizeFormControlMaxWidth}", styles, StringComparison.Ordinal);
        Assert.DoesNotContain("Value=\"300\"", styles, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ N7D: containment

    [Theory]
    // box (top, bottom), page height → where the list opens, how tall it may be
    [InlineData(40, 70, 400, "Bottom", 148)]   // room below: as before
    [InlineData(330, 360, 400, "Top", 148)]    // no room below, room above: it opens upward
    [InlineData(60, 90, 180, "Bottom", 64)]    // room for neither: the roomier side, whole rows (2 × 28 + 8)
    [InlineData(100, 130, 180, "Top", 92)]     // above is roomier: 3 rows
    [InlineData(10, 40, 60, "Bottom", 64)]     // never fewer than two rows
    public void TheList_OpensWhereItFits_ElseWithFewerRows(double top, double bottom, double page, string mode, double maxHeight)
    {
        var placement = FloatingTools.App.Controls.ComboBoxContainmentBehavior.Decide(
            new Rect(14, top, 260, bottom - top), new Size(300, page), wanted: 148, row: 28, chrome: 8, gap: 3, cap: 148);
        Assert.Equal(Enum.Parse<PlacementMode>(mode), placement.Mode);
        Assert.Equal(maxHeight, placement.MaxHeight, 1);
        Assert.Equal(300 - 14 - FloatingTools.App.Controls.ComboBoxContainmentBehavior.EdgeMargin, placement.MaxWidth, 1); // never past the page's edge
    }

    [Fact]
    public void OnASettingsPage_AListNearTheBottomOpensUpward_InsideThePage() => WpfTestApplication.Run(() =>
    {
        var top = new ComboBox { Style = (Style)Application.Current.FindResource("CompactFormComboBoxStyle"),
            ItemsSource = Enumerable.Range(1, 40).Select(index => $"Choice {index}").ToList(), SelectedIndex = 0 };
        var bottom = new ComboBox { Style = (Style)Application.Current.FindResource("CompactFormComboBoxStyle"),
            ItemsSource = Enumerable.Range(1, 40).Select(index => $"Choice {index}").ToList(), SelectedIndex = 0 };
        var form = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        form.Children.Add(top);
        form.Children.Add(bottom);
        var shell = new FloatingTools.App.SharedUi.Controls.SettingsPageShell { Title = "Settings", Content = new StackPanel { Children = { new Border { Height = 0 } } } };
        var host = new Grid();
        host.Children.Add(shell);
        var window = new Window { Content = host, Width = 300, Height = 300, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            shell.Content = new Grid { Height = 230, Children = { form } };
            Drain(window);

            top.IsDropDownOpen = true;
            Drain(window);
            var (topPopup, topList) = (PopupOf(top), Parts(top).Popup);
            Assert.Equal(PlacementMode.Bottom, topPopup.Placement);
            Assert.Equal(148, topList.MaxHeight, 1);
            top.IsDropDownOpen = false;
            Drain(window);

            bottom.IsDropDownOpen = true;
            Drain(window);
            var (bottomPopup, bottomList) = (PopupOf(bottom), Parts(bottom).Popup);
            Assert.Equal(PlacementMode.Top, bottomPopup.Placement);           // no room below the last control
            Assert.Equal(new Thickness(0, 0, 0, 3), bottomList.Margin);       // the gap is on the box's side
            Assert.True(bottomList.MaxHeight <= 148);
            var box = bottom.TransformToAncestor(shell).TransformBounds(new Rect(bottom.RenderSize));
            Assert.True(box.Top - 3 - bottomList.MaxHeight >= 0, "the list fits above, inside the page");
            Assert.True(bottom.IsDropDownOpen);
        }
        finally
        {
            window.Close();
        }
    });

    private static Popup PopupOf(ComboBox combo) => (Popup)combo.Template.FindName("PART_Popup", combo);

    // ------------------------------------------------------------------ N7E: the user's video

    /// <summary>
    /// A long list in the shared template on a settings page that itself scrolls (the small
    /// panel), as in the user's video: the page's own smooth wheel heard the wheel first (it
    /// tunnels from outside in), scrolled the page, and the page's scrolling closed the list.
    /// </summary>
    private static (Window Window, ComboBox Combo, ScrollViewer Page) OnAScrollingSettingsPage()
    {
        var combo = new ComboBox { Style = (Style)Application.Current.FindResource("CompactFormComboBoxStyle"),
            ItemsSource = Enumerable.Range(1, 200).Select(index => $"Font {index}").ToList(), SelectedIndex = 100 };
        var form = new StackPanel();
        form.Children.Add(new Border { Height = 40 });
        form.Children.Add(combo);
        form.Children.Add(new Border { Height = 400 });                     // taller than the window: the page scrolls
        var shell = new FloatingTools.App.SharedUi.Controls.SettingsPageShell { Title = "Settings", Content = form };
        var window = new Window { Content = shell, Width = 300, Height = 260, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        Drain(window);
        var page = (ScrollViewer)shell.Template.FindName("BodyScrollViewer", shell);
        Assert.True(page.ScrollableHeight > 100, $"the page scrolls ({page.ScrollableHeight})");
        return (window, combo, page);
    }

    [Fact]
    public void ScrollingInsideAnOpenList_OnAScrollingPage_ScrollsTheList_AndItStaysOpen() => WpfTestApplication.Run(() =>
    {
        var (window, combo, page) = OnAScrollingSettingsPage();
        try
        {
            combo.IsDropDownOpen = true;
            Drain(window);
            Assert.True(combo.IsDropDownOpen);
            var (_, list) = Parts(combo);
            var item = Containers(combo).First(container => container.IsVisible);   // the pointer over an item

            double Wheel(params int[] deltas)
            {
                var before = list.VerticalOffset;
                foreach (var delta in deltas)
                {
                    item.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta)
                        { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                }

                Settle(window, list);
                return list.VerticalOffset - before;
            }

            Assert.Equal(20, Wheel(-120), 1);                                  // a mouse notch: the list moves…
            Assert.True(combo.IsDropDownOpen, "…and the list stays open");
            Assert.Equal(0, page.VerticalOffset);                              // the page under it never moved
            Assert.Equal(20, Wheel(-15, -15, -15, -15, -15, -15, -15, -15), 1); // touchpad steps: gradual
            Assert.True(combo.IsDropDownOpen);
            Assert.Equal(-20, Wheel(120), 1);                                   // and back up
            Assert.True(combo.IsDropDownOpen);
            Assert.Equal(0, page.VerticalOffset);

            var thumb = Descendants(list).OfType<Thumb>().First(part => part.IsVisible);
            var dragged = list.VerticalOffset;
            thumb.RaiseEvent(new DragDeltaEventArgs(0, 30));                    // the scrollbar's thumb
            Drain(window);
            Assert.True(list.VerticalOffset > dragged);
            Assert.True(combo.IsDropDownOpen);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void OnAScrollingPage_TheKeyboardAClickAndEscStillClose_AndThePagesOwnScrollStillDismisses() => WpfTestApplication.Run(() =>
    {
        var (window, combo, page) = OnAScrollingSettingsPage();
        try
        {
            combo.Focus();
            combo.IsDropDownOpen = true;
            Drain(window);
            Key(window, System.Windows.Input.Key.Down);                        // the keyboard moves the choice…
            Assert.True(combo.IsDropDownOpen, "…and the list stays open");
            Key(window, System.Windows.Input.Key.Enter);
            Assert.False(combo.IsDropDownOpen);
            Assert.Equal(101, combo.SelectedIndex);

            combo.IsDropDownOpen = true;
            Drain(window);
            Key(window, System.Windows.Input.Key.Escape);                      // Esc closes
            Assert.False(combo.IsDropDownOpen);

            combo.IsDropDownOpen = true;
            Drain(window);
            var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(102);
            item.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });                // a click on an item chooses it and closes
            Drain(window);
            Assert.Equal(102, combo.SelectedIndex);
            Assert.False(combo.IsDropDownOpen);

            combo.IsDropDownOpen = true;                                       // the page's own scrolling still dismisses
            Drain(window);
            page.ScrollToVerticalOffset(60);
            Drain(window);
            Assert.False(combo.IsDropDownOpen);
        }
        finally
        {
            window.Close();
        }
    });

    private static void Key(Window window, System.Windows.Input.Key key)
    {
        var source = PresentationSource.FromVisual(window)!;
        System.Windows.Input.InputManager.Current.ProcessInput(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key)
            { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent, Source = (object?)System.Windows.Input.Keyboard.FocusedElement ?? window });
        Drain(window);
    }

    // ------------------------------------------------------------------ N7D: the wheel

    [Fact]
    public void TheWheel_MovesTheListGradually_InProportionToEachStep_AndTheListStaysOpen() => WpfTestApplication.Run(() =>
    {
        var (window, combo) = Host("CompactFormComboBoxStyle", 120);
        try
        {
            combo.IsDropDownOpen = true;
            Drain(window);
            var (_, scroller) = Parts(combo);
            Assert.True(FloatingTools.App.Controls.SmoothWheelScrollBehavior.GetIsEnabled(scroller));

            double Wheel(params int[] deltas)
            {
                var before = scroller.VerticalOffset;
                foreach (var delta in deltas)
                {
                    scroller.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta)
                        { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                }

                Settle(window, scroller);
                return scroller.VerticalOffset - before;
            }

            // A mouse notch: 20 px (less than a row), where WPF's default jumps 48 (three lines).
            Assert.Equal(20, Wheel(-120), 1);
            // A precision touchpad's small steps move in proportion: eight 15s are one notch.
            Assert.Equal(2.5, Wheel(-15), 0.5);
            Assert.Equal(20, Wheel(-15, -15, -15, -15, -15, -15, -15, -15), 1);
            Assert.Equal(-20, Wheel(120), 1);
            Assert.True(combo.IsDropDownOpen, "its own scrolling never closes it");

            // The scrollbar's thumb still drags the list.
            var thumb = Descendants(scroller).OfType<Thumb>().First(item => item.IsVisible);
            var dragged = scroller.VerticalOffset;
            thumb.RaiseEvent(new DragDeltaEventArgs(0, 30));
            Drain(window);
            Assert.True(scroller.VerticalOffset > dragged);
            Assert.True(combo.IsDropDownOpen);
        }
        finally
        {
            window.Close();
        }
    });

    // Lets the smooth scroll run its frames until it settles.
    private static void Settle(Window window, ScrollViewer scroller)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        var last = double.NaN;
        while (DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            if (scroller.VerticalOffset == last && !FloatingTools.App.Controls.SmoothWheelScrollBehavior.IsUserScrollActive(scroller)) break;
            last = scroller.VerticalOffset;
        }

        Drain(window);
    }

    private static (Window Window, ComboBox Combo) Host(string style, int count)
    {
        var combo = new ComboBox
        {
            Style = (Style)Application.Current.FindResource(style),
            ItemsSource = Enumerable.Range(1, count).Select(index => $"Choice {index}").ToList(),
            SelectedIndex = 0
        };
        var form = new StackPanel { Width = 260, Children = { combo } };
        var window = new Window { Content = form, Width = 300, Height = 400, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        Drain(window);
        return (window, combo);
    }

    private static (FrameworkElement Popup, ScrollViewer Scroller) Parts(ComboBox combo)
    {
        var popup = (FrameworkElement)((Popup)combo.Template.FindName("PART_Popup", combo)).Child;
        return (popup, Descendants(popup).OfType<ScrollViewer>().First());
    }

    private static IEnumerable<ComboBoxItem> Containers(ComboBox combo) =>
        Enumerable.Range(0, combo.Items.Count).Select(index => combo.ItemContainerGenerator.ContainerFromIndex(index)).OfType<ComboBoxItem>();

    private static int Visible(ComboBox combo, ScrollViewer scroller)
    {
        var viewport = new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight);
        return Containers(combo).Count(item =>
        {
            if (!item.IsVisible) return false;
            var bounds = item.TransformToAncestor(scroller).TransformBounds(new Rect(item.RenderSize));
            bounds.Inflate(-0.5, -0.5);
            return viewport.Contains(bounds);
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Drain(Window window)
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        window.UpdateLayout();
    }
}
