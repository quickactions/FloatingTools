using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using FloatingTools.App.Converters;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class TopDockInputWidthTests
{
    [Theory]
    [InlineData(460, 241.5)]
    [InlineData(720, 378)]
    public void SharedWidth_TracksStandardAndLargeTopPanels(double panelWidth, double expected)
    {
        var converter = new TopDockInputWidthConverter();
        Assert.Equal(expected, converter.Convert(panelWidth, typeof(double), null,
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(460, 391)]
    [InlineData(720, 612)]
    public void ComposerWidth_TracksStandardAndLargeTopPanels(double panelWidth, double expected)
    {
        var converter = new TopDockInputWidthConverter { Ratio = TopDockInputWidthConverter.ComposerWidthRatio };
        Assert.Equal(expected, converter.Convert(panelWidth, typeof(double), null,
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ExistingSearchFields_AreLeftAlignedAtSharedRatioOnlyInTopDock()
        => WpfTestApplication.Run(() =>
        {
            var notes = new NotesToolView();
            var notesMenu = (Border)notes.FindName("NotesHeaderExpandedContent");
            notesMenu.Visibility = Visibility.Visible;
            var notesSearch = (TextBox)notes.FindName("NotesSearchTextBox");
            VerifySearch(notes, notesSearch, notes.SetTopDocked);

            var translation = new TranslationToolView();
            var savedSearch = (TextBox)translation.FindName("SavedWordsSearchTextBox");
            var savedSearchHost = (Grid)translation.FindName("SavedWordsSearchHost");
            ((Grid)VisualTreeHelper.GetParent(savedSearchHost)).Visibility = Visibility.Visible;
            VerifySearch(translation, savedSearch, translation.SetTopDocked);
        });

    private static void VerifySearch(UserControl view, TextBox search, Action<bool> setTopDocked)
    {
        var window = new Window
        {
            Content = view, Width = 720, Height = 560,
            Left = -10000, Top = -10000, ShowInTaskbar = false,
            ShowActivated = false, WindowStyle = WindowStyle.None
        };
        try
        {
            setTopDocked(true);
            window.Show();
            Dispatcher.CurrentDispatcher.Invoke(
                DispatcherPriority.ApplicationIdle, new Action(() => { }));
            view.UpdateLayout();
            Assert.Equal(view.ActualWidth * TopDockInputWidthConverter.WidthRatio,
                search.Width, 1);
            Assert.Equal(HorizontalAlignment.Left, search.HorizontalAlignment);
            Assert.Equal(search.Width, search.ActualWidth, 1);
            Assert.Same(Application.Current.FindResource("FloatingToolsBrushTopDockSearchSurface"), search.Background);
            var container = (FrameworkElement)VisualTreeHelper.GetParent(search);
            var left = search.TranslatePoint(new Point(), container).X;
            Assert.Equal(search.Margin.Left, left, 1);

            setTopDocked(false);
            view.UpdateLayout();
            Assert.True(double.IsNaN(search.Width));
            Assert.Equal(HorizontalAlignment.Stretch, search.HorizontalAlignment);
            Assert.Same(Application.Current.FindResource("FloatingToolsBrushSurfaceControl"), search.Background);
        }
        finally { window.Close(); }
    }
}
