using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Media;
using System.Xml.Linq;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class TopDockStageBUiTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void TranslationMenu_OptsIntoExistingSharedScrollViewerStyle()
    {
        var document = XDocument.Load(SourcePath("TranslationToolView.xaml"));
        var menu = document.Descendants(Presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute(X + "Name") ==
                "TranslationHeaderMenuScrollViewer");

        Assert.Equal("{StaticResource FloatingToolsSharedScrollViewerStyle}",
            (string?)menu.Attribute("Style"));
        Assert.Equal("Auto", (string?)menu.Attribute("VerticalScrollBarVisibility"));
    }
    [Fact]
    public void TranslationMenu_UsesItsOwnBoundedScrollViewportOnlyInTopDock()
        => WpfTestApplication.Run(() =>
        {
            var view = new TranslationToolView();
            var menu = (Border)view.FindName("TranslationHeaderExpandedContent");
            var scroller = (ScrollViewer)view.FindName("TranslationHeaderMenuScrollViewer");
            var feedHost = (Grid)view.FindName("TranslationFeedHost");
            menu.Visibility = Visibility.Visible;
            view.SetTopDocked(true);
            var window = new Window
            {
                Content = view, Width = 460, Height = 190,
                Left = -10000, Top = -10000, ShowInTaskbar = false,
                ShowActivated = false, WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                Dispatcher.CurrentDispatcher.Invoke(
                    DispatcherPriority.ApplicationIdle, new Action(() => { }));
                view.UpdateLayout();

                Assert.True(view.IsTopDocked);
                Assert.Equal(feedHost.ActualHeight, menu.MaxHeight, 1);
                Assert.Equal(ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);
                Assert.True(scroller.ScrollableHeight > 0);
                Assert.Same(Application.Current.FindResource("FloatingToolsSharedScrollViewerStyle"),
                    scroller.Style);
                var scrollbar = (ScrollBar)scroller.Template.FindName(
                    "PART_VerticalScrollBar", scroller);
                Assert.Same(Application.Current.FindResource("FloatingToolsSharedMinimalScrollBarStyle"),
                    scrollbar.Style);
                Assert.True(scrollbar.IsVisible);
                scroller.ScrollToBottom();
                view.UpdateLayout();
                Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);

                view.SetTopDocked(false);
                Assert.False(view.IsTopDocked);
                Assert.True(double.IsPositiveInfinity(menu.MaxHeight));
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void TopOnlyReadingWidths_DoNotConstrainEditorsOrSideDockMessages()
    {
        var translation = XDocument.Load(SourcePath("TranslationToolView.xaml"));
        var quickChat = XDocument.Load(SourcePath("QuickChatToolView.xaml"));

        foreach (var name in new[] { "SavedWordItemSurface", "FrequentWordItemSurface" })
        {
            var item = translation.Descendants(Presentation + "Border")
                .Single(element => (string?)element.Attribute(X + "Name") == name);
            var trigger = item.Parent!.Element(Presentation + "DataTemplate.Triggers")!
                .Element(Presentation + "DataTrigger")!;
            Assert.Equal("True", (string?)trigger.Attribute("Value"));
            Assert.Contains("IsTopDocked", (string?)trigger.Attribute("Binding"));
            var setter = trigger.Element(Presentation + "Setter")!;
            Assert.Equal(name, (string?)setter.Attribute("TargetName"));
            Assert.Equal("Style", (string?)setter.Attribute("Property"));
            Assert.Equal("{StaticResource TopDockWordRowInsetStyle}",
                (string?)setter.Attribute("Value"));
            Assert.Null(item.Attribute("MaxWidth"));
            Assert.Null(item.Attribute("Style"));
            Assert.Contains(item.Descendants(Presentation + "TextBox"),
                text => text.Attribute("FlowDirection") is not null
                    && text.Attribute("TextAlignment") is not null);
        }

        var feed = translation.Descendants(Presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute(X + "Name") == "FeedScrollViewer");
        var feedTemplate = feed.Descendants(Presentation + "DataTemplate").First();
        var entry = feedTemplate.Element(Presentation + "Border")!;
        var feedTrigger = feedTemplate.Element(Presentation + "DataTemplate.Triggers")!
            .Element(Presentation + "DataTrigger")!;
        Assert.Contains("IsTopDocked", (string?)feedTrigger.Attribute("Binding"));
        Assert.Equal("True", (string?)feedTrigger.Attribute("Value"));
        var feedSetter = feedTrigger.Element(Presentation + "Setter")!;
        Assert.Equal("TranslationEntrySurface", (string?)feedSetter.Attribute("TargetName"));
        Assert.Equal("Style", (string?)feedSetter.Attribute("Property"));
        Assert.Equal("{StaticResource TopDockWordRowInsetStyle}", (string?)feedSetter.Attribute("Value"));
        Assert.Null(entry.Attribute("MaxWidth"));
        Assert.Null(entry.Attribute("Style"));
        Assert.Contains(entry.Descendants(Presentation + "TextBox"),
            text => text.Attribute("FlowDirection") is not null
                && text.Attribute("TextAlignment") is not null);

        var chatTemplate = quickChat.Descendants(Presentation + "DataTemplate")
            .Single(template => template.Descendants(Presentation + "Border")
                .Any(element => (string?)element.Attribute(X + "Name") == "MessageSurface"));
        var surface = chatTemplate.Descendants(Presentation + "Border")
            .Single(element => (string?)element.Attribute(X + "Name") == "MessageSurface");
        var triggers = chatTemplate.Element(Presentation + "DataTemplate.Triggers")!
            .Elements(Presentation + "DataTrigger").ToArray();
        // Top Dock sizes the whole conversation column, not each message.
        Assert.DoesNotContain(triggers, trigger =>
            ((string?)trigger.Attribute("Binding"))?.Contains("IsTopDocked") == true);
        var column = quickChat.Descendants(Presentation + "ItemsControl")
            .Single(element => (string?)element.Attribute(X + "Name") == "MessageItemsControl");
        var columnTrigger = column.Element(Presentation + "ItemsControl.Style")!
            .Descendants(Presentation + "DataTrigger").Single();
        Assert.Contains("IsTopDocked", (string?)columnTrigger.Attribute("Binding"));
        Assert.Contains(columnTrigger.Elements(Presentation + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "Width"
            && ((string?)setter.Attribute("Value"))!.Contains("TopDockComposerWidthConverter"));
        Assert.Equal("{Binding IsUser}", (string?)triggers[0].Attribute("Binding"));
        Assert.Contains(triggers[0].Elements(Presentation + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "HorizontalAlignment"
            && (string?)setter.Attribute("Value") == "Right");
        Assert.Equal("Stretch", (string?)surface.Attribute("HorizontalAlignment"));
        Assert.Null(surface.Attribute("MaxWidth"));
        Assert.Null(quickChat.Descendants(Presentation + "Border")
            .Single(element => (string?)element.Attribute(X + "Name") == "ComposerContainer")
            .Attribute("MaxWidth"));
    }

    [Fact]
    public void TranslationEntry_UsesAvailableWidthInTopAndSideDock()
        => WpfTestApplication.Run(() =>
        {
            var view = new TranslationToolView
            {
                DataContext = new
                {
                    Items = new[]
                    {
                        new
                        {
                            SourceText = "שלום hello",
                            SourceFlowDirection = FlowDirection.RightToLeft,
                            SourceTextAlignment = TextAlignment.Right
                        }
                    }
                }
            };
            var window = new Window
            {
                Content = view, Width = 720, Height = 560,
                Left = -10000, Top = -10000, ShowInTaskbar = false,
                ShowActivated = false, WindowStyle = WindowStyle.None
            };
            try
            {
                view.SetTopDocked(true);
                window.Show();
                Dispatcher.CurrentDispatcher.Invoke(
                    DispatcherPriority.ApplicationIdle, new Action(() => { }));
                var scroller = (ScrollViewer)view.FindName("FeedScrollViewer");
                var items = (ItemsControl)scroller.Content;
                var presenter = (ContentPresenter)items.ItemContainerGenerator.ContainerFromIndex(0);
                presenter.ApplyTemplate();
                var surface = (Border)VisualTreeHelper.GetChild(presenter, 0);
                Assert.True(double.IsPositiveInfinity(surface.MaxWidth));
                Assert.Equal(HorizontalAlignment.Stretch, surface.HorizontalAlignment);
                Assert.True(surface.ActualWidth > 560);
                Assert.Equal(new Thickness(24, 0, 24, 0), surface.Margin);
                Assert.Contains(surface.Child is Grid grid ? grid.Children.OfType<TextBox>() : [],
                    text => (string?)text.Tag == "Source"
                        && text.FlowDirection == FlowDirection.RightToLeft
                        && text.TextAlignment == TextAlignment.Right);

                view.SetTopDocked(false);
                Assert.True(double.IsPositiveInfinity(surface.MaxWidth));
                Assert.Equal(HorizontalAlignment.Stretch, surface.HorizontalAlignment);
                Assert.Equal(new Thickness(0), surface.Margin);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SavedWordsSearch_AlignsWithInsetRowsOnlyInTopDock()
        => WpfTestApplication.Run(() =>
        {
            var view = new TranslationToolView();
            var window = new Window
            {
                Content = view, Width = 720, Height = 560,
                Left = -10000, Top = -10000, ShowInTaskbar = false,
                ShowActivated = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                var search = (Grid)view.FindName("SavedWordsSearchHost");
                view.SetTopDocked(true);
                view.UpdateLayout();
                Assert.Equal(new Thickness(36, 3, 36, 5), search.Margin);

                view.SetTopDocked(false);
                view.UpdateLayout();
                Assert.Equal(new Thickness(10, 3, 10, 5), search.Margin);
            }
            finally { window.Close(); }
        });
    private static string SourcePath(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            {
                return Path.Combine(directory.FullName, "src", "FloatingTools.App", "Views", name);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate FloatingTools.sln.");
    }
}
