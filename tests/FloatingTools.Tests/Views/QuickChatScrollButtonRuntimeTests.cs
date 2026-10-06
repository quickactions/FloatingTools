using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FloatingTools.App.SharedUi.Scrolling;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class QuickChatScrollButtonRuntimeTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void SharedTab_RestAndUnseenStatesUseTransparentHitSurface(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var button = new Button
            {
                Style = (Style)Application.Current.FindResource("FloatingToolsScrollToAnchorButtonStyle")
            };
            var window = new Window
            {
                Content = button, Width = 100, Height = 60, Left = -10000, Top = -10000,
                ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                button.ApplyTemplate();
                var surface = (Border)button.Template.FindName("ButtonSurface", button);
                var glyph = (System.Windows.Shapes.Path)button.Template.FindName("Chevron", button);
                var dot = (Ellipse)button.Template.FindName("UnseenContentDot", button);
                Assert.Equal(56, button.ActualWidth);
                Assert.Equal(20, button.ActualHeight);
                Assert.Equal(new CornerRadius(5, 5, 0, 0), surface.CornerRadius);
                Assert.Equal(new Thickness(0), surface.BorderThickness);
                Assert.Equal(0, ((SolidColorBrush)surface.Background).Color.A);
                Assert.Equal(0, ((SolidColorBrush)surface.BorderBrush).Color.A);
                Assert.Equal(0, glyph.Opacity);
                Assert.Equal(Visibility.Collapsed, dot.Visibility);
                Assert.NotNull(VisualTreeHelper.HitTest(button, new Point(3, 10)));
                Assert.NotNull(VisualTreeHelper.HitTest(button, new Point(53, 10)));

                ScrollToAnchor.SetHasUnseenContent(button, true);
                window.UpdateLayout();
                Assert.Equal(Visibility.Visible, dot.Visibility);
                Assert.Equal(5, dot.ActualWidth);
                Assert.Equal(5, dot.ActualHeight);
                Assert.Equal(0.7, dot.Opacity);
                Assert.Equal(0, glyph.Opacity);
                Assert.Equal(0, ((SolidColorBrush)surface.Background).Color.A);

                var focus = Assert.IsType<Style>(button.FocusVisualStyle);
                var template = Assert.IsType<ControlTemplate>(focus.Setters
                    .OfType<Setter>().Single(setter => setter.Property == Control.TemplateProperty).Value);
                var ring = Assert.IsType<Border>(template.LoadContent());
                Assert.Equal(new CornerRadius(5, 5, 0, 0), ring.CornerRadius);
            }
            finally { window.Close(); }
        });
}
