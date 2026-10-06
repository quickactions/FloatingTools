using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.SharedUi.Scrolling;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    [Theory]
    [InlineData(ToolId.QuickChat, DockSide.Right, PanelSizePreset.Standard)]
    [InlineData(ToolId.QuickChat, DockSide.Right, PanelSizePreset.Large)]
    [InlineData(ToolId.QuickChat, DockSide.Top, PanelSizePreset.Standard)]
    [InlineData(ToolId.QuickChat, DockSide.Top, PanelSizePreset.Large)]
    [InlineData(ToolId.QuickChat, DockSide.Left, PanelSizePreset.Standard)]
    [InlineData(ToolId.QuickChat, DockSide.Left, PanelSizePreset.Large)]
    [InlineData(ToolId.Translation, DockSide.Right, PanelSizePreset.Standard)]
    [InlineData(ToolId.Translation, DockSide.Right, PanelSizePreset.Large)]
    [InlineData(ToolId.Translation, DockSide.Top, PanelSizePreset.Standard)]
    [InlineData(ToolId.Translation, DockSide.Top, PanelSizePreset.Large)]
    [InlineData(ToolId.Translation, DockSide.Left, PanelSizePreset.Standard)]
    [InlineData(ToolId.Translation, DockSide.Left, PanelSizePreset.Large)]
    public void ScrollTab_FollowsComposerAndReceivesWindowInput(
        ToolId tool, DockSide dock, PanelSizePreset preset)
        => WpfTestApplication.Run(() => VerifyScrollTab(tool, dock, preset));

    private static void VerifyScrollTab(ToolId tool, DockSide dock, PanelSizePreset preset)
    {
        using var harness = ShortcutHarness.Create(tool, null,
            historyStore: tool == ToolId.Translation ? TranslationHistory() : null,
            topDockLanguage: dock == DockSide.Top ? ApplicationLanguageMode.English : null,
            quickChatSession: tool == ToolId.QuickChat ? LongConversation() : null);
        if (dock == DockSide.Left)
        {
            PrepareDrop(harness, DockSide.Left);
            harness.Toolbar.CompletePendingDrag();
            DrainDispatcher();
        }
        if (preset == PanelSizePreset.Large)
        {
            harness.ViewModel.SelectPanelSizeCommand.Execute(preset);
            DrainDispatcher();
        }

        var view = (UserControl)harness.Fixture.HostContent(tool)!;
        var scroller = (ScrollViewer)view.FindName(tool == ToolId.QuickChat
            ? "ConversationScrollViewer" : "FeedScrollViewer");
        if (tool == ToolId.Translation)
        {
            harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            DrainDispatcher();
        }
        var button = (Button)view.FindName("ScrollToLatestButton");
        var composer = (FrameworkElement)view.FindName(tool == ToolId.QuickChat
            ? "ComposerContainer" : "TranslationComposerSurface");
        Assert.Equal(Visibility.Collapsed, button.Visibility);
        Assert.True(tool == ToolId.QuickChat
            ? !((FloatingTools.App.ViewModels.QuickChatViewModel)view.DataContext).IsNewChatConfirmationOpen
            : !harness.Translation.IsAppMenuOpen);
        if (tool == ToolId.Translation)
            Assert.Equal(Visibility.Collapsed,
                ((FrameworkElement)view.FindName("TranslationHeaderExpandedContent")).Visibility);

        var window = harness.Panel;
        DrainDispatcher();
        window.UpdateLayout();
        DrainDispatcher();
        window.UpdateLayout();
        Assert.True(scroller.VerticalOffset > 0);
        if (view is QuickChatToolView chat)
            chat.ScrollAnchor.RecordWheel(120);
        else
            ((TranslationToolView)view).ScrollAnchor.RecordWheel(120);
        DrainDispatcher();
        Assert.Equal(Visibility.Visible, button.Visibility);
        window.UpdateLayout();
        var composerShown = WindowBounds(composer, window);
        var tab = WindowBounds(button, window);
        var scale = tab.Width / 56;
        Assert.Equal(56, button.ActualWidth, 1);
        Assert.Equal(20, button.ActualHeight, 1);
        Assert.Equal(20 * scale, tab.Height, 1);
        Assert.InRange(Math.Abs(tab.Left + tab.Width / 2 - composerShown.Left - composerShown.Width / 2), 0, scale);
        Assert.InRange(Math.Abs(tab.Bottom - composerShown.Top), 0, scale);

        foreach (var point in new[]
        {
            new Point(tab.Left + tab.Width / 2, tab.Top + tab.Height / 2),
            new Point(tab.Left + tab.Width / 2, tab.Top + 3 * scale),
            new Point(tab.Left + 3 * scale, tab.Top + tab.Height / 2),
            new Point(tab.Right - 3 * scale, tab.Top + tab.Height / 2)
        })
        {
            var hit = Assert.IsAssignableFrom<DependencyObject>(window.InputHitTest(point));
            Assert.True(HasAncestor(hit, button),
                $"Window hit {hit.GetType().Name} instead of the tab at {point}; tab={tab}");
        }

        foreach (var point in new[]
        {
            new Point(tab.Left - 2 * scale, tab.Top + tab.Height / 2),
            new Point(tab.Right + 2 * scale, tab.Top + tab.Height / 2),
            new Point(tab.Left + tab.Width / 2, tab.Top - 2 * scale)
        })
        {
            var hit = Assert.IsAssignableFrom<DependencyObject>(window.InputHitTest(point));
            Assert.False(HasAncestor(hit, button));
            Assert.True(HasAncestor(hit, scroller));
        }
        var below = Assert.IsAssignableFrom<DependencyObject>(window.InputHitTest(
            new Point(tab.Left + tab.Width / 2, tab.Bottom + 2 * scale)));
        Assert.True(HasAncestor(below, composer));

        button.ApplyTemplate();
        var dot = (System.Windows.Shapes.Ellipse)button.Template.FindName("UnseenContentDot", button);
        Assert.Equal(ScrollToAnchor.GetHasUnseenContent(button), dot.Visibility == Visibility.Visible);

        // Compare the two visibility arrangements after the real controller has detached.
        // This isolates the tab's layout effect from deferred feed content measurement.
        var feedHeight = scroller.ActualHeight;
        var viewport = scroller.ViewportHeight;
        var extent = scroller.ExtentHeight;
        button.Visibility = Visibility.Collapsed;
        window.UpdateLayout();
        AssertBounds(composerShown, WindowBounds(composer, window));
        Assert.Equal(feedHeight, scroller.ActualHeight, 1);
        Assert.Equal(viewport, scroller.ViewportHeight, 1);
        Assert.Equal(extent, scroller.ExtentHeight, 1);
        button.Visibility = Visibility.Visible;
        window.UpdateLayout();
        AssertBounds(composerShown, WindowBounds(composer, window));
        Assert.Equal(feedHeight, scroller.ActualHeight, 1);
        Assert.Equal(viewport, scroller.ViewportHeight, 1);
        Assert.Equal(extent, scroller.ExtentHeight, 1);

        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        DrainDispatcher();
        Assert.Equal(Visibility.Collapsed, button.Visibility);
    }

    [Theory]
    [InlineData(ToolId.QuickChat)]
    [InlineData(ToolId.Translation)]
    public void ScrollTab_StaysUnderMenuOrConfirmation(ToolId tool)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(tool, null,
                historyStore: tool == ToolId.Translation ? TranslationHistory() : null,
                topDockLanguage: ApplicationLanguageMode.English,
                quickChatSession: tool == ToolId.QuickChat ? LongConversation() : null);
            var view = (UserControl)harness.Fixture.HostContent(tool)!;
            if (tool == ToolId.Translation)
            {
                harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
                DrainDispatcher();
            }
            var scroller = (ScrollViewer)view.FindName(tool == ToolId.QuickChat
                ? "ConversationScrollViewer" : "FeedScrollViewer");
            if (view is QuickChatToolView chat)
                chat.ScrollAnchor.RecordWheel(120);
            else
                ((TranslationToolView)view).ScrollAnchor.RecordWheel(120);
            DrainDispatcher();
            var button = (Button)view.FindName("ScrollToLatestButton");
            Assert.Equal(Visibility.Visible, button.Visibility);
            var tab = WindowBounds(button, harness.Panel);
            var center = new Point(tab.Left + tab.Width / 2, tab.Top + tab.Height / 2);
            Assert.True(HasAncestor((DependencyObject)harness.Panel.InputHitTest(center), button));

            if (view is QuickChatToolView)
                ((FloatingTools.App.ViewModels.QuickChatViewModel)view.DataContext).IsNewChatConfirmationOpen = true;
            else
                harness.Translation.IsAppMenuOpen = true;
            DrainDispatcher();
            var hit = Assert.IsAssignableFrom<DependencyObject>(harness.Panel.InputHitTest(center));
            Assert.False(HasAncestor(hit, button));
            if (tool == ToolId.Translation)
                Assert.True(HasAncestor(hit,
                    (FrameworkElement)view.FindName("TranslationHeaderExpandedContent")));
        });

    [Theory]
    [InlineData(ToolId.QuickChat)]
    [InlineData(ToolId.Translation)]
    public void ScrollTab_ZoomAndRtlKeepComposerAlignmentAndInput(ToolId tool)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(tool, null,
                historyStore: tool == ToolId.Translation ? TranslationHistory() : null,
                quickChatSession: tool == ToolId.QuickChat ? LongConversation() : null);
            var view = (UserControl)harness.Fixture.HostContent(tool)!;
            if (tool == ToolId.Translation)
            {
                harness.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
                DrainDispatcher();
            }
            var scroller = (ScrollViewer)view.FindName(tool == ToolId.QuickChat
                ? "ConversationScrollViewer" : "FeedScrollViewer");
            if (view is QuickChatToolView chat)
                chat.ScrollAnchor.RecordWheel(120);
            else
                ((TranslationToolView)view).ScrollAnchor.RecordWheel(120);
            DrainDispatcher();
            var button = (Button)view.FindName("ScrollToLatestButton");
            var composer = (FrameworkElement)view.FindName(tool == ToolId.QuickChat
                ? "ComposerContainer" : "TranslationComposerSurface");
            Assert.Equal(Visibility.Visible, button.Visibility);
            view.FlowDirection = FlowDirection.RightToLeft;
            view.LayoutTransform = new ScaleTransform(1.25, 1.25);
            harness.Panel.UpdateLayout();
            var tab = WindowBounds(button, harness.Panel);
            var box = WindowBounds(composer, harness.Panel);
            Assert.InRange(Math.Abs(tab.Left + tab.Width / 2 - box.Left - box.Width / 2), 0, 1.25);
            Assert.InRange(Math.Abs(tab.Bottom - box.Top), 0, 1.25);
            var center = new Point(tab.Left + tab.Width / 2, tab.Top + tab.Height / 2);
            var hit = Assert.IsAssignableFrom<DependencyObject>(harness.Panel.InputHitTest(center));
            Assert.True(HasAncestor(hit, button));
        });

    [Fact]
    public void QuickChatScrollTab_StaysAttachedWhenComposerErrorAppears()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.QuickChat, null,
                quickChatSession: LongConversation());
            var view = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            var chat = (FloatingTools.App.ViewModels.QuickChatViewModel)view.DataContext;
            var button = (Button)view.FindName("ScrollToLatestButton");
            var composer = (FrameworkElement)view.FindName("ComposerContainer");
            var scroller = (ScrollViewer)view.FindName("ConversationScrollViewer");
            view.ScrollAnchor.RecordWheel(120);
            Assert.Equal(Visibility.Visible, button.Visibility);

            chat.ErrorMessage = "A representative inline composer error.";
            DrainDispatcher();
            var tab = WindowBounds(button, harness.Panel);
            var box = WindowBounds(composer, harness.Panel);
            Assert.InRange(Math.Abs(tab.Left + tab.Width / 2 - box.Left - box.Width / 2), 0, 1);
            Assert.InRange(Math.Abs(tab.Bottom - box.Top), 0, 1);
            var point = new Point(tab.Left + tab.Width / 2, tab.Top + tab.Height / 2);
            var hit = Assert.IsAssignableFrom<DependencyObject>(harness.Panel.InputHitTest(point));
            Assert.True(HasAncestor(hit, button));
            Assert.True(scroller.ViewportHeight > 0);
        });

    private static Rect WindowBounds(FrameworkElement element, Visual window) =>
        element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));

    private static void AssertBounds(Rect expected, Rect actual)
    {
        Assert.InRange(Math.Abs(expected.Left - actual.Left), 0, 1);
        Assert.InRange(Math.Abs(expected.Top - actual.Top), 0, 1);
        Assert.InRange(Math.Abs(expected.Width - actual.Width), 0, 1);
        Assert.InRange(Math.Abs(expected.Height - actual.Height), 0, 1);
    }

    private static bool HasAncestor(DependencyObject hit, DependencyObject ancestor)
    {
        for (DependencyObject? current = hit; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }
}
