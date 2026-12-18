using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using RealKey = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Navigation, shortcuts and item history with real OS input in the production PanelWindow:
/// Alt+PageDown/PageUp, Alt+Q, Ctrl+number and F1; the Translation X and Ctrl+Z (the text box
/// first, then the item history), Ctrl+Y; Ctrl+Click selection in Notes with Delete and Ctrl+Z;
/// and dragging a tool in Settings → Tool order. Opt-in: FLOATINGTOOLS_REAL_INPUT=1 (results
/// also go to FLOATINGTOOLS_REAL_INPUT_LOG when set). Input is sent only while the test window
/// is in front; an aborted run fails, it never passes.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    private const RealKey PageUpKey = (RealKey)0x21;
    private const RealKey QKey = (RealKey)0x51;
    private const RealKey D1Key = (RealKey)0x31;
    private const RealKey D2Key = (RealKey)0x32;
    private const RealKey D4Key = (RealKey)0x34;
    private const RealKey F1Key = (RealKey)0x70;

    [Fact]
    public void Navigation_RealKeyboardAndMouse_SwitchSelectDeleteAndUndo()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1") return;

        WpfTestApplication.Run(() =>
        {
            var notes = Enumerable.Range(1, 4).Select(index => new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Real note {index}",
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddMinutes(-index)
            }).ToList();
            foreach (var note in notes) note.Blocks.Add(new TextNoteBlock { Text = note.Title });
            PanelFixture.NotesOverride = () => new NotesToolViewModel(
                new FixedNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id }), TimeSpan.Zero);
            var store = new InMemoryTranslationHistoryStore();
            store.AddOrUpdateAsync(new TranslationEntry
            {
                Id = Guid.NewGuid(),
                SourceText = "keyboard",
                Result = new TranslationResult("מקלדת", detectedLanguage: "en", provider: "Test", targetLanguage: "he"),
                CreatedAt = DateTimeOffset.Now,
                LastUsedAt = DateTimeOffset.Now
            }).GetAwaiter().GetResult();
            var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
            toolbar.SelectToolCommand.Execute(ToolId.Translation);
            using var panel = PanelFixture.Create(toolbar, historyStore: store);
            PanelFixture.NotesOverride = null;
            panel.Translation.LoadHistoryAsync().GetAwaiter().GetResult();
            var history = new ApplicationHistory();
            panel.Translation.History = history;
            panel.Notes.History = history;
            var router = new ApplicationShortcutRouter(new ShortcutRegistry(), toolbar) { ShowGuide = panel.Window.ShowShortcutGuide };
            panel.Window.AttachNavigation(history, new UndoNoticeModel(history), router);
            panel.Window.Left = 140;
            panel.Window.Top = 100;
            panel.Window.Topmost = true;
            DrainDispatcher();
            var run = new NoteRichTextRealInputTests.Run(panel.Window, new CapturedOutput());
            try
            {
                Assert.True(run.EnsureForeground(), "the panel could not take the foreground");
                var translationView = (TranslationToolView)((ContentControl)panel.Window.FindName("TranslationTool")).Content;
                var composer = (TextBox)translationView.FindName("ComposerTextBox");
                run.ClickElement(composer);

                // 1. Tool navigation keys (application-local).
                run.Chord(RealKey.Alt, RealKey.PageDown);
                run.Check("1. Alt+PageDown opens the next tool", toolbar.ActiveTool == ToolId.Notes, toolbar.ActiveTool);
                run.Chord(RealKey.Alt, PageUpKey);
                run.Check("2. Alt+PageUp goes back", toolbar.ActiveTool == ToolId.Translation, toolbar.ActiveTool);
                run.Chord(RealKey.Alt, PageUpKey);
                run.Check("3. Alt+PageUp wraps around to the last tool", toolbar.ActiveTool == ToolId.Calendar, toolbar.ActiveTool);
                run.Chord(RealKey.Alt, QKey);
                run.Check("4. Alt+Q returns to the tool used before", toolbar.ActiveTool == ToolId.Translation, toolbar.ActiveTool);
                run.Chord(RealKey.Control, D4Key);
                run.Check("5. Ctrl+4 opens the fourth tool", toolbar.ActiveTool == ToolId.Calendar, toolbar.ActiveTool);
                run.Check("5b. the panel stayed open in place", toolbar.PanelState == PanelState.ActiveTool && panel.Window.IsVisible
                    && panel.Window.Left == 140, $"{toolbar.PanelState} @ {panel.Window.Left}");
                run.Chord(F1Key);
                run.Check("6. F1 opens the shortcut guide", panel.Window.IsShortcutGuideOpen, panel.Window.IsShortcutGuideOpen);
                run.Chord(RealKey.Escape);
                run.Check("7. Esc closes the guide, not the panel", !panel.Window.IsShortcutGuideOpen
                    && toolbar.PanelState == PanelState.ActiveTool, toolbar.PanelState);

                // 2. Translation: the X, then Ctrl+Z (the text box first), Ctrl+Y.
                run.Chord(RealKey.Control, D1Key);
                run.Check("8. Ctrl+1 opens Translation", toolbar.ActiveTool == ToolId.Translation, toolbar.ActiveTool);
                run.ClickElement(composer);
                run.Type("ab");
                var x = EscapeDescendants(translationView).OfType<Button>().FirstOrDefault(button => button.Name == "DeleteTranslationButton");
                if (x is not null)
                {
                    run.Glide(x);
                    run.Check("9. the X shows when the entry is pointed at", x.Opacity == 1, x.Opacity);
                    run.ClickElement(x);
                }

                run.Check("10. the X deletes the entry", panel.Translation.Items.Count == 0, panel.Translation.Items.Count);
                run.Check("10b. the notice says so in the header", ((TextBlock)panel.Window.FindName("UndoNoticeText")).Text == "Translation deleted"
                    && ((FrameworkElement)panel.Window.FindName("UndoNoticeHost")).IsVisible, ((TextBlock)panel.Window.FindName("UndoNoticeText")).Text);
                run.ClickElement(composer);
                run.Chord(RealKey.Control, RealKey.Z);
                run.Check("11. Ctrl+Z first undoes the typing in the text box", composer.Text.Length == 0
                    && panel.Translation.Items.Count == 0, $"'{composer.Text}' / {panel.Translation.Items.Count}");
                run.Chord(RealKey.Control, RealKey.Z);
                run.Pump(300);
                run.Check("12. the next Ctrl+Z restores the deleted entry", panel.Translation.Items.Count == 1, panel.Translation.Items.Count);
                run.Chord(RealKey.Control, RealKey.Y);
                run.Pump(300);
                run.Check("13. Ctrl+Y first redoes the typing in the text box", composer.Text == "ab"
                    && panel.Translation.Items.Count == 1, $"'{composer.Text}' / {panel.Translation.Items.Count}");
                run.Chord(RealKey.Control, RealKey.Y);
                run.Pump(300);
                run.Check("13b. the next Ctrl+Y deletes the entry again", panel.Translation.Items.Count == 0, panel.Translation.Items.Count);
                run.Chord(RealKey.Control, RealKey.Z);
                run.Chord(RealKey.Control, RealKey.Z);
                run.Pump(300);
                run.Check("14. Ctrl+Z undoes the typing, then restores the entry", composer.Text.Length == 0
                    && panel.Translation.Items.Count == 1, $"'{composer.Text}' / {panel.Translation.Items.Count}");

                // 3. Notes overview: Ctrl+Click selection, Delete, Ctrl+Z; Ctrl+A; Esc.
                run.Chord(RealKey.Control, D2Key);
                panel.Notes.IsMenuOpen = true;
                run.Pump(400);
                var notesView = (NotesToolView)((ContentControl)panel.Window.FindName("NotesTool")).Content;
                var rows = EscapeDescendants(notesView).OfType<Button>().Where(button => button.Name == "NoteRowButton" && button.IsVisible).ToList();
                run.Check("15. the overview shows the four notes", rows.Count == 4, rows.Count);
                if (rows.Count == 4)
                {
                    run.WithKeysHeld([RealKey.Control], () =>
                    {
                        run.ClickElement(rows[1]);
                        run.ClickElement(rows[3]);
                    });
                }

                run.Check("16. Ctrl+Click selects two notes without opening them", panel.Notes.NoteSelection.Count == 2
                    && panel.Notes.IsMenuOpen && ReferenceEquals(panel.Notes.ActiveNote, notes[0]), panel.Notes.NoteSelection.Count);
                if (rows.Count == 4)
                {
                    run.WithKeysHeld([RealKey.Shift], () => run.ClickElement(rows[0]));
                }

                run.Check("17. Shift+Click selects the range from the last clicked note", panel.Notes.NoteSelection.Count == 4,
                    panel.Notes.NoteSelection.Count);
                if (rows.Count == 4)
                {
                    run.WithKeysHeld([RealKey.Control], () => run.ClickElement(rows[0]));
                    run.WithKeysHeld([RealKey.Control], () => run.ClickElement(rows[2]));
                }

                run.Chord(RealKey.Delete);
                run.Pump(400);
                run.Check("18. Delete deletes the selected notes as one action", panel.Notes.Notes.Count == 2
                    && history.UndoDescription(HistoryContext.Notes) == "2 notes deleted", $"{panel.Notes.Notes.Count} / {history.UndoDescription(HistoryContext.Notes)}");
                run.Chord(RealKey.Control, RealKey.Z);
                run.Pump(400);
                run.Check("19. Ctrl+Z brings both back in their places", panel.Notes.Notes.Select(note => note.Id).SequenceEqual(notes.Select(note => note.Id)),
                    string.Join(",", panel.Notes.Notes.Select(note => note.Title)));
                var visibleRows = EscapeDescendants(notesView).OfType<Button>().Where(button => button.Name == "NoteRowButton" && button.IsVisible).ToList();
                if (visibleRows.Count > 0) run.WithKeysHeld([RealKey.Control], () => run.ClickElement(visibleRows[0]));
                run.Chord(RealKey.Control, RealKey.A);
                run.Check("20. Ctrl+A in the list selects every shown note", panel.Notes.NoteSelection.Count == 4, panel.Notes.NoteSelection.Count);
                run.Chord(RealKey.Escape);
                run.Check("21. Esc leaves selecting, the panel stays", !panel.Notes.NoteSelection.IsSelectionMode
                    && toolbar.PanelState == PanelState.ActiveTool, toolbar.PanelState);
                run.ClickElement((TextBox)notesView.FindName("NotesSearchTextBox"));
                run.Type("Real");
                run.Chord(RealKey.Control, RealKey.A);
                run.Check("22. Ctrl+A in the search box selects its text, not notes", panel.Notes.NoteSelection.Count == 0
                    && ((TextBox)notesView.FindName("NotesSearchTextBox")).SelectedText == "Real", panel.Notes.NoteSelection.Count);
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
    public void ToolOrder_RealDragAndKeyboard_ReorderWithoutActivating()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1") return;

        WpfTestApplication.Run(() =>
        {
            var appSettings = new AppSettings();
            var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
            var history = new ApplicationHistory();
            var service = new ToolOrderService(toolbar, appSettings, () => { }) { History = history };
            var settings = new SettingsViewModel(appSettings, new NoOpSettingsStore(), _ => { })
            {
                ToolOrder = new ToolOrderSettingsViewModel(service),
                Shortcuts = new ShortcutSettingsViewModel(new ShortcutRegistry())
            };
            var view = new ApplicationSettingsView { DataContext = settings };
            var scroller = new ScrollViewer { Content = view };
            var window = new Window
            {
                Content = scroller, Width = 380, Height = 760, Left = 160, Top = 60,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true
            };
            var run = new NoteRichTextRealInputTests.Run(window, new CapturedOutput());
            try
            {
                window.Show();
                run.Pump(400);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var list = (ItemsControl)view.FindPageElement("ToolOrderList")!;
                list.BringIntoView();
                run.Pump(300);
                var first = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
                var third = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(2);
                var from = new Point(60, first.ActualHeight / 2);
                var to = third.TranslatePoint(new Point(60, third.ActualHeight * 0.85), first);
                run.DragThroughModalLoop(first, from, to);
                run.Check("1. dragging Translation below Quick Chat moves it there",
                    toolbar.OrderedTools.SequenceEqual([ToolId.Notes, ToolId.QuickChat, ToolId.Translation, ToolId.Calendar]),
                    string.Join(",", toolbar.OrderedTools));
                run.Check("1b. the drop indicator is gone and nothing was activated",
                    ((FrameworkElement)view.FindPageElement("ToolOrderDropIndicator")!).Visibility != Visibility.Visible && toolbar.PanelState == PanelState.Closed,
                    toolbar.PanelState);

                var row = FloatingTools.App.Views.Settings.ToolsSettingsPage.FindRow((DependencyObject)list.ItemContainerGenerator.ContainerFromIndex(2))!;
                run.ClickElement(row);
                run.Chord(RealKey.Alt, RealKey.Up);
                run.Check("2. Alt+Up moves the focused tool up", toolbar.OrderedTools[1] == ToolId.Translation, string.Join(",", toolbar.OrderedTools));
                run.Chord(RealKey.Alt, RealKey.Down);
                run.Chord(RealKey.Alt, RealKey.Down);
                run.Check("3. Alt+Down twice moves it to the end", toolbar.OrderedTools[3] == ToolId.Translation, string.Join(",", toolbar.OrderedTools));
                run.Check("4. focus stays on the moved tool", Keyboard.FocusedElement is FrameworkElement { DataContext: ToolOrderItem { Tool: ToolId.Translation } },
                    (Keyboard.FocusedElement as FrameworkElement)?.DataContext);
                run.Check("5. every change is one undo step", history.UndoCount(HistoryContext.ToolOrder) == 4, history.UndoCount(HistoryContext.ToolOrder));
            }
            finally
            {
                window.Close();
                var log = Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT_LOG");
                if (!string.IsNullOrEmpty(log)) File.AppendAllLines(log, run.Results);
            }

            Assert.False(run.Aborted, string.Join(Environment.NewLine, run.Results));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromMinutes(2));
    }

    private sealed class NoOpSettingsStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }
}
