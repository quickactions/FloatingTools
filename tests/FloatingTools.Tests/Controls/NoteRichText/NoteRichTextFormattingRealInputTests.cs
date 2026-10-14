using System.Collections.ObjectModel;
using System.Windows;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N5 with real OS input (SendInput) in the default Notes editor: typing at a bold word's end
/// continues it, a formatting change is one Ctrl+Z / Ctrl+Y step, and Enter / Backspace carry
/// the paragraph formatting. Opt-in like the other real-input harness: FLOATINGTOOLS_REAL_INPUT=1;
/// input is only sent while the test window is in the foreground under the pointer.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextFormattingRealInputTests(ITestOutputHelper output)
{
    [Fact]
    public void RealKeyboard_TypesUndoesAndBreaksLinesWithFormatting()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var block = NoteRichTextFormattingTests.Formatted("Bold plain text", [NoteTextMark.Bold(0, 4)],
                [new NoteParagraphFormat { Index = 0, Align = "center" }]);
            var note = new NoteDocument { Title = "Real formatting", Blocks = new ObservableCollection<NoteBlock>([block]) };
            var vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 520, Height = 360, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            string Marks(NoteRichTextEditor editor) => TextFormattingModelTestsBridge.Describe(editor.Formatting);
            try
            {
                window.Show();
                run.Pump(500);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

                // A click right after the bold word, then real typing: it continues bold.
                editor.Select(4, 0);
                run.ClickAt(editor, editor.CaretPosition);
                editor.CaretIndex = 4;
                run.TypeKeys("12");
                run.Check("typing at a bold word's end continues bold", block.Text == "Bold12 plain text" && Marks(editor) == "bold[0,6)", Marks(editor));
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z takes the typing back with its formatting", block.Text == "Bold plain text" && Marks(editor) == "bold[0,4)", Marks(editor));

                // A formatting change is its own step.
                editor.Select(5, 5);
                editor.ToggleItalic();
                run.Check("italic applied", Marks(editor) == "bold[0,4) italic[5,10)", Marks(editor));
                run.Chord(Key.Control, Key.Z);
                run.Check("Ctrl+Z removes only the italic", Marks(editor) == "bold[0,4)" && block.Text == "Bold plain text", Marks(editor));
                run.Chord(Key.Control, Key.Y);
                run.Check("Ctrl+Y brings it back", Marks(editor) == "bold[0,4) italic[5,10)", Marks(editor));

                // Enter splits the centered paragraph (both centered); Backspace joins it again.
                editor.CaretIndex = 4;
                run.Chord(Key.Enter);
                run.Check("Enter splits the paragraph, both keep its alignment",
                    block.Text == "Bold\r\n plain text" && editor.Formatting.AlignmentOf(1) == NoteParagraphAlignment.Center, block.Text);
                run.Chord(Key.Back);
                run.Check("Backspace joins them again", block.Text == "Bold plain text"
                    && editor.Formatting.AlignmentOf(0) == NoteParagraphAlignment.Center && Marks(editor) == "bold[0,4) italic[5,10)", Marks(editor));
                run.Check("the stored formatting is the editor's, for exactly its text",
                    TextBlockFormatting.Resolve(block).Marks.SequenceEqual(editor.Formatting.Marks), block.Formatting?.TextHash);
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
