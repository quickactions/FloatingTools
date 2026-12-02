using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Services.Operations;
using FloatingTools.Tests.ViewModels;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The reported failures, with real OS input (SendInput) in real views: Translation's More
/// actions → Add to Notes shows its destinations and hands off once per choice; Quick Chat's
/// header menu opens over the Chats page by mouse and keyboard and closes with Escape; an
/// answer's Add to Notes stays visible while the pointer moves into its menu; a table is
/// edited with clicks, typing, Tab and Ctrl+Z; selections in cells and paragraphs are one at a
/// time (the reported stale cell selections). Opt-in: FLOATINGTOOLS_REAL_INPUT=1; input is only
/// sent while the test window is in the foreground (otherwise the run reports ABORTED and fails).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class AcceptanceMenusRealInputTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"acceptance-real-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private bool Enabled()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") == "1") return true;
        output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
        return false;
    }

    [Fact]
    public void Translation_MoreActions_AddToNotes_FirstClickShowsTheDestinations_OneHandoffPerChoice_EscapeCancels()
    {
        if (!Enabled()) return;
        WpfTestApplication.Run(() =>
        {
            var handoff = new TranslationCaptureWorkflowTests.RecordingHandoff();
            var settings = new AppSettings();
            var savedWords = new SavedWordsService(new InMemorySavedWordsStore());
            var frequentWords = new FrequentWordsService(new InMemoryFrequentWordsStore());
            var viewModel = new TranslationToolViewModel(
                new RequestRecordingTranslationService(), new InMemoryTranslationHistoryStore(), new NullClipboardService(),
                savedWords, new NullSavedWordsExportService(), frequentWords,
                appSettings: settings, languagePreferences: new LanguagePreferencesService(settings), toolHandoff: handoff);
            var view = new TranslationToolView { DataContext = viewModel };
            var window = Window(view, 400, 560);
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                Await(run, savedWords.InitializeAsync());
                Await(run, frequentWords.InitializeAsync());
                Assert.True(viewModel.ReceiveText("Good morning").Succeeded);
                Await(run, viewModel.SendCommand.ExecuteAsync(null));
                window.Show();
                run.Pump(400);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                viewModel.Items[0].ToggleActionsCommand.Execute(null);
                run.Pump(300);
                var more = Descendants<Button>(view).First(button =>
                    System.Windows.Automation.AutomationProperties.GetName(button) == "More translation actions" && button.IsVisible);

                run.ClickElement(more);
                var menu = more.ContextMenu!;
                run.Check("one click opens More actions", menu.IsOpen, menu.IsOpen);
                run.Check("its button shows it is open", InteractionState.GetIsMenuOpen(more), InteractionState.GetIsMenuOpen(more));
                var addToNotes = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Add to Notes"));
                run.Glide(addToNotes);
                run.Pump(700); // the system's submenu delay
                var popup = (Popup)addToNotes.Template.FindName("PART_Popup", addToNotes);
                run.Check("pointing at Add to Notes shows its destinations", addToNotes.IsSubmenuOpen && popup.IsOpen, $"{addToNotes.IsSubmenuOpen}/{popup.IsOpen}");
                var newNote = addToNotes.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, NotesDestinationMenu.NewNoteHeader));
                run.Check("they are the shared destinations", newNote is not null && addToNotes.Items.Count == 2, addToNotes.Items.Count);
                run.Check("nothing is handed off yet", handoff.Notes.Count == 0, handoff.Notes.Count);
                if (newNote is not null)
                {
                    run.Glide(newNote, steps: 6);
                    run.ClickElement(newNote);
                    run.Pump(400);
                }

                run.Check("one choice, one handoff", handoff.Notes.Count == 1, handoff.Notes.Count);
                run.Check("the menu closed after the choice", !menu.IsOpen, menu.IsOpen);
                run.Check("and its button is no longer open", !InteractionState.GetIsMenuOpen(more), InteractionState.GetIsMenuOpen(more));

                run.ClickElement(more);
                run.Check("it opens again on the first click", menu.IsOpen, menu.IsOpen);
                run.Chord(Key.Escape);
                run.Pump(400);
                run.Check("Escape closes it", !menu.IsOpen, menu.IsOpen);
                run.Check("cancelling hands nothing off", HandoffCount(handoff) == 1, HandoffCount(handoff));
            }
            finally
            {
                window.Close();
            }

            Report(run);
        }, TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void QuickChat_HeaderMenu_OnTheChatsPage_OpensByMouseAndKeyboard_EscapeClosesIt()
    {
        if (!Enabled()) return;
        WpfTestApplication.Run(() =>
        {
            var library = new JsonQuickChatLibrary(Path.Combine(_root, JsonQuickChatStore.StorageFileName));
            var viewModel = QuickChatDeleteButtonTests.CreateViewModel(library, Path.Combine(_root, "assets"), null, "First question", "Second question");
            var view = new QuickChatToolView { DataContext = viewModel };
            var window = Window(view, 360, 560);
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(400);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                viewModel.ToggleConversationListCommand.Execute(null);
                run.Pump(300);
                var header = Descendants<ToolHeaderControl>(view).Single();
                var title = Descendants<TextBlock>(header).First(text => text.Text == "Quick Chat");

                run.ClickElement(title);
                run.Check("on the Chats page, one click opens the header menu", viewModel.IsHeaderExpanded, viewModel.IsHeaderExpanded);
                var content = (FrameworkElement)view.FindName("QuickChatHeaderExpandedContent");
                var settings = Descendants<Button>(content).Single(button => Equals(button.ToolTip, "Open settings"));
                run.Check("the menu is shown", content.IsVisible && settings.IsVisible, content.IsVisible);
                run.ClickElement(settings);
                run.Check("its item is clicked, not the list under it", viewModel.IsSettingsPage && !viewModel.IsHeaderExpanded, viewModel.CurrentPage);

                viewModel.ToggleConversationListCommand.Execute(null);
                run.Pump(300);
                run.ClickElement(title);
                run.Check("it opens again (no stuck state)", viewModel.IsHeaderExpanded, viewModel.IsHeaderExpanded);
                run.ClickElement(title);
                run.Check("a second click closes it", !viewModel.IsHeaderExpanded, viewModel.IsHeaderExpanded);

                header.Focus();
                run.Pump(200);
                run.Chord(Key.Space);
                run.Check("Space on the header opens it", viewModel.IsHeaderExpanded, viewModel.IsHeaderExpanded);
                run.Chord(Key.Escape);
                run.Check("Escape closes it", !viewModel.IsHeaderExpanded, viewModel.IsHeaderExpanded);
                run.Check("the Chats page it opened over is still there", viewModel.IsConversationListOpen, viewModel.IsConversationListOpen);
                run.Chord(Key.Enter);
                run.Check("Enter opens it too", viewModel.IsHeaderExpanded, viewModel.IsHeaderExpanded);
                run.Chord(Key.Escape);
            }
            finally
            {
                window.Close();
            }

            Report(run);
        }, TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void QuickChat_AddToNotes_StaysVisibleWhileThePointerMovesIntoItsMenu_OneHandoff()
    {
        if (!Enabled()) return;
        WpfTestApplication.Run(() =>
        {
            var handoff = new QuickChatDeleteButtonTests.RecordingHandoff(); // records every Add to Notes call (Markdown included)
            var library = new JsonQuickChatLibrary(Path.Combine(_root, JsonQuickChatStore.StorageFileName));
            var viewModel = QuickChatDeleteButtonTests.CreateViewModel(library, Path.Combine(_root, "assets"), handoff, "A question");
            var view = new QuickChatToolView { DataContext = viewModel };
            var window = Window(view, 360, 560);
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var button = Descendants<Button>(view).Single(candidate =>
                    System.Windows.Automation.AutomationProperties.GetName(candidate) == "Add answer to Notes" && candidate.Tag is "An answer.");
                var row = (StackPanel)VisualTreeHelper.GetParent(button);

                run.Glide(button);
                run.Check("pointing at the answer shows its actions", row.Opacity > 0.9, row.Opacity);
                run.ClickElement(button);
                var menu = OpenMenus().SingleOrDefault();
                run.Check("one click opens the destinations", menu is not null, menu is not null);
                if (menu is not null)
                {
                    var newNote = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, NotesDestinationMenu.NewNoteHeader));
                    run.Glide(newNote, steps: 16); // the pointer leaves the answer on its way into the menu
                    run.Pump(500);
                    run.Check("the answer is no longer under the pointer", !IsOver(view, "MessageHoverArea"), "-");
                    run.Check("the actions stay while the menu is open", row.Opacity > 0.99 && row.IsHitTestVisible, row.Opacity);
                    run.Check("Add to Notes shows it is open", InteractionState.GetIsMenuOpen(button), InteractionState.GetIsMenuOpen(button));
                    run.Check("the menu is still open", menu.IsOpen, menu.IsOpen);
                    run.ClickElement(newNote);
                    run.Pump(500);
                    run.Check("one choice, one handoff: the answer, as Markdown, into a new note", handoff.Calls.Count == 1 && handoff.Calls[0].Item2 == NotesContentKind.Markdown && handoff.Calls[0].Item3 is null, handoff.Calls.Count);
                    run.Check("the menu closed", !menu.IsOpen, menu.IsOpen);
                    run.Pump(600);
                    run.Check("and the actions fade with it (the pointer is elsewhere)", row.Opacity < 0.01, row.Opacity);
                }

                run.Glide(button);
                run.ClickElement(button);
                menu = OpenMenus().SingleOrDefault();
                run.Check("it opens again", menu is not null, menu is not null);
                run.Chord(Key.Escape);
                run.Pump(500);
                run.Check("Escape closes it", OpenMenus().Count() == 0, OpenMenus().Count());
                run.Check("cancelling hands nothing off", HandoffCount(handoff) == 1, HandoffCount(handoff));
            }
            finally
            {
                window.Close();
            }

            Report(run);
        }, TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void ATable_ClickTypeTabAndUndo_WithRealKeys()
    {
        if (!Enabled()) return;
        WpfTestApplication.Run(() =>
        {
            var table = NoteTables.FromCells(
                Enumerable.Range(0, 3).Select(row => Enumerable.Range(0, 3).Select(column => new TextNoteBlock { Text = $"r{row}c{column}" })),
                headerRow: true);
            var note = FloatingTools.Tests.Notes.Tables.NoteTableModelTests.Note(new TextNoteBlock { Text = "Above" }, table);
            Directory.CreateDirectory(_root);
            var store = new JsonNotesStore(Path.Combine(_root, "notes.json"));
            // Saved before Notes exists: it opens the saved note (the view may start loading at once).
            Task.Run(() => store.SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id })).GetAwaiter().GetResult();
            var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1));
            var view = new NotesToolView { DataContext = vm };
            NoteEditorFeatures.SetUseRichTextEditor(view, true);
            var window = Window(view, 460, 420);
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                Await(run, vm.InitializeAsync());
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var shown = vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
                var control = view.FindTableControl(shown)!;

                var cell = control.EditorAt(1, 1)!;
                run.ClickAt(cell, cell.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward));
                run.Check("a click puts the caret in the cell", cell.IsKeyboardFocusWithin, System.Windows.Input.Keyboard.FocusedElement);
                run.TypeFast("!");
                run.Check("typing edits that cell", shown.Rows[1].Cells[1].Text == "r1c1!", shown.Rows[1].Cells[1].Text);
                run.Chord(Key.Tab);
                run.Check("Tab moves to the next cell", control.EditorAt(1, 2)!.IsKeyboardFocusWithin, System.Windows.Input.Keyboard.FocusedElement);
                run.Chord(Key.Shift, Key.Tab);
                run.Check("Shift+Tab moves back", cell.IsKeyboardFocusWithin, System.Windows.Input.Keyboard.FocusedElement);
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z undoes the typing in the cell", shown.Rows[1].Cells[1].Text == "r1c1", shown.Rows[1].Cells[1].Text);

                var last = control.EditorAt(2, 2)!;
                run.ClickAt(last, last.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward));
                run.Chord(Key.Tab);
                run.Pump(300);
                var grown = vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
                run.Check("Tab in the last cell adds a row", grown.Rows.Count == 4, grown.Rows.Count);
                var grownControl = view.FindTableControl(grown);
                run.Check("the keyboard is in the new row", grownControl?.EditorAt(3, 0)?.IsKeyboardFocusWithin == true, System.Windows.Input.Keyboard.FocusedElement);
                run.Chord(Key.Control, Key.Z);
                run.Pump(300);
                var back = vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
                run.Check("Ctrl+Z (no typing since) removes the row again", back.Rows.Count == 3, back.Rows.Count);
                run.Check("the other cells are unchanged", back.Rows[2].Cells[2].Text == "r2c2" && back.Rows[1].Cells[1].Text == "r1c1",
                    string.Join(",", back.Cells.Select(c => c.Text)));
            }
            finally
            {
                window.Close();
            }

            Report(run);
        }, TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void TableSelections_OneAtATime_AcrossCellsAndParagraphs_WithRealMouseAndKeys()
    {
        if (!Enabled()) return;
        WpfTestApplication.Run(() =>
        {
            var table = NoteTables.FromCells(
            [
                [new TextNoteBlock { Text = "שוקולד" }, new TextNoteBlock { Text = "שולחן" }, new TextNoteBlock { Text = "כדור" }],
                [new TextNoteBlock { Text = "דקרק" }, new TextNoteBlock { Text = "apple pie" }, new TextNoteBlock { Text = "banana split" }],
                [new TextNoteBlock { Text = "cherry" }, new TextNoteBlock { Text = "תפוח" }, new TextNoteBlock { Text = "date palm" }]
            ], headerRow: true);
            var note = FloatingTools.Tests.Notes.Tables.NoteTableModelTests.Note(
                new TextNoteBlock { Text = "English paragraph above" }, table, new TextNoteBlock { Text = "פסקה בעברית מתחת" });
            Directory.CreateDirectory(_root);
            var store = new JsonNotesStore(Path.Combine(_root, "notes.json"));
            Task.Run(() => store.SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id })).GetAwaiter().GetResult();
            var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1));
            var view = new NotesToolView { DataContext = vm };
            NoteEditorFeatures.SetUseRichTextEditor(view, true);
            var window = Window(view, 460, 460);
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                Await(run, vm.InitializeAsync());
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var shown = vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
                var control = view.FindTableControl(shown)!;
                var above = Descendants<App.Controls.NoteRichText.NoteRichTextEditor>(view).First(e => e.Text.StartsWith("English", StringComparison.Ordinal));
                var below = Descendants<App.Controls.NoteRichText.NoteRichTextEditor>(view).First(e => e.Text.StartsWith("פסקה", StringComparison.Ordinal));
                List<string> Selected() => Descendants<App.Controls.NoteRichText.NoteRichTextEditor>(view)
                    .Where(e => e.SelectionLength > 0).Select(e => e.Text).ToList();
                bool Only(App.Controls.NoteRichText.NoteRichTextEditor editor) => Selected() is [var one] && one == editor.Text;
                void DragOver(App.Controls.NoteRichText.NoteRichTextEditor editor) =>
                    run.Drag(editor, editor.Document.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward),
                        editor.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward));

                // The reported sequence: select in one cell, then in others.
                DragOver(control.EditorAt(0, 0)!);
                run.Check("a drag selects in the first cell", Only(control.EditorAt(0, 0)!), string.Join("|", Selected()));
                DragOver(control.EditorAt(0, 1)!);
                run.Check("selecting in another cell leaves only that selection", Only(control.EditorAt(0, 1)!), string.Join("|", Selected()));
                DragOver(control.EditorAt(0, 2)!);
                DragOver(control.EditorAt(1, 0)!);
                run.Check("after four cells, still one selection", Only(control.EditorAt(1, 0)!), string.Join("|", Selected()));
                var plain = control.EditorAt(1, 1)!;
                run.ClickAt(plain, plain.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward));
                run.Check("a click in another cell leaves no selection", Selected().Count == 0, string.Join("|", Selected()));

                // Back into a cell that had a selection: a caret there, no old selection.
                var first = control.EditorAt(0, 0)!;
                run.ClickAt(first, first.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward));
                run.TypeFast("x");
                run.Check("typing there inserts at the caret, replacing nothing", shown.Rows[0].Cells[0].Text == "שוקולדx", shown.Rows[0].Cells[0].Text);
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z undoes it", shown.Rows[0].Cells[0].Text == "שוקולד", shown.Rows[0].Cells[0].Text);

                // Paragraphs and cells share the one selection.
                DragOver(above);
                run.Check("a paragraph's selection", Only(above), string.Join("|", Selected()));
                DragOver(control.EditorAt(2, 2)!);
                run.Check("then a cell's: the paragraph's is gone", Only(control.EditorAt(2, 2)!), string.Join("|", Selected()));
                DragOver(below);
                run.Check("then the Hebrew paragraph below: the cell's is gone", Only(below), string.Join("|", Selected()));
                run.ClickAt(view, new Point(view.ActualWidth / 2, view.ActualHeight - 12));
                run.Check("a click on the empty page below clears it", Selected().Count == 0, string.Join("|", Selected()));

                // Formatting and the context menu act on (and keep) the active selection.
                var bold = control.EditorAt(1, 2)!;
                DragOver(control.EditorAt(1, 1)!);
                DragOver(bold);
                run.Chord(Key.Control, Key.B);
                run.Check("Ctrl+B formats only the active cell", NoteFormattingToolbarTests.Marks(bold) == "bold[0,12)" && NoteFormattingToolbarTests.Marks(control.EditorAt(1, 1)!) == string.Empty,
                    $"{NoteFormattingToolbarTests.Marks(bold)} / {NoteFormattingToolbarTests.Marks(control.EditorAt(1, 1)!)}");
                run.Check("and keeps its selection", Only(bold) && bold.SelectionLength == 12, string.Join("|", Selected()));
                run.ClickElement(bold, right: true);
                run.Check("a right-click in the selection opens the cell's menu", OpenMenus().Any(), OpenMenus().Count());
                run.Check("the selection it acts on is kept", Only(bold) && bold.SelectionLength == 12, string.Join("|", Selected()));
                run.Chord(Key.Escape);
                run.Pump(300);
                run.Check("Escape closes it; the selection is still the one", OpenMenus().Count() == 0 && Only(bold), string.Join("|", Selected()));
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z takes the bold off", NoteFormattingToolbarTests.Marks(bold) == string.Empty, NoteFormattingToolbarTests.Marks(bold));

                // Tab and Shift+Tab: the cell moved to is the one selection.
                DragOver(control.EditorAt(1, 0)!);
                run.Chord(Key.Tab);
                run.Check("Tab: the next cell's content, nothing else", Only(control.EditorAt(1, 1)!), string.Join("|", Selected()));
                run.Chord(Key.Shift, Key.Tab);
                run.Check("Shift+Tab: back, nothing else", Only(control.EditorAt(1, 0)!), string.Join("|", Selected()));
                run.Chord(Key.Down);
                run.Check("Down: a caret in the cell below, no selection", control.EditorAt(2, 0)!.IsKeyboardFocusWithin && Selected().Count == 0, string.Join("|", Selected()));

                // Copy takes the active selection only. (The second cell is below the first: the
                // formatting toolbar shows above a selection and takes the presses it covers.)
                DragOver(control.EditorAt(1, 1)!);
                DragOver(control.EditorAt(2, 0)!);
                run.Check("the last drag's cell has the one selection and the keyboard",
                    Only(control.EditorAt(2, 0)!) && control.EditorAt(2, 0)!.IsKeyboardFocusWithin,
                    $"{string.Join("|", Selected())} / {System.Windows.Input.Keyboard.FocusedElement}");
                run.Chord(Key.Control, Key.C);
                run.Pump(200);
                var copied = ClipboardText();
                run.Check("Ctrl+C copies the active selection only", copied.Trim() == "cherry", copied);
                run.Check("the cells are unchanged", shown.Cells.Select(c => c.Text).SequenceEqual(table.Cells.Select(c => c.Text)), string.Join(",", shown.Cells.Select(c => c.Text)));
            }
            finally
            {
                window.Close();
            }

            Report(run);
        }, TimeSpan.FromSeconds(120));
    }

    // ------------------------------------------------------------------ helpers

    private static string ClipboardText()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(50);
            }
        }

        return string.Empty;
    }

    private void Report(NoteRichTextRealInputTests.Run run)
    {
        output.WriteLine(string.Join(Environment.NewLine, run.Results));
        Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
        Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
    }

    private static Window Window(FrameworkElement content, double width, double height) => new()
    {
        Content = content, Width = width, Height = height, Left = 120, Top = 120,
        WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true
    };

    private static void Await(NoteRichTextRealInputTests.Run run, Task task)
    {
        for (var waited = 0; !task.IsCompleted && waited < 10_000; waited += 20) run.Pump(20);
        task.GetAwaiter().GetResult();
    }

    private static int HandoffCount(TranslationCaptureWorkflowTests.RecordingHandoff handoff) => handoff.Notes.Count;

    private static int HandoffCount(QuickChatDeleteButtonTests.RecordingHandoff handoff) => handoff.Calls.Count;

    private static bool IsOver(DependencyObject root, string name) =>
        Descendants<FrameworkElement>(root).Any(element => element.Name == name && element.IsMouseOver);

    private static IEnumerable<ContextMenu> OpenMenus() =>
        PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(source => source.CheckAccess()).Select(source => source.RootVisual).OfType<Visual>()
            .SelectMany(root => Descendants<DependencyObject>(root).Prepend(root)).OfType<ContextMenu>()
            .Where(menu => menu.IsOpen);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject =>
        AnchoredMenuTests.Descendants<T>(root);
}
