using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The quiet reveal that follows a dock change with an open panel. Behaviour is checked
/// through the reveal controller's state and the target's opacity and transform; the
/// 140 ms clock is never waited on except in the one test that proves natural completion.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    private sealed record RevealSnapshot(double Opacity, Vector Offset, bool Active, int Generation);

    [Theory]
    [InlineData(DockSide.Top, DockSide.Right)]
    [InlineData(DockSide.Top, DockSide.Left)]
    [InlineData(DockSide.Right, DockSide.Top)]
    [InlineData(DockSide.Left, DockSide.Top)]
    [InlineData(DockSide.Right, DockSide.Left)]
    [InlineData(DockSide.Left, DockSide.Right)]
    public void DockReveal_IsPreparedBeforeShowTowardTheToolbarAndEndsClean(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(initial, ToolId.Translation);
            var frames = EnableReveal(harness);
            harness.Panel.Reveal.CompleteNow();
            var host = RevealHost(harness);
            var snapshots = TrackVisible(harness);

            PrepareDrop(harness, destination);
            var generation = harness.Panel.Reveal.Generation;
            harness.Toolbar.CompletePendingDrag();

            // First exposure of the window: already hidden, already displaced.
            var first = Assert.Single(snapshots);
            var opening = harness.Settings.WindowPlacement!.TopOpeningDirection;
            var expected = destination == DockSide.Top
                ? new Vector(opening == TopOpeningDirection.Right ? -6 : 6, 0)
                : new Vector(0, -6);
            Assert.Equal(0, first.Opacity);
            Assert.Equal(expected, first.Offset);
            Assert.True(first.Active);
            Assert.Equal(generation + 1, first.Generation);

            // Running: clocks attached, final base values untouched by layout.
            frames.Render(2);
            Assert.True(harness.Panel.Reveal.IsAnimating);
            Assert.True(host.HasAnimatedProperties);

            harness.Panel.Reveal.CompleteNow();
            AssertRevealSettled(harness);
        });

    [Theory]
    [InlineData(0, 6, 0)]
    [InlineData(1, 0, 6)]
    [InlineData(2, -6, 0)]
    [InlineData(3, 0, -6)]
    public void DockReveal_StartsTowardTheToolbarForEveryContactEdge(
        int toolbarEdge, double x, double y)
        => Assert.Equal(new Vector(x, y),
            PanelRevealController.StartOffsetFor((BlockEdge)toolbarEdge));

    [Fact]
    public void DockReveal_TopWithLeftOpeningSlidesFromTheRight()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                topDockLanguage: ApplicationLanguageMode.Hebrew);
            var frames = EnableReveal(harness);
            var snapshots = TrackVisible(harness);

            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            harness.Panel.Reveal.CompleteNow();
            PrepareDrop(harness, DockSide.Top);
            harness.Toolbar.CompletePendingDrag();

            Assert.Equal(TopOpeningDirection.Left,
                harness.Settings.WindowPlacement!.TopOpeningDirection);
            Assert.Equal(new Vector(6, 0), snapshots[^1].Offset);
            Assert.Equal(0, snapshots[^1].Opacity);
            harness.Panel.Reveal.CompleteNow();
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_NormalPanelOpenAndToolSwitchDoNotAnimate()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, ToolId.Translation);
            var frames = EnableReveal(harness);
            var generation = harness.Panel.Reveal.Generation;
            var snapshots = TrackVisible(harness);

            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            DrainDispatcher();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            Assert.Empty(snapshots);

            harness.ClosePanel();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
            DrainDispatcher();

            var shown = Assert.Single(snapshots);
            Assert.Equal(1, shown.Opacity);
            Assert.Equal(default, shown.Offset);
            Assert.False(shown.Active);
            Assert.Equal(generation, shown.Generation);
            Assert.False(harness.Panel.Reveal.IsAnimating);
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_ToolMenuOpeningDoesNotAnimate()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, ToolId.Translation);
            var frames = EnableReveal(harness);
            var generation = harness.Panel.Reveal.Generation;

            ((Button)harness.Toolbar.FindName("ToolsMenuButton")).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            ((Button)harness.Toolbar.FindName("TranslationTileButton")).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            DrainDispatcher();

            Assert.Equal(generation, harness.Panel.Reveal.Generation);
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_ReducedMotionShowsTheFinalStateImmediately()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            var generation = harness.Panel.Reveal.Generation;
            var snapshots = TrackVisible(harness);

            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();

            var shown = Assert.Single(snapshots);
            Assert.Equal(1, shown.Opacity);
            Assert.Equal(default, shown.Offset);
            Assert.False(shown.Active);
            Assert.Equal(generation, shown.Generation);
            Assert.False(harness.Panel.Reveal.IsAnimating);
            Assert.Equal(DockSide.Right, harness.Settings.WindowPlacement!.DockSide);
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_NewDragCancelsTheRevealAndHidesThePanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var frames = EnableReveal(harness);
            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            frames.Render(2);
            Assert.True(harness.Panel.Reveal.IsAnimating);

            PrepareDrop(harness, DockSide.Left);

            Assert.False(harness.Panel.IsVisible);
            Assert.False(harness.Panel.Reveal.IsActive);
            AssertRevealSettled(harness);
            harness.Toolbar.CompletePendingDrag();
            harness.Panel.Reveal.CompleteNow();
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_HideAndCloseCancelTheRevealWithoutALaterStaleCompletion()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var frames = EnableReveal(harness);
            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            frames.Render(2);
            Assert.True(harness.Panel.Reveal.IsAnimating);

            harness.ClosePanel();
            Assert.False(harness.Panel.Reveal.IsActive);
            AssertRevealSettled(harness);

            // Later ordinary open: a stale completion of the cancelled clock must not
            // touch the new, unanimated state.
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
            WaitFor(TimeSpan.FromMilliseconds(250));
            Assert.True(harness.Panel.IsVisible);
            AssertRevealSettled(harness);
            Assert.False(harness.Panel.Reveal.IsActive);

            PrepareDrop(harness, DockSide.Left);
            harness.Toolbar.CompletePendingDrag();
            harness.Coordinator.CloseAll();
            Assert.False(harness.Panel.Reveal.IsActive);
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_SuccessiveTransitionsSupersedeEachOther()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var frames = EnableReveal(harness);
            var snapshots = TrackVisible(harness);

            foreach (var destination in new[] { DockSide.Right, DockSide.Top, DockSide.Left, DockSide.Top })
            {
                PrepareDrop(harness, destination);
                harness.Toolbar.CompletePendingDrag();
                frames.Render(2);
                Assert.True(harness.Panel.Reveal.IsAnimating);
            }

            Assert.Equal(4, snapshots.Count);
            Assert.All(snapshots, snapshot =>
            {
                Assert.Equal(0, snapshot.Opacity);
                Assert.Equal(6, Math.Abs(snapshot.Offset.X) + Math.Abs(snapshot.Offset.Y));
            });
            Assert.Equal(4, snapshots.Select(snapshot => snapshot.Generation).Distinct().Count());
            harness.Panel.Reveal.CompleteNow();
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_NeverChangesWindowOrLayoutGeometry()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var frames = EnableReveal(harness);
            PrepareDrop(harness, DockSide.Right);
            var placement = new WindowPlacementService();
            var toolbarHandle = new WindowInteropHelper(harness.Toolbar).Handle;
            var panelHandle = new WindowInteropHelper(harness.Panel).Handle;
            var host = RevealHost(harness);

            harness.Toolbar.CompletePendingDrag();
            frames.Render(2);
            Assert.True(harness.Panel.Reveal.IsAnimating);
            var toolbar = placement.GetWindowBounds(toolbarHandle);
            var panel = placement.GetWindowBounds(panelHandle);
            var size = (host.ActualWidth, host.ActualHeight, harness.Panel.Width, harness.Panel.Height);
            var margin = host.Margin;

            using var log = new NativeGeometryLog(harness.Toolbar, harness.Panel, () => true);
            DrainDispatcher();
            harness.Panel.Reveal.CompleteNow();
            harness.Panel.UpdateLayout();
            DrainDispatcher();
            log.Stop();

            Assert.Empty(log.Changes);
            Assert.Equal(toolbar, placement.GetWindowBounds(toolbarHandle));
            Assert.Equal(panel, placement.GetWindowBounds(panelHandle));
            Assert.Equal(size, (host.ActualWidth, host.ActualHeight, harness.Panel.Width, harness.Panel.Height));
            Assert.Equal(margin, host.Margin);
        });

    [Fact]
    public void DockReveal_RunsToCompletionOnItsOwnAndLeavesNoClocks()
        => WpfTestApplication.Run(() =>
        {
            // Real WPF render passes: the reveal waits for them, starts, and completes.
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            harness.Panel.Reveal.AnimationsEnabled = () => true;
            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            Assert.True(harness.Panel.Reveal.IsWaitingForFirstFrame);

            var started = false;
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (harness.Panel.Reveal.IsActive && DateTime.UtcNow < deadline)
            {
                started |= harness.Panel.Reveal.IsAnimating;
                WaitFor(TimeSpan.FromMilliseconds(10));
            }

            Assert.True(started);
            Assert.False(harness.Panel.Reveal.IsActive);
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_ClockStartsOnlyAfterTheFirstRenderPassOfTheShownPanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var frames = EnableReveal(harness);
            var host = RevealHost(harness);
            var order = new List<string>();
            harness.Panel.HideLastPresentedFrame = _ =>
            {
                order.Add(harness.Panel.IsVisible ? "stale-hidden-after-show" : "stale-hidden");
                return true;
            };
            harness.Panel.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) order.Add($"show opacity={host.Opacity}");
            };
            PrepareDrop(harness, DockSide.Right);

            harness.Toolbar.CompletePendingDrag();
            order.Add($"after-show waiting={harness.Panel.Reveal.IsWaitingForFirstFrame}");
            Assert.False(harness.Panel.Reveal.IsAnimating);
            Assert.Equal(1, frames.Subscribers);

            // The first render pass draws the prepared state; the clock has not started.
            frames.Render(1);
            Assert.False(harness.Panel.Reveal.IsAnimating);
            Assert.Equal(0, host.Opacity);
            order.Add("frame-1 rendered");

            // The next pass begins after it: the reveal starts and stops listening.
            frames.Render(1);
            Assert.True(harness.Panel.Reveal.IsAnimating);
            Assert.Equal(0, frames.Subscribers);
            order.Add("reveal started");

            Assert.Equal(new[]
            {
                "stale-hidden", "show opacity=0", "after-show waiting=True",
                "frame-1 rendered", "reveal started"
            }, order);
            harness.Panel.Reveal.CompleteNow();
            AssertRevealSettled(harness);
        });

    [Fact]
    public void DockReveal_CancelWhileWaitingForTheFirstFrameNeverStartsLater()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var frames = EnableReveal(harness);
            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            Assert.True(harness.Panel.Reveal.IsWaitingForFirstFrame);
            var stale = frames.Handlers.ToArray();

            PrepareDrop(harness, DockSide.Left);

            Assert.False(harness.Panel.IsVisible);
            Assert.False(harness.Panel.Reveal.IsWaitingForFirstFrame);
            Assert.Equal(0, frames.Subscribers);
            // A frame callback captured before the cancel cannot start the old reveal.
            foreach (var handler in stale) handler(null, EventArgs.Empty);
            Assert.False(harness.Panel.Reveal.IsActive);
            AssertRevealSettled(harness);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DockReveal_HidesTheStaleFrameBeforeShowOnlyForDockTransitions(bool animations)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            EnableReveal(harness);
            harness.Panel.Reveal.AnimationsEnabled = () => animations;
            var calls = new List<bool>();
            var handle = new WindowInteropHelper(harness.Panel).Handle;
            harness.Panel.HideLastPresentedFrame = window =>
            {
                Assert.Equal(handle, window);
                calls.Add(harness.Panel.IsVisible);
                return true;
            };

            // Ordinary close/open and tool switches keep presenting as before.
            harness.ClosePanel();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            DrainDispatcher();
            Assert.Empty(calls);

            // A dock transition, with or without motion, hides the stale frame while hidden.
            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            Assert.Equal(new[] { false }, calls);
            Assert.True(harness.Panel.IsVisible);
            harness.Panel.Reveal.CompleteNow();
            AssertRevealSettled(harness);
        });

    [Fact]
    public void LayeredWindowSurface_AppliesOnlyToLayeredWindows()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, ToolId.Translation);
            var panel = new WindowInteropHelper(harness.Panel).Handle;
            Assert.True(harness.Panel.AllowsTransparency);
            Assert.True(LayeredWindowSurface.HideLastPresentedFrame(panel));

            var plain = new Window
            {
                Left = -10_000, Top = -10_000, Width = 50, Height = 50,
                ShowInTaskbar = false, ShowActivated = false
            };
            try
            {
                plain.Show();
                Assert.False(LayeredWindowSurface.HideLastPresentedFrame(
                    new WindowInteropHelper(plain).Handle));
                Assert.False(LayeredWindowSurface.HideLastPresentedFrame(IntPtr.Zero));
            }
            finally { plain.Close(); }
        });

    [Fact]
    public void DockReveal_KeepsViewsStateAndQuickChatScrollIntact()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.QuickChat, LongConversation());
            var frames = EnableReveal(harness);
            var view = harness.Fixture.HostContent(ToolId.QuickChat);
            var scroller = ConversationScroller(harness);
            ((QuickChatToolView)view!).ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            harness.Panel.UpdateLayout();
            var before = TopVisibleMessage((QuickChatToolView)view, scroller);
            ((QuickChatViewModel)((FrameworkElement)view).DataContext).DraftText = "keep";

            PrepareDrop(harness, DockSide.Right);
            harness.Toolbar.CompletePendingDrag();
            harness.Panel.UpdateLayout();
            frames.Render(2);
            Assert.True(harness.Panel.Reveal.IsAnimating);
            var during = TopVisibleMessage((QuickChatToolView)view, scroller);
            Assert.Same(before.Item, during.Item);
            DrainDispatcher();
            harness.Panel.Reveal.CompleteNow();

            var after = TopVisibleMessage((QuickChatToolView)view, scroller);
            Assert.Same(before.Item, after.Item);
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
            Assert.Same(view, harness.Fixture.HostContent(ToolId.QuickChat));
            Assert.Equal("keep", ((QuickChatViewModel)((FrameworkElement)view).DataContext).DraftText);
            Assert.Equal(ToolId.QuickChat, harness.ViewModel.ActiveTool);
        });

    /// <summary>Allows animation and drives the reveal's frame gate by hand.</summary>
    private static ManualFrames EnableReveal(ShortcutHarness harness)
    {
        var frames = new ManualFrames();
        harness.Panel.Reveal.AnimationsEnabled = () => true;
        harness.Panel.Reveal.SubscribeToFrames = frames.Subscribe;
        return frames;
    }

    private sealed class ManualFrames
    {
        public List<EventHandler> Handlers { get; } = [];

        public int Subscribers => Handlers.Count;

        public Action Subscribe(EventHandler handler)
        {
            Handlers.Add(handler);
            return () => Handlers.Remove(handler);
        }

        public void Render(int count)
        {
            for (var frame = 0; frame < count; frame++)
                foreach (var handler in Handlers.ToArray()) handler(null, EventArgs.Empty);
        }
    }

    private static Grid RevealHost(ShortcutHarness harness) =>
        (Grid)harness.Panel.FindName("VisiblePanelHost")!;

    private static List<RevealSnapshot> TrackVisible(ShortcutHarness harness)
    {
        var snapshots = new List<RevealSnapshot>();
        var host = RevealHost(harness);
        var transform = (TranslateTransform)host.RenderTransform;
        harness.Panel.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
                snapshots.Add(new RevealSnapshot(host.Opacity, new Vector(transform.X, transform.Y),
                    harness.Panel.Reveal.IsActive, harness.Panel.Reveal.Generation));
        };
        return snapshots;
    }

    /// <summary>Final state: fully opaque, identity transform, no animation clocks.</summary>
    private static void AssertRevealSettled(ShortcutHarness harness)
    {
        var host = RevealHost(harness);
        var transform = (TranslateTransform)host.RenderTransform;
        Assert.Equal(1, host.Opacity);
        Assert.Equal(0, transform.X);
        Assert.Equal(0, transform.Y);
        Assert.False(host.HasAnimatedProperties);
        Assert.False(transform.HasAnimatedProperties);
        Assert.False(harness.Panel.Reveal.IsAnimating);
    }

    private static void WaitFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
