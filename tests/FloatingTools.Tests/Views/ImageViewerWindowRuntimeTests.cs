using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class ImageViewerWindowRuntimeTests
{
    private static readonly MonitorWorkArea Monitor = new("test",
        new PixelRect(-10000, -10000, -9100, -9400), new PixelRect(-10000, -10000, -9100, -9400), 1, true);
    private static ImageViewerItem[] Items => [new(Guid.NewGuid(), Path.Combine(Path.GetTempPath(), "a.png"), "Image 1"),
        new(Guid.NewGuid(), Path.Combine(Path.GetTempPath(), "b.png"), "מדריך WPF"),
        new(Guid.NewGuid(), Path.Combine(Path.GetTempPath(), "c.png"), "Last diagram")];

    [Fact]
    public void OpeningOnMiddleItemShowsTitleCounterAndPhysicalNavigationControls()
        => Run(viewer =>
        {
            Assert.Equal(1, viewer.CurrentIndex);
            Assert.Equal(Items[1].AssetPath, viewer.ImagePath);
            Assert.Equal("מדריך WPF", viewer.DisplayTitle);
            Assert.Equal("2 / 3", Counter(viewer).Text);
            Assert.Equal("Image 2 of 3", AutomationProperties.GetName(Counter(viewer)));
            Assert.Equal("מדריך WPF", AutomationProperties.GetName((TextBlock)viewer.FindName("ImageTitle")));
            Assert.Equal(FlowDirection.LeftToRight, viewer.FlowDirection);
            var previous = Button(viewer, "PreviousButton"); var next = Button(viewer, "NextButton");
            Assert.Equal(38, previous.ActualWidth); Assert.Equal(38, previous.ActualHeight);
            Assert.Equal(38, next.ActualWidth); Assert.Equal(Visibility.Visible, previous.Visibility);
            Assert.Equal("Previous image", AutomationProperties.GetName(previous));
            Assert.Equal("Next image", AutomationProperties.GetName(next));
            Assert.Equal("Close image viewer", AutomationProperties.GetName(Button(viewer, "CloseButton")));
            var image = (Image)viewer.FindName("ViewerImage");
            Assert.Equal(Stretch.Uniform, image.Stretch);
            Assert.True(previous.TranslatePoint(new Point(previous.ActualWidth, 0), viewer).X <= image.Margin.Left);
            Assert.True(next.TranslatePoint(new Point(), viewer).X >= viewer.ActualWidth - image.Margin.Right);
        });

    [Theory]
    [InlineData("PreviousButton", 0, "1 / 3", "Image 1")]
    [InlineData("NextButton", 2, "3 / 3", "Last diagram")]
    public void NavigationClickUpdatesImageTitleCounterAndDoesNotClose(string name, int index, string counter, string title)
        => Run(viewer =>
        {
            Button(viewer, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Drain(viewer);
            Assert.Equal(index, viewer.CurrentIndex);
            Assert.Equal(Items[index].AssetPath, viewer.ImagePath);
            Assert.Equal(title, ((TextBlock)viewer.FindName("ImageTitle")).Text);
            Assert.Equal(counter, Counter(viewer).Text);
            Assert.Equal($"Image {index + 1} of 3", AutomationProperties.GetName(Counter(viewer)));
            Assert.True(viewer.IsVisible);
        });

    [Theory]
    [InlineData(Key.Left, 0)]
    [InlineData(Key.Right, 2)]
    [InlineData(Key.Home, 0)]
    [InlineData(Key.End, 2)]
    public void RoutedKeyboardNavigationUsesPhysicalKeys(Key key, int index)
        => Run(viewer =>
        {
            PressKey(viewer, key); Drain(viewer);
            Assert.Equal(index, viewer.CurrentIndex);
            Assert.True(viewer.IsVisible);
        });

    [Theory]
    [InlineData(0, Key.Left, "PreviousButton")]
    [InlineData(2, Key.Right, "NextButton")]
    public void EndsDisableArrowAndNeverWrapOrClose(int index, Key key, string disabled)
        => Run(viewer =>
        {
            viewer.NavigateTo(index); Drain(viewer);
            var button = Button(viewer, disabled);
            Assert.False(button.IsEnabled);
            Assert.Equal((double)Application.Current.FindResource("FloatingToolsOpacityDisabled"), button.Opacity);
            for (var i = 0; i < 3; i++) PressKey(viewer, key);
            Assert.Equal(index, viewer.CurrentIndex);
            // Mouse down over a disabled control still must not count as backdrop.
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseDownEvent });
            Assert.True(viewer.IsVisible);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleImageHidesArrowsAndCounterAndKeepsQuickChatTitlePrivate(bool notesMode)
        => WpfTestApplication.Run(() =>
        {
            var path = Items[0].AssetPath;
            var viewer = notesMode ? new ImageViewerWindow([new(Guid.NewGuid(), path, "Image 1")], 0, Monitor)
                : new ImageViewerWindow(path, Monitor);
            try
            {
                viewer.Show(); Drain(viewer);
                Assert.Equal(path, viewer.ImagePath);
                Assert.False(viewer.IsGallery);
                Assert.Equal(Visibility.Collapsed, Button(viewer, "PreviousButton").Visibility);
                Assert.Equal(Visibility.Collapsed, Button(viewer, "NextButton").Visibility);
                Assert.Equal(Visibility.Collapsed, Counter(viewer).Visibility);
                Assert.Equal(notesMode ? Visibility.Visible : Visibility.Collapsed,
                    ((FrameworkElement)viewer.FindName("GalleryHeading")).Visibility);
                Assert.False(viewer.HandleNavigationKey(Key.Right));
                Assert.DoesNotContain(Path.GetFileName(path), viewer.DisplayTitle);
            }
            finally { viewer.Close(); }
        });

    [Theory]
    [InlineData("Esc")]
    [InlineData("Close")]
    [InlineData("Backdrop")]
    public void ExistingCloseActionsStillClose(string action)
        => Run(viewer =>
        {
            if (action == "Esc") PressKey(viewer, Key.Escape);
            else if (action == "Close") Button(viewer, "CloseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            else ((Grid)viewer.FindName("ViewerRoot")).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseDownEvent });
            Assert.False(viewer.IsVisible);
        });

    [Fact]
    public void ImageClickDoesNotCloseAndNavigationRemainsAvailable()
        => Run(viewer =>
        {
            ((Image)viewer.FindName("ViewerImage")).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseDownEvent });
            Assert.True(viewer.IsVisible);
            Button(viewer, "NextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(viewer.IsVisible);
            Assert.Equal(2, viewer.CurrentIndex);
        });

    [Fact]
    public void TabCyclesInteractiveControlsAndSkipsDisabledEnds()
        => Run(viewer =>
        {
            var previous = Button(viewer, "PreviousButton"); var next = Button(viewer, "NextButton");
            var close = Button(viewer, "CloseButton");
            Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation((Grid)viewer.FindName("ViewerRoot")));
            viewer.Activate(); previous.Focus(); Drain(viewer);
            Assert.Same(previous, Keyboard.FocusedElement);
            previous.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Assert.Same(next, Keyboard.FocusedElement);
            next.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Assert.Same(close, Keyboard.FocusedElement);
            close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Assert.Same(previous, Keyboard.FocusedElement);
            viewer.NavigateTo(0); Drain(viewer); close.Focus();
            close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Assert.Same(next, Keyboard.FocusedElement);
        });

    [Fact]
    public void ViewerDefensivelyFreezesTheProvidedListAndIgnoresNoOpNavigation()
        => WpfTestApplication.Run(() =>
        {
            var items = Items.ToList();
            var viewer = new ImageViewerWindow(items, 1, Monitor);
            try
            {
                items.Clear();
                Assert.Equal("2 / 3", viewer.Counter);
                var changes = 0; viewer.PropertyChanged += (_, _) => changes++;
                viewer.NavigateTo(1); Assert.Equal(0, changes);
                viewer.NavigateTo(-10); Assert.Equal(0, viewer.CurrentIndex);
                changes = 0; viewer.NavigateTo(-1); Assert.Equal(0, changes);
            }
            finally { viewer.Close(); }
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void NavigationResolvesSharedSurfaceFocusAndThemeResources(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var viewer = new ImageViewerWindow(Items, 1, Monitor);
            try
            {
                viewer.Show(); Drain(viewer);
                var button = Button(viewer, "NextButton");
                var surface = Assert.IsType<SolidColorBrush>(button.Background);
                Assert.Equal(0.75, surface.Opacity);
                Assert.Equal((Color)Application.Current.FindResource("FloatingToolsColorSurfaceControl"), surface.Color);
                Assert.Equal(Color.FromRgb(241, 241, 242),
                    Assert.IsType<SolidColorBrush>(((TextBlock)viewer.FindName("ImageTitle")).Foreground).Color);
                Assert.NotNull(button.FocusVisualStyle);
                Assert.NotNull(button.Template.FindName("ButtonSurface", button));
            }
            finally { viewer.Close(); }
        });

    [Fact]
    public void NavigationActuallyLoadsEachImageWithoutLockingTheAsset()
        => WpfTestApplication.Run(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), $"viewer-load-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            ImageViewerWindow? viewer = null;
            try
            {
                var paths = Enumerable.Range(0, 3).Select(index => Path.Combine(folder, $"{index}.png")).ToArray();
                foreach (var path in paths)
                    File.WriteAllBytes(path, Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScL/nwAAAABJRU5ErkJggg=="));
                viewer = new ImageViewerWindow(paths.Select((path, i) => new ImageViewerItem(Guid.NewGuid(), path, $"Image {i + 1}")).ToArray(), 1, Monitor);
                viewer.Show(); Drain(viewer);
                foreach (var index in new[] { 1, 2, 0 })
                {
                    viewer.NavigateTo(index); Drain(viewer);
                    var source = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(
                        ((Image)viewer.FindName("ViewerImage")).Source);
                    Assert.Equal(new Uri(paths[index]), source.UriSource);
                    Assert.True(source.IsFrozen);
                    using var stream = File.Open(paths[index], FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
            }
            finally { viewer?.Close(); Directory.Delete(folder, true); }
        });

    private static Button Button(ImageViewerWindow viewer, string name) => (Button)viewer.FindName(name);
    private static TextBlock Counter(ImageViewerWindow viewer) => (TextBlock)viewer.FindName("ImageCounter");
    private static void PressKey(ImageViewerWindow viewer, Key key) => viewer.RaiseEvent(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(viewer)!, 0, key)
        { RoutedEvent = UIElement.PreviewKeyDownEvent });
    private static void Drain(Window viewer)
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        if (viewer.IsVisible) viewer.UpdateLayout();
    }
    private static void Run(Action<ImageViewerWindow> assertion) => WpfTestApplication.Run(() =>
    {
        var viewer = new ImageViewerWindow(Items, 1, Monitor);
        try { viewer.Show(); Drain(viewer); assertion(viewer); }
        finally { viewer.Close(); }
    });
}
