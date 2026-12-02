using System.IO;
using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using RealKey = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The reported failure, with the real mouse: in selection mode, clicking a row's check box
/// selects that item and clicking it again deselects it (one change per click), the row itself
/// toggles too, and the selection deletes with Delete and comes back with Ctrl+Z / Ctrl+Y.
/// Notes runs in the production PanelWindow, the chats list in its own window. Opt-in:
/// FLOATINGTOOLS_REAL_INPUT=1 (results also go to FLOATINGTOOLS_REAL_INPUT_LOG when set).
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void NotesSelectionCheck_RealClicks_SelectDeselectDeleteAndUndo()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1") return;

        WpfTestApplication.Run(() =>
        {
            var notes = Enumerable.Range(1, 4).Select(index => new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Check note {index}",
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddMinutes(-index)
            }).ToList();
            foreach (var note in notes) note.Blocks.Add(new TextNoteBlock { Text = note.Title });
            var stamps = notes.Select(note => note.UpdatedAt).ToList();
            PanelFixture.NotesOverride = () => new NotesToolViewModel(
                new FixedNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }), TimeSpan.Zero);
            var toolbar = new FloatingToolbarViewModel(ToolId.Notes);
            toolbar.SelectToolCommand.Execute(ToolId.Notes);
            using var panel = PanelFixture.Create(toolbar);
            PanelFixture.NotesOverride = null;
            var history = new ApplicationHistory();
            panel.Notes.History = history;
            panel.Window.AttachNavigation(history, new UndoNoticeModel(history),
                new ApplicationShortcutRouter(new ShortcutRegistry(), toolbar));
            panel.Window.Left = 140;
            panel.Window.Top = 100;
            panel.Window.Topmost = true;
            panel.Notes.IsMenuOpen = true;
            DrainDispatcher();
            var run = new NoteRichTextRealInputTests.Run(panel.Window, new CapturedOutput());
            try
            {
                Assert.True(run.EnsureForeground(), "the panel could not take the foreground");
                var view = (NotesToolView)((ContentControl)panel.Window.FindName("NotesTool")).Content;
                var selection = panel.Notes.NoteSelection;
                run.ClickElement((Button)view.FindName("NotesSelectButton"));
                run.Check("1. Select starts selection mode", selection.IsSelectionMode, selection.IsSelectionMode);
                var checks = EscapeDescendants(view).OfType<CheckBox>().Where(check => check.Name == "NoteRowSelectionCheck" && check.IsVisible).ToList();
                run.Check("2. every row shows its check box", checks.Count == 4, checks.Count);
                if (checks.Count == 4)
                {
                    run.ClickElement(checks[1]);
                    run.Check("3. clicking an unchecked box selects that note", selection.Count == 1 && notes[1].IsSelected
                        && checks[1].IsChecked == true, $"{selection.Count} / {checks[1].IsChecked}");
                    var countText = (TextBlock)((FrameworkElement)view.FindName("NotesSelectionBar")).FindName("SelectionCountText");
                    run.Check("3b. the count updates at once", countText.Text == "1 selected", countText.Text);
                    run.ClickElement(checks[1]);
                    run.Check("4. clicking it again deselects it", selection.Count == 0 && !notes[1].IsSelected
                        && checks[1].IsChecked == false, $"{selection.Count} / {checks[1].IsChecked}");
                    run.ClickElement(checks[0]);
                    run.ClickElement(checks[2]);
                    var rows = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "NoteRowButton" && button.IsVisible).ToList();
                    if (rows.Count == 4) run.ClickElement(rows[3]);
                    run.Check("5. two boxes and a row: three notes selected, one change per click", selection.Count == 3
                        && notes[0].IsSelected && notes[2].IsSelected && notes[3].IsSelected && checks[3].IsChecked == true, selection.Count);
                    run.Check("6. selecting opened nothing and changed no note", ReferenceEquals(panel.Notes.ActiveNote, notes[0])
                        && notes.Select(note => note.UpdatedAt).SequenceEqual(stamps), panel.Notes.ActiveNote?.Title);
                }

                run.Chord(RealKey.Delete);
                run.Pump(400);
                run.Check("7. Delete deletes the three as one action", panel.Notes.Notes.Count == 1
                    && history.UndoDescription(HistoryContext.Notes) == "3 notes deleted", $"{panel.Notes.Notes.Count} / {history.UndoDescription(HistoryContext.Notes)}");
                run.Chord(RealKey.Control, RealKey.Z);
                run.Pump(400);
                run.Check("8. Ctrl+Z brings them back in their places", panel.Notes.Notes.Select(note => note.Id).SequenceEqual(notes.Select(note => note.Id)),
                    string.Join(",", panel.Notes.Notes.Select(note => note.Title)));
                run.Chord(RealKey.Control, RealKey.Y);
                run.Pump(400);
                run.Check("9. Ctrl+Y deletes them again", panel.Notes.Notes.Count == 1, panel.Notes.Notes.Count);
                run.Chord(RealKey.Control, RealKey.Z);
                run.Pump(400);
                run.Check("10. Ctrl+Z restores them, unchanged", panel.Notes.Notes.Count == 4
                    && notes.Select(note => note.UpdatedAt).SequenceEqual(stamps), panel.Notes.Notes.Count);
            }
            finally
            {
                var log = Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT_LOG");
                if (!string.IsNullOrEmpty(log)) File.AppendAllLines(log, run.Results);
            }

            Assert.False(run.Aborted, string.Join(Environment.NewLine, run.Results));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void QuickChatSelectionCheck_RealClicks_SelectDeselectAndDelete()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1") return;

        WpfTestApplication.Run(() =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
            var library = new JsonQuickChatLibrary(Path.Combine(directory, JsonQuickChatStore.StorageFileName));
            var vm = QuickChatDeleteButtonTests.CreateViewModel(library, Path.Combine(directory, "assets"), null,
                "First question", "Second question", "שאלה שלישית");
            var history = new ApplicationHistory();
            vm.History = history;
            vm.ToggleConversationListCommand.Execute(null);
            var view = new QuickChatToolView { DataContext = vm };
            var window = new Window
            {
                Content = view, Width = 340, Height = 560, Left = 160, Top = 80,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true
            };
            var run = new NoteRichTextRealInputTests.Run(window, new CapturedOutput());
            try
            {
                window.Show();
                run.Pump(400);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var selection = vm.ConversationSelection;
                var current = vm.Conversations.Single(item => item.IsCurrent);
                selection.EnterSelectionModeCommand.Execute(null);
                run.Pump(300);
                var checks = EscapeDescendants(view).OfType<CheckBox>().Where(check => check.Name == "ConversationSelectionCheck" && check.IsVisible).ToList();
                run.Check("1. every chat shows its check box", checks.Count == 3, checks.Count);
                if (checks.Count == 3)
                {
                    run.ClickElement(checks[0]);
                    run.Check("2. clicking an unchecked box selects that chat", selection.Count == 1 && checks[0].IsChecked == true, selection.Count);
                    run.ClickElement(checks[0]);
                    run.Check("3. clicking it again deselects it", selection.Count == 0 && checks[0].IsChecked == false, selection.Count);
                    run.ClickElement(checks[1]);
                    var rows = EscapeDescendants(view).OfType<Button>().Where(button => button.Name == "ConversationRowButton" && button.IsVisible).ToList();
                    if (rows.Count == 3) run.ClickElement(rows[2]);
                    run.Check("4. a box and a row: two chats selected, none opened", selection.Count == 2 && checks[2].IsChecked == true
                        && ReferenceEquals(current, vm.Conversations.Single(item => item.IsCurrent)), selection.Count);
                }

                run.Chord(RealKey.Delete);
                run.Pump(600);
                run.Check("5. Delete deletes the two chats as one action", vm.Conversations.Count == 1
                    && history.UndoCount(HistoryContext.QuickChat) == 1, vm.Conversations.Count);
                var undone = Pumped(history.UndoAsync(HistoryContext.QuickChat));
                run.Pump(400);
                run.Check("6. Undo brings both chats back", undone.Succeeded && vm.Conversations.Count == 3, vm.Conversations.Count);
            }
            finally
            {
                window.Close();
                Pumped(history.ReleaseAllAsync());
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                var log = Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT_LOG");
                if (!string.IsNullOrEmpty(log)) File.AppendAllLines(log, run.Results);
            }

            Assert.False(run.Aborted, string.Join(Environment.NewLine, run.Results));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromMinutes(2));
    }
}
