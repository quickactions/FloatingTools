using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using Xunit.Abstractions;
using Key = FloatingTools.Tests.Controls.NoteRichText.NoteRichTextRealInputTests.Key;

namespace FloatingTools.Tests.Controls.ChatMarkdown;

/// <summary>
/// Copying a Quick Chat answer with formulas through the real keyboard, mouse and Windows
/// clipboard: Ctrl+A / Ctrl+C, the context menu's Copy, and a mouse selection across a formula
/// all give the formulas as their LaTeX source in reading order (never blank lines), and Ctrl+V
/// into a note gives editable formulas. Opt-in: FLOATINGTOOLS_REAL_INPUT=1 (input only while
/// the test window is in front; the clipboard's text is restored afterwards).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class ChatMarkdownCopyRealInputTests(ITestOutputHelper output)
{
    private const string Answer = "Area is \\(\\pi r^2\\) here.\n\n\\[\n\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0\n\\]\n\nשטח המעגל הוא $\\pi r^2$ בדיוק.";

    private const string Expected = "Area is $\\pi r^2$ here.\r\n$$\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0$$\r\nשטח המעגל הוא $\\pi r^2$ בדיוק.";

    [Fact]
    public void RealInput_CopiesFormulasAsSource_AndPastesThemIntoNotesAsFormulas()
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var saved = SavedClipboardText();
            var answer = new ChatMarkdownView { Markdown = Answer, Margin = new Thickness(12) };
            var block = new TextNoteBlock { Text = "" };
            var note = new NoteDocument { Title = "Paste target", HasManualTitle = true, Blocks = new ObservableCollection<NoteBlock>([block]) };
            var notes = new NotesToolViewModel(new MemoryStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.FromHours(1));
            notes.InitializeAsync().GetAwaiter().GetResult();
            var notesView = new NotesToolView { DataContext = notes };
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition());
            layout.Children.Add(answer);
            Grid.SetRow(notesView, 1);
            layout.Children.Add(notesView);
            layout.SetResourceReference(Panel.BackgroundProperty, "FloatingToolsBrushSurfaceBase");
            var window = new Window { Content = layout, Width = 520, Height = 620, Left = 120, Top = 80,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(500);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");

                // 1. Ctrl+A, Ctrl+C in the answer.
                Clear();
                run.ClickAt(answer, answer.Document.ContentStart.GetPositionAtOffset(3)!);
                run.Chord(Key.Control, Key.A);
                run.Chord(Key.Control, Key.C);
                run.Check("1. Ctrl+C copies prose and every formula's source in reading order", Clipboard() == Expected, Clipboard());

                // 2. The context menu's Copy, with the same selection.
                Clear();
                run.ClickElement(answer, right: true);
                var copy = answer.ContextMenu!.Items.OfType<MenuItem>().First(item => Equals(item.Header, "Copy"));
                run.Check("2. the context menu offers Copy for a selection holding only formulas and prose", copy.IsEnabled, copy.IsEnabled);
                run.ClickElement(copy);
                run.Check("2b. its Copy gives the same text", Clipboard() == Expected, Clipboard());

                // 3. A mouse selection across the inline formula of the first paragraph.
                Clear();
                var first = (Paragraph)answer.Document.Blocks.FirstBlock;
                // A press inside an existing selection would drag that text: click it away first.
                run.ClickAt(answer, ((Paragraph)answer.Document.Blocks.LastBlock).ContentEnd);
                run.Check("3. a click clears the selection", answer.Selection.IsEmpty, answer.Selection.Text);
                run.Drag(answer, first.ContentStart, first.ContentEnd);
                run.Check("3a. the drag selects the first paragraph", answer.SelectedText == "Area is $\\pi r^2$ here.", answer.SelectedText);
                run.Chord(Key.Control, Key.C);
                run.Check("3b. a mouse selection across a formula copies it as $…$", Clipboard() == "Area is $\\pi r^2$ here.", Clipboard());

                // 4. Ctrl+V into a note: the formulas are Notes formulas, the prose is text.
                run.ClickAt(answer, ((Paragraph)answer.Document.Blocks.LastBlock).ContentEnd);
                run.Chord(Key.Control, Key.A);
                run.Chord(Key.Control, Key.C);
                var editor = Descendants(notesView).OfType<NoteRichTextEditor>().First();
                run.ClickAt(editor, editor.Document.ContentEnd);
                run.Chord(Key.Control, Key.V);
                run.Pump(300);
                var formulas = editor.FormulaElements.Select(formula => formula.Latex).ToList();
                run.Check("4. pasted into Notes, the three formulas are formulas",
                    formulas.SequenceEqual(["\\pi r^2", "\\int \\frac{1}{x}\\,dx = \\ln|x| + C,\\ x \\neq 0", "\\pi r^2"]),
                    string.Join(" | ", formulas));
                run.Check("4b. and the prose arrived as text", block.Text.Contains("here.", StringComparison.Ordinal) && block.Text.Contains("בדיוק.", StringComparison.Ordinal),
                    block.Text);
            }
            finally
            {
                window.Close();
                RestoreClipboardText(saved);
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(60));
    }

    private static string? Clipboard()
    {
        try { return NoteRichTextEditorTests.Retry(System.Windows.Clipboard.GetText); }
        catch (COMException) { return null; }
    }

    private static void Clear()
    {
        try { NoteRichTextEditorTests.Retry(() => System.Windows.Clipboard.SetText("(nothing copied)")); }
        catch (COMException) { }
    }

    private static string? SavedClipboardText()
    {
        try { return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null; }
        catch (COMException) { return null; }
    }

    private static void RestoreClipboardText(string? text)
    {
        if (text is null) return;
        try { NoteRichTextEditorTests.Retry(() => System.Windows.Clipboard.SetText(text)); }
        catch (COMException) { }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);

        public Task SaveAsync(NotesStorageState saved, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
