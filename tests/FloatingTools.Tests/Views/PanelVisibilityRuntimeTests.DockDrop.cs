using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The dock drop is one transaction: the toolbar snap is decided first, the panel
/// layout is prepared, and toolbar and panel are then placed natively together.
/// Geometry is observed through WM_WINDOWPOSCHANGED, so every native move or resize
/// is counted no matter which code issued it.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    private const int WmWindowPosChanged = 0x0047;

    [Theory]
    [InlineData(DockSide.Top, DockSide.Right)]
    [InlineData(DockSide.Top, DockSide.Left)]
    [InlineData(DockSide.Right, DockSide.Top)]
    [InlineData(DockSide.Left, DockSide.Top)]
    [InlineData(DockSide.Right, DockSide.Left)]
    public void DockDrop_PlacesToolbarOnceWithPanelLayoutAlreadyPrepared(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(initial, ToolId.Translation);
            var view = (TranslationToolView)harness.Fixture.HostContent(ToolId.Translation)!;
            var toolbarHandle = new WindowInteropHelper(harness.Toolbar).Handle;
            var placement = new WindowPlacementService();
            PrepareDrop(harness, destination);
            var dragged = placement.GetWindowBounds(toolbarHandle);

            using var log = new NativeGeometryLog(harness.Toolbar, harness.Panel,
                () => view.IsTopDocked == (destination == DockSide.Top));
            harness.Toolbar.CompletePendingDrag();
            log.Stop();

            var toolbar = placement.GetWindowBounds(toolbarHandle);
            var scale = VisualTreeHelper.GetDpi(harness.Toolbar).DpiScaleX;
            var monitor = WindowPlacementCalculator.SelectMonitor(toolbar, placement.GetMonitors());
            Assert.Equal(destination, harness.Settings.WindowPlacement!.DockSide);
            Assert.Equal(Pixels(destination == DockSide.Top ? 48 : 80, scale), toolbar.Width);
            Assert.Equal(Pixels(destination == DockSide.Top ? 80 : 48, scale), toolbar.Height);

            // One native change takes the toolbar from the drop point to its final
            // docked bounds, size included, after the panel layout was switched.
            var toolbarChange = Assert.Single(log.Changes, change => change.Window == "toolbar");
            Assert.Equal(toolbar, toolbarChange.Bounds);
            Assert.True(toolbarChange.PanelLayoutPrepared);
            Assert.NotEqual(dragged, toolbar);

            // The panel is resized and placed only while hidden.
            Assert.All(log.Changes.Where(change => change.Window == "panel"),
                change => Assert.False(change.Visible));
            Assert.True(harness.Panel.IsVisible);
            Assert.True(log.PanelBecameVisibleAt(placement.GetWindowBounds(
                new WindowInteropHelper(harness.Panel).Handle)));

            // The toolbar lands on its dock edge inside the work area.
            Assert.True(toolbar.Left >= monitor.WorkArea.Left && toolbar.Right <= monitor.WorkArea.Right);
            Assert.True(toolbar.Top >= monitor.WorkArea.Top && toolbar.Bottom <= monitor.WorkArea.Bottom);
            switch (destination)
            {
                case DockSide.Left: Assert.Equal(monitor.WorkArea.Left, toolbar.Left); break;
                case DockSide.Right: Assert.Equal(monitor.WorkArea.Right, toolbar.Right); break;
                default: Assert.Equal(monitor.WorkArea.Top, toolbar.Top); break;
            }

            // The result is the same fixed point the normal placement path computes
            // from the real window bounds: aligning again moves nothing.
            using var again = new NativeGeometryLog(harness.Toolbar, harness.Panel, () => true);
            harness.Coordinator.ShowPanel();
            again.Stop();
            Assert.Empty(again.Changes);
        });

    [Theory]
    [InlineData(DockSide.Right)]
    [InlineData(DockSide.Left)]
    public void DockDrop_UnclampedSideDropKeepsTheResolvedRestorePosition(DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            var toolbarHandle = new WindowInteropHelper(harness.Toolbar).Handle;
            var placement = new WindowPlacementService();
            var monitor = placement.GetMonitors().First(candidate => candidate.IsPrimary);
            PrepareDrop(harness, destination, monitor.WorkArea.Top + 4);

            harness.Toolbar.CompletePendingDrag();

            // Dropped at the top of the work area, the panel fits below the toolbar,
            // so the toolbar keeps exactly the position Restore resolves.
            var toolbar = placement.GetWindowBounds(toolbarHandle);
            var expected = new WindowPlacementService(harness.Settings).ResolvePlacement(
                harness.Settings.WindowPlacement, placement.GetMonitors(),
                toolbar.Width, toolbar.Height);
            Assert.Equal(expected.Left, toolbar.Left);
            Assert.Equal(expected.Top, toolbar.Top);
            Assert.Equal(monitor.WorkArea.Top + 4, toolbar.Top);
        });

    [Fact]
    public void DockDrop_WithClosedPanelPlacesTheToolbarInOneNativeOperation()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            harness.ClosePanel();
            var toolbarHandle = new WindowInteropHelper(harness.Toolbar).Handle;
            var placement = new WindowPlacementService();
            PrepareDrop(harness, DockSide.Right);

            using var log = new NativeGeometryLog(harness.Toolbar, harness.Panel, () => true);
            harness.Toolbar.CompletePendingDrag();
            log.Stop();

            var toolbar = placement.GetWindowBounds(toolbarHandle);
            var change = Assert.Single(log.Changes);
            Assert.Equal("toolbar", change.Window);
            Assert.Equal(toolbar, change.Bounds);
            Assert.Equal(DockSide.Right, harness.Settings.WindowPlacement!.DockSide);
            Assert.False(harness.Panel.IsVisible);
            Assert.Null(harness.Toolbar.TakePendingDockTarget());
        });

    [Theory]
    [InlineData(DockSide.Top, DockSide.Right)]
    [InlineData(DockSide.Right, DockSide.Top)]
    public void DockDrop_PersistsTheDockAfterTheTransactionInsteadOfDuringIt(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(initial, ToolId.Translation);
            var store = new SettingsService(harness.SettingsPath);
            Assert.Equal(initial, store.Load().WindowPlacement!.DockSide);
            PrepareDrop(harness, destination);

            harness.Toolbar.CompletePendingDrag();

            // The drop itself does not write the settings file...
            Assert.Equal(destination, harness.Settings.WindowPlacement!.DockSide);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(initial, store.Load().WindowPlacement!.DockSide);

            // ...the deferred save persists the final dock shortly after.
            DrainDispatcher();
            Assert.Equal(harness.Settings.WindowPlacement, store.Load().WindowPlacement);
        });

    [Fact]
    public void DockDrop_FlushesThePendingDockSaveWhenTheAppClosesFirst()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Top, ToolId.Translation);
            PrepareDrop(harness, DockSide.Left);
            harness.Toolbar.CompletePendingDrag();
            var dropped = harness.Settings.WindowPlacement;

            harness.Coordinator.CloseAll();

            Assert.Equal(dropped, new SettingsService(harness.SettingsPath).Load().WindowPlacement);
        });

    [Theory]
    [InlineData(DockSide.Top, DockSide.Right)]
    [InlineData(DockSide.Top, DockSide.Left)]
    [InlineData(DockSide.Right, DockSide.Top)]
    [InlineData(DockSide.Left, DockSide.Top)]
    public void QuickChatFollowingTheLatestMessageStillFollowsItInTheFirstLayoutAfterTheDrop(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(initial, ToolId.QuickChat, LongConversation());
            var scroller = ConversationScroller(harness);
            Assert.True(scroller.ScrollableHeight > 300);
            // Scrolled by the user into the follow zone near the end, not via ScrollToEnd,
            // so the viewer holds a plain offset that a reflow does not move by itself.
            var nearEnd = scroller.ScrollableHeight - 20;
            scroller.ScrollToVerticalOffset(nearEnd);
            harness.Panel.UpdateLayout();
            Assert.Equal(nearEnd, scroller.VerticalOffset, 1);
            PrepareDrop(harness, destination);

            harness.Toolbar.CompletePendingDrag();
            // The layout pass that precedes the first render already shows the end.
            harness.Panel.UpdateLayout();

            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
            DrainDispatcher();
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
        });

    [Theory]
    [InlineData(DockSide.Top, DockSide.Right)]
    [InlineData(DockSide.Top, DockSide.Left)]
    [InlineData(DockSide.Right, DockSide.Top)]
    [InlineData(DockSide.Left, DockSide.Top)]
    public void QuickChatReadingPositionSurvivesTheDropWithoutALaterJumpToTheEnd(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(initial, ToolId.QuickChat, LongConversation());
            var scroller = ConversationScroller(harness);
            var quickChat = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            quickChat.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            harness.Panel.UpdateLayout();
            Assert.False(quickChat.ScrollAnchor.IsAttached);
            var before = TopVisibleMessage(quickChat, scroller);
            PrepareDrop(harness, destination);

            harness.Toolbar.CompletePendingDrag();
            harness.Panel.UpdateLayout();
            DrainDispatcher();

            var after = TopVisibleMessage(quickChat, scroller);
            Assert.Same(before.Item, after.Item);
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
            Assert.False(quickChat.ScrollAnchor.IsAttached);
            Assert.True(scroller.ScrollableHeight - scroller.VerticalOffset > 12);
        });

    [Theory]
    [InlineData(DockSide.Top, DockSide.Right)]
    [InlineData(DockSide.Right, DockSide.Top)]
    public void NotesTopVisibleLineSurvivesDockDropBeforeAndAfterReveal(
        DockSide initial, DockSide destination)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(initial, ToolId.Notes);
            var view = (NotesToolView)harness.Fixture.HostContent(ToolId.Notes)!;
            var notes = (NotesToolViewModel)view.DataContext;
            notes.Content = string.Join(" ", Enumerable.Range(0, 130)
                .Select(i => $"Line {i} keeps a stable logical reading place through a dock change."));
            DrainDispatcher();
            var viewer = EscapeDescendants(view).OfType<ScrollViewer>()
                .Single(item => item.Name == "NotePageScrollViewer");
            viewer.ScrollToVerticalOffset(1250);
            DrainDispatcher();
            var editor = NoteTextEditorHandle.All(view).Single(); // N4: the product default editor
            var point = viewer.TranslatePoint(new Point(18, 1), editor);
            var index = editor.GetCharacterIndexFromPoint(point, true);
            index = editor.Editor.GetLineStartIndex(index);
            var before = editor.TranslatePoint(new Point(0,
                editor.GetRectFromCharacterIndex(index, true).Top), viewer).Y;

            PrepareDrop(harness, destination);
            harness.Toolbar.CompletePendingDrag();
            harness.Panel.UpdateLayout();
            var firstFrame = editor.TranslatePoint(new Point(0,
                editor.GetRectFromCharacterIndex(index, true).Top), viewer).Y;
            Assert.InRange(Math.Abs(firstFrame - before), 0, 2);
            DrainDispatcher();
            var settled = editor.TranslatePoint(new Point(0,
                editor.GetRectFromCharacterIndex(index, true).Top), viewer).Y;
            Assert.InRange(Math.Abs(settled - before), 0, 2);
        });

    [Fact]
    public void QuickChatOrdinaryReshowPreservesDetachedReadingPosition()
        => WpfTestApplication.Run(() =>
        {
            var session = LongConversation();
            using var harness = CreateDockHarness(DockSide.Right, ToolId.QuickChat, session);
            var scroller = ConversationScroller(harness);

            var quickChat = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            quickChat.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            harness.Panel.UpdateLayout();
            var before = TopVisibleMessage(quickChat, scroller);
            foreach (var discardedTransition in new[] { false, true })
            {
                if (discardedTransition) harness.Panel.BeginDockTransition();
                harness.Panel.Hide();
                session.AppendAssistant("New content while reading older messages.");
                if (discardedTransition) harness.Panel.EndDockTransition();
                harness.Panel.Show();
                DrainDispatcher();

                var after = TopVisibleMessage(quickChat, scroller);
                Assert.Same(before.Item, after.Item);
                Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
                Assert.False(quickChat.ScrollAnchor.IsAttached);
                Assert.True(quickChat.ScrollAnchor.HasUnseenContent);
            }
        });

    [Fact]
    public void QuickChatAttachedHideAndReopenShowsLatestContent()
        => WpfTestApplication.Run(() =>
        {
            var session = LongConversation();
            using var harness = CreateDockHarness(DockSide.Right, ToolId.QuickChat, session);
            var view = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            var scroller = ConversationScroller(harness);
            Assert.True(view.ScrollAnchor.IsAttached);

            harness.Panel.Hide();
            session.AppendAssistant("Message received while the panel is hidden.");
            harness.Panel.Show();
            DrainDispatcher();

            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
        });

    [Fact]
    public void QuickChatRoutedWheelDetachesEvenWhenSmoothWheelHandlesTheEvent()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, ToolId.QuickChat, LongConversation());
            var view = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            var scroller = ConversationScroller(harness);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent
            };

            scroller.RaiseEvent(wheel);

            Assert.True(wheel.Handled);
            Assert.False(view.ScrollAnchor.IsAttached);
        });

    [Fact]
    public void QuickChatStreamingDetachedReturnOwnSendAndNewChatUseOneScrollState()
        => WpfTestApplication.Run(() =>
        {
            var session = LongConversation();
            using var harness = CreateDockHarness(DockSide.Right, ToolId.QuickChat, session);
            var view = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            var scroller = ConversationScroller(harness);
            var chat = (QuickChatViewModel)view.DataContext;
            Assert.True(view.ScrollAnchor.IsAttached);
            session.AppendAssistant("A new message while attached.");
            DrainDispatcher();
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);

            view.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            DrainDispatcher();
            var before = TopVisibleMessage(view, scroller);
            session.AppendAssistant("A new message while detached.");
            DrainDispatcher();
            var after = TopVisibleMessage(view, scroller);
            Assert.Same(before.Item, after.Item);
            Assert.True(view.ScrollAnchor.HasUnseenContent);
            var returnButton = (Button)view.FindName("ScrollToLatestButton");
            returnButton.ApplyTemplate();
            var unseenDot = (System.Windows.Shapes.Ellipse)returnButton.Template.FindName("UnseenContentDot", returnButton);
            Assert.Equal(Visibility.Visible, returnButton.Visibility);
            Assert.Equal(Visibility.Visible, unseenDot.Visibility);
            returnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.False(view.ScrollAnchor.HasUnseenContent);
            Assert.Equal(Visibility.Collapsed, returnButton.Visibility);

            view.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            DrainDispatcher();
            chat.DraftText = "My new question";
            chat.SendAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);

            view.ScrollAnchor.RecordWheel(120);
            chat.NewChatAsync().GetAwaiter().GetResult();
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.False(view.ScrollAnchor.HasUnseenContent);
            Assert.Empty(chat.Messages);
        });

    [Theory]
    [InlineData(DockSide.Top)]
    [InlineData(DockSide.Right)]
    public void QuickChatPresetChangesKeepLatestOrTopVisibleMessage(DockSide dock)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(dock, ToolId.QuickChat, LongConversation());
            var view = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
            var scroller = ConversationScroller(harness);
            harness.ViewModel.SelectPanelSizeCommand.Execute(PanelSizePreset.Large);
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
            harness.ViewModel.SelectPanelSizeCommand.Execute(PanelSizePreset.Standard);
            DrainDispatcher();
            Assert.True(view.ScrollAnchor.IsAttached);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);

            view.ScrollAnchor.RecordWheel(120);
            scroller.ScrollToVerticalOffset(120);
            DrainDispatcher();
            var before = TopVisibleMessage(view, scroller);
            harness.ViewModel.SelectPanelSizeCommand.Execute(PanelSizePreset.Large);
            DrainDispatcher();
            var after = TopVisibleMessage(view, scroller);
            Assert.Same(before.Item, after.Item);
            Assert.InRange(Math.Abs(before.Top - after.Top), 0, 8);
            Assert.False(view.ScrollAnchor.IsAttached);
        });

    [Theory]
    [InlineData(ToolId.Translation)]
    [InlineData(ToolId.Notes)]
    [InlineData(ToolId.QuickChat)]
    [InlineData(ToolId.Calendar)]
    public void DockDrops_KeepToolViewsAndTheirState(ToolId tool)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Right, tool);
            var vm = harness.ViewModel;
            var content = harness.Fixture.HostContent(tool);
            Assert.NotNull(content);
            var toolViewModel = ((FrameworkElement)content!).DataContext;
            switch (toolViewModel)
            {
                case TranslationToolViewModel translation: translation.InputText = "translation draft"; break;
                case NotesToolViewModel notes: notes.Content = "keep note"; break;
                case QuickChatViewModel quickChat: quickChat.DraftText = "chat draft"; break;
                case CalendarToolViewModel calendar:
                    calendar.SelectDateCommand.Execute(new DateOnly(2026, 9, 20));
                    calendar.SearchText = "standup";
                    ((CalendarToolView)content).FocusSearch();
                    break;
            }
            DrainDispatcher();
            // Notes text is the rich editor (N4 default); the other tools use TextBoxes.
            var editor = EscapeDescendants((DependencyObject)content).OfType<System.Windows.Controls.Primitives.TextBoxBase>()
                .First(textBox => textBox.IsVisible && textBox.IsEnabled);
            string EditorText() => editor is FloatingTools.App.Controls.INoteTextEditor note ? note.Text : ((TextBox)editor).Text;
            int EditorCaret() => editor is FloatingTools.App.Controls.INoteTextEditor note ? note.CaretIndex : ((TextBox)editor).CaretIndex;
            if (editor is FloatingTools.App.Controls.INoteTextEditor noteEditor) noteEditor.CaretIndex = Math.Min(4, noteEditor.Text.Length);
            else ((TextBox)editor).CaretIndex = Math.Min(4, ((TextBox)editor).Text.Length);
            var (editorText, caret) = (EditorText(), EditorCaret());
            var zoom = vm.PanelZoomPercentage;
            var preset = vm.ActiveToolPanelSize;
            var opening = harness.Settings.WindowPlacement!.TopOpeningDirection;
            var language = harness.Settings.ApplicationLanguage;

            foreach (var destination in new[] { DockSide.Top, DockSide.Left, DockSide.Right })
            {
                PrepareDrop(harness, destination);
                harness.Toolbar.CompletePendingDrag();
                DrainDispatcher();

                Assert.Equal(destination, harness.Settings.WindowPlacement!.DockSide);
                Assert.True(harness.Panel.IsVisible);
                Assert.Equal(PanelState.ActiveTool, vm.PanelState);
                Assert.Equal(tool, vm.ActiveTool);
                Assert.Same(content, harness.Fixture.HostContent(tool));
                Assert.Same(toolViewModel, ((FrameworkElement)content).DataContext);
                Assert.Equal(zoom, vm.PanelZoomPercentage);
                Assert.Equal(preset, vm.ActiveToolPanelSize);
                Assert.Equal(opening, harness.Settings.WindowPlacement.TopOpeningDirection);
                Assert.Equal(language, harness.Settings.ApplicationLanguage);
                Assert.Equal(editorText, EditorText());
                Assert.Equal(caret, EditorCaret());
                switch (toolViewModel)
                {
                    case TranslationToolViewModel translation:
                        Assert.Equal("translation draft", translation.InputText); break;
                    case NotesToolViewModel notes: Assert.Equal("keep note", notes.Content); break;
                    case QuickChatViewModel quickChat: Assert.Equal("chat draft", quickChat.DraftText); break;
                    case CalendarToolViewModel calendar:
                        Assert.Equal(new DateOnly(2026, 9, 20), calendar.SelectedDate);
                        Assert.Equal("standup", calendar.SearchText);
                        break;
                }
            }
        });

    private static ShortcutHarness CreateDockHarness(
        DockSide initial, ToolId tool, IActiveQuickChatConversation? quickChatSession = null)
    {
        var harness = ShortcutHarness.Create(tool, null,
            topDockLanguage: initial == DockSide.Top ? ApplicationLanguageMode.English : null,
            quickChatSession: quickChatSession);
        if (initial == DockSide.Left)
        {
            PrepareDrop(harness, DockSide.Left);
            harness.Toolbar.CompletePendingDrag();
            DrainDispatcher();
        }

        Assert.Equal(initial, harness.Settings.WindowPlacement!.DockSide);
        Assert.True(harness.Panel.IsVisible);
        return harness;
    }

    /// <summary>Starts a toolbar drag and moves the toolbar next to the destination edge.</summary>
    private static void PrepareDrop(ShortcutHarness harness, DockSide destination, int? top = null)
    {
        typeof(ToolbarWindow).GetMethod("BeginToolbarDrag",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(harness.Toolbar, null);
        Assert.False(harness.Panel.IsVisible);
        var placement = new WindowPlacementService();
        var handle = new WindowInteropHelper(harness.Toolbar).Handle;
        var bounds = placement.GetWindowBounds(handle);
        var work = placement.GetMonitors().First(monitor => monitor.IsPrimary).WorkArea;
        var sideTop = top ?? work.Top + work.Height / 3;
        var (x, y) = destination switch
        {
            DockSide.Left => (work.Left + 12, sideTop),
            DockSide.Right => (work.Right - bounds.Width - 12, sideTop),
            _ => (work.Left + (work.Width - bounds.Width) / 2, work.Top + 6)
        };
        placement.MoveWindow(handle, x, y);
    }

    private static ScrollViewer ConversationScroller(ShortcutHarness harness)
    {
        var view = (QuickChatToolView)harness.Fixture.HostContent(ToolId.QuickChat)!;
        harness.Panel.UpdateLayout();
        return (ScrollViewer)view.FindName("ConversationScrollViewer");
    }

    private static (object Item, double Top) TopVisibleMessage(
        QuickChatToolView view, ScrollViewer scroller)
    {
        var items = (ItemsControl)view.FindName("MessageItemsControl");
        for (var i = 0; i < items.Items.Count; i++)
        {
            if (items.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;
            var top = container.TransformToAncestor(scroller).Transform(new Point()).Y;
            if (top + container.ActualHeight > scroller.Padding.Top)
                return (items.Items[i], top - scroller.Padding.Top);
        }
        throw new InvalidOperationException("No visible Quick Chat message.");
    }

    private static int Pixels(double logical, double scale) =>
        (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero);

    private static MessageQuickChatSession LongConversation() => new(
        Enumerable.Range(0, 24).Select(index => new QuickChatMessage
        {
            Id = Guid.NewGuid(),
            Role = index % 2 == 0 ? QuickChatMessageRole.User : QuickChatMessageRole.Assistant,
            Text = $"Message {index}: a longer line of conversation text that wraps across "
                + "several lines in the narrow side panel and fewer lines in the wide top panel.",
            Status = QuickChatMessageStatus.Completed,
            CreatedAt = DateTimeOffset.UtcNow
        }).ToArray());

    private sealed record NativeGeometryChange(
        string Window, PixelRect Bounds, bool Visible, bool PanelLayoutPrepared);

    /// <summary>Records every native bounds change of the toolbar and panel windows.</summary>
    private sealed class NativeGeometryLog : IDisposable
    {
        private readonly WindowPlacementService _placement = new();
        private readonly HwndSource _toolbar;
        private readonly HwndSource _panel;
        private readonly Func<bool> _panelLayoutPrepared;
        private readonly Dictionary<IntPtr, PixelRect> _last = new();
        private readonly HwndSourceHook _hook;
        private PixelRect? _panelBoundsWhenShown;
        private bool _stopped;

        public NativeGeometryLog(Window toolbar, Window panel, Func<bool> panelLayoutPrepared)
        {
            _toolbar = HwndSource.FromHwnd(new WindowInteropHelper(toolbar).Handle)!;
            _panel = HwndSource.FromHwnd(new WindowInteropHelper(panel).EnsureHandle())!;
            _panelLayoutPrepared = panelLayoutPrepared;
            _last[_toolbar.Handle] = _placement.GetWindowBounds(_toolbar.Handle);
            _last[_panel.Handle] = _placement.GetWindowBounds(_panel.Handle);
            _hook = Hook;
            _toolbar.AddHook(_hook);
            _panel.AddHook(_hook);
        }

        public List<NativeGeometryChange> Changes { get; } = [];

        public bool PanelBecameVisibleAt(PixelRect bounds) => _panelBoundsWhenShown == bounds;

        private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_stopped || message != WmWindowPosChanged) return IntPtr.Zero;
            var bounds = _placement.GetWindowBounds(hwnd);
            var visible = IsWindowVisible(hwnd);
            if (hwnd == _panel.Handle && visible && _panelBoundsWhenShown is null)
                _panelBoundsWhenShown = bounds;
            if (_last[hwnd] == bounds) return IntPtr.Zero;
            _last[hwnd] = bounds;
            Changes.Add(new NativeGeometryChange(
                hwnd == _toolbar.Handle ? "toolbar" : "panel", bounds, visible,
                _panelLayoutPrepared()));
            return IntPtr.Zero;
        }

        public void Stop() => _stopped = true;

        public void Dispose()
        {
            _stopped = true;
            _toolbar.RemoveHook(_hook);
            _panel.RemoveHook(_hook);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    private sealed class MessageQuickChatSession(QuickChatMessage[] messages)
        : IActiveQuickChatConversation
    {
        public event EventHandler<QuickChatConversationChangedEventArgs>? Changed;

        public QuickChatConversationState CurrentState { get; } = new() { Messages = [.. messages] };

        public IReadOnlyList<QuickChatMessage> Messages => CurrentState.Messages;

        public string? AdditionalInstructions => null;

        public bool IsGenerating => false;

        public bool IsInitialized { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            IsInitialized = true;
            return Task.CompletedTask;
        }

        public Task SendAsync(string? text, IReadOnlyList<QuickChatAttachment>? attachments = null,
            CancellationToken cancellationToken = default)
        {
            var user = new QuickChatMessage { Id = Guid.NewGuid(), Role = QuickChatMessageRole.User,
                Text = text, Attachments = [.. attachments ?? []],
                Status = QuickChatMessageStatus.Completed, CreatedAt = DateTimeOffset.UtcNow };
            CurrentState.Messages.Add(user);
            Changed?.Invoke(this, new QuickChatConversationChangedEventArgs(
                QuickChatConversationChangeKind.MessageAdded, user));
            AppendAssistant("Answer to the new question.");
            return Task.CompletedTask;
        }

        public void AppendAssistant(string text)
        {
            var assistant = new QuickChatMessage { Id = Guid.NewGuid(),
                Role = QuickChatMessageRole.Assistant, Text = text,
                Status = QuickChatMessageStatus.Completed, CreatedAt = DateTimeOffset.UtcNow };
            CurrentState.Messages.Add(assistant);
            Changed?.Invoke(this, new QuickChatConversationChangedEventArgs(
                QuickChatConversationChangeKind.MessageAdded, assistant));
        }

        public Task RetryAsync(Guid assistantMessageId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task NewChatAsync(CancellationToken cancellationToken = default)
        {
            CurrentState.Messages.Clear();
            Changed?.Invoke(this, new QuickChatConversationChangedEventArgs(
                QuickChatConversationChangeKind.Reset));
            return Task.CompletedTask;
        }

        public Task SetAdditionalInstructionsAsync(string? instructions,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteUnsentAttachmentAsync(string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PrepareForExitAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
