using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Views;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class TopDockRuntimeTests
{
    private const double FixedRowsHeight = 38 + 25;

    [Theory]
    [InlineData(PanelSizePreset.Standard, 460, 258, 212, 412, 92)]
    [InlineData(PanelSizePreset.Large, 720, 518, 472, 672, 180)]
    public void TopCalendar_ScrollsOnlyThePeriodRegionWhileNavigationAndDayPanelStayFixed(
        PanelSizePreset preset, double width, double height, double bodyHeight,
        double fullMonthHeight, double dayMinimum)
        => WpfTestApplication.Run(() =>
        {
            var viewModel = CalendarEventsStageTwoTests.CreateCalendar();
            viewModel.SelectDateCommand.Execute(new DateOnly(2026, 9, 8));
            var view = new CalendarToolView { DataContext = viewModel };
            view.SetTopDocked(true, preset);
            var window = new Window
            {
                Content = view, Width = width, Height = height,
                Left = -10000, Top = -10000, ShowInTaskbar = false,
                ShowActivated = false, WindowStyle = WindowStyle.None
            };
            try
            {
                window.Show();
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                view.UpdateLayout();

                var monthScroller = (ScrollViewer)view.FindName("MonthScrollViewer");
                var weekScroller = (ScrollViewer)view.FindName("WeekScrollViewer");
                var dayScroller = (ScrollViewer)view.FindName("DayPanelScrollViewer");
                var body = (Grid)view.FindName("CalendarBody");
                var main = (Grid)view.FindName("CalendarMainContent");
                var monthLayer = (Grid)view.FindName("MonthContentLayer");
                var title = (TextBlock)view.FindName("PeriodTitleText");
                var dayPanel = (Grid)view.FindName("DayPanelOverlay");
                var dayContent = (Border)view.FindName("DayPanelExpandedContent");

                Assert.Same(body, main.Parent);
                Assert.Equal(1, Grid.GetRowSpan(main));
                Assert.Equal(0, main.MinHeight);
                Assert.Equal(1, Grid.GetRow(dayPanel));
                Assert.Equal(1, Grid.GetRowSpan(dayPanel));
                Assert.Same(body, dayPanel.Parent);
                Assert.Equal(bodyHeight, body.MinHeight);
                Assert.Equal(fullMonthHeight - FixedRowsHeight, monthLayer.MinHeight);
                Assert.Equal(dayMinimum, dayContent.MinHeight);
                Assert.Equal(Visibility.Collapsed, ((Border)view.FindName("MonthOverlayInset")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((Border)view.FindName("WeekOverlayInset")).Visibility);
                Assert.Equal(ScrollBarVisibility.Auto, monthScroller.VerticalScrollBarVisibility);
                Assert.Equal(ScrollBarVisibility.Auto, weekScroller.VerticalScrollBarVisibility);
                Assert.Equal(ScrollBarVisibility.Auto, dayScroller.VerticalScrollBarVisibility);
                Assert.DoesNotContain(Ancestors(main), ancestor => ancestor is ScrollViewer);
                Assert.True(monthScroller.ScrollableHeight > 100);

                var titleTop = title.TransformToAncestor(body).Transform(new Point()).Y;
                var dayTop = dayPanel.TransformToAncestor(body).Transform(new Point()).Y;
                monthScroller.ScrollToBottom();
                view.UpdateLayout();
                Assert.True(monthScroller.VerticalOffset > 100);
                Assert.Equal(titleTop, title.TransformToAncestor(body).Transform(new Point()).Y, 1);
                Assert.Equal(dayTop, dayPanel.TransformToAncestor(body).Transform(new Point()).Y, 1);
                Assert.InRange(dayPanel.TransformToAncestor(body)
                    .Transform(new Point(0, dayPanel.ActualHeight)).Y,
                    0, body.ActualHeight + 1);
                Assert.Equal(new DateOnly(2026, 9, 8), viewModel.SelectedDate);

                view.SetTopDocked(false, preset);
                view.UpdateLayout();
                Assert.Equal(2, Grid.GetRowSpan(main));
                Assert.Equal(0, main.MinHeight);
                Assert.Equal(0, monthLayer.MinHeight);
                Assert.Equal(0, Grid.GetRow(dayPanel));
                Assert.Equal(2, Grid.GetRowSpan(dayPanel));
                Assert.Equal(ScrollBarVisibility.Auto, monthScroller.VerticalScrollBarVisibility);
                Assert.Equal(ScrollBarVisibility.Auto, weekScroller.VerticalScrollBarVisibility);
                Assert.Equal(Visibility.Visible, ((Border)view.FindName("MonthOverlayInset")).Visibility);
                Assert.Equal(Visibility.Visible, ((Border)view.FindName("WeekOverlayInset")).Visibility);
                Assert.Equal(0, body.MinHeight);
                Assert.True(double.IsNaN(body.Height));
            }
            finally { window.Close(); }
        });

    private static IEnumerable<DependencyObject> Ancestors(FrameworkElement element)
    {
        for (var current = System.Windows.Media.VisualTreeHelper.GetParent(element); current is not null;
             current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            yield return current;
        }
    }
}
