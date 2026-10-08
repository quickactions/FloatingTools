using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class CalendarScrollPreservationRuntimeTests
{
    private static readonly DateOnly Day = new(2026, 9, 8);

    [Theory]
    [InlineData(300, 500, 720, 560)]
    [InlineData(720, 560, 300, 500)]
    [InlineData(300, 500, 460, 300)]
    [InlineData(460, 300, 300, 500)]
    public void SameDayKeepsKeyedEventAcrossPanelReflow(
        double initialWidth, double initialHeight, double nextWidth, double nextHeight)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(initialWidth, initialHeight, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * 0.6);
            fixture.Drain();
            var before = scroll.VerticalOffset;
            Assert.True(before > 0);
            var oldItems = fixture.ViewModel.DayPanel.Entries;
            var oldKey = FirstVisibleEvent(fixture.View);

            fixture.View.CaptureLayoutChange();
            fixture.Window.Width = nextWidth;
            fixture.Window.Height = nextHeight;
            fixture.View.SetTopDocked(nextHeight == 300,
                PanelSizePreset.Standard);
            fixture.View.RestoreLayoutChange();
            fixture.Drain();

            Assert.Equal(Day, fixture.ViewModel.SelectedDate);
            Assert.Equal(oldItems.Select(item => item.Id),
                fixture.ViewModel.DayPanel.Entries.Select(item => item.Id));
            Assert.InRange(scroll.VerticalOffset, 0, scroll.ScrollableHeight);
            Assert.True(scroll.VerticalOffset > 0 || scroll.ScrollableHeight == 0);
            Assert.True(VisibleEvents(fixture.View).Contains(oldKey),
                $"Anchor {oldKey} left viewport; before={before:F1}, after={scroll.VerticalOffset:F1}, "
                + $"max={scroll.ScrollableHeight:F1}, viewport={scroll.ViewportHeight:F1}, "
                + $"visible={string.Join(',', VisibleEvents(fixture.View))}");
        });

    [Fact]
    public void RebuiltDayItemsUseStableGuidInsteadOfObjectIdentity()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * 0.6);
            fixture.Drain();
            var oldKey = FirstVisibleEvent(fixture.View);
            var oldItem = fixture.ViewModel.DayPanel.Entries.Single(item => item.Id == oldKey);

            fixture.ViewModel.SelectDateCommand.Execute(Day);
            fixture.Drain();
            Assert.NotSame(oldItem, fixture.ViewModel.DayPanel.Entries.Single(item => item.Id == oldKey));
        });

    [Fact]
    public void NewDayAndReturningToOldDayStartAtTop()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToEnd();
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);

            fixture.ViewModel.SelectDateCommand.Execute(Day.AddDays(1));
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
            fixture.ViewModel.SelectDateCommand.Execute(Day);
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void SameDayHideAndReopenKeepsScrollOffset()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToEnd();
            fixture.Drain();
            var before = scroll.VerticalOffset;
            Assert.True(before > 0);
            fixture.Window.Hide();
            fixture.Window.Show();
            fixture.Drain();
            Assert.Equal(before, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void EventsPageReopenKeepsSameContextPosition()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.View.FullEventsBodyScrollViewer!;
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            fixture.Drain();
            var before = scroll.VerticalOffset;
            fixture.ViewModel.BackToCalendarCommand.Execute(null);
            fixture.Drain();
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Drain();
            Assert.InRange(scroll.VerticalOffset, before - 2, before + 2);
        });

    [Fact]
    public void ContextualListStartsAtTopAndSortResetsIt()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.OpenContextualEventsCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.Scroll("ContextualEventsScrollViewer");
            Assert.Equal(0, scroll.VerticalOffset, 1);
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            fixture.Drain();
            fixture.View.CaptureLayoutChange();
            fixture.Window.Width = 460;
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);
            fixture.ViewModel.ContextualEventsViewModel!.ToggleSortCommand.Execute(null);
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void ReopeningContextualListStartsAtTopInsteadOfRememberingOldList()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.OpenContextualEventsCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.Scroll("ContextualEventsScrollViewer");
            scroll.ScrollToEnd();
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);
            fixture.ViewModel.CloseContextualEventsCommand.Execute(null);
            fixture.Drain();
            fixture.ViewModel.OpenContextualEventsCommand.Execute(null);
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void ContextualListRebuildAndRowExpansionKeepReadingAnchor()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.OpenContextualEventsCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.Scroll("ContextualEventsScrollViewer");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            fixture.Drain();
            var before = scroll.VerticalOffset;
            var item = fixture.ViewModel.ContextualEventsViewModel!.Items[1];
            if (item.HasHiddenContent) item.ToggleExpandedCommand.Execute(null);
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);
            Assert.InRange(scroll.VerticalOffset, before - 80, before + 80);
        });

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void ScaledCalendarKeepsDayReadingPosition(double scale)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            fixture.Drain();
            var key = FirstVisibleEvent(fixture.View);
            fixture.View.CaptureLayoutChange();
            fixture.View.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
            fixture.Window.Width = 300 * scale;
            fixture.Window.Height = 500 * scale;
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            Assert.Contains(key, VisibleEvents(fixture.View));
        });

    [Fact]
    public void HeaderSearchSameQueryKeepsRawScrollThroughResize()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.IsHeaderExpanded = true;
            fixture.ViewModel.SearchText = "Event";
            fixture.Drain();
            var scroll = fixture.Scroll("SearchResultsScrollViewer");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            fixture.Drain();
            var before = scroll.VerticalOffset;
            Assert.True(before > 0);
            fixture.View.CaptureLayoutChange();
            fixture.Window.Width = 460;
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);
        });

    [Fact]
    public void NewWeekPeriodResetsPeriodScroll()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.ShowWeekCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.Scroll("WeekScrollViewer");
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToEnd();
            fixture.Drain();
            fixture.ViewModel.NavigateNextCommand.Execute(null);
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void SelectedWeekDayRemainsVisibleAfterViewportShrinks()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.ShowWeekCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.Scroll("WeekScrollViewer");
            var items = (ItemsControl)fixture.View.FindName("WeekDayItems");
            var selected = fixture.ViewModel.SelectedDate;
            var selectedIndex = fixture.ViewModel.WeekDays.ToList()
                .FindIndex(day => day.Date == selected);
            Assert.True(selectedIndex >= 0);
            var element = (FrameworkElement)items.ItemContainerGenerator
                .ContainerFromIndex(selectedIndex);
            Assert.True(IsVisible(element, scroll));
            fixture.View.CaptureLayoutChange();
            fixture.Window.Height = 300;
            fixture.View.SetTopDocked(true, PanelSizePreset.Standard);
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            Assert.True(IsVisible(element, scroll));
        });

    [Fact]
    public void AddingEventRevealsNewEntryWithoutLeavingTheSelectedDay()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 4);
            var before = fixture.ViewModel.DayPanel.Entries.Select(item => item.Id).ToHashSet();
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.ViewModel.EventDraftText = "New entry";
            fixture.ViewModel.SaveEventCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            fixture.Drain();
            var added = Assert.Single(fixture.ViewModel.DayPanel.Entries,
                item => !before.Contains(item.Id));
            Assert.Equal(Day, fixture.ViewModel.SelectedDate);
            Assert.Contains(added.Id, VisibleEvents(fixture.View));
        });

    [Fact]
    public void UserScrollAfterSaveCancelsDeferredNewEntryReveal()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 4);
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.ViewModel.EventDraftText = "New entry";
            fixture.ViewModel.SaveEventCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, 120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            });
            scroll.ScrollToTop();
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void EmptyAndSingleItemDaysRemainAtValidOffsets()
        => WpfTestApplication.Run(() =>
        {
            using var empty = new CalendarFixture(300, 500);
            empty.View.CaptureLayoutChange();
            empty.Window.Width = 720;
            empty.View.RestoreLayoutChange();
            empty.Drain();
            Assert.Equal(0, empty.Scroll("DayPanelScrollViewer").VerticalOffset);
            using var single = new CalendarFixture(300, 500, dayEntries: 1);
            single.View.CaptureLayoutChange();
            single.Window.Width = 720;
            single.View.RestoreLayoutChange();
            single.Drain();
            Assert.InRange(single.Scroll("DayPanelScrollViewer").VerticalOffset,
                0, single.Scroll("DayPanelScrollViewer").ScrollableHeight);
        });

    [Fact]
    public void SameContextEventRebuildKeepsKeyWhileNewFilterAndSortReset()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Drain();
            var scroll = fixture.View.FullEventsBodyScrollViewer!;
            Assert.True(scroll.ScrollableHeight > 0);
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            fixture.Drain();
            var before = scroll.VerticalOffset;
            var events = fixture.ViewModel.EventsViewModel!;
            var oldItems = events.Items;
            events.RefreshSource(oldItems.Select(item => new CalendarEntry
            {
                Id = item.Id, Date = item.Date, Text = item.Text
            }), false);
            fixture.Drain();
            Assert.NotSame(oldItems, events.Items);
            Assert.True(scroll.VerticalOffset > 0);

            fixture.View.CaptureLayoutChange();
            fixture.Window.Width = 720;
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);

            events.SearchText = "Event";
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
            scroll.ScrollToVerticalOffset(before);
            fixture.Drain();
            events.ToggleSortCommand.Execute(null);
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
            scroll.ScrollToVerticalOffset(before);
            fixture.Drain();
            events.SelectedPreset = CalendarEventsPreset.FromToday;
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void DeletedHighlightedDayEventClearsHighlight()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var entry = fixture.ViewModel.DayPanel.Entries[2];
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Drain();
            fixture.ViewModel.EventsViewModel!.ActivateEventCommand.Execute(
                fixture.ViewModel.EventsViewModel.Items.Single(item => item.Id == entry.Id));
            fixture.Drain();
            Assert.Equal(entry.Id, fixture.ViewModel.HighlightedEntryId);
            fixture.ViewModel.DeleteEventCommand.ExecuteAsync(entry).GetAwaiter().GetResult();
            fixture.Drain();
            Assert.Null(fixture.ViewModel.HighlightedEntryId);
            Assert.DoesNotContain(fixture.ViewModel.DayPanel.Entries,
                item => item.Id == entry.Id);
        });

    [Fact]
    public void HighlightedEventAndOpenEditorRemainVisibleThroughReflow()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 4);
            var entry = fixture.ViewModel.DayPanel.Entries[3];
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Drain();
            fixture.ViewModel.EventsViewModel!.ActivateEventCommand.Execute(
                fixture.ViewModel.EventsViewModel.Items.Single(item => item.Id == entry.Id));
            fixture.Drain();
            Assert.Equal(entry.Id, fixture.ViewModel.HighlightedEntryId);
            Assert.Contains(entry.Id, VisibleEvents(fixture.View));

            fixture.View.CaptureLayoutChange();
            fixture.Window.Width = 460;
            fixture.Window.Height = 300;
            fixture.View.SetTopDocked(true, PanelSizePreset.Standard);
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            Assert.Contains(entry.Id, VisibleEvents(fixture.View));

            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.Drain();
            var editor = (FrameworkElement)fixture.View.FindName("EventEditorSection");
            Assert.True(editor.IsVisible);
            fixture.View.CaptureLayoutChange();
            fixture.Window.Width = 720;
            fixture.Window.Height = 560;
            fixture.View.SetTopDocked(true, PanelSizePreset.Large);
            fixture.View.RestoreLayoutChange();
            fixture.Drain();
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            var top = editor.TranslatePoint(new Point(), scroll).Y;
            Assert.True(top + editor.ActualHeight > 0 && top < scroll.ViewportHeight);
        });

    [Fact]
    public void PendingRestoreSuppressesIncidentalEditorBringIntoView()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 4);
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            fixture.Drain();
            fixture.View.CaptureLayoutChange();
            fixture.View.RestoreLayoutChange();
            Assert.True(fixture.View.IsDayScrollRestorePending);
            var editor = (FrameworkElement)fixture.View.FindName("EventEditorSection");
            var observedHandled = false;
            fixture.Scroll("DayPanelScrollViewer").AddHandler(
                FrameworkElement.RequestBringIntoViewEvent,
                new RequestBringIntoViewEventHandler((_, args) =>
                    observedHandled = args.Handled), true);
            editor.BringIntoView();
            Assert.True(observedHandled);
            fixture.Drain();
            Assert.False(fixture.View.IsDayScrollRestorePending);
        });

    [Fact]
    public void DeletingTopVisibleEventKeepsNeighborInsteadOfJumpingToTop()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * 0.55);
            fixture.Drain();
            var key = FirstVisibleEvent(fixture.View);
            var oldOrder = fixture.ViewModel.DayPanel.Entries.Select(item => item.Id).ToArray();
            var index = Array.IndexOf(oldOrder, key);
            var neighbor = oldOrder[index < oldOrder.Length - 1 ? index + 1 : index - 1];
            var entry = fixture.ViewModel.DayPanel.Entries[index];
            fixture.ViewModel.DeleteEventCommand.ExecuteAsync(entry).GetAwaiter().GetResult();
            fixture.Drain();
            Assert.Contains(neighbor, VisibleEvents(fixture.View));
            Assert.True(scroll.VerticalOffset > 0);
        });

    [Fact]
    public void HeaderSearchQueryResetsResultsScroll()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, manyEntries: 60);
            fixture.ViewModel.IsHeaderExpanded = true;
            fixture.ViewModel.SearchText = "Event";
            fixture.Drain();
            var scroll = fixture.Scroll("SearchResultsScrollViewer");
            scroll.ScrollToEnd();
            fixture.Drain();
            Assert.True(scroll.VerticalOffset > 0);
            fixture.ViewModel.SearchText = "Event 1";
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void MouseWheelCancelsPendingRestoreWithoutLateSnapBack()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToEnd();
            fixture.Drain();
            fixture.View.CaptureLayoutChange();
            fixture.View.RestoreLayoutChange();
            scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            });
            scroll.ScrollToTop();
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PointerPressAndScrollbarPressCancelPendingDayRestore(bool onScrollBar)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 5);
            var scroll = fixture.Scroll("DayPanelScrollViewer");
            scroll.ScrollToEnd();
            fixture.Drain();
            fixture.View.CaptureLayoutChange();
            fixture.View.RestoreLayoutChange();
            Assert.True(fixture.View.IsDayScrollRestorePending);
            var target = onScrollBar
                ? FindScrollBar(scroll) ?? (UIElement)scroll
                : scroll;
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseDownEvent
            });
            Assert.False(fixture.View.IsDayScrollRestorePending);
            scroll.ScrollToTop();
            fixture.Drain();
            Assert.Equal(0, scroll.VerticalOffset, 1);
        });

    [Fact]
    public void OpeningEditorCancelsPendingRestore()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 4);
            fixture.View.CaptureLayoutChange();
            fixture.View.RestoreLayoutChange();
            Assert.True(fixture.View.IsDayScrollRestorePending);
            fixture.ViewModel.BeginAddEventCommand.Execute(null);
            Assert.False(fixture.View.IsDayScrollRestorePending);
            fixture.Drain();
            Assert.True(fixture.ViewModel.IsEventEditorOpen);
        });

    [Fact]
    public void ExplicitEntryActivationCancelsPendingRestore()
        => WpfTestApplication.Run(() =>
        {
            using var fixture = new CalendarFixture(300, 500, dayEntries: 4);
            fixture.ViewModel.OpenEventsCommand.Execute(null);
            fixture.Drain();
            var item = fixture.ViewModel.EventsViewModel!.Items[2];
            fixture.ViewModel.BackToCalendarCommand.Execute(null);
            fixture.Drain();
            fixture.View.CaptureLayoutChange();
            fixture.View.RestoreLayoutChange();
            Assert.True(fixture.View.IsDayScrollRestorePending);
            fixture.ViewModel.EventsViewModel.ActivateEventCommand.Execute(item);
            Assert.False(fixture.View.IsDayScrollRestorePending);
            fixture.Drain();
            Assert.Equal(item.Id, fixture.ViewModel.HighlightedEntryId);
            Assert.Contains(item.Id, VisibleEvents(fixture.View));
        });

    private static bool IsVisible(FrameworkElement element, ScrollViewer scroll)
    {
        var top = element.TranslatePoint(new Point(), scroll).Y;
        return top + element.ActualHeight > 0 && top < scroll.ViewportHeight;
    }

    private static UIElement? FindScrollBar(DependencyObject root)
    {
        if (root is System.Windows.Controls.Primitives.ScrollBar bar) return bar;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollBar(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found)
                return found;
        return null;
    }

    private static Guid FirstVisibleEvent(CalendarToolView view)
    {
        return VisibleEvents(view).First();
    }

    private static IEnumerable<Guid> VisibleEvents(CalendarToolView view)
    {
        var items = (ItemsControl)view.FindName("DayPanelEventItems");
        var scroll = (ScrollViewer)view.FindName("DayPanelScrollViewer");
        for (var i = 0; i < items.Items.Count; i++)
        {
            if (items.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement element)
                continue;
            var top = element.TranslatePoint(new Point(), scroll).Y;
            if (top + element.ActualHeight > 0 && top < scroll.ViewportHeight)
                yield return ((CalendarEntryItemViewModel)items.Items[i]).Id;
        }
    }

    private sealed class CalendarFixture : IDisposable
    {
        internal CalendarToolViewModel ViewModel { get; }
        internal CalendarToolView View { get; }
        internal Window Window { get; }

        internal CalendarFixture(double width, double height,
            int dayEntries = 0, int manyEntries = 0)
        {
            ViewModel = new CalendarToolViewModel(
                new CalendarSettings { Language = CalendarLanguageMode.English,
                    FirstDayOfWeek = FirstDayOfWeekMode.Sunday },
                new CalendarLanguageResolver(() => new CultureInfo("en-US")),
                new HebrewCalendarHolidayProvider(), () => Day,
                new CultureInfo("en-US"));
            ViewModel.SelectDateCommand.Execute(Day);
            for (var i = 0; i < dayEntries + manyEntries; i++)
            {
                if (i >= dayEntries)
                    ViewModel.SelectDateCommand.Execute(Day.AddDays((i - dayEntries) / 5));
                ViewModel.BeginAddEventCommand.Execute(null);
                ViewModel.EventDraftText = $"Event {i}: a long enough description to wrap onto several lines in the narrow panel";
                ViewModel.SaveEventCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            }
            ViewModel.SelectDateCommand.Execute(Day);
            View = new CalendarToolView { DataContext = ViewModel };
            Window = new Window { Content = View, Width = width, Height = height,
                Left = -10000, Top = -10000, ShowInTaskbar = false,
                ShowActivated = false, WindowStyle = WindowStyle.None };
            Window.Show();
            Drain();
        }

        internal ScrollViewer Scroll(string name) =>
            (ScrollViewer)View.FindName(name);

        internal void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle,
                new Action(() => { }));
            Window.UpdateLayout();
        }

        public void Dispose() => Window.Close();
    }
}
