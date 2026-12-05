using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Regression coverage for the reported "hide/show returns to Translation"
/// behavior. Hiding is temporary visibility only: it must not disturb
/// PanelState/ActiveTool, and the same tool view must still be the visible one
/// after the panel window is shown again. The window-level style triggers that
/// pick the active tool view are re-evaluated by WPF on Show, so this is
/// exercised against a real, laid-out PanelWindow rather than the view model
/// alone.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void TranslationDeleteAction_IsTheSharedXIcon_AndStillDeletesItsEntry()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            harness.Translation.InputText = "UI test entry";
            harness.Translation.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            var entry = Assert.Single(harness.Translation.Items);
            entry.ToggleActionsCommand.Execute(null);
            DrainDispatcher();
            var view = (TranslationToolView)((ContentControl)harness.Panel.FindName("TranslationTool")).Content;
            // One delete per entry: the shared X (the expanded actions no longer repeat it).
            var button = EscapeDescendants(view).OfType<Button>()
                .Single(candidate => ReferenceEquals(candidate.Command, harness.Translation.DeleteEntryCommand));
            Assert.Same(entry, button.CommandParameter);
            Assert.Equal("Delete this translation (Ctrl+Z restores it)", button.ToolTip);
            Assert.Equal("Delete this translation", System.Windows.Automation.AutomationProperties.GetName(button));
            Assert.True(button.IsVisible);
            Assert.True(button.IsEnabled);
            Assert.Same(view.FindResource("FloatingToolsSharedRevealRemoveItemButtonStyle"), button.Style);
            Assert.Empty(EscapeDescendants(button).OfType<TextBlock>());
            var icon = Assert.Single(EscapeDescendants(button).OfType<System.Windows.Shapes.Path>());
            Assert.True(icon.ActualWidth > 0 && icon.ActualHeight > 0);
            // The expanded entry's action row: the innermost horizontal row holding Copy and Alternative.
            var actions = EscapeDescendants(view).OfType<StackPanel>()
                .Where(panel => panel.Orientation == Orientation.Horizontal
                    && EscapeDescendants(panel).OfType<TextBlock>().Any(text => text.Text == "Copy")
                    && EscapeDescendants(panel).OfType<TextBlock>().Any(text => text.Text == "Alternative"))
                .Last();
            var otherLabels = EscapeDescendants(actions).OfType<TextBlock>().Select(text => text.Text).ToArray();
            Assert.Equal(new[] { "Copy", "Save", "Alternative" }, otherLabels);
            var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
            var invoke = (System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(
                System.Windows.Automation.Peers.PatternInterface.Invoke);
            invoke.Invoke();
            DrainDispatcher();
            Assert.Empty(harness.Translation.Items);
            Assert.Null(harness.Translation.ActiveExpandedEntry);
        });

    [Theory]
    [InlineData(ToolId.Translation)]
    [InlineData(ToolId.Notes)]
    [InlineData(ToolId.QuickChat)]
    [InlineData(ToolId.Calendar)]
    public void Escape_FromToolTextControlClosesPanelWithoutExitingOrChangingTool(ToolId tool)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(tool, null);
            var host = (ContentControl)harness.Panel.FindName(tool + "Tool");
            if (tool == ToolId.Notes)
                ((NotesToolViewModel)((FrameworkElement)host.Content).DataContext).Content = "keep note";
            if (tool == ToolId.Calendar)
                ((CalendarToolView)host.Content).FocusSearch();
            DrainDispatcher();
            // TextBoxBase: Notes text is the rich editor (N4 default); the other tools use TextBoxes.
            var editor = EscapeDescendants((DependencyObject)host.Content).OfType<System.Windows.Controls.Primitives.TextBoxBase>()
                .First(textBox => textBox.IsVisible && textBox.IsEnabled);
            editor.Focus();
            var args = RaiseEscape(editor);
            DrainDispatcher();
            Assert.True(args.Handled);
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.False(harness.Panel.IsVisible);
            Assert.Equal(tool, harness.ViewModel.ActiveTool);
            Assert.True(harness.Toolbar.IsVisible);
            Assert.True(harness.Toolbar.IsLoaded);
        });

    [Theory]
    [InlineData(PanelState.ActiveTool)]
    [InlineData(PanelState.ToolMenu)]
    [InlineData(PanelState.Closed)]
    public void Escape_FromToolbarClosesOpenSurfaceAndClosedIsANoOp(PanelState initial)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            if (initial == PanelState.ToolMenu) harness.ViewModel.ToggleToolMenuCommand.Execute(null);
            if (initial == PanelState.Closed) harness.ClosePanel();
            var changes = 0;
            harness.ViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FloatingToolbarViewModel.PanelState)) changes++;
            };
            var button = (Button)harness.Toolbar.FindName("ToolsMenuButton");
            var args = RaiseEscape(button);
            DrainDispatcher();
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.Equal(initial == PanelState.Closed ? 0 : 1, changes);
            Assert.Equal(initial != PanelState.Closed, args.Handled);
            Assert.False(harness.Toolbar.IsToolStripExpanded);
            Assert.False(harness.Panel.IsVisible);
            Assert.True(harness.Toolbar.IsLoaded);
        });

    [Fact]
    public void Escape_ChildHandlerGetsFirstChanceAndDoesNotClosePanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var view = (TranslationToolView)((ContentControl)harness.Panel.FindName("TranslationTool")).Content;
            var editor = (TextBox)view.FindName("ComposerTextBox");
            editor.KeyDown += (_, e) => { if (e.Key == Key.Escape) e.Handled = true; };
            Assert.True(RaiseEscape(editor).Handled);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.True(harness.Panel.IsVisible);
        });

    [Fact]
    public void Escape_TranslationAssistantMenuClosesBeforePanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var view = (TranslationToolView)((ContentControl)harness.Panel.FindName("TranslationTool")).Content;
            var editor = (TextBox)view.FindName("ComposerTextBox");
            harness.Translation.IsAppMenuOpen = true;
            Assert.True(RaiseEscape(editor).Handled);
            Assert.False(harness.Translation.IsAppMenuOpen);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.True(RaiseEscape(editor).Handled);
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
        });

    [Fact]
    public void Escape_ContextMenuConsumesInputWithoutClosingPanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var view = (TranslationToolView)((ContentControl)harness.Panel.FindName("TranslationTool")).Content;
            var editor = (TextBox)view.FindName("ComposerTextBox");
            var item = new MenuItem { Header = "Copy" };
            var menu = new ContextMenu { PlacementTarget = editor };
            menu.Items.Add(item);
            try
            {
                menu.IsOpen = true;
                DrainDispatcher();
                Assert.True(menu.IsOpen);
                item.Focus();
                Assert.True(RaiseEscape(item).Handled);
                DrainDispatcher();
                Assert.False(menu.IsOpen);
                Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
                Assert.True(harness.Panel.IsVisible);
            }
            finally { menu.IsOpen = false; }
        });

    private static KeyEventArgs RaiseEscape(UIElement control)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(control),
            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        control.RaiseEvent(args);
        if (!args.Handled)
        {
            args.RoutedEvent = Keyboard.KeyDownEvent;
            control.RaiseEvent(args);
        }
        return args;
    }

    [Fact]
    public void Escape_NotesRenameCancelsEditingWithoutClosingPanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Notes, null);
            var view = (NotesToolView)((ContentControl)harness.Panel.FindName("NotesTool")).Content;
            var notes = (NotesToolViewModel)view.DataContext;
            notes.Content = "existing note";
            notes.IsMenuOpen = true;
            notes.BeginRenameCommand.Execute(notes.ActiveNote);
            DrainDispatcher();
            Assert.NotNull(notes.RenamingNote);
            var editor = EscapeDescendants(view).OfType<TextBox>()
                .Single(textBox => textBox.IsVisible && textBox.DataContext is NoteDocument { IsRenaming: true });
            Assert.True(RaiseEscape(editor).Handled);
            Assert.Null(notes.RenamingNote);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.True(harness.Panel.IsVisible);
        });

    [Fact]
    public void CalendarDayPanelStartsClosedAndRetainsManualStateAcrossPanelReopen()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null);
            var host = (ContentControl)harness.Panel.FindName("CalendarTool");
            var view = (CalendarToolView)host.Content;
            var calendar = (CalendarToolViewModel)view.DataContext;
            var dayContent = (Border)view.FindName("DayPanelExpandedContent");

            Assert.False(calendar.IsDayPanelExpanded);
            Assert.False(calendar.IsCompactPanelExpanded);
            Assert.Equal(Visibility.Collapsed, dayContent.Visibility);

            calendar.ToggleDayPanelCommand.Execute(null);
            DrainDispatcher();
            Assert.True(calendar.IsDayPanelExpanded);
            harness.ClosePanel();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            DrainDispatcher();
            Assert.Same(view, host.Content);
            Assert.True(calendar.IsDayPanelExpanded);

            calendar.ToggleDayPanelCommand.Execute(null);
            harness.ClosePanel();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            DrainDispatcher();
            Assert.Same(view, host.Content);
            Assert.False(calendar.IsDayPanelExpanded);
            Assert.Equal(Visibility.Collapsed, dayContent.Visibility);
        });

    [Fact]
    public void Escape_CalendarEventEditorCancelsEditingWithoutClosingPanel()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null);
            var view = (CalendarToolView)((ContentControl)harness.Panel.FindName("CalendarTool")).Content;
            var calendar = (CalendarToolViewModel)view.DataContext;
            calendar.SelectDateCommand.Execute(new DateOnly(2026, 9, 17));
            calendar.BeginAddEventCommand.Execute(null);
            DrainDispatcher();
            Assert.True(calendar.IsEventEditorOpen);
            var editor = (TextBox)view.FindName("EventEditorTextBox");
            Assert.True(RaiseEscape(editor).Handled);
            Assert.False(calendar.IsEventEditorOpen);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.True(harness.Panel.IsVisible);
        });

    [Fact]
    public void ApplicationClose_DoesNotClearPersistentTranslationHistory()
        => WpfTestApplication.Run(() =>
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                using (var harness = ShortcutHarness.Create(ToolId.Translation, null,
                    historyStore: new JsonTranslationHistoryStore(path)))
                {
                    harness.Translation.InputText = "keep after shutdown";
                    harness.Translation.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    Assert.Single(harness.Translation.Items);
                }
                var restored = new JsonTranslationHistoryStore(path).LoadAsync().GetAwaiter().GetResult();
                Assert.Equal("keep after shutdown", Assert.Single(restored).SourceText);
            }
            finally { System.IO.File.Delete(path); }
        });

    private static IEnumerable<DependencyObject> EscapeDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in EscapeDescendants(child)) yield return descendant;
        }
    }

    [Fact]
    public void ToolMenu_ReplacesActivePanelAndSelectionOpensChosenTool()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Notes, null);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            var chevron = (Button)harness.Toolbar.FindName("ToolsMenuButton");
            chevron.RaiseEvent(new RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(harness.Toolbar.IsToolStripExpanded);
            Assert.False(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Notes, harness.ViewModel.ActiveTool);
            Assert.Equal(PanelState.ToolMenu, harness.ViewModel.PanelState);
            ((Button)harness.Toolbar.FindName("CalendarTileButton")).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.False(harness.Toolbar.IsToolStripExpanded);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.Equal(ToolId.Calendar, harness.ViewModel.ActiveTool);
        });

    [Fact]
    public void ToolMenu_DragTemporarilyHidesAndRestoresWithoutChangingState()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            ((Button)harness.Toolbar.FindName("ToolsMenuButton")).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(PanelState.ToolMenu, harness.ViewModel.PanelState);
            Assert.True(harness.Toolbar.IsToolStripExpanded);
            typeof(ToolbarWindow).GetMethod("BeginToolbarDrag",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(harness.Toolbar, null);
            Assert.False(harness.Toolbar.IsToolStripExpanded);
            Assert.Equal(PanelState.ToolMenu, harness.ViewModel.PanelState);
            harness.Toolbar.CompletePendingDrag();
            Assert.True(harness.Toolbar.IsToolStripExpanded);
            Assert.Equal(PanelState.ToolMenu, harness.ViewModel.PanelState);
            Assert.False(harness.Panel.IsVisible);
        });

    [Theory]
    [InlineData(80)]
    [InlineData(100)]
    [InlineData(140)]
    public void ActiveToolZoom_ScalesContentLayoutWhileHeaderStaysUnscaled(
        double percentage)
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(
                ToolId.Translation,
                PanelSizePreset.Standard,
                percentage);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var expected = PanelZoomCalculator.CalculateLayout(
                PanelSizePreset.Standard,
                percentage,
                2000,
                2000);

            var hostLayout = PanelZoomCalculator.CalculateLayout(
                PanelSizePreset.Standard,
                PanelZoomCalculator.GetMaximumPercentage(PanelSizePreset.Standard),
                2000,
                2000);
            fixture.Window.SetHostSize(hostLayout.WindowSize);
            fixture.Window.PrepareVisibleLayout(
                PanelState.ActiveTool,
                expected,
                DockSide.Left,
                visibleTopOffsetDip: 0);
            fixture.Window.UpdateLayout();

            var visiblePanel = (Grid)fixture.Window.FindName("VisiblePanelHost")!;
            var content = (Grid)fixture.Window.FindName("ActiveToolContent")!;
            var header = (FrameworkElement)fixture.Window.FindName("ActiveToolHeader")!;
            var transform = Assert.IsType<System.Windows.Media.ScaleTransform>(
                content.LayoutTransform);

            Assert.InRange(
                Math.Abs(hostLayout.WindowSize.Width - fixture.Window.Width),
                0,
                1);
            Assert.InRange(
                Math.Abs(hostLayout.WindowSize.Height - fixture.Window.Height),
                0,
                1);
            Assert.Equal(expected.WindowSize.Width, visiblePanel.ActualWidth, 3);
            Assert.Equal(expected.WindowSize.Height, visiblePanel.ActualHeight, 3);
            Assert.InRange(
                Math.Abs(expected.LogicalSize.Width - content.ActualWidth),
                0,
                1);
            Assert.InRange(
                Math.Abs(
                    expected.LogicalSize.Height
                    - PanelZoomCalculator.ActiveToolHeaderHeight
                    - content.ActualHeight),
                0,
                1);
            Assert.Equal(percentage / 100d, transform.ScaleX, 6);
            Assert.Equal(percentage / 100d, transform.ScaleY, 6);
            Assert.Equal(PanelZoomCalculator.ActiveToolHeaderHeight, header.ActualHeight, 3);
        });

    [Theory]
    [InlineData(DockSide.Left)]
    [InlineData(DockSide.Right)]
    public void FixedHost_OrdinaryZoomKeepsNativeBoundsStable(DockSide dockSide)
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(
                ToolId.Translation,
                PanelSizePreset.Standard,
                panelZoomPercentage: 80);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var fixedLayout = PanelZoomCalculator.CalculateFixedHostLayout(
                PanelSizePreset.Standard,
                80,
                2000,
                2000);
            fixture.Window.SetHostSize(fixedLayout.HostLayout.WindowSize);
            fixture.Window.PrepareVisibleLayout(
                PanelState.ActiveTool,
                fixedLayout.VisibleLayout,
                dockSide,
                visibleTopOffsetDip: 0);
            fixture.Window.UpdateLayout();

            var placement = new WindowPlacementService();
            var handle = new WindowInteropHelper(fixture.Window).EnsureHandle();
            var originalBounds = placement.GetWindowBounds(handle);
            var visiblePanel = (Grid)fixture.Window.FindName("VisiblePanelHost")!;

            for (var percentage = 80d; percentage <= 140; percentage += 10)
            {
                var layout = PanelZoomCalculator.CalculateFixedHostLayout(
                    PanelSizePreset.Standard,
                    percentage,
                    2000,
                    2000);
                fixture.Window.PrepareVisibleLayout(
                    PanelState.ActiveTool,
                    layout.VisibleLayout,
                    dockSide,
                    visibleTopOffsetDip: 0);
                fixture.Window.UpdateLayout();

                Assert.Equal(originalBounds, placement.GetWindowBounds(handle));
                Assert.Equal(
                    layout.VisibleLayout.WindowSize.Width,
                    visiblePanel.ActualWidth,
                    3);
                Assert.Equal(
                    layout.VisibleLayout.WindowSize.Height,
                    visiblePanel.ActualHeight,
                    3);
                Assert.Equal(
                    dockSide == DockSide.Left
                        ? HorizontalAlignment.Left
                        : HorizontalAlignment.Right,
                    visiblePanel.HorizontalAlignment);
            }
        });

    [Fact]
    public void FixedHost_UnusedTransparentAreaDoesNotParticipateInHitTesting()
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(
                ToolId.Translation,
                PanelSizePreset.Standard,
                panelZoomPercentage: 80);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var layout = PanelZoomCalculator.CalculateFixedHostLayout(
                PanelSizePreset.Standard,
                80,
                2000,
                2000);
            fixture.Window.SetHostSize(layout.HostLayout.WindowSize);
            fixture.Window.PrepareVisibleLayout(
                PanelState.ActiveTool,
                layout.VisibleLayout,
                DockSide.Right,
                visibleTopOffsetDip: 100);
            fixture.Window.UpdateLayout();

            var hostRoot = (Grid)fixture.Window.FindName("PanelHostRoot")!;
            var visiblePanel = (Grid)fixture.Window.FindName("VisiblePanelHost")!;
            var visibleLeft = hostRoot.ActualWidth - visiblePanel.ActualWidth;

            Assert.Null(hostRoot.Background);
            Assert.Null(hostRoot.InputHitTest(new Point(10, 10)));
            Assert.False(fixture.Window.IsInsideVisiblePanel(new Point(10, 10)));
            Assert.True(fixture.Window.IsInsideVisiblePanel(new Point(
                visibleLeft + 10,
                visiblePanel.Margin.Top + 10)));
            Assert.NotNull(hostRoot.InputHitTest(new Point(
                visibleLeft + 10,
                visiblePanel.Margin.Top + 10)));
        });

    [Theory]
    [InlineData(TopOpeningDirection.Right, HorizontalAlignment.Left)]
    [InlineData(TopOpeningDirection.Left, HorizontalAlignment.Right)]
    public void TopDock_VisiblePanelAlignmentAndTransparentArea(
        TopOpeningDirection opening, HorizontalAlignment expectedAlignment)
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(
                ToolId.Translation, PanelSizePreset.Standard, panelZoomPercentage: 80);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var layout = PanelZoomCalculator.CalculateFixedHostLayout(
                PanelSizePreset.Standard, 80, 2000, 2000, DockSide.Top);
            fixture.Window.SetHostSize(layout.HostLayout.WindowSize);
            fixture.Window.PrepareVisibleLayout(
                PanelState.ActiveTool, layout.VisibleLayout, DockSide.Top, 0, opening);
            fixture.Window.UpdateLayout();

            var hostRoot = (Grid)fixture.Window.FindName("PanelHostRoot")!;
            var visible = (Grid)fixture.Window.FindName("VisiblePanelHost")!;
            Assert.Equal(expectedAlignment, visible.HorizontalAlignment);
            Assert.Null(hostRoot.Background);
            var transparentX = opening == TopOpeningDirection.Right
                ? hostRoot.ActualWidth - 10 : 10;
            var visibleX = opening == TopOpeningDirection.Right
                ? 10 : hostRoot.ActualWidth - 10;
            Assert.False(fixture.Window.IsInsideVisiblePanel(new Point(transparentX, 10)));
            Assert.True(fixture.Window.IsInsideVisiblePanel(new Point(visibleX, 10)));
        });

    [Fact]
    public void ToolMenu_RemainsAtItsUnscaledGeometryAfterActiveToolZoom()
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(
                panelZoomPercentage: 140);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var zoomLayout = PanelZoomCalculator.CalculateLayout(
                PanelSizePreset.Standard,
                140,
                2000,
                2000);

            fixture.Window.PrepareVisibleLayout(
                PanelState.ActiveTool,
                zoomLayout,
                DockSide.Left,
                visibleTopOffsetDip: 0);
            var menuSize = fixture.Window.PrepareVisibleLayout(
                PanelState.ToolMenu,
                zoomLayout,
                DockSide.Left,
                visibleTopOffsetDip: 0);
            fixture.Window.SetHostSize(menuSize);

            Assert.InRange(
                Math.Abs(PanelSizeCalculator.ToolMenuWidth - fixture.Window.Width),
                0,
                1);
            Assert.InRange(
                Math.Abs(
                    PanelSizeCalculator.GetToolMenuHeight(Enum.GetValues<ToolId>().Length)
                    - fixture.Window.Height),
                0,
                1);
        });

    [Theory]
    [InlineData(ToolId.QuickChat)]
    [InlineData(ToolId.Calendar)]
    [InlineData(ToolId.Notes)]
    public void HideThenShow_KeepsTheSameToolViewVisible(ToolId tool)
        => WpfTestApplication.Run(() =>
        {
            var toolbarViewModel = new FloatingToolbarViewModel(tool);
            toolbarViewModel.SelectToolCommand.Execute(tool);
            using var fixture = PanelFixture.Create(toolbarViewModel);

            Assert.Equal(tool, toolbarViewModel.ActiveTool);
            Assert.Equal(PanelState.ActiveTool, toolbarViewModel.PanelState);
            Assert.Equal(Visibility.Visible, fixture.VisibilityOf(tool));

            fixture.Window.Hide();
            fixture.Window.UpdateLayout();
            fixture.Window.Show();
            fixture.Window.UpdateLayout();

            // The tool must survive a hide/show round trip untouched.
            Assert.Equal(tool, toolbarViewModel.ActiveTool);
            Assert.Equal(PanelState.ActiveTool, toolbarViewModel.PanelState);
            Assert.Equal(Visibility.Visible, fixture.VisibilityOf(tool));

            foreach (var other in new[]
                     {
                         ToolId.Translation, ToolId.Notes,
                         ToolId.QuickChat, ToolId.Calendar
                     })
            {
                if (other != tool)
                {
                    Assert.Equal(Visibility.Collapsed, fixture.VisibilityOf(other));
                }
            }
        });

    [Fact]
    public void ToolViews_AreNotConstructedUntilTheirToolIsFirstOpened()
        => WpfTestApplication.Run(() =>
        {
            var toolbarViewModel = new FloatingToolbarViewModel(ToolId.Translation);
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(toolbarViewModel);

            // Only the tool actually shown has been built.
            Assert.NotNull(fixture.HostContent(ToolId.Translation));
            Assert.Null(fixture.HostContent(ToolId.Notes));
            Assert.Null(fixture.HostContent(ToolId.QuickChat));
            Assert.Null(fixture.HostContent(ToolId.Calendar));
            Assert.Null(fixture.SettingsContent());

            toolbarViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            fixture.Window.UpdateLayout();

            Assert.NotNull(fixture.HostContent(ToolId.Calendar));
            Assert.Null(fixture.HostContent(ToolId.Notes));
            Assert.Null(fixture.HostContent(ToolId.QuickChat));
        });

    [Fact]
    public void ReopeningATool_ReusesTheSameViewInstanceSoItsStateSurvives()
        => WpfTestApplication.Run(() =>
        {
            var toolbarViewModel = new FloatingToolbarViewModel(ToolId.Notes);
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Notes);
            using var fixture = PanelFixture.Create(toolbarViewModel);
            var firstInstance = fixture.HostContent(ToolId.Notes);
            Assert.NotNull(firstInstance);

            toolbarViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            fixture.Window.UpdateLayout();
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Notes);
            fixture.Window.UpdateLayout();

            // Same instance: the tool is created at most once per session, so
            // its view state (scroll position, selection, drafts) is preserved.
            Assert.Same(firstInstance, fixture.HostContent(ToolId.Notes));
        });

    [Fact]
    public void SettingsView_IsBuiltOnlyWhenTheSettingsPageIsFirstOpened()
        => WpfTestApplication.Run(() =>
        {
            var toolbarViewModel = new FloatingToolbarViewModel(ToolId.Translation);
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(toolbarViewModel);

            Assert.Null(fixture.SettingsContent());

            toolbarViewModel.OpenApplicationSettingsCommand.Execute(null);
            fixture.Window.UpdateLayout();

            var settings = fixture.SettingsContent();
            Assert.NotNull(settings);

            // Returning to a tool and back keeps the same settings instance.
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Translation);
            fixture.Window.UpdateLayout();
            toolbarViewModel.OpenApplicationSettingsCommand.Execute(null);
            fixture.Window.UpdateLayout();
            Assert.Same(settings, fixture.SettingsContent());
        });

    [Theory]
    [InlineData(ToolId.Translation)]
    [InlineData(ToolId.Notes)]
    [InlineData(ToolId.QuickChat)]
    [InlineData(ToolId.Calendar)]
    public void SelectingEachTool_BuildsAndShowsThatToolExactlyAsBefore(ToolId tool)
        => WpfTestApplication.Run(() =>
        {
            // Mirrors the Ctrl+1..Ctrl+4 key bindings, which route through
            // SelectToolCommand with the same parameters.
            var toolbarViewModel = new FloatingToolbarViewModel(ToolId.Translation);
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(toolbarViewModel);

            toolbarViewModel.SelectToolCommand.Execute(tool);
            fixture.Window.UpdateLayout();

            Assert.Equal(tool, toolbarViewModel.ActiveTool);
            Assert.Equal(Visibility.Visible, fixture.VisibilityOf(tool));
            Assert.NotNull(fixture.HostContent(tool));
        });

    [Fact]
    public void HidingTheOwnerWindowThenRestoring_KeepsTheSameToolViewVisible()
        => WpfTestApplication.Run(() =>
        {
            // Production hides BOTH windows (WindowCoordinator.HideApplicationVisibility)
            // and the panel is owned by the toolbar, so an owner-driven hide is the
            // closest reproduction of the reported Ctrl+Alt+H round trip.
            var toolbarViewModel = new FloatingToolbarViewModel(ToolId.QuickChat);
            toolbarViewModel.SelectToolCommand.Execute(ToolId.QuickChat);
            using var fixture = PanelFixture.Create(toolbarViewModel);
            var owner = new Window
            {
                Left = -10_000,
                Top = -10_000,
                Width = 60,
                Height = 60,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                owner.Show();
                fixture.Window.Owner = owner;
                fixture.Window.UpdateLayout();
                Assert.Equal(Visibility.Visible, fixture.VisibilityOf(ToolId.QuickChat));

                // Hide panel, then owner — the production hide order.
                fixture.Window.Hide();
                owner.Hide();

                // Restore in the production order: owner (toolbar) first, then panel.
                owner.Show();
                fixture.Window.Show();
                fixture.Window.UpdateLayout();

                Assert.Equal(ToolId.QuickChat, toolbarViewModel.ActiveTool);
                Assert.Equal(PanelState.ActiveTool, toolbarViewModel.PanelState);
                Assert.Equal(Visibility.Visible, fixture.VisibilityOf(ToolId.QuickChat));
                Assert.Equal(
                    Visibility.Collapsed, fixture.VisibilityOf(ToolId.Translation));
            }
            finally
            {
                fixture.Window.Owner = null;
                owner.Close();
            }
        });

    [Fact]
    public void HideThenShow_KeepsAnInternalToolPageOpen()
        => WpfTestApplication.Run(() =>
        {
            var toolbarViewModel = new FloatingToolbarViewModel(ToolId.Translation);
            toolbarViewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(toolbarViewModel);

            // Translation -> Saved Words is an internal page owned by the
            // Translation view model, so hiding the window must not reset it.
            fixture.Translation.OpenSavedWordsCommand.Execute(null);
            fixture.Window.UpdateLayout();
            Assert.True(fixture.Translation.IsSavedWordsPage);

            fixture.Window.Hide();
            fixture.Window.UpdateLayout();
            fixture.Window.Show();
            fixture.Window.UpdateLayout();

            Assert.True(fixture.Translation.IsSavedWordsPage);
            Assert.Equal(ToolId.Translation, toolbarViewModel.ActiveTool);
            Assert.Equal(Visibility.Visible, fixture.VisibilityOf(ToolId.Translation));
        });

    [Theory]
    [InlineData(DockSide.Left, PanelSizePreset.Standard, 140)]
    [InlineData(DockSide.Right, PanelSizePreset.Standard, 140)]
    [InlineData(DockSide.Left, PanelSizePreset.Large, 100)]
    [InlineData(DockSide.Right, PanelSizePreset.Large, 100)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard, 140)]
    [InlineData(DockSide.Top, PanelSizePreset.Large, 100)]
    public void Coordinator_OrdinaryZoomKeepsPresetHostBoundsAndFlushesPreference(
        DockSide dockSide,
        PanelSizePreset preset,
        double maximum)
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(
                ToolId.Translation,
                preset,
                panelZoomPercentage: preset == PanelSizePreset.Standard ? 80 : 100,
                largePanelZoomPercentage: preset == PanelSizePreset.Large ? 80 : 100);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                Guid.NewGuid() + ".json");
            var placement = new WindowPlacementService();
            var monitor = placement.GetMonitors()[0];
            var settings = new AppSettings
            {
                ActiveToolPanelSize = preset,
                WindowPlacement = new WindowPlacement(
                    monitor.MonitorId,
                    dockSide,
                    100),
                StandardPanelZoomPercentage =
                    preset == PanelSizePreset.Standard ? 80 : 100,
                LargePanelZoomPercentage =
                    preset == PanelSizePreset.Large ? 80 : 100
            };
            var store = new SettingsService(path);
            var toolbar = new ToolbarWindow(placement, store, settings);
            using var hotkeys = new GlobalHotkeyService();
            using var theme = new ThemeService(
                AppAppearanceMode.Dark,
                new AppAppearanceResolver(),
                new WindowsThemeWatcher(),
                new ResourceDictionary());
            var coordinator = fixture.Coordinator(
                toolbar,
                viewModel,
                placement,
                store,
                settings,
                hotkeys,
                theme);

            try
            {
                coordinator.ShowToolbar();
                coordinator.ShowPanel();
                var panelHandle = new WindowInteropHelper(
                    fixture.Window).EnsureHandle();
                var originalHostBounds = placement.GetWindowBounds(panelHandle);

                for (var percentage = 90d; percentage <= maximum; percentage += 10)
                {
                    viewModel.ZoomInCommand.Execute(null);
                    Assert.Equal(percentage, viewModel.PanelZoomPercentage);
                    var currentHostBounds = placement.GetWindowBounds(panelHandle);
                    if (dockSide == DockSide.Top)
                    {
                        // The native host keeps its size. Connected Top placement may
                        // shift it to keep the selected opening side on-screen.
                        Assert.Equal(originalHostBounds.Width, currentHostBounds.Width);
                        Assert.Equal(originalHostBounds.Height, currentHostBounds.Height);
                        Assert.Equal(originalHostBounds.Top, currentHostBounds.Top);
                    }
                    else
                    {
                        Assert.Equal(originalHostBounds, currentHostBounds);
                    }
                }

                coordinator.CloseAll();
                var persisted = store.Load();
                Assert.Equal(
                    preset == PanelSizePreset.Standard ? maximum : 100,
                    persisted.StandardPanelZoomPercentage);
                Assert.Equal(
                    preset == PanelSizePreset.Large ? maximum : 100,
                    persisted.LargePanelZoomPercentage);
            }
            finally
            {
                coordinator.CloseAll();
                System.IO.File.Delete(path);
            }
        });
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProductionTaskbarCycles_PreservePanelPageAndInstances(bool panelVisible)
        => WpfTestApplication.Run(() =>
        {
            var vm = new FloatingToolbarViewModel(ToolId.Translation);
            vm.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(vm);
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
            var settings = new AppSettings();
            var store = new SettingsService(path);
            var placement = new WindowPlacementService();
            var toolbar = new ToolbarWindow(placement, store, settings);
            using var hotkeys = new GlobalHotkeyService();
            using var theme = new ThemeService(AppAppearanceMode.Dark, new AppAppearanceResolver(), new WindowsThemeWatcher(), new ResourceDictionary());
            var coordinator = fixture.Coordinator(toolbar, vm, placement, store, settings, hotkeys, theme);
            var originalMain = Application.Current.MainWindow;
            try
            {
                coordinator.ShowToolbar();
                coordinator.ShowPanel();
                fixture.Translation.OpenSavedWordsCommand.Execute(null);
                var content = fixture.HostContent(ToolId.Translation);
                if (!panelVisible) coordinator.HidePanel();
                for (var cycle = 0; cycle < 3; cycle++)
                {
                    typeof(WindowCoordinator).GetMethod("ToggleApplicationVisibility", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(coordinator, null);
                    DrainDispatcher();
                    Assert.Equal(WindowState.Minimized, toolbar.WindowState);
                    Assert.True(toolbar.IsVisible);
                    Assert.False(toolbar.CanUseNormalPlacement);
                    if (cycle % 2 == 0) toolbar.RestoreUi(); // Native taskbar restoration also changes WindowState.
                    else typeof(WindowCoordinator).GetMethod("ToggleApplicationVisibility", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(coordinator, null);
                    DrainDispatcher();
                    Assert.Equal(WindowState.Normal, toolbar.WindowState);
                    Assert.True(toolbar.CanUseNormalPlacement);
                    Assert.Equal(panelVisible, fixture.Window.IsVisible);
                    Assert.Equal(ToolId.Translation, vm.ActiveTool);
                    Assert.Equal(PanelState.ActiveTool, vm.PanelState);
                    Assert.True(fixture.Translation.IsSavedWordsPage);
                    Assert.Same(content, fixture.HostContent(ToolId.Translation));
                    Assert.True(toolbar.Topmost);
                    Assert.True(fixture.Window.Topmost);
                    Assert.True(toolbar.ShowInTaskbar);
                    Assert.False(fixture.Window.ShowInTaskbar);
                    Assert.Same(toolbar, fixture.Window.Owner);
                }
                Assert.Same(originalMain, Application.Current.MainWindow);
                var saved = settings.WindowPlacement;
                toolbar.MinimizeUi();
                toolbar.CompletePendingDrag();
                coordinator.CloseAll();
                Assert.Equal(saved, store.Load().WindowPlacement);
            }
            finally { coordinator.CloseAll(); System.IO.File.Delete(path); }
        });

    private static void DrainDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    [Theory]
    [InlineData("Hello from OCR", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   \t", false)]
    public void OcrShortcutWithClosedPanel_OnlyUsefulTextOpensTranslation(
        string? capturedText,
        bool shouldOpenTranslation)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, capturedText);
            harness.Translation.InputText = "Previous translation text";
            harness.ClosePanel();

            harness.RunCapture();

            Assert.Equal(shouldOpenTranslation, harness.Panel.IsVisible);
            Assert.Equal(
                shouldOpenTranslation ? ToolId.Translation : ToolId.Calendar,
                harness.ViewModel.ActiveTool);
            Assert.Equal(
                shouldOpenTranslation ? "Hello from OCR" : "Previous translation text",
                harness.Translation.InputText);
            if (capturedText is not null && !shouldOpenTranslation)
            {
                // The three-second tooltip may expire while this capture
                // harness drains native restore callbacks under suite load.
                Assert.Equal("No text detected.", harness.Toolbar.TransientStatusText);
            }
            else
                Assert.False(harness.Toolbar.IsTransientStatusVisible);
            Assert.Equal(
                capturedText is not null && !shouldOpenTranslation
                    ? "No text detected."
                    : string.Empty,
                harness.Toolbar.TransientStatusText);
        });

    [Fact]
    public void OcrShortcutWithVisibleOtherTool_KeepsPanelOpenAndShowsCapturedText()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.QuickChat, "Visible capture");

            harness.RunCapture();

            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
            Assert.Equal("Visible capture", harness.Translation.InputText);
        });

    [Fact]
    public void OcrShortcutWhileApplicationHidden_RestoresAfterCompletedSelection()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, "Hidden capture");
            harness.ToggleApplicationVisibility();
            Assert.Equal(WindowState.Minimized, harness.Toolbar.WindowState);
            Assert.False(harness.Panel.IsVisible);

            harness.RunCapture();

            Assert.Equal(WindowState.Normal, harness.Toolbar.WindowState);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
            Assert.Equal("Hidden capture", harness.Translation.InputText);
            Assert.Equal(0, harness.Translator.CallCount);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenSuccessfulCapture_OpensTranslationEvenIfPanelWasClosed(bool translate)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, "Captured words");
            harness.ClosePanel();
            harness.ToggleApplicationVisibility();

            harness.RunCapture(translate);

            Assert.Equal(WindowState.Normal, harness.Toolbar.WindowState);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
            Assert.Equal(translate ? 1 : 0, harness.Translator.CallCount);
            if (translate) Assert.Equal("Captured words", harness.Translator.LastText);
            else Assert.Equal("Captured words", harness.Translation.InputText);
        });

    [Fact]
    public void CaptureAndTranslateHotkey_SendsOnlyTheNewCapture()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, "New OCR words");
            harness.Translation.InputText = "old draft";
            harness.ClosePanel();

            harness.RunCapture(translate: true);

            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
            Assert.Equal(1, harness.Translator.CallCount);
            Assert.Equal("New OCR words", harness.Translator.LastText);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenNoText_RestoresPreviousPanelStateAndShowsToolbarStatus(bool panelWasOpen)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, "");
            harness.Translation.InputText = "keep draft";
            if (!panelWasOpen) harness.ClosePanel();
            harness.ToggleApplicationVisibility();

            harness.RunCapture(translate: true);

            Assert.Equal(WindowState.Normal, harness.Toolbar.WindowState);
            Assert.Equal(panelWasOpen, harness.Panel.IsVisible);
            Assert.Equal(ToolId.Calendar, harness.ViewModel.ActiveTool);
            Assert.Equal("keep draft", harness.Translation.InputText);
            Assert.Equal(0, harness.Translator.CallCount);
            Assert.Equal("No text detected.", harness.Toolbar.TransientStatusText);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenCancelledSelection_PreservesHiddenState(bool panelWasOpen)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null);
            harness.Translation.InputText = "keep draft";
            if (!panelWasOpen) harness.ClosePanel();
            harness.ToggleApplicationVisibility();

            harness.RunCapture(translate: true);

            Assert.Equal(WindowState.Minimized, harness.Toolbar.WindowState);
            Assert.False(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Calendar, harness.ViewModel.ActiveTool);
            Assert.Equal("keep draft", harness.Translation.InputText);
            Assert.Equal(0, harness.Translator.CallCount);
            Assert.False(harness.Toolbar.IsTransientStatusVisible);
            harness.ToggleApplicationVisibility();
            Assert.Equal(panelWasOpen, harness.Panel.IsVisible);
        });

    [Fact]
    public void CaptureAndTranslate_SupersedesAnInFlightTranslation()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, "Captured text");
            harness.Translator.HoldFirstRequest = true;
            harness.Translation.InputText = "Earlier draft";
            var earlier = harness.Translation.SendCommand.ExecuteAsync(null);
            Assert.Equal(1, harness.Translator.CallCount);

            harness.RunCapture(translate: true);
            WaitForCapture(earlier);

            Assert.Equal(2, harness.Translator.CallCount);
            Assert.True(harness.Translator.FirstRequestCancelled);
            Assert.Equal("Captured text", harness.Translator.LastText);
            Assert.Equal("Captured text", Assert.Single(harness.Translation.Items).SourceText);
        });

    [Fact]
    public void ShutdownDuringHotkeySelection_DoesNotSendOrRestoreUi()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, "Captured text");
            harness.ShutdownDuringCapture();

            Assert.Equal(0, harness.Translator.CallCount);
            Assert.False(harness.Toolbar.IsVisible);
            Assert.False(harness.Panel.IsVisible);
        });

    [Fact]
    public void HiddenOcrFailure_RestoresToolbarAndShowsAccessibleFeedback()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Calendar, "selected", ocrFails: true);
            harness.Translation.InputText = "keep draft";
            harness.ClosePanel();
            harness.ToggleApplicationVisibility();

            harness.RunCapture(translate: true);

            Assert.Equal(WindowState.Normal, harness.Toolbar.WindowState);
            Assert.False(harness.Panel.IsVisible);
            Assert.Equal(ToolId.Calendar, harness.ViewModel.ActiveTool);
            Assert.Equal("keep draft", harness.Translation.InputText);
            Assert.Equal(0, harness.Translator.CallCount);
            Assert.Equal("Could not read text from the selected area.",
                harness.Toolbar.TransientStatusText);
        });

    [Fact]
    public void CaptureAndTranslateOverLimit_LeavesTextForManualEditing()
        => WpfTestApplication.Run(() =>
        {
            // Captured text may be a few paragraphs (not the 30-word typing limit); beyond that it waits.
            var text = string.Join(' ', Enumerable.Repeat("word", TranslationOperations.CapturedTextMaximumWordCount + 1));
            using var harness = ShortcutHarness.Create(ToolId.Calendar, text);

            harness.RunCapture(translate: true);

            Assert.Equal(text, harness.Translation.InputText);
            Assert.Equal(0, harness.Translator.CallCount);
            Assert.Equal(TranslationOperations.CapturedTextTooLongMessage,
                harness.Translation.InputValidationMessage);
        });

    [Fact]
    public void CaptureAndTranslateParagraph_IsSentOnce()
        => WpfTestApplication.Run(() =>
        {
            var text = string.Join(' ', Enumerable.Repeat("word", 45));
            using var harness = ShortcutHarness.Create(ToolId.Calendar, text);

            harness.RunCapture(translate: true);

            Assert.Equal(1, harness.Translator.CallCount);
            Assert.Equal(text, Assert.Single(harness.Translation.Items).SourceText);
        });

    [Theory]
    [InlineData(false, true, "success")]
    [InlineData(false, false, "success")]
    [InlineData(true, true, "success")]
    [InlineData(false, true, "cancel")]
    [InlineData(true, true, "cancel")]
    [InlineData(false, false, "failure")]
    [InlineData(false, true, "restore")]
    [InlineData(true, true, "restore")]
    [InlineData(false, true, "query-restore")]
    [InlineData(true, true, "hotkey-restore")]
    [InlineData(false, true, "hide-during-capture")]
    [InlineData(false, true, "shutdown")]
    [InlineData(false, true, "real-overlay")]
    public void ProductionCapture_PreservesTaskbarAndRestoresOnlyAfterCleanup(bool initiallyHidden, bool panelVisible, string outcome)
        => RunProductionCaptureLifecycle(initiallyHidden, panelVisible, outcome, captureImage: false);

    // Notes captures images through the same workflow: same overlay, suspension, and
    // CaptureStarting/CaptureFinished restore on success, cancel, failure, and shutdown.
    [Theory]
    [InlineData(false, true, "success")]
    [InlineData(false, false, "success")]
    [InlineData(true, true, "success")]
    [InlineData(false, true, "cancel")]
    [InlineData(true, true, "cancel")]
    [InlineData(false, false, "failure")]
    [InlineData(false, true, "restore")]
    [InlineData(true, true, "hotkey-restore")]
    [InlineData(false, true, "hide-during-capture")]
    [InlineData(false, true, "shutdown")]
    [InlineData(false, true, "real-overlay")]
    public void ProductionImageCapture_PreservesTaskbarAndRestoresOnlyAfterCleanup(bool initiallyHidden, bool panelVisible, string outcome)
        => RunProductionCaptureLifecycle(initiallyHidden, panelVisible, outcome, captureImage: true);

    private static void RunProductionCaptureLifecycle(bool initiallyHidden, bool panelVisible, string outcome, bool captureImage)
        => WpfTestApplication.Run(() =>
        {
            var vm = new FloatingToolbarViewModel(ToolId.Translation);
            vm.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(vm);
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
            var settings = new AppSettings();
            var store = new SettingsService(path);
            var placement = new WindowPlacementService();
            var toolbar = new ToolbarWindow(placement, store, settings);
            var overlay = new ControlledOverlay();
            ScreenCaptureOverlayWindow? realOverlay = null;
            var capture = new ScreenTextCaptureService(placement, new FakeRegionCapture(), new FakeOcr(), monitor =>
            {
                if (outcome == "real-overlay") return realOverlay = new ScreenCaptureOverlayWindow(monitor);
                return overlay;
            }, () => placement.GetMonitors().First(monitor => monitor.IsPrimary));
            using var hotkeys = new GlobalHotkeyService();
            using var theme = new ThemeService(AppAppearanceMode.Dark, new AppAppearanceResolver(), new WindowsThemeWatcher(), new ResourceDictionary());
            var coordinator = fixture.Coordinator(toolbar, vm, placement, store, settings, hotkeys, theme, capture);
            var originalMain = Application.Current.MainWindow;
            var auxiliary = new Window { ShowInTaskbar = false, ShowActivated = false, Left = -10000 };
            var toolbarHiddenEvents = 0;
            try
            {
                Application.Current.MainWindow = toolbar;
                coordinator.ShowToolbar();
                coordinator.ShowPanel();
                if (!panelVisible) coordinator.HidePanel();
                if (initiallyHidden)
                    typeof(WindowCoordinator).GetMethod("ToggleApplicationVisibility", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(coordinator, null);
                var normalPlacement = settings.WindowPlacement;
                var content = fixture.HostContent(ToolId.Translation);
                auxiliary.Show();
                toolbar.IsVisibleChanged += (_, _) => { if (!toolbar.IsVisible) toolbarHiddenEvents++; };
                using var cancel = new CancellationTokenSource();
                var task = captureImage
                    ? capture.CaptureImageAsync(cancel.Token).ContinueWith(image =>
                    {
                        using var captured = image.Result;
                        if (captured.Status == ScreenImageCaptureStatus.Captured)
                            Assert.Equal([1], captured.Image!.Data.ToArray());
                        else Assert.Null(captured.Image);
                        return captured.Status switch
                        {
                            ScreenImageCaptureStatus.Captured => ScreenTextCaptureResult.Success("image"),
                            ScreenImageCaptureStatus.Failed => ScreenTextCaptureResult.Failed(),
                            _ => ScreenTextCaptureResult.Cancelled(),
                        };
                    }, TaskScheduler.Default)
                    : capture.CaptureTextAsync(cancel.Token);
                DrainDispatcher();
                Assert.True(capture.IsCapturing);
                Assert.False(task.IsCompleted);
                Assert.Equal(WindowState.Minimized, toolbar.WindowState);
                Assert.True(toolbar.IsVisible);
                Assert.True(toolbar.ShowInTaskbar);
                Assert.False(auxiliary.IsVisible);
                Assert.Equal(0, toolbarHiddenEvents);
                if (realOverlay is not null)
                {
                    Assert.Same(toolbar, realOverlay.Owner);
                    Assert.True(realOverlay.IsVisible);
                    Assert.True(realOverlay.Topmost);
                }
                else Assert.Same(toolbar, overlay.Owner);

                switch (outcome)
                {
                    case "success": overlay.Selection.SetResult(new PixelRect(0, 0, 10, 10)); break;
                    case "failure": overlay.Selection.SetException(new InvalidOperationException("Selection failed")); break;
                    case "restore":
                    case "query-restore":
                        RequestNativeRestore(new WindowInteropHelper(toolbar).Handle, outcome == "restore" ? 0x0112 : 0x0013, new IntPtr(0xF120), IntPtr.Zero);
                        Assert.Equal(WindowState.Minimized, toolbar.WindowState);
                        Assert.False(overlay.Closed);
                        break;
                    case "hotkey-restore":
                    case "hide-during-capture":
                        typeof(WindowCoordinator).GetMethod("ToggleApplicationVisibility", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(coordinator, null);
                        if (outcome == "hide-during-capture") cancel.Cancel();
                        break;
                    case "shutdown": coordinator.CloseAll(); break;
                    default: cancel.Cancel(); break;
                }
                WaitForCapture(task);
                DrainDispatcher();
                Assert.True(task.IsCompleted);
                var result = task.GetAwaiter().GetResult();
                Assert.Equal(outcome == "success" ? ScreenTextCaptureStatus.Success : outcome == "failure" ? ScreenTextCaptureStatus.Failed : ScreenTextCaptureStatus.Cancelled, result.Status);
                Assert.False(capture.IsCapturing);
                if (realOverlay is not null) Assert.False(realOverlay.IsVisible);
                else Assert.True(overlay.Closed);
                if (outcome == "shutdown")
                {
                    Assert.False(toolbar.IsVisible);
                    Assert.False(auxiliary.IsVisible);
                }
                else
                {
                    Assert.Equal(0, toolbarHiddenEvents);
                    Assert.True(auxiliary.IsVisible);
                    var remainsHidden = (initiallyHidden && outcome != "success"
                        && outcome != "restore" && outcome != "hotkey-restore")
                        || outcome == "hide-during-capture";
                    Assert.Equal(remainsHidden ? WindowState.Minimized : WindowState.Normal, toolbar.WindowState);
                    if (!remainsHidden) Assert.Equal(panelVisible, fixture.Window.IsVisible);
                    else Assert.Equal(normalPlacement, settings.WindowPlacement);
                    Assert.Same(content, fixture.HostContent(ToolId.Translation));
                    Assert.Equal(ToolId.Translation, vm.ActiveTool);
                }
            }
            finally
            {
                coordinator.CloseAll();
                auxiliary.Close();
                Application.Current.MainWindow = originalMain;
                System.IO.File.Delete(path);
            }
        });

    [Theory]
    [InlineData("success")]
    [InlineData("no-text")]
    [InlineData("failure")]
    [InlineData("cancel")]
    [InlineData("shutdown")]
    public void ProductionCapture_RestoresAfterPixelsWhileOcrRemainsPending(
        string outcome)
        => WpfTestApplication.Run(() =>
        {
            var vm = new FloatingToolbarViewModel(ToolId.Translation);
            vm.SelectToolCommand.Execute(ToolId.Translation);
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
            var settings = new AppSettings();
            var store = new SettingsService(path);
            var placement = new WindowPlacementService();
            var toolbar = new ToolbarWindow(placement, store, settings);
            var overlay = new ControlledOverlay();
            var regionCapture = new PendingRegionCapture(() => overlay.Closed);
            var ocr = new PendingOcr();
            var capture = new ScreenTextCaptureService(
                placement,
                regionCapture,
                ocr,
                _ => overlay,
                () => placement.GetMonitors().First(monitor => monitor.IsPrimary));
            using var fixture = PanelFixture.Create(vm, capture);
            using var hotkeys = new GlobalHotkeyService();
            using var theme = new ThemeService(
                AppAppearanceMode.Dark,
                new AppAppearanceResolver(),
                new WindowsThemeWatcher(),
                new ResourceDictionary());
            var coordinator = fixture.Coordinator(
                toolbar, vm, placement, store, settings, hotkeys, theme, capture);
            var originalMain = Application.Current.MainWindow;
            try
            {
                Application.Current.MainWindow = toolbar;
                coordinator.ShowToolbar();
                coordinator.ShowPanel();

                var operation = fixture.Translation.CaptureTextCommand.ExecuteAsync(null);
                DrainDispatcher();

                Assert.Equal("Reading text…", fixture.Translation.CaptureMessage);
                Assert.Equal(WindowState.Minimized, toolbar.WindowState);
                Assert.False(fixture.Window.IsVisible);

                overlay.Selection.SetResult(new PixelRect(0, 0, 10, 10));
                WaitUntil(() => regionCapture.Started.Task.IsCompleted);

                Assert.True(regionCapture.OverlayWasClosedAtCapture);
                Assert.Equal(WindowState.Minimized, toolbar.WindowState);
                Assert.False(fixture.Window.IsVisible);
                Assert.False(ocr.Started.Task.IsCompleted);

                regionCapture.Completion.SetResult(new CapturedScreenImage([1]));
                WaitUntil(() =>
                    ocr.Started.Task.IsCompleted
                    && toolbar.WindowState == WindowState.Normal
                    && fixture.Window.IsVisible);

                Assert.False(operation.IsCompleted);
                Assert.True(capture.IsCapturing);
                Assert.Equal("Reading text…", fixture.Translation.CaptureMessage);

                switch (outcome)
                {
                    case "success":
                        ocr.Completion.SetResult("Captured while visible");
                        break;
                    case "no-text":
                        ocr.Completion.SetResult(string.Empty);
                        break;
                    case "failure":
                        ocr.Completion.SetException(new InvalidOperationException("OCR failed"));
                        break;
                    case "cancel":
                        capture.CancelActiveCapture();
                        break;
                    case "shutdown":
                        coordinator.CloseAll();
                        break;
                }
                WaitForCapture(operation);
                DrainDispatcher();

                Assert.False(capture.IsCapturing);
                if (outcome == "shutdown")
                {
                    Assert.False(toolbar.IsVisible);
                    Assert.False(fixture.Window.IsVisible);
                    Assert.Equal(ScreenTextCaptureStatus.Cancelled, fixture.Translation.LastCaptureStatus);
                }
                else
                {
                    Assert.Equal(WindowState.Normal, toolbar.WindowState);
                    Assert.True(fixture.Window.IsVisible);
                }

                switch (outcome)
                {
                    case "success":
                        Assert.Equal("Captured while visible", fixture.Translation.InputText);
                        Assert.Null(fixture.Translation.CaptureMessage);
                        break;
                    case "no-text":
                        Assert.Equal("No text detected.", fixture.Translation.CaptureMessage);
                        Assert.Equal(string.Empty, fixture.Translation.InputText);
                        break;
                    case "failure":
                        Assert.Equal(
                            "Could not read text from the selected area.",
                            fixture.Translation.ErrorMessage);
                        Assert.Null(fixture.Translation.CaptureMessage);
                        break;
                    default:
                        Assert.Null(fixture.Translation.CaptureMessage);
                        Assert.Equal(string.Empty, fixture.Translation.InputText);
                        break;
                }
            }
            finally
            {
                coordinator.CloseAll();
                Application.Current.MainWindow = originalMain;
                System.IO.File.Delete(path);
            }
        });

    private static void WaitForCapture(Task task)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false)), TaskScheduler.Default);
        timeout.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timeout.Stop(); }
        Assert.True(task.IsCompleted, "Capture must finish after its selection completes or is cancelled.");
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        var probe = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(10)
        };
        timeout.Tick += (_, _) => frame.Continue = false;
        probe.Tick += (_, _) =>
        {
            if (condition()) frame.Continue = false;
        };
        timeout.Start();
        probe.Start();
        try { Dispatcher.PushFrame(frame); }
        finally
        {
            probe.Stop();
            timeout.Stop();
        }
        Assert.True(condition(), "Capture lifecycle did not reach its expected intermediate state.");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr RequestNativeRestore(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private sealed class ControlledOverlay : IScreenCaptureOverlay
    {
        public Window? Owner { get; set; }
        public bool Closed { get; private set; }
        public TaskCompletionSource<PixelRect?> Selection { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PixelRect?> SelectAsync() => Selection.Task;
        public void CloseOverlay() { Closed = true; Selection.TrySetResult(null); }
    }

    private sealed class FakeRegionCapture : IScreenRegionCaptureService
    {
        public Task<CapturedScreenImage> CaptureAsync(PixelRect region, CancellationToken cancellationToken = default)
            => Task.FromResult(new CapturedScreenImage([1]));
    }

    private sealed class PendingRegionCapture(Func<bool> overlayWasClosed)
        : IScreenRegionCaptureService
    {
        public TaskCompletionSource<bool> Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<CapturedScreenImage> Completion { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public bool OverlayWasClosedAtCapture { get; private set; }

        public async Task<CapturedScreenImage> CaptureAsync(
            PixelRect region,
            CancellationToken cancellationToken = default)
        {
            OverlayWasClosedAtCapture = overlayWasClosed();
            Started.TrySetResult(true);
            return await Completion.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class FakeOcr(string text = "Hello world") : ILocalOcrService
    {
        public Task<OcrRecognition> RecognizeAsync(CapturedScreenImage image, CancellationToken cancellationToken = default)
            => Task.FromResult(OcrRecognition.FromText(text));
        public void Dispose() { }
    }

    private sealed class ThrowingOcr : ILocalOcrService
    {
        public Task<OcrRecognition> RecognizeAsync(
            CapturedScreenImage image,
            CancellationToken cancellationToken = default) =>
            Task.FromException<OcrRecognition>(new InvalidOperationException("OCR failed"));

        public void Dispose() { }
    }

    private sealed class PendingOcr : ILocalOcrService
    {
        public TaskCompletionSource<bool> Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<string> Completion { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<OcrRecognition> RecognizeAsync(
            CapturedScreenImage image,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(true);
            return OcrRecognition.FromText(await Completion.Task.WaitAsync(cancellationToken));
        }

        public void Dispose() { }
    }

    [Fact]
    public void TopDock_LanguageSwitchFlipsDirectionWithoutResettingActiveTranslation()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Translation, null, topDockLanguage: ApplicationLanguageMode.Hebrew);
            harness.Translation.InputText = "Retain this draft";
            var content = harness.Panel.FindName("TranslationTool");
            var visibleHost = (FrameworkElement)harness.Panel.FindName("VisiblePanelHost")!;
            Assert.Equal(TopOpeningDirection.Left,
                harness.Settings.WindowPlacement!.TopOpeningDirection);
            Assert.Equal(HorizontalAlignment.Right, visibleHost.HorizontalAlignment);
            Assert.True(harness.Panel.IsVisible);

            harness.Settings.ApplicationLanguage = ApplicationLanguageMode.English;
            harness.Coordinator.RefreshTopOpeningDirection();
            DrainDispatcher();
            Assert.Equal(TopOpeningDirection.Right,
                harness.Settings.WindowPlacement!.TopOpeningDirection);
            Assert.Equal(HorizontalAlignment.Left, visibleHost.HorizontalAlignment);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.Equal("Retain this draft", harness.Translation.InputText);
            Assert.Same(content, harness.Panel.FindName("TranslationTool"));

            harness.Settings.ApplicationLanguage = ApplicationLanguageMode.Hebrew;
            harness.Coordinator.RefreshTopOpeningDirection();
            DrainDispatcher();
            Assert.Equal(TopOpeningDirection.Left,
                harness.Settings.WindowPlacement!.TopOpeningDirection);
            Assert.Equal(HorizontalAlignment.Right, visibleHost.HorizontalAlignment);
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal("Retain this draft", harness.Translation.InputText);
        });

    [Theory]
    [InlineData(ApplicationLanguageMode.Hebrew, DockSide.Right)]
    [InlineData(ApplicationLanguageMode.English, DockSide.Left)]
    public void MainReset_PreservesOpenTranslationAndComposer(
        ApplicationLanguageMode language, DockSide expectedSide)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Translation, null, topDockLanguage: language);
            harness.Translation.InputText = "Keep this draft";
            var content = harness.Panel.FindName("TranslationTool");
            var placement = harness.Toolbar.ResetToLanguageDefaultDock();

            Assert.Equal(expectedSide, placement!.DockSide);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
            Assert.True(harness.Panel.IsVisible);
            Assert.Same(content, harness.Panel.FindName("TranslationTool"));
            Assert.Equal("Keep this draft", harness.Translation.InputText);

            harness.ClosePanel();
            harness.Toolbar.ResetToLanguageDefaultDock();
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.False(harness.Panel.IsVisible);
            Assert.Equal("Keep this draft", harness.Translation.InputText);
        });

    [Fact]
    public void DockShortcut_PreservesOpenPanelAndClosedPanelOpensWithoutToolbarMove()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Translation, null, topDockLanguage: ApplicationLanguageMode.English);
            harness.Translation.InputText = "Keep this draft";
            var content = harness.Panel.FindName("TranslationTool");
            var placementService = new WindowPlacementService(harness.Settings);
            var handle = new WindowInteropHelper(harness.Toolbar).Handle;

            harness.Toolbar.RequestDockShortcut(DockShortcutClick.Double);
            DrainDispatcher();
            Assert.Equal(DockSide.Left, harness.Settings.WindowPlacement!.DockSide);
            Assert.True(harness.Panel.IsVisible);
            Assert.Same(content, harness.Panel.FindName("TranslationTool"));
            Assert.Equal("Keep this draft", harness.Translation.InputText);

            harness.ClosePanel();
            harness.Toolbar.RequestDockShortcut(DockShortcutClick.Double);
            DrainDispatcher();
            Assert.Equal(DockSide.Top, harness.Settings.WindowPlacement!.DockSide);
            var closedBounds = placementService.GetWindowBounds(handle);
            Assert.False(harness.Panel.IsVisible);

            harness.ViewModel.SelectPanelSizeCommand.Execute(PanelSizePreset.Large);
            DrainDispatcher();
            var recenteredClosedBounds = placementService.GetWindowBounds(handle);
            Assert.NotEqual(closedBounds.Left, recenteredClosedBounds.Left);

            harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
            DrainDispatcher();
            Assert.Equal(recenteredClosedBounds, placementService.GetWindowBounds(handle));
            Assert.True(harness.Panel.IsVisible);
            Assert.Equal("Keep this draft", harness.Translation.InputText);
        });

    [Fact]
    public void DockShortcut_PresetRecentersButZoomAndManualPlacementDoNot()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Translation, null, topDockLanguage: ApplicationLanguageMode.English);
            var service = new WindowPlacementService(harness.Settings);
            var handle = new WindowInteropHelper(harness.Toolbar).Handle;
            harness.Toolbar.RequestDockShortcut(DockShortcutClick.Double);
            DrainDispatcher();
            var standard = service.GetWindowBounds(handle);

            ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(PanelSizePreset.Large, harness.Settings.ActiveToolPanelSize);
            DrainDispatcher();
            var large = service.GetWindowBounds(handle);
            Assert.NotEqual(standard.Top, large.Top);

            harness.ViewModel.ZoomOutCommand.Execute(null);
            DrainDispatcher();
            Assert.Equal(large.Top, service.GetWindowBounds(handle).Top);

            var monitor = WindowPlacementCalculator.SelectMonitor(
                large, service.GetMonitors());
            service.MoveWindow(handle, monitor.WorkArea.Left,
                monitor.WorkArea.Top + 180);
            var manual = service.GetWindowBounds(handle);
            ((Button)harness.Panel.FindName("PanelSizeButton")).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal(PanelSizePreset.Standard, harness.Settings.ActiveToolPanelSize);
            DrainDispatcher();
            Assert.Equal(manual.Top, service.GetWindowBounds(handle).Top);
        });

    [Fact]
    public void DockShortcut_TopLanguageChangeRecentersAndToolMenuRestores()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Translation, null, topDockLanguage: ApplicationLanguageMode.English);
            var service = new WindowPlacementService(harness.Settings);
            var handle = new WindowInteropHelper(harness.Toolbar).Handle;
            harness.Toolbar.RequestDockShortcut(DockShortcutClick.Triple);
            DrainDispatcher();
            Assert.Equal(DockSide.Right, harness.Settings.WindowPlacement!.DockSide);
            harness.Toolbar.RequestDockShortcut(DockShortcutClick.Double);
            DrainDispatcher();
            Assert.Equal(DockSide.Top, harness.Settings.WindowPlacement!.DockSide);
            var english = service.GetWindowBounds(handle);

            harness.Settings.ApplicationLanguage = ApplicationLanguageMode.Hebrew;
            harness.Coordinator.RefreshTopOpeningDirection();
            DrainDispatcher();
            Assert.Equal(TopOpeningDirection.Left,
                harness.Settings.WindowPlacement!.TopOpeningDirection);
            Assert.NotEqual(english.Left, service.GetWindowBounds(handle).Left);

            harness.ViewModel.ToggleToolMenuCommand.Execute(null);
            DrainDispatcher();
            Assert.True(harness.Toolbar.IsToolStripExpanded);
            harness.Toolbar.RequestDockShortcut(DockShortcutClick.Double);
            DrainDispatcher();
            Assert.Equal(DockSide.Right, harness.Settings.WindowPlacement!.DockSide);
            Assert.Equal(PanelState.ToolMenu, harness.ViewModel.PanelState);
            Assert.True(harness.Toolbar.IsToolStripExpanded);
        });

    [Fact]
    public void ManualTopPlacement_IsNotRecenteredByLanguageChange()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(
                ToolId.Translation, null, topDockLanguage: ApplicationLanguageMode.English);
            var service = new WindowPlacementService(harness.Settings);
            var handle = new WindowInteropHelper(harness.Toolbar).Handle;
            var monitor = service.GetMonitors().First(candidate => candidate.IsPrimary);
            service.MoveWindow(handle, monitor.WorkArea.Left + 800, monitor.WorkArea.Top);
            var manual = service.GetWindowBounds(handle);

            harness.Settings.ApplicationLanguage = ApplicationLanguageMode.Hebrew;
            harness.Coordinator.RefreshTopOpeningDirection();
            DrainDispatcher();

            Assert.Equal(manual.Left, service.GetWindowBounds(handle).Left);
            Assert.Equal(TopOpeningDirection.Left,
                harness.Settings.WindowPlacement!.TopOpeningDirection);
        });

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void PanelSizeButton_OneClickTogglesActionIconLabelAndKeepsPresetZooms(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var viewModel = new FloatingToolbarViewModel(
                ToolId.Translation, PanelSizePreset.Standard,
                panelZoomPercentage: 90, largePanelZoomPercentage: 80);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            var button = (Button)fixture.Window.FindName("PanelSizeButton");
            var header = (Border)fixture.Window.FindName("ActiveToolHeader");
            var close = ((Grid)header.Child).Children.OfType<Button>()
                .Single(child => Grid.GetColumn(child) == 2);
            button.ApplyTemplate();
            close.ApplyTemplate();
            var expectedRadius = (CornerRadius)button.FindResource("FloatingToolsRadiusControl");
            Assert.Equal(expectedRadius,
                ((Border)button.Template.FindName("ButtonSurface", button)).CornerRadius);
            Assert.Equal(expectedRadius,
                ((Border)close.Template.FindName("ButtonSurface", close)).CornerRadius);
            Assert.Null(button.ContextMenu);
            Assert.Equal("Use large panel", button.ToolTip);
            Assert.Equal("Use large panel", System.Windows.Automation.AutomationProperties.GetName(button));
            Assert.Same(button.TryFindResource("PanelSizeExpandIconTemplate"),
                button.ContentTemplate);

            button.RaiseEvent(new RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            DrainDispatcher();
            Assert.Equal(PanelSizePreset.Large, viewModel.ActiveToolPanelSize);
            Assert.Equal(80, viewModel.PanelZoomPercentage);
            Assert.Equal("Use standard panel", button.ToolTip);
            Assert.Equal("Use standard panel",
                System.Windows.Automation.AutomationProperties.GetName(button));
            Assert.Same(button.TryFindResource("PanelSizeShrinkIconTemplate"),
                button.ContentTemplate);

            button.RaiseEvent(new RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            DrainDispatcher();
            Assert.Equal(PanelSizePreset.Standard, viewModel.ActiveToolPanelSize);
            Assert.Equal(90, viewModel.PanelZoomPercentage);
            Assert.Equal(80, viewModel.LargePanelZoomPercentage);
            Assert.Equal("Use large panel", button.ToolTip);
            Assert.Same(button.TryFindResource("PanelSizeExpandIconTemplate"),
                button.ContentTemplate);
        });

    private sealed class ShortcutHarness : IDisposable
    {
        private readonly string _settingsPath;
        private readonly Window? _originalMainWindow;
        private readonly PanelFixture _fixture;
        private readonly WindowCoordinator _coordinator;
        private readonly GlobalHotkeyService _hotkeys;
        private readonly ThemeService _theme;
        private readonly ControlledOverlay _overlay;
        private readonly ScreenTextCaptureService _capture;
        private readonly string? _capturedText;

        private ShortcutHarness(
            string settingsPath,
            Window? originalMainWindow,
            PanelFixture fixture,
            WindowCoordinator coordinator,
            GlobalHotkeyService hotkeys,
            ThemeService theme,
            ToolbarWindow toolbar,
            FloatingToolbarViewModel viewModel,
            ControlledOverlay overlay,
            ScreenTextCaptureService capture,
            string? capturedText,
            RecordingTranslationService translator,
            AppSettings settings)
        {
            _settingsPath = settingsPath;
            _originalMainWindow = originalMainWindow;
            _fixture = fixture;
            _coordinator = coordinator;
            _hotkeys = hotkeys;
            _theme = theme;
            Toolbar = toolbar;
            ViewModel = viewModel;
            _overlay = overlay;
            _capture = capture;
            _capturedText = capturedText;
            Translator = translator;
            Settings = settings;
        }

        public AppSettings Settings { get; }
        public string SettingsPath => _settingsPath;
        public PanelFixture Fixture => _fixture;
        public WindowCoordinator Coordinator => _coordinator;
        public RecordingTranslationService Translator { get; }
        public ToolbarWindow Toolbar { get; }
        public PanelWindow Panel => _fixture.Window;
        public FloatingToolbarViewModel ViewModel { get; }
        public TranslationToolViewModel Translation => _fixture.Translation;

        public static ShortcutHarness Create(
            ToolId initialTool, string? capturedText, bool ocrFails = false,
            ITranslationHistoryStore? historyStore = null,
            ApplicationLanguageMode? topDockLanguage = null,
            IActiveQuickChatConversation? quickChatSession = null)
        {
            var viewModel = new FloatingToolbarViewModel(initialTool);
            viewModel.SelectToolCommand.Execute(initialTool);
            var settingsPath = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json");
            var settings = new AppSettings();
            if (topDockLanguage is { } language)
            {
                settings.ApplicationLanguage = language;
                settings.WindowPlacement = new WindowPlacement(
                    new WindowPlacementService().GetMonitors().First(monitor => monitor.IsPrimary).MonitorId,
                    DockSide.Top, 0)
                {
                    HorizontalOffset = 500,
                    TopOpeningDirection = language == ApplicationLanguageMode.Hebrew
                        ? TopOpeningDirection.Left : TopOpeningDirection.Right
                };
            }
            var store = new SettingsService(settingsPath);
            var placement = new WindowPlacementService(settings);
            var toolbar = new ToolbarWindow(placement, store, settings);
            var overlay = new ControlledOverlay();
            var capture = new ScreenTextCaptureService(
                placement,
                new FakeRegionCapture(),
                ocrFails
                    ? new ThrowingOcr()
                    : new FakeOcr(capturedText ?? string.Empty),
                _ => overlay,
                () => placement.GetMonitors().First(monitor => monitor.IsPrimary));
            var translator = new RecordingTranslationService();
            var fixture = PanelFixture.Create(viewModel, capture, translator, historyStore,
                quickChatSession);
            var hotkeys = new GlobalHotkeyService();
            var theme = new ThemeService(
                AppAppearanceMode.Dark,
                new AppAppearanceResolver(),
                new WindowsThemeWatcher(),
                new ResourceDictionary());
            var coordinator = fixture.Coordinator(
                toolbar, viewModel, placement, store, settings, hotkeys, theme, capture);
            var originalMainWindow = Application.Current.MainWindow;
            Application.Current.MainWindow = toolbar;
            coordinator.ShowToolbar();
            coordinator.ShowPanel();
            DrainDispatcher();
            return new ShortcutHarness(
                settingsPath,
                originalMainWindow,
                fixture,
                coordinator,
                hotkeys,
                theme,
                toolbar,
                viewModel,
                overlay,
                capture,
                capturedText,
                translator,
                settings);
        }

        public void ClosePanel()
        {
            ViewModel.ClosePanelCommand.Execute(null);
            DrainDispatcher();
            Assert.False(Panel.IsVisible);
        }

        public void ToggleApplicationVisibility()
        {
            InvokeCoordinator("ToggleApplicationVisibility");
            DrainDispatcher();
        }

        public void ShutdownDuringCapture()
        {
            var operation = (Task)typeof(WindowCoordinator).GetMethod(
                "CaptureFromHotkeyAsync",
                System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance)!
                .Invoke(_coordinator, [true])!;
            DrainDispatcher();
            Assert.True(_capture.IsCapturing);
            _coordinator.CloseAll();
            WaitForCapture(operation);
            DrainDispatcher();
        }

        public void RunCapture(bool translate = false)
        {
            var operation = (Task)typeof(WindowCoordinator).GetMethod(
                "CaptureFromHotkeyAsync",
                System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance)!
                .Invoke(_coordinator, [translate])!;
            DrainDispatcher();
            Assert.True(_capture.IsCapturing);
            _overlay.Selection.SetResult(
                _capturedText is null ? null : new PixelRect(0, 0, 10, 10));
            WaitForCapture(operation);
            DrainDispatcher();
        }

        private void InvokeCoordinator(string methodName) =>
            typeof(WindowCoordinator).GetMethod(
                methodName,
                System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance)!.Invoke(_coordinator, null);

        private static void WaitUntil(Func<bool> condition)
        {
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer(DispatcherPriority.Send)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            var probe = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(10)
            };
            timeout.Tick += (_, _) => frame.Continue = false;
            probe.Tick += (_, _) =>
            {
                if (condition()) frame.Continue = false;
            };
            timeout.Start();
            probe.Start();
            try { Dispatcher.PushFrame(frame); }
            finally
            {
                probe.Stop();
                timeout.Stop();
            }
            Assert.True(condition(), "Shortcut capture did not reach its expected state.");
        }

        public void Dispose()
        {
            _coordinator.CloseAll();
            _fixture.Dispose();
            _hotkeys.Dispose();
            _theme.Dispose();
            Application.Current.MainWindow = _originalMainWindow;
            System.IO.File.Delete(_settingsPath);
        }
    }

    private sealed class RecordingTranslationService : ITranslationService
    {
        public int CallCount { get; private set; }
        public string? LastText { get; private set; }
        public bool HoldFirstRequest { get; set; }
        public bool FirstRequestCancelled { get; private set; }

        public Task<TranslationResult> TranslateAsync(
            string text,
            string? sourceLanguage,
            string targetLanguage,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastText = text;
            if (HoldFirstRequest && CallCount == 1)
            {
                var pending = new TaskCompletionSource<TranslationResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                cancellationToken.Register(() =>
                {
                    FirstRequestCancelled = true;
                    pending.TrySetCanceled(cancellationToken);
                });
                return pending.Task;
            }

            return Task.FromResult(new TranslationResult(
                "translated", sourceLanguage, "Test", targetLanguage: targetLanguage));
        }

        public Task<string?> TranslateAlternativeAsync(
            string sourceText,
            string sourceLanguage,
            string targetLanguage,
            string primaryTranslation,
            IReadOnlyList<string> existingAlternatives,
            CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    private sealed class PanelFixture(
        PanelWindow window,
        TranslationToolViewModel translation,
        NotesToolViewModel notes,
        QuickChatViewModel quickChat,
        CalendarToolViewModel calendar) : IDisposable
    {
        /// <summary>A Notes view model for the next fixtures this thread creates (null: an empty one).</summary>
        [ThreadStatic]
        public static Func<NotesToolViewModel>? NotesOverride;

        public PanelWindow Window { get; } = window;

        public TranslationToolViewModel Translation { get; } = translation;

        public NotesToolViewModel Notes { get; } = notes;

        public WindowCoordinator Coordinator(ToolbarWindow toolbar, FloatingToolbarViewModel vm,
            WindowPlacementService placement, SettingsService store, AppSettings settings,
            GlobalHotkeyService hotkeys, ThemeService theme, ScreenTextCaptureService? capture = null) => new(toolbar, Window, vm,
                placement, store, settings, Notes, new IdleQuickChatSession(), quickChat, calendar,
                Translation, hotkeys, theme, capture);

        public static PanelFixture Create(
            FloatingToolbarViewModel toolbarViewModel,
            IScreenTextCaptureService? screenTextCaptureService = null,
            ITranslationService? translationService = null,
            ITranslationHistoryStore? historyStore = null,
            IActiveQuickChatConversation? quickChatSession = null,
            bool? richNotesEditor = null)
        {
            var savedWords = new SavedWordsService(new InMemorySavedWordsStore());
            savedWords.InitializeAsync().GetAwaiter().GetResult();
            var frequentWords = new FrequentWordsService(new InMemoryFrequentWordsStore());
            frequentWords.InitializeAsync().GetAwaiter().GetResult();
            var translation = new TranslationToolViewModel(
                translationService ?? new UnconfiguredTranslationService(),
                historyStore ?? new InMemoryTranslationHistoryStore(),
                new NullClipboardService(),
                savedWords,
                new NullSavedWordsExportService(),
                frequentWords,
                screenTextCaptureService: screenTextCaptureService);
            var notes = NotesOverride?.Invoke() ?? new NotesToolViewModel(
                new EmptyNotesStore(),
                TimeSpan.Zero);
            notes.InitializeAsync().GetAwaiter().GetResult();
            var quickChat = new QuickChatViewModel(
                quickChatSession ?? new IdleQuickChatSession(),
                new UnusedQuickChatImageStore());
            var calendar = new CalendarToolViewModel(
                new CalendarSettings { Language = CalendarLanguageMode.English },
                new CalendarLanguageResolver(() => new CultureInfo("en-US")),
                new HebrewCalendarHolidayProvider(),
                () => new DateOnly(2026, 9, 17));
            var appSettings = new AppSettings();
            var settings = new SettingsViewModel(
                appSettings,
                new NoOpAppSettingsStore(),
                _ => { });

            var window = new PanelWindow(
                toolbarViewModel,
                translation,
                notes,
                quickChat,
                calendar,
                settings)
            {
                Left = -10_000,
                Top = -10_000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            // null keeps the product default (N4: the rich editor); true/false pins this window's Notes editor.
            if (richNotesEditor is { } pinned) NoteEditorFeatures.SetUseRichTextEditor(window, pinned);
            window.Show();
            window.UpdateLayout();
            return new PanelFixture(window, translation, notes, quickChat, calendar);
        }

        /// <summary>Materialized content of a tool host, or null if never opened.</summary>
        public object? HostContent(ToolId tool) =>
            ((ContentControl)Window.FindName(HostName(tool))!).Content;

        public object? SettingsContent() =>
            ((ContentControl)Window.FindName("ApplicationSettings")!).Content;

        private static string HostName(ToolId tool) => tool switch
        {
            ToolId.Controller => "ControllerTool",
            ToolId.Translation => "TranslationTool",
            ToolId.Notes => "NotesTool",
            ToolId.QuickChat => "QuickChatTool",
            ToolId.Calendar => "CalendarTool",
            _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null)
        };

        public Visibility VisibilityOf(ToolId tool)
        {
            var name = tool switch
            {
                ToolId.Controller => "ControllerTool",
                ToolId.Translation => "TranslationTool",
                ToolId.Notes => "NotesTool",
                ToolId.QuickChat => "QuickChatTool",
                ToolId.Calendar => "CalendarTool",
                _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null)
            };
            var element = (FrameworkElement)Window.FindName(name)!;
            return element.Visibility;
        }

        public void Dispose()
        {
            if (Window.IsLoaded)
            {
                Window.Close();
            }
        }
    }

    private sealed class EmptyNotesStore : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new NotesStorageState { Notes = [] });

        public Task SaveAsync(
            NotesStorageState state,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class IdleQuickChatSession : IActiveQuickChatConversation
    {
        public event EventHandler<QuickChatConversationChangedEventArgs>? Changed;

        public QuickChatConversationState CurrentState { get; } = new();

        public IReadOnlyList<QuickChatMessage> Messages => CurrentState.Messages;

        public string? AdditionalInstructions => null;

        public bool IsGenerating => false;

        public bool IsInitialized => true;

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(
                this,
                new QuickChatConversationChangedEventArgs(
                    QuickChatConversationChangeKind.Reset));
            return Task.CompletedTask;
        }

        public Task SendAsync(
            string? text,
            IReadOnlyList<QuickChatAttachment>? attachments = null,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RetryAsync(
            Guid assistantMessageId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task NewChatAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task SetAdditionalInstructionsAsync(
            string? instructions,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteUnsentAttachmentAsync(
            string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task PrepareForExitAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class UnusedQuickChatImageStore : IQuickChatImageStore
    {
        public Task<ManagedQuickChatImage> ImportFileAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ManagedQuickChatImage> ImportBytesAsync(
            ReadOnlyMemory<byte> bytes,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public string GetAbsolutePath(string assetFileName) => assetFileName;

        public IReadOnlyList<string> GetManagedAssetFileNames() => [];

        public Task DeleteAsync(
            string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoOpAppSettingsStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }
}
