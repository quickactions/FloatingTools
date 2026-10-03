using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Converters;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class UnifiedTopDockInputRuntimeTests
{
    [Fact]
    public void SearchSurface_ContrastsWithItsImmediateSurfacesInBothThemes()
        => WpfTestApplication.Run(() =>
        {
            foreach (var (file, shouldBeLighter) in new[]
            {
                ("Colors.Dark.xaml", true), ("Colors.Light.xaml", false)
            })
            {
                var theme = new ResourceDictionary
                {
                    Source = new Uri($"/FloatingTools.App;component/SharedUi/Tokens/{file}", UriKind.Relative)
                };
                var field = ((SolidColorBrush)theme["FloatingToolsBrushSurfaceSearch"]).Color;
                foreach (var surface in new[] { "FloatingToolsBrushSurfaceHeader", "FloatingToolsBrushSurfaceBase" })
                {
                    var background = ((SolidColorBrush)theme[surface]).Color;
                    var difference = field.R + field.G + field.B
                        - background.R - background.G - background.B;
                    Assert.True(shouldBeLighter ? difference >= 30 : difference <= -30,
                        $"{file}: {surface}");
                }
            }
        });

    [Fact]
    public void ComposerAndFocusBrushes_AreValidInBothThemes()
        => WpfTestApplication.Run(() =>
        {
            foreach (var file in new[] { "Colors.Dark.xaml", "Colors.Light.xaml" })
            {
                var theme = new ResourceDictionary
                {
                    Source = new Uri($"/FloatingTools.App;component/SharedUi/Tokens/{file}", UriKind.Relative)
                };
                foreach (var key in new[] { "FloatingToolsBrushSurfaceInput", "FloatingToolsBrushSurfacePressed" })
                {
                    var color = ((SolidColorBrush)theme[key]).Color;
                    Assert.Equal(255, color.A);
                    Assert.NotEqual(Colors.Black, color);
                }
            }
        });

    [Fact]
    public void Composers_AreCenteredAndShorterOnlyInTopDock()
        => WpfTestApplication.Run(() =>
        {
            VerifyComposer(new TranslationToolView(), "TranslationComposerSurface",
                value => ((TranslationToolView)value).SetTopDocked(true),
                value => ((TranslationToolView)value).SetTopDocked(false));
            VerifyComposer(new QuickChatToolView(), "ComposerContainer",
                value => ((QuickChatToolView)value).SetTopDocked(true),
                value => ((QuickChatToolView)value).SetTopDocked(false));
        });

    [Fact]
    public void CalendarInputs_FollowSharedWidthAndLanguageDirection()
        => WpfTestApplication.Run(() =>
        {
            var language = new CalendarDirectionState();
            var view = new CalendarToolView { DataContext = language };
            var window = CreateWindow(view);
            try
            {
                view.SetTopDocked(true, PanelSizePreset.Large);
                ((Border)view.FindName("CalendarHeaderExpandedContent")).Visibility = Visibility.Visible;
                ((Grid)view.FindName("CalendarBody")).Visibility = Visibility.Visible;
                ((Border)view.FindName("EventEditorSection")).Visibility = Visibility.Visible;
                window.Show();
                FlushLayout(view);
                var menuSearch = (TextBox)view.FindName("CalendarSearchTextBox");
                var eventEditor = (TextBox)view.FindName("EventEditorTextBox");
                var fullEventsHost = (Grid)view.FindName("FullEventsSearchHost");
                var fullEventsSearch = (TextBox)view.FindName("FullEventsSearchTextBox");
                Assert.Equal(view.ActualWidth * TopDockInputWidthConverter.WidthRatio, menuSearch.Width, 1);
                Assert.Equal(view.ActualWidth * TopDockInputWidthConverter.WidthRatio, eventEditor.Width, 1);
                Assert.Equal(view.ActualWidth * TopDockInputWidthConverter.WidthRatio, fullEventsHost.MaxWidth, 1);
                Assert.Equal(HorizontalAlignment.Left, menuSearch.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Left, eventEditor.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Left, fullEventsHost.HorizontalAlignment);
                Assert.Equal(menuSearch.Width, menuSearch.ActualWidth, 1);
                Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceSearch"), menuSearch.Background);
                Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceSearch"), fullEventsSearch.Background);
                var menuHost = (FrameworkElement)VisualTreeHelper.GetParent(menuSearch);
                var physicalLeft = menuSearch.TranslatePoint(new Point(), menuHost).X;
                Assert.InRange(physicalLeft, -1, 2);

                language.ContentFlowDirection = FlowDirection.RightToLeft;
                FlushLayout(view);
                Assert.Equal(HorizontalAlignment.Right, menuSearch.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Right, eventEditor.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Right, fullEventsHost.HorizontalAlignment);
                var bounds = menuSearch.TransformToAncestor(menuHost).TransformBounds(
                    new Rect(0, 0, menuSearch.ActualWidth, menuSearch.ActualHeight));
                var physicalRight = menuHost.ActualWidth - bounds.Right;
                Assert.True(physicalRight >= -1 && physicalRight <= 2,
                    $"right={physicalRight}, view={view.ActualWidth}, host={menuHost.ActualWidth}, field={menuSearch.ActualWidth}, bounds={bounds}");

                view.SetTopDocked(false, PanelSizePreset.Large);
                FlushLayout(view);
                Assert.True(double.IsNaN(menuSearch.Width));
                Assert.True(double.IsNaN(eventEditor.Width));
                Assert.True(double.IsPositiveInfinity(fullEventsHost.MaxWidth));
                Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceSearch"), menuSearch.Background);
                Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceSearch"), fullEventsSearch.Background);
            }
            finally { window.Close(); }
        });

    private static void VerifyComposer(UserControl view, string name,
        Action<UserControl> setTop, Action<UserControl> setSide)
    {
        var window = CreateWindow(view);
        try
        {
            setTop(view);
            window.Show();
            FlushLayout(view);
            var surface = (Border)view.FindName(name);
            Assert.Equal(view.ActualWidth * TopDockInputWidthConverter.ComposerWidthRatio, surface.Width, 1);
            Assert.Equal(HorizontalAlignment.Center, surface.HorizontalAlignment);
            Assert.Equal(surface.Width, surface.ActualWidth, 1);
            var container = (FrameworkElement)VisualTreeHelper.GetParent(surface);
            var left = surface.TranslatePoint(new Point(), container).X;
            Assert.Equal((container.ActualWidth - surface.ActualWidth) / 2, left, 2);
            Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceInput"), surface.Background);
            Assert.Equal((CornerRadius)Application.Current.FindResource("FloatingToolsRadiusOuter"), surface.CornerRadius);
            Assert.Equal(new Thickness(1), surface.BorderThickness);
            Assert.Equal(((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushBorderInput")).Color,
                ((SolidColorBrush)surface.BorderBrush).Color);

            var composer = (TextBox)view.FindName("ComposerTextBox");
            Assert.True(composer.Focus());
            FlushLayout(view);
            Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceInput"), surface.Background);
            Assert.Equal(((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushBorderFocus")).Color,
                ((SolidColorBrush)surface.BorderBrush).Color);
            System.Windows.Input.Keyboard.ClearFocus();
            composer.ApplyTemplate();
            var topTemplate = composer.Template;
            if (view is QuickChatToolView)
            {
                var focusTrigger = Assert.Single(topTemplate.Triggers.OfType<Trigger>(), trigger =>
                    trigger.Property == UIElement.IsKeyboardFocusWithinProperty && Equals(trigger.Value, true));
                Assert.Contains(focusTrigger.Setters.OfType<Setter>(), setter =>
                    setter.TargetName == "InputSurface" && setter.Property.Name == "BorderBrush");
            }

            setSide(view);
            FlushLayout(view);
            Assert.Same(topTemplate, composer.Template);
            Assert.True(double.IsNaN(surface.Width));
            Assert.Equal(HorizontalAlignment.Stretch, surface.HorizontalAlignment);
            Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceInput"), surface.Background);
        }
        finally { window.Close(); }
    }

    private static Window CreateWindow(UserControl view) => new()
    {
        Content = view, Width = 720, Height = 560,
        Left = -10000, Top = -10000, ShowInTaskbar = false,
        ShowActivated = false, WindowStyle = WindowStyle.None
    };

    private static void FlushLayout(UserControl view)
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        view.UpdateLayout();
    }

    private sealed class CalendarDirectionState : INotifyPropertyChanged
    {
        private FlowDirection _flowDirection = FlowDirection.LeftToRight;
        public event PropertyChangedEventHandler? PropertyChanged;
        public FlowDirection ContentFlowDirection
        {
            get => _flowDirection;
            set
            {
                _flowDirection = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ContentFlowDirection)));
            }
        }
    }
}
