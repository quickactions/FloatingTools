using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Shortcuts;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class ShortcutGuideNarrowTests
{
    [Theory]
    [InlineData("Light", 260, false)]
    [InlineData("Light", 260, true)]
    [InlineData("Light", 300, false)]
    [InlineData("Light", 300, true)]
    [InlineData("Dark", 300, false)]
    [InlineData("Dark", 300, true)]
    [InlineData("Light", 520, false)]
    public void ANarrowGuide_KeepsTheHeadingNamesAndKeysWhole(string theme, double width, bool hebrew) => WpfTestApplication.RunInTheme(theme, () =>
    {
        var guide = new ShortcutGuidePanel(new ShortcutRegistry())
        {
            GuideLanguage = hebrew ? ApplicationDisplayLanguage.Hebrew : ApplicationDisplayLanguage.English
        };
        var window = new Window
        {
            Content = guide, Width = width, Height = 2000, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Left = -10000, ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var rows = Rows(guide);
            Assert.NotEmpty(rows);
            var heading = Descendants(guide).OfType<TextBlock>().Single(text => text.Text == guide.TitleText);
            AssertNotClipped(heading);
            Assert.All(rows.SelectMany(row => row.Children.OfType<Border>()).SelectMany(chip => ((WrapPanel)chip.Child).Children.OfType<TextBlock>()), chord =>
            {
                // One line each, whole, and starting with a key rather than a separator.
                Assert.False(chord.Text.StartsWith('+') || chord.Text.StartsWith('/'), chord.Text);
                Assert.True(chord.ActualHeight < 22, $"{chord.Text}: {chord.ActualHeight}");
                AssertNotClipped(chord);
            });
            Assert.All(rows, row =>
            {
                var name = row.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 0);
                var chip = row.Children.OfType<Border>().Single();
                var scope = row.Children.OfType<TextBlock>().Single(text => Grid.GetColumn(text) == 2);
                // The name keeps a readable width (or fits on one line), and keys and scope stay inside the row.
                Assert.True(name.ActualWidth >= 100 || name.ActualHeight < 20, $"{name.Text}: {name.ActualWidth} x {name.ActualHeight}");
                var keys = chip.TransformToAncestor(row).TransformBounds(new Rect(chip.RenderSize));
                var end = scope.TransformToAncestor(row).TransformBounds(new Rect(scope.RenderSize));
                Assert.True(keys.Left >= -0.5 && end.Right <= row.ActualWidth + 0.5, $"{name.Text}: {keys.Left}..{end.Right} of {row.ActualWidth}");
            });
        }
        finally { window.Close(); }
    });

    private static void AssertNotClipped(TextBlock text)
    {
        Assert.Null(LayoutInformation.GetLayoutClip(text));
        Assert.True(text.DesiredSize.Width - text.Margin.Left - text.Margin.Right <= text.ActualWidth + 0.5, text.Text);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root))
            .Select(index => VisualTreeHelper.GetChild(root, index))
            .SelectMany(child => Descendants(child).Prepend(child));

    private static List<Grid> Rows(ShortcutGuidePanel guide) =>
        ((StackPanel)((StackPanel)guide.Scroll.Content).Children[0]).Children.OfType<Grid>().ToList();
}
