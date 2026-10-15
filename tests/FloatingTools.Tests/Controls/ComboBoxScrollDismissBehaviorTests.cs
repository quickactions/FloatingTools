using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FloatingTools.App.Controls;

namespace FloatingTools.Tests.Controls;

[Collection(WpfResourceCollection.Name)]
public sealed class ComboBoxScrollDismissBehaviorTests
{
    [Fact]
    public void OwningScrollViewerScroll_ClosesDropDownAndPreservesSelection()
    {
        RunOnSta(() =>
        {
            var comboBox = new ComboBox
            {
                ItemsSource = new[] { "Sol", "Terra", "Luna" },
                SelectedIndex = 1
            };
            ComboBoxScrollDismissBehavior.SetIsEnabled(comboBox, true);

            var content = new StackPanel();
            content.Children.Add(comboBox);
            content.Children.Add(new Border { Height = 800 });
            var scrollViewer = new ScrollViewer
            {
                Height = 120,
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var window = new Window
            {
                Width = 240,
                Height = 160,
                ShowInTaskbar = false,
                Content = scrollViewer
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                var selectedItem = comboBox.SelectedItem;
                comboBox.IsDropDownOpen = true;

                scrollViewer.ScrollToVerticalOffset(80);
                window.Dispatcher.Invoke(
                    DispatcherPriority.Background,
                    static () => { });

                Assert.False(comboBox.IsDropDownOpen);
                Assert.Same(selectedItem, comboBox.SelectedItem);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void OuterScrollViewerScroll_ClosesDropDownInsideNestedViewer()
    {
        RunOnSta(() =>
        {
            var comboBox = new ComboBox
            {
                ItemsSource = new[] { "Automatic", "English", "Hebrew" },
                SelectedIndex = 0
            };
            ComboBoxScrollDismissBehavior.SetIsEnabled(comboBox, true);

            var innerContent = new StackPanel();
            innerContent.Children.Add(comboBox);
            innerContent.Children.Add(new Border { Height = 200 });
            var innerViewer = new ScrollViewer
            {
                Height = 220,
                Content = innerContent
            };
            var outerContent = new StackPanel();
            outerContent.Children.Add(innerViewer);
            outerContent.Children.Add(new Border { Height = 600 });
            var outerViewer = new ScrollViewer
            {
                Height = 120,
                Content = outerContent
            };
            var window = new Window
            {
                Width = 240,
                Height = 160,
                ShowInTaskbar = false,
                Content = outerViewer
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                comboBox.IsDropDownOpen = true;

                outerViewer.ScrollToVerticalOffset(80);
                window.Dispatcher.Invoke(
                    DispatcherPriority.Background,
                    static () => { });

                Assert.False(comboBox.IsDropDownOpen);
                Assert.Equal("Automatic", comboBox.SelectedItem);
            }
            finally
            {
                window.Close();
            }
        });
    }

    // N7 correction: ScrollChanged bubbles. The dropdown's own item list scrolls when an item
    // is focused (the selected one on open, the hovered one while the pointer moves); that
    // event reached the page's viewer and used to close the dropdown under the pointer.
    [Fact]
    public void TheDropDownsOwnListScrolling_NeverClosesIt_AndThePageStaysPut() => WpfTestApplication.Run(() =>
    {
        var (window, page, comboBox) = LongListInScrollingPage();
        try
        {
            page.ScrollToVerticalOffset(60);
            Drain(window);
            comboBox.IsDropDownOpen = true;
            Drain(window);
            var list = DropDownScrollViewer(comboBox);
            Assert.True(list.ScrollableHeight > 0, "the item list scrolls");

            list.ScrollToVerticalOffset(list.ScrollableHeight / 2); // what focusing a far item does
            Drain(window);
            Assert.True(comboBox.IsDropDownOpen);
            Assert.Equal(60, page.VerticalOffset);

            // Focusing items (hover) inside the open list: still open, the page never moves.
            foreach (var index in new[] { 150, 151, 5 })
            {
                comboBox.UpdateLayout();
                list.ScrollToVerticalOffset(index * 20);
                Drain(window);
                ((ComboBoxItem?)comboBox.ItemContainerGenerator.ContainerFromIndex(index))?.Focus();
                Drain(window);
            }

            Assert.True(comboBox.IsDropDownOpen);
            Assert.Equal(60, page.VerticalOffset);

            page.ScrollToVerticalOffset(120); // the page itself scrolling still dismisses
            Drain(window);
            Assert.False(comboBox.IsDropDownOpen);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ANestedOwnerScrollingItself_StillDismisses() => WpfTestApplication.Run(() =>
    {
        var comboBox = new ComboBox { ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0 };
        ComboBoxScrollDismissBehavior.SetIsEnabled(comboBox, true);
        var inner = new StackPanel();
        inner.Children.Add(comboBox);
        inner.Children.Add(new Border { Height = 400 });
        var innerViewer = new ScrollViewer { Height = 120, Content = inner };
        var outer = new StackPanel();
        outer.Children.Add(innerViewer);
        outer.Children.Add(new Border { Height = 600 });
        var window = new Window { Width = 240, Height = 180, Left = -10000, ShowInTaskbar = false, ShowActivated = false,
            Content = new ScrollViewer { Height = 160, Content = outer } };
        try
        {
            window.Show();
            Drain(window);
            comboBox.IsDropDownOpen = true;
            innerViewer.ScrollToVerticalOffset(50); // an owner (not the outermost) moving the combo
            Drain(window);
            Assert.False(comboBox.IsDropDownOpen);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void TheKeyboard_StillWorks_DownMovesEnterChoosesEscCloses() => WpfTestApplication.Run(() =>
    {
        var (window, _, comboBox) = LongListInScrollingPage();
        try
        {
            window.Activate();
            comboBox.Focus();
            comboBox.SelectedIndex = 3;
            comboBox.IsDropDownOpen = true;
            Drain(window);
            Key(window, System.Windows.Input.Key.Down);
            Key(window, System.Windows.Input.Key.Down);
            Assert.True(comboBox.IsDropDownOpen);
            Key(window, System.Windows.Input.Key.Enter);
            Assert.False(comboBox.IsDropDownOpen);
            Assert.Equal(5, comboBox.SelectedIndex);

            comboBox.IsDropDownOpen = true;
            Drain(window);
            Key(window, System.Windows.Input.Key.Down);
            Key(window, System.Windows.Input.Key.Escape);
            Assert.False(comboBox.IsDropDownOpen);
            Assert.Equal(5, comboBox.SelectedIndex); // Esc keeps what was chosen
        }
        finally
        {
            window.Close();
        }
    });

    // The shared settings style, a long list (like the installed fonts), in a page that scrolls.
    private static (Window Window, ScrollViewer Page, ComboBox ComboBox) LongListInScrollingPage()
    {
        var comboBox = new ComboBox
        {
            Style = (Style)Application.Current.FindResource("SettingsComboBoxStyle"),
            ItemsSource = Enumerable.Range(0, 200).Select(index => $"Font {index:000}").ToList(),
            SelectedIndex = 150,
        };
        var content = new StackPanel();
        content.Children.Add(new Border { Height = 100 });
        content.Children.Add(comboBox);
        content.Children.Add(new Border { Height = 800 });
        var page = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var window = new Window { Width = 260, Height = 240, Left = -10000, Top = -10000, ShowInTaskbar = false,
            ShowActivated = false, Content = page };
        window.Show();
        Drain(window);
        return (window, page, comboBox);
    }

    private static ScrollViewer DropDownScrollViewer(ComboBox comboBox)
    {
        var popup = (System.Windows.Controls.Primitives.Popup)comboBox.Template.FindName("PART_Popup", comboBox);
        return Descendants(popup.Child).OfType<ScrollViewer>().First();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Key(Window window, System.Windows.Input.Key key)
    {
        var target = System.Windows.Input.Keyboard.FocusedElement ?? window;
        var source = PresentationSource.FromVisual(window)!;
        System.Windows.Input.InputManager.Current.ProcessInput(new System.Windows.Input.KeyEventArgs(
            System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent, Source = target });
        Drain(window);
    }

    private static void Drain(Window window)
    {
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, static () => { });
        window.UpdateLayout();
    }

    [Fact]
    public void SharedSettingsStyle_EnablesOnlyTheAffectedComboBoxes()
    {
        var xaml = File.ReadAllText(FindSharedStylePath());

        Assert.Contains(
            "<Setter Property=\"controls:ComboBoxScrollDismissBehavior.IsEnabled\" Value=\"True\" />",
            xaml);
        Assert.Contains("x:Key=\"SettingsComboBoxStyle\"", xaml);
        Assert.Contains("ContentTemplate=\"{Binding SelectionBoxItemTemplate,", xaml);
        Assert.Contains("<ItemsPresenter />", xaml);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw failure;
        }
    }

    private static string FindSharedStylePath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            {
                return Path.Combine(
                    directory.FullName,
                    "src",
                    "FloatingTools.App",
                    "SharedUi",
                    "Styles",
                    "SettingsComboBoxes.xaml");
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the FloatingTools solution.");
    }
}
