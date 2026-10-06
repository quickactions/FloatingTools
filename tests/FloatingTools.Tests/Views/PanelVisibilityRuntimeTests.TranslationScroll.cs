using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void TranslationHistoryLoadsAtLatestWithoutStealingComposerFocus()
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, historyStore: store);
            var view = TranslationView(harness);
            var scroller = TranslationScroller(view);
            var focusBefore = Keyboard.FocusedElement;

            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();

            Assert.Equal(24, harness.Translation.Items.Count);
            Assert.True(scroller.ScrollableHeight > 200);
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
            Assert.Same(focusBefore, Keyboard.FocusedElement);
        });

    [Fact]
    public void TranslationDetachedPassiveAppendShowsQuietReturnAndPreservesReadingPosition()
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, historyStore: store);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);
            var button = (Button)view.FindName("ScrollToLatestButton");
            button.ApplyTemplate();
            var dot = (System.Windows.Shapes.Ellipse)button.Template.FindName("UnseenContentDot", button);
            Assert.Equal(Visibility.Collapsed, button.Visibility);

            view.ScrollAnchor.RecordWheel(120);
            ScrollTranslationEntryToTop(view, scroller, 5);
            DrainDispatcher();
            var before = TopVisibleTranslation(view, scroller);
            Assert.False(view.ScrollAnchor.IsAttached);
            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.Equal(Visibility.Collapsed, dot.Visibility);
            Assert.Same(Application.Current.FindResource("FloatingToolsScrollToAnchorButtonStyle"),
                button.Style);

            var focusBefore = Keyboard.FocusedElement;
            harness.Translation.Items.Add(new TranslationEntryViewModel(
                TranslationHistoryEntry(99), new NullClipboardService(), store));
            DrainDispatcher();
            var after = TopVisibleTranslation(view, scroller);
            Assert.Same(before.Item, after.Item);
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
            Assert.True(view.ScrollAnchor.HasUnseenContent);
            Assert.Equal(Visibility.Visible, dot.Visibility);
            Assert.Same(focusBefore, Keyboard.FocusedElement);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.False(view.ScrollAnchor.HasUnseenContent);
            Assert.Equal(Visibility.Collapsed, button.Visibility);
            Assert.Equal(Visibility.Collapsed, dot.Visibility);
            Assert.True(scroller.VerticalOffset > 120);
        });

    [Fact]
    public void TranslationAttachedPassiveAppendFollowsLatestAndUserReturnReattachesWithinTwelveDip()
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, historyStore: store);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);

            harness.Translation.Items.Add(new TranslationEntryViewModel(
                TranslationHistoryEntry(99), new NullClipboardService(), store));
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);

            view.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(scroller.ScrollableHeight - 50);
            DrainDispatcher();
            Assert.False(view.ScrollAnchor.IsAttached);
            view.ScrollAnchor.RecordWheel(-120);
            scroller.ScrollToVerticalOffset(scroller.ScrollableHeight - 12);
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.False(view.ScrollAnchor.HasUnseenContent);
            Assert.Equal(Visibility.Collapsed,
                ((Button)view.FindName("ScrollToLatestButton")).Visibility);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TranslationExplicitSentenceAndWordResultsRevealLatest(bool contextualWord)
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, historyStore: store);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);
            view.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            DrainDispatcher();
            Assert.False(view.ScrollAnchor.IsAttached);
            var focusRequests = 0;
            harness.Translation.ComposerFocusRequested += (_, _) => focusRequests++;

            if (contextualWord)
            {
                harness.Translation.InputText = "preserved draft";
                harness.Translation.TranslateEnglishWordInContextCommand.ExecuteAsync(
                    new ContextualWordTranslationRequest("apply", "I will apply today."))
                    .GetAwaiter().GetResult();
                Assert.Equal("preserved draft", harness.Translation.InputText);
                Assert.Equal("apply", harness.Translation.Items.Last().SourceText);
                Assert.Equal(0, focusRequests);
            }
            else
            {
                harness.Translation.InputText = "new sentence";
                harness.Translation.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.Equal(string.Empty, harness.Translation.InputText);
                Assert.Equal("new sentence", harness.Translation.Items.Last().SourceText);
                Assert.Equal(1, focusRequests);
            }
            DrainDispatcher();

            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.False(view.ScrollAnchor.HasUnseenContent);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
        });

    [Theory]
    [InlineData(DockSide.Right, DockSide.Top)]
    [InlineData(DockSide.Top, DockSide.Right)]
    public void TranslationDockChangePreservesLatestOrTopVisibleEntry(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                historyStore: store,
                topDockLanguage: initial == DockSide.Top ? ApplicationLanguageMode.English : null);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);

            PrepareDrop(harness, destination);
            harness.Toolbar.CompletePendingDrag();
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);

            view.ScrollAnchor.RecordWheel(120);
            ScrollTranslationEntryToTop(view, scroller, 5);
            DrainDispatcher();
            var before = TopVisibleTranslation(view, scroller);
            PrepareDrop(harness, initial);
            harness.Toolbar.CompletePendingDrag();
            DrainDispatcher();
            var after = TopVisibleTranslation(view, scroller);
            Assert.True(ReferenceEquals(before.Item, after.Item),
                $"Before={((TranslationEntryViewModel)before.Item).SourceText}, " +
                $"after={((TranslationEntryViewModel)after.Item).SourceText}, " +
                $"offset={scroller.VerticalOffset}, height={scroller.ScrollableHeight}");
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
            Assert.False(view.ScrollAnchor.IsAttached);
        });

    [Theory]
    [InlineData(DockSide.Right, false)]
    [InlineData(DockSide.Right, true)]
    [InlineData(DockSide.Top, false)]
    [InlineData(DockSide.Top, true)]
    public void TranslationPresetChangesPreserveLatestOrReadingEntry(DockSide dock, bool detached)
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                historyStore: store,
                topDockLanguage: dock == DockSide.Top ? ApplicationLanguageMode.English : null);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);
            if (detached)
            {
                view.ScrollAnchor.RecordWheel(120);
                ScrollTranslationEntryToTop(view, scroller, 5);
                DrainDispatcher();
            }
            var before = detached ? TopVisibleTranslation(view, scroller) : default;

            foreach (var preset in new[] { PanelSizePreset.Large, PanelSizePreset.Standard })
            {
                harness.ViewModel.SelectPanelSizeCommand.Execute(preset);
                DrainDispatcher();
                Assert.Equal(!detached, view.ScrollAnchor.IsAttached);
                if (detached)
                {
                    var after = TopVisibleTranslation(view, scroller);
                    Assert.Same(before.Item, after.Item);
                    Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
                }
                else Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TranslationReopenPreservesAttachedOrDetachedPosition(bool detached)
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, historyStore: store);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);
            if (detached)
            {
                view.ScrollAnchor.RecordWheel(120);
                scroller.ScrollToVerticalOffset(120);
                DrainDispatcher();
            }
            var before = detached ? TopVisibleTranslation(view, scroller) : default;

            harness.Panel.Hide();
            harness.Translation.Items.Add(new TranslationEntryViewModel(
                TranslationHistoryEntry(99), new NullClipboardService(), store));
            harness.Panel.Show();
            DrainDispatcher();

            Assert.Equal(!detached, view.ScrollAnchor.IsAttached);
            Assert.Equal(detached, view.ScrollAnchor.HasUnseenContent);
            if (detached)
            {
                var after = TopVisibleTranslation(view, scroller);
                Assert.Same(before.Item, after.Item);
                Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
            }
            else Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
        });

    [Fact]
    public void TranslationClearHistoryResetsDetachedAndUnseenState()
        => WpfTestApplication.Run(() =>
        {
            var store = TranslationHistory();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, historyStore: store);
            var view = TranslationView(harness);
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            var scroller = TranslationScroller(view);
            view.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            DrainDispatcher();
            harness.Translation.Items.Add(new TranslationEntryViewModel(
                TranslationHistoryEntry(99), new NullClipboardService(), store));
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.HasUnseenContent);

            harness.Translation.ClearHistoryCommand.Execute(null);
            DrainDispatcher();

            Assert.Empty(harness.Translation.Items);
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.False(view.ScrollAnchor.HasUnseenContent);
            Assert.Equal(Visibility.Collapsed,
                ((Button)view.FindName("ScrollToLatestButton")).Visibility);
        });

    private static TranslationToolView TranslationView(ShortcutHarness harness) =>
        (TranslationToolView)harness.Fixture.HostContent(ToolId.Translation)!;

    private static ScrollViewer TranslationScroller(TranslationToolView view) =>
        (ScrollViewer)view.FindName("FeedScrollViewer");

    private static (object Item, double Top) TopVisibleTranslation(
        TranslationToolView view, ScrollViewer scroller)
    {
        var items = (ItemsControl)view.FindName("FeedItemsControl");
        for (var i = 0; i < items.Items.Count; i++)
        {
            if (items.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;
            var top = container.TransformToAncestor(scroller).Transform(new Point()).Y;
            if (top + container.ActualHeight > scroller.Padding.Top)
                return (items.Items[i], top - scroller.Padding.Top);
        }
        throw new InvalidOperationException("No visible Translation entry.");
    }

    private static void ScrollTranslationEntryToTop(
        TranslationToolView view, ScrollViewer scroller, int index)
    {
        var items = (ItemsControl)view.FindName("FeedItemsControl");
        var container = (FrameworkElement)items.ItemContainerGenerator.ContainerFromIndex(index);
        var top = container.TransformToAncestor(scroller).Transform(new Point()).Y;
        // Place the target slightly inside the viewport so fractional WPF layout
        // rounding cannot count the preceding entry's final pixel as visible.
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset + top - scroller.Padding.Top + 10);
    }

    private static InMemoryTranslationHistoryStore TranslationHistory()
    {
        var store = new InMemoryTranslationHistoryStore();
        for (var index = 0; index < 24; index++)
            store.AddOrUpdateAsync(TranslationHistoryEntry(index)).GetAwaiter().GetResult();
        return store;
    }

    private static TranslationEntry TranslationHistoryEntry(int index)
    {
        var created = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(index);
        return new TranslationEntry
        {
            Id = Guid.NewGuid(),
            SourceText = $"Entry {index}: a long source sentence with enough words to wrap in the narrow panel.",
            Result = new TranslationResult(
                $"Result {index}: a longer translated sentence that changes height as the panel changes width."),
            CreatedAt = created,
            LastUsedAt = created
        };
    }
}
