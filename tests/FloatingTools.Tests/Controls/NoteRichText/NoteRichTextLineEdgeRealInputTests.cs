using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// The right-to-left end-of-line bug with real OS input in the product Notes view: a real click
/// past the visual end of a Hebrew line that ends with a number, English words, punctuation or a
/// formula, then real typing, must continue the sentence (not insert before the last run).
/// Opt-in: FLOATINGTOOLS_REAL_INPUT=1; input is only sent while the test window is in front.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextLineEdgeRealInputTests(ITestOutputHelper output)
{
    private static readonly string[] Lines =
    [
        "שלום עולם 123",
        "שלום עולם hello",
        "שלום hello world",
        "שלום, עולם (ok).",
        "שלום $x^2$",
        "שלום abc def ghi jkl mno pqr stu vwx abc def ghi jkl mno pqr stu vwx abc def ghi",
    ];

    [Fact]
    public void RealClicksPastTheEndOfHebrewLines_ContinueTheSentence()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var text = string.Join("\n", Lines);
            var block = new TextNoteBlock { Text = text };
            var note = new NoteDocument { Title = "RTL", Blocks = new ObservableCollection<NoteBlock>([block]) };
            var vm = new NotesToolViewModel(new FloatingTools.Tests.Views.PdfReader.MemoryNotesStore(
                new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window { Content = view, Width = 460, Height = 420, Left = 120, Top = 120,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                var editor = Descendants(view).OfType<NoteRichTextEditor>().Single();
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                run.Check("the Hebrew block reads right to left", editor.FlowDirection == FlowDirection.RightToLeft, editor.FlowDirection);

                int StartOf(int line) => Lines.Take(line).Sum(value => value.Length + 1);
                void ClickPastTheEnd(int line, int lineEnd)
                {
                    var extent = NoteRichTextLineEdgeTests.Extent(editor, StartOf(line), lineEnd);
                    run.ClickAt(editor, new Point(Math.Min(extent.End + 25, editor.ActualWidth - 8), extent.Y));
                }

                // Each line: a real click past its visual end, real typing, then Ctrl+Z.
                for (var line = 0; line < 5; line++)
                {
                    var end = StartOf(line) + Lines[line].Length;
                    ClickPastTheEnd(line, end);
                    run.Check($"line {line + 1}: a click past the end puts the caret at its logical end", editor.CaretIndex == end, editor.CaretIndex);
                    run.Type(" סוף");
                    run.Check($"line {line + 1}: typing continues the sentence", block.Text == text.Insert(end, " סוף"), Line(block.Text, line));
                    for (var undo = 0; undo < 3 && block.Text != text; undo++) { run.Chord(Key.Control, Key.Z); run.Pump(150); } // typing may be one or two undo groups
                    run.Check($"line {line + 1}: Ctrl+Z restores it", block.Text == text, Line(block.Text, line));
                }

                // A wrapped line: past the end of its first visual line is that line's end.
                var wrapped = StartOf(5);
                var second = Enumerable.Range(wrapped + 1, Lines[5].Length - 1).Select(editor.GetLineStartIndex).First(start => start > wrapped);
                ClickPastTheEnd(5, second);
                run.Check("a wrapped line: the click is at the end of its first visual line", editor.CaretIndex == second, $"{editor.CaretIndex} (line ends at {second})");
                run.Type("Z");
                run.Check("a wrapped line: typing goes there", block.Text == text.Insert(second, "Z"), block.Text[wrapped..]);
                run.Chord(Key.Control, Key.Z);
                run.Pump(150);

                // Backspace deletes the number's last digit; Ctrl+Z / Ctrl+Y.
                ClickPastTheEnd(0, Lines[0].Length);
                run.Chord(Key.Back);
                run.Check("Backspace after the click deletes the last digit", Line(block.Text, 0) == "שלום עולם 12", Line(block.Text, 0));
                run.Chord(Key.Control, Key.Z);
                run.Pump(150);
                run.Check("Ctrl+Z restores the digit", block.Text == text, Line(block.Text, 0));
                run.Chord(Key.Control, Key.Y);
                run.Pump(150);
                run.Check("Ctrl+Y deletes it again", Line(block.Text, 0) == "שלום עולם 12", Line(block.Text, 0));
                run.Chord(Key.Control, Key.Z);
                run.Pump(150);

                // Delete at the logical end of the last line changes nothing.
                var last = text.Length;
                var lastLine = NoteRichTextLineEdgeTests.Extent(editor, editor.GetLineStartIndex(last), last);
                run.ClickAt(editor, new Point(Math.Min(lastLine.End + 25, editor.ActualWidth - 8), lastLine.Y));
                run.Chord(Key.Delete);
                run.Check("Delete at the end of the note changes nothing", block.Text == text, block.Text.Length);

                // The keyboard: End from inside the line goes to its logical end.
                editor.CaretIndex = 2;
                run.Chord(Key.End);
                run.Check("End goes to the logical end of the line", editor.CaretIndex == Lines[0].Length, editor.CaretIndex);
                run.Chord(Key.Home);
                run.Check("Home goes to its start", editor.CaretIndex == 0, editor.CaretIndex);
            }
            finally
            {
                window.Close();
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(120));
    }

    private static string Line(string text, int line) => text.Split('\n') is var lines && line < lines.Length ? lines[line] : string.Empty;

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
