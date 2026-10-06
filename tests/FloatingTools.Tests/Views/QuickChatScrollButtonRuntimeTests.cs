using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class QuickChatScrollButtonRuntimeTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void DetachedRest_HasTransparentFullHitTargetAndOnlyUnseenDot(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var view = new QuickChatToolView();
            var window = new Window
            {
                Content = view, Width = 360, Height = 420, Left = -10000, Top = -10000,
                ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                var button = (Button)view.FindName("ScrollToLatestButton");
                var dot = (Ellipse)view.FindName("UnseenContentDot");
                Assert.Equal(Visibility.Collapsed, button.Visibility);
                Assert.Equal(Visibility.Collapsed, dot.Visibility);

                button.Visibility = Visibility.Visible;
                window.UpdateLayout();
                button.ApplyTemplate();
                var surface = (Border)button.Template.FindName("ButtonSurface", button);
                var glyph = Descendants(button).OfType<System.Windows.Shapes.Path>().Single();
                Assert.Equal(28, button.ActualWidth);
                Assert.Equal(28, button.ActualHeight);
                Assert.True(button.IsHitTestVisible);
                Assert.NotNull(VisualTreeHelper.HitTest(button, new Point(2, 14)));
                Assert.NotNull(VisualTreeHelper.HitTest(button, new Point(26, 14)));
                Assert.Equal(0, ((SolidColorBrush)surface.Background).Color.A);
                Assert.Equal(0, ((SolidColorBrush)surface.BorderBrush).Color.A);
                Assert.Equal(0, glyph.Opacity);

                dot.Visibility = Visibility.Visible;
                Assert.Equal(5, dot.Width);
                Assert.Equal(5, dot.Height);
                Assert.Equal(0.7, dot.Opacity);
                Assert.Equal(((SolidColorBrush)Application.Current.FindResource(
                    "FloatingToolsBrushAccent")).Color, ((SolidColorBrush)dot.Fill).Color);
                Assert.Equal(0, glyph.Opacity);
                Assert.Equal(0, ((SolidColorBrush)surface.Background).Color.A);

                var focus = Assert.IsType<Style>(button.FocusVisualStyle);
                var template = Assert.IsType<ControlTemplate>(focus.Setters
                    .OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value);
                var ring = Assert.IsType<Border>(template.LoadContent());
                Assert.Equal(new CornerRadius(14), ring.CornerRadius);
            }
            finally { window.Close(); }
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }
}
