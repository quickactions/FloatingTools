using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Every Search field is one component family: one surface, in every dock and theme,
/// with a stable fill on focus. Top Dock may only change width and alignment.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class SearchFieldFamilyConsistencyTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void AllSearchFields_ShareTheSearchSurfaceInTopAndSideDock(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var searchSurface = Color("FloatingToolsBrushSurfaceSearch");
            Assert.Equal(Color("FloatingToolsBrushTopDockSearchSurface"), searchSurface);
            Assert.NotEqual(Color("FloatingToolsBrushSurfaceBase"), searchSurface);
            Assert.NotEqual(Color("FloatingToolsBrushSurfaceHeader"), searchSurface);

            var notes = new NotesToolView();
            ((Border)notes.FindName("NotesHeaderExpandedContent")).Visibility = Visibility.Visible;
            var translation = new TranslationToolView();
            ((Grid)System.Windows.Media.VisualTreeHelper.GetParent(
                (DependencyObject)translation.FindName("SavedWordsSearchHost"))).Visibility = Visibility.Visible;
            var calendar = new CalendarToolView
            {
                DataContext = CalendarEventsStageTwoTests.CreateCalendar()
            };
            ((Border)calendar.FindName("CalendarHeaderExpandedContent")).Visibility = Visibility.Visible;

            var cases = new (UserControl View, string Name, Action<bool> SetTop)[]
            {
                (notes, "NotesSearchTextBox", top => notes.SetTopDocked(top)),
                (translation, "SavedWordsSearchTextBox", top => translation.SetTopDocked(top)),
                (calendar, "CalendarSearchTextBox", top => calendar.SetTopDocked(top, PanelSizePreset.Standard)),
                (calendar, "FullEventsSearchTextBox", top => calendar.SetTopDocked(top, PanelSizePreset.Standard))
            };
            foreach (var (view, name, setTop) in cases)
            {
                var search = (TextBox)view.FindName(name);
                var sharedStyle = (Style)Application.Current.FindResource("FloatingToolsSearchTextBoxStyle");
                Assert.True(DerivesFrom(search.Style, sharedStyle), $"{name} is not a shared Search style");

                var window = new Window
                {
                    Content = view, Width = 720, Height = 560, Left = -10000, Top = -10000,
                    ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
                };
                try
                {
                    window.Show();
                    foreach (var top in new[] { true, false })
                    {
                        setTop(top);
                        window.UpdateLayout();
                        view.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                        Assert.True(searchSurface == ((SolidColorBrush)search.Background).Color,
                            $"{name} top={top}: {((SolidColorBrush)search.Background).Color}");
                        search.ApplyTemplate();
                        var border = (Border)search.Template.FindName("InputSurface", search);
                        Assert.Equal(searchSurface, ((SolidColorBrush)border.Background).Color);
                        Assert.Equal((CornerRadius)Application.Current.FindResource("FloatingToolsRadiusControl"),
                            border.CornerRadius);
                    }
                }
                finally
                {
                    window.Content = null;
                    window.Close();
                }
            }
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void SearchFocus_KeepsTheFillAndOnlyAddsTheFocusBorder(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var search = new TextBox
            {
                Style = (Style)Application.Current.FindResource("FloatingToolsSearchTextBoxStyle")
            };
            var window = new Window
            {
                Content = search, Width = 240, Height = 80, Left = -10000, Top = -10000,
                ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                search.ApplyTemplate();
                var border = (Border)search.Template.FindName("InputSurface", search);
                var fill = ((SolidColorBrush)border.Background).Color;
                Assert.Equal(0, ((SolidColorBrush)border.BorderBrush).Color.A);
                Assert.True(search.Focus());
                Assert.Equal(fill, ((SolidColorBrush)border.Background).Color);
                Assert.Equal(Color("FloatingToolsBrushBorderFocus"), ((SolidColorBrush)border.BorderBrush).Color);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SearchFamilyViews_DeclareNoSurfaceOverridesOfTheirOwn()
    {
        foreach (var (file, style) in new[]
        {
            ("NotesToolView.xaml", "NotesSearchTextBoxStyle"),
            ("TranslationToolView.xaml", "SavedWordsSearchTextBoxStyle"),
            ("CalendarToolView.xaml", "CalendarMenuSearchStyle"),
            ("CalendarToolView.xaml", "FullEventsFilledSearchStyle")
        })
        {
            var element = System.Xml.Linq.XDocument.Load(SourcePath("Views", file)).Descendants()
                .Single(candidate => (string?)candidate.Attribute(
                    System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == style);
            Assert.Equal("{StaticResource FloatingToolsSearchTextBoxStyle}",
                (string?)element.Attribute("BasedOn"));
            Assert.DoesNotContain(element.Descendants(), setter =>
                (string?)setter.Attribute("Property") == "Background");
        }
    }

    private static bool DerivesFrom(Style? style, Style target)
    {
        for (var current = style; current is not null; current = current.BasedOn)
        {
            if (ReferenceEquals(current, target)) return true;
        }

        return false;
    }

    private static System.Windows.Media.Color Color(string key) =>
        ((SolidColorBrush)Application.Current.FindResource(key)).Color;

    private static string SourcePath(params string[] segments)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            var path = System.IO.Path.Combine([directory.FullName, "src", "FloatingTools.App", .. segments]);
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException(string.Join('/', segments));
    }
}
