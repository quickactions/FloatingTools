using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Notes.Formatting;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N8 with real OS input, end to end: the header opens the overview, a real click on Import
/// Markdown… imports a synthetic file (the picker is a test double — never the Windows dialog,
/// never the user's files), and the new note is then edited with the real mouse and keyboard:
/// the imported bold selected with Shift+Right shows Bold on the formatting toolbar, Ctrl+B / Ctrl+Z /
/// Ctrl+Y change and restore it, typing goes in, and the title follows. Opt-in:
/// FLOATINGTOOLS_REAL_INPUT=1 (input only while the test window is in front).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesMarkdownImportRealInputTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"notes-n8-real-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void RealMouseAndKeyboard_ImportMarkdown_ThenEditTheNewNote()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        Directory.CreateDirectory(_root);
        var markdownPath = Path.Combine(_root, "Sample notes.md");
        File.WriteAllText(markdownPath, NotesMarkdownImportTests.Sample, new UTF8Encoding(false));
        var notesPath = Path.Combine(_root, "notes.json");

        WpfTestApplication.Run(() =>
        {
            using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
            var existing = new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = "Existing",
                HasManualTitle = true,
                UpdatedAt = DateTimeOffset.Now.AddHours(-1),
                Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "An existing note" }])
            };
            var store = new JsonNotesStore(notesPath);
            NotesMarkdownImportTests.Wait(store.SaveAsync(new NotesStorageState { Notes = [existing], LastOpenedNoteId = existing.Id }));
            var import = new NotesMarkdownImportTests.FakeImport();
            import.Picks.Enqueue(markdownPath);
            var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1), importService: import);
            NotesMarkdownImportTests.Wait(vm.InitializeAsync());
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 420, Height = 560, Left = 120, Top = 80,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

                // 1. The header opens the overview; a real click on Import Markdown… imports.
                run.ClickElement(NotesOverviewTests.Descendants(view).OfType<ToolHeaderControl>().First());
                run.Check("1. the header opens the overview", vm.IsMenuOpen, vm.IsMenuOpen);
                run.ClickElement((Button)view.FindName("NotesImportMarkdownButton"));
                for (var wait = 0; wait < 100 && (import.PickCount == 0 || vm.ImportMarkdownCommand.IsRunning); wait++) run.Pump(50);
                run.Pump(300);
                var note = vm.ActiveNote!;
                run.Check("1b. one new note, open and current, titled by its heading",
                    vm.Notes.Count == 2 && note.Id != existing.Id && !vm.IsMenuOpen && note.Title == "Imported heading",
                    $"{vm.Notes.Count} notes, '{note.Title}', overview {vm.IsMenuOpen}");
                var block = note.Blocks.OfType<TextNoteBlock>().First();
                var editor = NotesOverviewTests.Descendants(view).OfType<NoteRichTextEditor>().First(item => ReferenceEquals(item.DataContext, block));

                // 2. The imported bold words selected with the real keyboard (Shift+Right from their
                // start): the toolbar shows Bold. (A mouse drag across two words also takes the
                // space after them, WPF's own selection — not what this checks.)
                var bold = block.Text.IndexOf("bold words", StringComparison.Ordinal);
                editor.BringIntoView();
                run.Pump(200);
                run.ClickAt(editor, PointerAt(editor, bold));
                editor.CaretIndex = bold; // where the selection starts, exactly
                for (var step = 0; step < "bold words".Length; step++) run.Chord(Key.Shift, Key.Right);
                var toolbar = editor.FormattingToolbar;
                run.Check("2. Shift+Right selects the imported bold words", editor.SelectionStart == bold && editor.SelectionLength == "bold words".Length,
                    (editor.SelectionStart, editor.SelectionLength));
                run.Check("2b. the formatting toolbar is shown and says Bold", toolbar.IsShown && toolbar.State?.Bold == true,
                    $"{toolbar.IsShown} / {toolbar.State?.Bold}");

                // 3. Ctrl+B un-bolds it; Ctrl+Z restores; Ctrl+Y again; Ctrl+Z back.
                bool BoldNow() => TextBlockFormatting.Resolve(block).StyleAt(bold).Bold;
                run.Chord(Key.Control, Key.B);
                run.Check("3. Ctrl+B removes the bold", !BoldNow(), BoldNow());
                run.Chord(Key.Control, Key.Z);
                run.Check("3b. Ctrl+Z restores it", BoldNow(), BoldNow());
                run.Chord(Key.Control, Key.Y);
                run.Check("3c. Ctrl+Y removes it again", !BoldNow(), BoldNow());
                run.Chord(Key.Control, Key.Z);
                run.Check("3d. Ctrl+Z restores it again", BoldNow(), BoldNow());

                // 4. Typing at the end of the heading: the text and the automatic title follow.
                run.ClickAt(editor, PointerAt(editor, "Imported heading".Length, LogicalDirection.Backward));
                run.Chord(Key.End);
                run.Type(" edited");
                run.Check("4. typing goes into the imported note", block.Text.StartsWith("Imported heading edited\n", StringComparison.Ordinal),
                    block.Text.Split('\n')[0]);
                NotesMarkdownImportTests.Wait(vm.SaveNowAsync());
                run.Check("4b. the automatic title follows the first line", vm.ActiveTitle == "Imported heading edited", vm.ActiveTitle);
                run.Check("4c. the formula is still one formula", editor.FormulaElements.Count() == 1 && block.Text.Contains("$E=mc^2$", StringComparison.Ordinal),
                    editor.FormulaElements.Count());
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(60));
    }

    private static TextPointer PointerAt(NoteRichTextEditor editor, int offset, LogicalDirection direction = LogicalDirection.Forward)
    {
        var (start, length) = (editor.SelectionStart, editor.SelectionLength);
        editor.Select(offset, 0);
        var pointer = editor.CaretPosition.GetPositionAtOffset(0, direction)!;
        editor.Select(start, length);
        return pointer;
    }
}
