using System.Windows;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// A press beside a line (past its visual end, or before its start, in the paragraph's
/// direction) means that edge of the line in reading order. A right-to-left Hebrew line that
/// ends with a number or English words has that run's FIRST character at its visual end, so
/// WPF's own hit-test put the caret before the run and typing went into the sentence.
/// </summary>
public sealed class NoteRichTextLineEdgeTests
{
    // (text, the offset a press past the visual end means, the offset a press before the start means)
    public static TheoryData<string, int, int> Lines() => new()
    {
        { "שלום עולם 123", 13, 0 },                 // Hebrew ending in a number
        { "שלום עולם hello", 15, 0 },              // ... in an English word
        { "שלום hello world", 16, 0 },             // ... in several English words
        { "שלום עולם 3.14", 14, 0 },               // ... in a decimal number
        { "שלום עולם (123).", 16, 0 },             // mixed-direction punctuation at the end
        { "123 שלום עולם", 13, 0 },                 // a number at the start of a Hebrew line
        { "Hello world שלום", 16, 0 },              // English ending in Hebrew (the mirror case)
        { "שלום עולם", 9, 0 },                      // one direction: nothing to correct
    };

    [Theory]
    [MemberData(nameof(Lines))]
    public void APressBesideTheLine_MeansItsEdgeInReadingOrder(string text, int end, int start) => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        var line = Extent(editor, 0, text.Length);
        Assert.Equal(end, Effective(editor, new Point(Math.Min(line.End + 25, editor.ActualWidth - 6), line.Y)));
        Assert.Equal(end, Effective(editor, new Point(line.End + 0.5, line.Y))); // right at the edge
        Assert.Equal(start, Effective(editor, new Point(Math.Max(line.Start - 12, 2), line.Y)));
    });

    [Fact]
    public void APressOnTheText_IsWpfsOwn() => WpfTestApplication.Run(() =>
    {
        // The middle of "123" is a position inside the number, as before: only presses beside the text change.
        const string text = "שלום עולם 123";
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        var two = editor.GetRectFromCharacterIndex(11, false);
        var point = new Point(two.X + (editor.GetRectFromCharacterIndex(11, true).X - two.X) / 2, two.Y + two.Height / 2);
        Assert.Null(editor.LineEdgeAt(point));
        var line = Extent(editor, 0, text.Length);
        Assert.Null(editor.LineEdgeAt(new Point((line.Start + line.End) / 2, line.Y)));
    });

    [Theory]
    [InlineData("שלום עולם 123", " עוד", "שלום עולם 123 עוד")]
    [InlineData("שלום עולם hello", " ועוד", "שלום עולם hello ועוד")]
    [InlineData("Hello world שלום", "!", "Hello world שלום!")]
    public void TypingAfterAPressPastTheEnd_ContinuesTheSentence(string text, string typed, string expected) => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.CaretIndex = 0;
        PressPastTheEnd(editor, 0, text.Length);
        Assert.Equal(text.Length, editor.CaretIndex);
        f.Type(editor, typed);
        Assert.Equal(expected, f.First.Text);
        Assert.Equal(expected, editor.Text);
    });

    [Fact]
    public void BackspaceDeleteUndoAndRedo_AfterAPressPastTheEnd() => WpfTestApplication.Run(() =>
    {
        const string text = "שלום עולם 123";
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        PressPastTheEnd(editor, 0, text.Length);
        f.Key(editor, Key.Delete); // nothing after the end
        Assert.Equal(text, f.First.Text);
        f.Key(editor, Key.Back); // the last digit, not the space before the number
        Assert.Equal("שלום עולם 12", f.First.Text);
        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
        Assert.Equal(text, f.First.Text);
        PressPastTheEnd(editor, 0, text.Length);
        f.Type(editor, " סוף");
        Assert.Equal("שלום עולם 123 סוף", f.First.Text);
        ApplicationCommands.Undo.Execute(null, editor);
        f.Drain();
        Assert.Equal(text, f.First.Text);
        ApplicationCommands.Redo.Execute(null, editor);
        f.Drain();
        Assert.Equal("שלום עולם 123 סוף", f.First.Text);
    });

    [Fact]
    public void AShiftPressPastTheEnd_SelectsToTheLogicalEnd() => WpfTestApplication.Run(() =>
    {
        const string text = "שלום עולם 123";
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.CaretIndex = 5;
        var line = Extent(editor, 0, text.Length);
        Assert.True(editor.HandleLineEdgePress(new Point(line.End + 20, line.Y), 1, ModifierKeys.Shift));
        Assert.Equal((5, 8), (editor.SelectionStart, editor.SelectionLength)); // "עולם 123", the number whole
        editor.EndFormulaDrag();
    });

    [Fact]
    public void WrappedLines_EachLineHasItsOwnEnd() => WpfTestApplication.Run(() =>
    {
        // A Hebrew paragraph whose first visual line ends inside a run of English words.
        const string text = "שלום abc def ghi jkl mno pqr stu vwx abc def ghi jkl mno pqr stu vwx abc def";
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 260);
        var editor = f.Editor(f.First);
        var second = Enumerable.Range(1, text.Length - 1).First(index => editor.GetLineStartIndex(index) > 0);
        second = editor.GetLineStartIndex(second);
        Assert.True(second is > 5 and < 60, $"the paragraph wraps after the first line ({second})");
        var line = Extent(editor, 0, second);
        Assert.Equal(second, Effective(editor, new Point(Math.Min(line.End + 15, editor.ActualWidth - 6), line.Y)));

        f.FocusEditor(editor);
        Assert.True(editor.HandleLineEdgePress(new Point(Math.Min(line.End + 15, editor.ActualWidth - 6), line.Y), 1, ModifierKeys.None));
        editor.EndFormulaDrag();
        f.Type(editor, "Z");
        Assert.Equal(text.Insert(second, "Z"), f.First.Text);
    });

    [Theory]
    [InlineData("שלום $x^2$")]
    [InlineData("שלום $x^2$ abc")]
    [InlineData("שלום abc $x^2$")]
    public void LinesEndingWithFormulas_EndAfterTheirLastContent(string text) => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        Assert.Equal(text, editor.Text);
        var line = Extent(editor, 0, text.Length);
        Assert.Equal(text.Length, Effective(editor, new Point(Math.Min(line.End + 25, editor.ActualWidth - 6), line.Y)));
        f.FocusEditor(editor);
        PressPastTheEnd(editor, 0, text.Length);
        f.Type(editor, " סוף");
        Assert.Equal(text + " סוף", f.First.Text);
    });

    [Fact]
    public void SavedCopiedAndExportedText_KeepsReadingOrder() => WpfTestApplication.Run(() =>
    {
        const string text = "שלום עולם 123";
        using var f = new NotesRichEditorViewTests.Fixture([new TextNoteBlock { Text = text }], rich: null, 420);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        PressPastTheEnd(editor, 0, text.Length);
        f.Type(editor, " סוף");
        editor.SelectAll();
        var copied = editor.CreateDataObject(editor.SelectionSpans(), null);
        Assert.Equal("שלום עולם 123 סוף", copied.GetData(DataFormats.UnicodeText)); // what a copy takes
        Assert.Equal("שלום עולם 123 סוף", f.First.Text); // what is saved and exported
    });

    private static void PressPastTheEnd(NoteRichTextEditor editor, int from, int to)
    {
        var line = Extent(editor, from, to);
        var point = new Point(Math.Min(line.End + 25, editor.ActualWidth - 6), line.Y);
        if (!editor.HandleLineEdgePress(point, 1, ModifierKeys.None))
        {
            // Already WPF's own answer (a line whose end is its last character): place it as WPF would.
            editor.CaretIndex = editor.GetCharacterIndexFromPoint(point, true);
        }

        editor.EndFormulaDrag();
    }

    // Where a press lands: the line edge beside the text, else WPF's own hit-test.
    private static int Effective(NoteRichTextEditor editor, Point point) =>
        editor.LineEdgeAt(point) is { } edge ? editor.OffsetOf(edge) : editor.GetCharacterIndexFromPoint(point, true);

    // The outermost glyph edges of the characters [from, to] in editor coordinates (paragraph direction: larger x is the end).
    internal static (double Start, double End, double Y) Extent(NoteRichTextEditor editor, int from, int to)
    {
        double start = double.PositiveInfinity, end = double.NegativeInfinity;
        var first = editor.GetRectFromCharacterIndex(from, false);
        for (var index = from; index <= to; index++)
        {
            foreach (var rect in index < to
                ? new[] { editor.GetRectFromCharacterIndex(index, false), editor.GetRectFromCharacterIndex(index, true) }
                : [editor.GetRectFromCharacterIndex(index, false)])
            {
                if (Math.Abs(rect.Y - first.Y) > first.Height / 2) continue; // another line
                start = Math.Min(start, rect.X);
                end = Math.Max(end, rect.X);
            }
        }

        return (start, end, first.Y + first.Height / 2);
    }
}
