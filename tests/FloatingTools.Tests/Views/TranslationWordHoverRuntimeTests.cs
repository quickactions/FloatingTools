using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using HoverPath = System.Windows.Shapes.Path;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class TranslationWordHoverRuntimeTests
{
    [Theory]
    [InlineData("Source")]
    [InlineData("Translation")]
    public void EligibleWordDrawsPassiveRoundedSurfaceAndCachesItsRange(string tag)
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, tag);
            Assert.True(EnglishWordHoverBehavior.GetIsEnabled(box));
            var index = box.Text.IndexOf("apply", StringComparison.Ordinal) + 2;
            var before = (box.SelectionStart, box.SelectionLength, box.CaretIndex,
                Keyboard.FocusedElement, box.Cursor);
            var scroller = (ScrollViewer)host.View.FindName("FeedScrollViewer");
            var scrollBefore = (scroller.VerticalOffset, scroller.ExtentHeight, scroller.ViewportHeight);

            EnglishWordHoverBehavior.UpdateAt(box, At(box, index));
            Assert.Equal(new EnglishWordSelection(index - 2, 5, "apply"),
                EnglishWordHoverBehavior.GetCurrentRange(box));
            Assert.True(TranslationToolView.TryCreateContextualWordTranslationRequest(
                box, At(box, index), out var request));
            Assert.Equal(EnglishWordHoverBehavior.GetCurrentRange(box)?.Word, request?.Word);
            var layer = Layer(box);
            var path = Assert.IsType<HoverPath>(Assert.Single(layer.Children));
            Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceHover"), path.Fill);
            Assert.False(layer.IsHitTestVisible);
            var geometry = Assert.IsType<GeometryGroup>(path.Data);
            var rectangle = Assert.IsType<RectangleGeometry>(Assert.Single(geometry.Children));
            Assert.Equal(3, rectangle.RadiusX);
            Assert.Equal(3, rectangle.RadiusY);
            var leading = box.GetRectFromCharacterIndex(index - 2);
            var trailing = box.GetRectFromCharacterIndex(index + 2, true);
            Assert.InRange(rectangle.Rect.Left, Math.Min(leading.Left, trailing.Left) - 3,
                Math.Min(leading.Left, trailing.Left) + 1);
            Assert.InRange(rectangle.Rect.Right, Math.Max(leading.Left, trailing.Left) - 1,
                Math.Max(leading.Left, trailing.Left) + 3);

            var builds = EnglishWordHoverBehavior.GetGeometryBuildCount(box);
            EnglishWordHoverBehavior.UpdateAt(box, At(box, index + 1));
            Assert.Equal(builds, EnglishWordHoverBehavior.GetGeometryBuildCount(box));
            Assert.Same(path, Assert.Single(layer.Children));
            Assert.Equal(before, (box.SelectionStart, box.SelectionLength, box.CaretIndex,
                Keyboard.FocusedElement, box.Cursor));
            Assert.Equal(scrollBefore,
                (scroller.VerticalOffset, scroller.ExtentHeight, scroller.ViewportHeight));
            Assert.Equal(Cursors.IBeam, box.Cursor);
        });

    [Fact]
    public void MovingToAnotherWordOrIneligibleTextUpdatesOrClears()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, "Source");
            EnglishWordHoverBehavior.UpdateAt(box, At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2));
            Assert.Single(Layer(box).Children);

            EnglishWordHoverBehavior.UpdateAt(box, At(box, box.Text.IndexOf("today", StringComparison.Ordinal) + 2));
            Assert.Equal("today", EnglishWordHoverBehavior.GetCurrentRange(box)?.Word);
            EnglishWordHoverBehavior.UpdateAt(box, At(box, box.Text.IndexOf("שלום", StringComparison.Ordinal) + 1));
            Assert.Empty(Layer(box).Children);
            Assert.Null(EnglishWordHoverBehavior.GetCurrentRange(box));
        });

    [Fact]
    public void MouseLeaveTextChangeSizeAndActiveSelectionClearWithoutTouchingSelection()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, "Source");
            var point = At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2);
            EnglishWordHoverBehavior.UpdateAt(box, point);
            box.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            { RoutedEvent = UIElement.MouseLeaveEvent });
            Assert.Empty(Layer(box).Children);

            EnglishWordHoverBehavior.UpdateAt(box, point);
            box.Select(box.Text.IndexOf("apply", StringComparison.Ordinal), 5);
            Assert.Empty(Layer(box).Children);
            Assert.Equal("apply", box.SelectedText);
            EnglishWordHoverBehavior.UpdateAt(box, point);
            Assert.Empty(Layer(box).Children);
            box.Select(0, 0);
            EnglishWordHoverBehavior.UpdateAt(box, point, leftPressed: true);
            Assert.Empty(Layer(box).Children);

            EnglishWordHoverBehavior.UpdateAt(box, point);
            Assert.Single(Layer(box).Children);
            box.SetCurrentValue(TextBox.TextProperty, box.Text + " more");
            Assert.Empty(Layer(box).Children);
            EnglishWordHoverBehavior.UpdateAt(box, point);
            host.Window.Width += 30;
            host.Window.UpdateLayout();
            Assert.Empty(Layer(box).Children);
        });

    [Fact]
    public void StationaryPointerReacquiresHoverAfterSizeChangeWithoutClickOrMouseMove()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, "Source");
            var point = At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2);
            EnglishWordHoverBehavior.SetPointerProbe(box,
                () => new EnglishWordHoverBehavior.PointerSnapshot(true, point, false));
            EnglishWordHoverBehavior.UpdateAt(box, point);
            Assert.Single(Layer(box).Children);
            var builds = EnglishWordHoverBehavior.GetGeometryBuildCount(box);
            var selection = (box.SelectionStart, box.SelectionLength, box.CaretIndex);

            // WPF clears on a transient remeasure while the pointer has not moved.
            // No click, MouseMove, or direct UpdateAt follows this size change.
            box.Width = box.ActualWidth - 40;
            host.Window.UpdateLayout();
            box.Dispatcher.Invoke(() => { },
                System.Windows.Threading.DispatcherPriority.Background);

            Assert.Equal("apply", EnglishWordHoverBehavior.GetCurrentRange(box)?.Word);
            Assert.Single(Layer(box).Children);
            Assert.True(EnglishWordHoverBehavior.GetGeometryBuildCount(box) > builds);
            Assert.Equal(selection, (box.SelectionStart, box.SelectionLength, box.CaretIndex));
        });

    [Fact]
    public void EndingSuppressionReacquiresStationaryPointerWithoutClick()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, "Source");
            var point = At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2);
            EnglishWordHoverBehavior.SetPointerProbe(box,
                () => new EnglishWordHoverBehavior.PointerSnapshot(true, point, false));
            EnglishWordHoverBehavior.UpdateAt(box, point);
            host.ViewModel.IsTranslating = true;
            Assert.Empty(Layer(box).Children);

            host.ViewModel.IsTranslating = false;
            box.Dispatcher.Invoke(() => { },
                System.Windows.Threading.DispatcherPriority.Background);
            Assert.Equal("apply", EnglishWordHoverBehavior.GetCurrentRange(box)?.Word);
            Assert.Single(Layer(box).Children);
        });

    [Fact]
    public void DataContextChangeAndHidingClearHoverAndShowingCanResolveAgain()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, "Source");
            var point = At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2);
            EnglishWordHoverBehavior.UpdateAt(box, point);
            Assert.Single(Layer(box).Children);
            var entry = box.DataContext;
            box.DataContext = new object();
            Assert.Empty(Layer(box).Children);
            box.DataContext = entry;
            host.Window.UpdateLayout();
            EnglishWordHoverBehavior.UpdateAt(box, At(box,
                box.Text.IndexOf("apply", StringComparison.Ordinal) + 2));
            Assert.Single(Layer(box).Children);
            host.Window.Hide();
            Assert.Null(EnglishWordHoverBehavior.GetCurrentRange(box));
            host.Window.Show();
            host.Window.UpdateLayout();
            EnglishWordHoverBehavior.UpdateAt(box, At(box,
                box.Text.IndexOf("apply", StringComparison.Ordinal) + 2));
            Assert.Single(Layer(box).Children);
        });

    [Fact]
    public void TranslatingSuppressesHoverAndOnlyLookupSurfacesAreEnabled()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var boxes = Descendants(host.View).OfType<TextBox>().ToArray();
            Assert.Equal(2, boxes.Count(EnglishWordHoverBehavior.GetIsEnabled));
            Assert.False(EnglishWordHoverBehavior.GetIsEnabled(
                boxes.Single(box => AutomationProperties.GetName(box) == "Corrected source text")));
            Assert.False(EnglishWordHoverBehavior.GetIsEnabled(
                boxes.Single(box => AutomationProperties.GetName(box) == "Ambiguous source message")));
            var source = FindEntryBox(host.View, "Source");
            var point = At(source, source.Text.IndexOf("apply", StringComparison.Ordinal) + 2);
            EnglishWordHoverBehavior.UpdateAt(source, point);
            Assert.Single(Layer(source).Children);
            host.ViewModel.IsTranslating = true;
            source.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.DataBind);
            Assert.True(EnglishWordHoverBehavior.GetIsSuppressed(source));
            Assert.Empty(Layer(source).Children);
            EnglishWordHoverBehavior.UpdateAt(source, point);
            Assert.Empty(Layer(source).Children);
        });

    [Fact]
    public void FeedVerticalScrollClearsHoverWithoutChangingScrollPosition()
        => WpfTestApplication.Run(() =>
        {
            using var host = Show();
            var now = DateTimeOffset.UtcNow;
            var store = new InMemoryTranslationHistoryStore();
            for (var index = 0; index < 20; index++)
                host.ViewModel.Items.Add(new TranslationEntryViewModel(new TranslationEntry
                {
                    Id = Guid.NewGuid(), SourceText = $"Another apply sentence {index}.",
                    Result = new TranslationResult("Another translation."),
                    CreatedAt = now, LastUsedAt = now
                }, new NullClipboardService(), store));
            host.Window.UpdateLayout();
            var box = FindEntryBox(host.View, "Source");
            EnglishWordHoverBehavior.UpdateAt(box,
                At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2));
            Assert.Single(Layer(box).Children);
            var scroller = (ScrollViewer)host.View.FindName("FeedScrollViewer");
            Assert.True(scroller.ScrollableHeight > 20);
            scroller.ScrollToVerticalOffset(20);
            host.Window.UpdateLayout();

            Assert.Empty(Layer(box).Children);
            Assert.Equal(20, scroller.VerticalOffset, 1);
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void HoverBrushTracksActiveTheme(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            using var host = Show();
            var box = FindEntryBox(host.View, "Source");
            EnglishWordHoverBehavior.UpdateAt(box,
                At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2));
            var path = Assert.IsType<HoverPath>(Assert.Single(Layer(box).Children));
            Assert.Same(box.FindResource("FloatingToolsBrushSurfaceHover"), path.Fill);
        });

    [Fact]
    public void WrappedHyphenatedWordKeepsOneTokenWithOneRectanglePerLine()
        => WpfTestApplication.Run(() =>
        {
            var view = new TranslationToolView();
            var box = new TextBox
            {
                Style = (Style)view.Resources["SelectableEntryTextStyle"],
                Text = "well-known", Width = 65, MinWidth = 65
            };
            EnglishWordHoverBehavior.SetIsEnabled(box, true);
            var window = new Window
            {
                Content = box, Width = 70, Height = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                ShowActivated = false, Left = -10_000, Top = -10_000
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(box.LineCount > 1);
                var index = box.Text.IndexOf("known", StringComparison.Ordinal) + 1;
                EnglishWordHoverBehavior.UpdateAt(box, At(box, index));
                Assert.Equal("well-known", EnglishWordHoverBehavior.GetCurrentRange(box)?.Word);
                var geometry = Assert.IsType<GeometryGroup>(
                    Assert.IsType<HoverPath>(Assert.Single(Layer(box).Children)).Data);
                Assert.Equal(2, geometry.Children.Count);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(false, 450, 1.0)]
    [InlineData(true, 720, 1.25)]
    public void LtrAndRtlGeometryRemainWithinTextBoxAcrossLayouts(
        bool topDocked, double width, double scale)
        => WpfTestApplication.Run(() =>
        {
            using var host = Show(width);
            host.View.SetTopDocked(topDocked);
            host.View.LayoutTransform = new ScaleTransform(scale, scale);
            host.Window.UpdateLayout();
            foreach (var tag in new[] { "Source", "Translation" })
            {
                var box = FindEntryBox(host.View, tag);
                Assert.Equal(tag == "Source" ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,
                    box.FlowDirection);
                EnglishWordHoverBehavior.UpdateAt(box,
                    At(box, box.Text.IndexOf("apply", StringComparison.Ordinal) + 2));
                var path = Assert.IsType<HoverPath>(Assert.Single(Layer(box).Children));
                var geometry = Assert.IsType<GeometryGroup>(path.Data);
                Assert.All(geometry.Children, child =>
                {
                    var rectangle = Assert.IsType<RectangleGeometry>(child);
                    Assert.InRange(rectangle.Rect.Left, 0, box.ActualWidth);
                    Assert.InRange(rectangle.Rect.Right, 0, box.ActualWidth);
                });
            }
        });

    private static Point At(TextBox box, int index)
    {
        var left = box.GetRectFromCharacterIndex(index);
        var right = box.GetRectFromCharacterIndex(index, true);
        return new Point((left.Left + right.Left) / 2, left.Top + left.Height / 2);
    }

    private static Canvas Layer(TextBox box)
    {
        box.ApplyTemplate();
        return (Canvas)box.Template.FindName("PART_WordHoverLayer", box);
    }

    private static TextBox FindEntryBox(TranslationToolView view, string tag) =>
        Descendants(view).OfType<TextBox>().First(box => Equals(box.Tag, tag));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static Host Show(double width = 540)
    {
        var store = new InMemoryTranslationHistoryStore();
        var viewModel = new TranslationToolViewModel(
            new UnconfiguredTranslationService(), store,
            new NullClipboardService(), new TestOpenAiConfigurationProvider());
        var now = DateTimeOffset.UtcNow;
        viewModel.Items.Add(new TranslationEntryViewModel(new TranslationEntry
        {
            Id = Guid.NewGuid(),
            SourceText = "I will apply today. שלום",
            Result = new TranslationResult("אני רוצה apply עכשיו.",
                correctedSourceText: "I will apply today.",
                correctionStatus: TranslationCorrectionStatus.Confident),
            CreatedAt = now, LastUsedAt = now, UsageCount = 1
        }, new NullClipboardService(), store));
        var view = new TranslationToolView { DataContext = viewModel };
        var window = new Window
        {
            Content = view, Width = width, Height = 540,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            ShowActivated = false, Left = -10_000, Top = -10_000
        };
        window.Show();
        window.UpdateLayout();
        return new Host(window, view, viewModel);
    }

    private sealed class Host(Window window, TranslationToolView view,
        TranslationToolViewModel viewModel) : IDisposable
    {
        internal Window Window => window;
        internal TranslationToolView View => view;
        internal TranslationToolViewModel ViewModel => viewModel;
        public void Dispose() => window.Close();
    }

    private sealed class NullClipboardService : IClipboardService
    {
        public void SetText(string text) { }
    }
}
