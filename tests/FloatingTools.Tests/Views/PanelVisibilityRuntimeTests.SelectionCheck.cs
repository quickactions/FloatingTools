using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The rows' selection check boxes take the click: a press where the box is drawn selects or
/// deselects exactly that item (once), the row's own surface still toggles while selecting, and
/// nothing about the items changes. The presses go through hit testing, as a mouse's would, so a
/// box that cannot be hit fails here. Also the shortcut guide's scroll bar is the shared one.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void NotesOverview_TheSelectionCheck_SelectsAndDeselectsOneItemPerClick_RowsToo_AndBulkDeleteUndoes()
        => WpfTestApplication.Run(() =>
        {
            var notes = Enumerable.Range(1, 4).Select(index => new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Note {index}",
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddMinutes(-index)
            }).ToList();
            foreach (var note in notes) note.Blocks.Add(new TextNoteBlock { Text = note.Title });
            var stamps = notes.Select(note => (note.UpdatedAt, note.CreatedAt, note.Title)).ToList();
            PanelFixture.NotesOverride = () => new NotesToolViewModel(
                new FixedNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }), TimeSpan.Zero);
            try
            {
                using var harness = ShortcutHarness.Create(ToolId.Notes, null);
                var history = Attach(harness);
                var vm = harness.Fixture.Notes;
                vm.IsMenuOpen = true;
                DrainDispatcher();
                var view = (NotesToolView)((ContentControl)harness.Panel.FindName("NotesTool")).Content;
                var bar = (ItemSelectionBar)view.FindName("NotesSelectionBar");
                var count = (TextBlock)bar.FindName("SelectionCountText");
                var delete = (Button)bar.FindName("DeleteSelectedButton");

                // Outside selection mode there is no check, and a row click opens the note.
                Assert.DoesNotContain(EscapeDescendants(view).OfType<CheckBox>(), check => check.Name == "NoteRowSelectionCheck" && check.IsVisible);

                Invoke((Button)view.FindName("NotesSelectButton"));
                DrainDispatcher();
                var checks = EscapeDescendants(view).OfType<CheckBox>().Where(check => check.Name == "NoteRowSelectionCheck" && check.IsVisible).ToList();
                Assert.Equal(4, checks.Count);

                PressWhereDrawn(harness.Panel, checks[1]);
                Assert.Equal(1, vm.NoteSelection.Count);
                Assert.True(notes[1].IsSelected);
                Assert.True(checks[1].IsChecked);
                Assert.Equal("1 selected", count.Text);
                Assert.True(delete.IsEnabled);

                PressWhereDrawn(harness.Panel, checks[1]);                // the same box again deselects it
                Assert.Equal(0, vm.NoteSelection.Count);
                Assert.False(checks[1].IsChecked);
                Assert.NotNull(BindingOperations.GetBindingExpression(checks[1], ToggleButton.IsCheckedProperty)); // still shows the item

                PressWhereDrawn(harness.Panel, checks[0]);
                PressWhereDrawn(harness.Panel, checks[2]);
                var rows = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "NoteRowButton" && button.IsVisible).ToList();
                PressWhereDrawn(harness.Panel, rows[3]);                  // the row itself toggles too
                Assert.Equal(3, vm.NoteSelection.Count);
                Assert.Equal("3 selected", count.Text);
                Assert.True(checks[3].IsChecked);
                Assert.Same(notes[0], vm.ActiveNote);                     // selecting opened nothing
                Assert.Equal(stamps, notes.Select(note => (note.UpdatedAt, note.CreatedAt, note.Title)).ToList());

                Invoke((Button)bar.FindName("ClearSelectionButton"));
                Assert.Equal(0, vm.NoteSelection.Count);
                Invoke((Button)bar.FindName("SelectAllButton"));
                Assert.Equal(4, vm.NoteSelection.Count);
                PressWhereDrawn(harness.Panel, checks[0]);
                Assert.Equal(3, vm.NoteSelection.Count);

                Invoke(delete);
                Wait(() => vm.Notes.Count == 1);
                Assert.Equal("3 notes deleted", history.UndoDescription(HistoryContext.Notes));
                Assert.True(history.UndoAsync(HistoryContext.Notes).GetAwaiter().GetResult().Succeeded);
                Assert.Equal(notes.Select(note => note.Id), vm.Notes.Select(note => note.Id));
                Assert.True(history.RedoAsync(HistoryContext.Notes).GetAwaiter().GetResult().Succeeded);
                Assert.Single(vm.Notes);
                Assert.True(history.UndoAsync(HistoryContext.Notes).GetAwaiter().GetResult().Succeeded);
                Assert.Equal(4, vm.Notes.Count);
                Assert.Equal(stamps, notes.Select(note => (note.UpdatedAt, note.CreatedAt, note.Title)).ToList());

                // Done leaves selecting; a row click opens its note again.
                Invoke((Button)view.FindName("NotesSelectButton"));
                Invoke((Button)bar.FindName("ExitSelectionButton"));
                DrainDispatcher();
                Assert.False(vm.NoteSelection.IsSelectionMode);
                rows = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "NoteRowButton" && button.IsVisible).ToList();
                PressRow(rows[2]);
                DrainDispatcher();
                Assert.Equal(vm.Notes[2], vm.ActiveNote);
            }
            finally
            {
                PanelFixture.NotesOverride = null;
            }
        });

    [Fact]
    public void QuickChatChats_TheSelectionCheck_SelectsAndDeselectsOneItemPerClick_AndBulkDeleteUndoes()
        => WpfTestApplication.Run(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
            try
            {
                var library = new JsonQuickChatLibrary(Path.Combine(directory, JsonQuickChatStore.StorageFileName));
                var vm = QuickChatDeleteButtonTests.CreateViewModel(library, Path.Combine(directory, "assets"), null,
                    "First question", "Second question", "שאלה שלישית");
                var history = new ApplicationHistory();
                vm.History = history;
                vm.ToggleConversationListCommand.Execute(null);
                var view = new QuickChatToolView { DataContext = vm };
                var window = new Window
                {
                    Content = view, Width = 320, Height = 600, Left = -10_000, Top = -10_000,
                    ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None
                };
                window.Show();
                try
                {
                    DrainDispatcher();
                    var current = vm.Conversations.Single(item => item.IsCurrent);
                    vm.ConversationSelection.EnterSelectionModeCommand.Execute(null);
                    DrainDispatcher();
                    var checks = EscapeDescendants(view).OfType<CheckBox>().Where(check => check.Name == "ConversationSelectionCheck" && check.IsVisible).ToList();
                    Assert.Equal(3, checks.Count);

                    PressWhereDrawn(window, checks[0]);
                    Assert.Equal(1, vm.ConversationSelection.Count);
                    Assert.True(checks[0].IsChecked);
                    PressWhereDrawn(window, checks[0]);
                    Assert.Equal(0, vm.ConversationSelection.Count);
                    Assert.False(checks[0].IsChecked);

                    PressWhereDrawn(window, checks[1]);
                    var rows = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "ConversationRowButton" && button.IsVisible).ToList();
                    PressWhereDrawn(window, rows[2]);
                    Assert.Equal(2, vm.ConversationSelection.Count);
                    Assert.True(checks[2].IsChecked);
                    Assert.Same(current, vm.Conversations.Single(item => item.IsCurrent)); // selecting switched nothing

                    Pumped(vm.ConversationSelection.DeleteSelectedAsync());
                    Wait(() => vm.Conversations.Count == 1);
                    Assert.True(Pumped(history.UndoAsync(HistoryContext.QuickChat)).Succeeded);
                    Wait(() => vm.Conversations.Count == 3);
                    Assert.True(Pumped(history.RedoAsync(HistoryContext.QuickChat)).Succeeded);
                    Wait(() => vm.Conversations.Count == 1);
                    Assert.True(Pumped(history.UndoAsync(HistoryContext.QuickChat)).Succeeded);
                    Wait(() => vm.Conversations.Count == 3);
                }
                finally
                {
                    window.Close();
                    Pumped(history.ReleaseAllAsync());
                }
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
        }, TimeSpan.FromMinutes(1));

    [Fact]
    public void TheSharedSelectionCheck_TakesClicks_ButNeverFocus()
        => WpfTestApplication.Run(() =>
        {
            var check = new CheckBox { Style = (Style)Application.Current.FindResource("FloatingToolsSharedSelectionCheckStyle") };
            Assert.True(check.IsHitTestVisible);
            Assert.False(check.Focusable);
            Assert.False(check.IsTabStop);
        });

    [Theory]
    [InlineData("Light", false, PanelSizePreset.Standard)]
    [InlineData("Dark", false, PanelSizePreset.Large)]
    [InlineData("Light", true, PanelSizePreset.Large)]
    [InlineData("Dark", true, PanelSizePreset.Standard)]
    public void ShortcutGuide_ScrollsWithTheSharedScrollBar_InBothLanguages_WithoutCoveringRows(
        string theme, bool hebrew, PanelSizePreset size)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Attach(harness);
            harness.ViewModel.SelectPanelSizeCommand.Execute(size);
            DrainDispatcher();
            harness.Panel.ShowShortcutGuide();
            DrainDispatcher();
            var guide = harness.Panel.ShortcutGuide!;
            if (hebrew) Invoke(guide.HebrewButton);
            guide.UpdateLayout();
            DrainDispatcher();
            var width = guide.ActualWidth;
            var scroll = guide.Scroll;

            Assert.Same(guide.FindResource("FloatingToolsSharedScrollViewerStyle"), scroll.Style);
            var bars = EscapeDescendants(guide).OfType<ScrollBar>().Where(candidate => candidate.IsVisible).ToList(); // (the search box keeps hidden ones)
            Assert.NotEmpty(bars);
            Assert.All(bars, bar => Assert.Same(guide.FindResource("FloatingToolsSharedMinimalScrollBarStyle"), bar.Style));
            Assert.Equal(hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, guide.FlowDirection);
            Assert.True(scroll.ScrollableHeight > 0, $"the guide should scroll ({scroll.ExtentHeight} in {scroll.ViewportHeight})");

            var bar = bars.Single(candidate => candidate.Orientation == Orientation.Vertical);
            Assert.True(bar.IsVisible);
            var rows = (FrameworkElement)scroll.Content;
            var barBounds = bar.TransformToAncestor(harness.Panel).TransformBounds(new Rect(bar.RenderSize));
            var rowBounds = rows.TransformToAncestor(harness.Panel).TransformBounds(new Rect(rows.RenderSize));
            Assert.True(barBounds.Left >= rowBounds.Right - 0.5 || barBounds.Right <= rowBounds.Left + 0.5,
                $"the scroll bar {barBounds} covers the rows {rowBounds}");
            Assert.Equal(hebrew, barBounds.Left < rowBounds.Left);   // the bar sits at the reading end

            // The wheel scrolls (smoothly), and so does the bar's range; the panel keeps its size.
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            ((UIElement)VisualTreeHelper.GetChild(rows, 0)).RaiseEvent(wheel);
            Wait(() => scroll.VerticalOffset > 0);
            Assert.True(scroll.VerticalOffset > 0);
            scroll.ScrollToEnd();
            guide.UpdateLayout();
            Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset, 0.5);
            Assert.Equal(scroll.ScrollableHeight, bar.Maximum, 0.5);
            Assert.Equal(width, guide.ActualWidth, 0.5);
            var guideBounds = guide.TransformToAncestor(harness.Panel).TransformBounds(new Rect(guide.RenderSize));
            Assert.True(guideBounds.Bottom <= harness.Panel.ActualHeight + 0.5 && guideBounds.Top >= -0.5, $"guide {guideBounds} clipped by the panel");
        });

    /// <summary>
    /// A left press where an element is drawn: hit testing picks the element under the point (as
    /// the mouse would), then the press and release are routed from it.
    /// </summary>
    private static void PressWhereDrawn(Window window, FrameworkElement target)
    {
        target.UpdateLayout();
        var point = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), window);
        var hit = window.InputHitTest(point) as DependencyObject;
        Assert.NotNull(hit);
        var element = hit as UIElement ?? FindUiAncestor(hit!);
        Assert.True(IsWithin(element, target), $"the press at the centre of {target.Name} lands on {element.GetType().Name}, not on it");
        var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
        element.RaiseEvent(down);
        if (!down.Handled)
            element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
        var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent };
        element.RaiseEvent(up);
        if (!up.Handled)
            element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
        Mouse.Capture(null);
        DrainDispatcher();
    }

    private static T Pumped<T>(Task<T> task) { Pumped((Task)task); return task.Result; }

    private static void Pumped(Task task)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static UIElement FindUiAncestor(DependencyObject node)
    {
        for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement element) return element;
        throw new InvalidOperationException("no element");
    }

    private static bool IsWithin(DependencyObject? node, DependencyObject ancestor)
    {
        for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }
}
