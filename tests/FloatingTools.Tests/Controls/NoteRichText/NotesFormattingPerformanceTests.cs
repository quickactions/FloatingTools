using System.Diagnostics;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N5 budgets: formatting must not make unformatted notes slower, and formatted notes must not
/// cost per keystroke in proportion to their marks. Each case is measured in the real Notes
/// view (layout included) against the same text without formatting.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesFormattingPerformanceTests(ITestOutputHelper output)
{
    private static string Words(int paragraphs, bool formulas) => string.Join("\n", Enumerable.Range(0, paragraphs).Select(index =>
        $"Line {index} with several words that wrap" + (formulas && index % 2 == 0 ? $" $x_{{{index}}}$ and $\\frac{{{index}}}{{2}}$" : "") + " here end."));

    // A mark on every other word: hundreds of ranges, alternating kinds.
    private static NoteTextMark[] ManyMarks(TextUnits units)
    {
        var marks = new List<NoteTextMark>();
        var start = -1;
        var word = 0;
        for (var unit = 0; unit <= units.Length; unit++)
        {
            var boundary = unit == units.Length || char.IsWhiteSpace(units.Text[unit]) || units.IsFormula(unit);
            if (!boundary) { if (start < 0) start = unit; continue; }
            if (start < 0) continue;
            if (word++ % 2 == 0)
                marks.Add((word / 2 % 3) switch
                {
                    0 => NoteTextMark.Bold(start, unit - start),
                    1 => NoteTextMark.Italic(start, unit - start),
                    _ => NoteTextMark.FontSize(start, unit - start, 14)
                });
            start = -1;
        }

        return [.. marks];
    }

    private (long Open, double Key, int Rebuilds, int Marks) Measure(string text, bool formatted, Func<RichEditorHostPosition, int> caret, string typed = "abcdefghij")
    {
        var result = (0L, 0.0, 0, 0);
        WpfTestApplication.Run(() =>
        {
            var block = new TextNoteBlock { Text = text };
            if (formatted)
                block.Formatting = NoteTextFormatting.From(TextFormatting.Create(ManyMarks(TextUnits.FromBlock(block)), [], TextUnits.FromBlock(block)), text, false);
            var open = Stopwatch.StartNew();
            using var f = new NotesRichEditorViewTests.Fixture([block], rich: null, 560);
            open.Stop();
            var editor = (NoteRichTextEditor)f.TextEditors().Single();
            f.FocusEditor(editor);
            editor.CaretIndex = caret(new RichEditorHostPosition(editor));
            f.Type(editor, "w"); // JIT warm-up
            var rebuilds = editor.FormattingRebuilds;
            var typing = Stopwatch.StartNew();
            f.Type(editor, typed);
            typing.Stop();
            result = (open.ElapsedMilliseconds, typing.Elapsed.TotalMilliseconds / typed.Length, editor.FormattingRebuilds - rebuilds, editor.Formatting.Marks.Count);
        });
        return result;
    }

    internal sealed record RichEditorHostPosition(NoteRichTextEditor Editor)
    {
        public int Middle => Editor.Text.Length / 2;
    }

    [Fact]
    public void FormattingCostsNothingUnformatted_AndStaysWithinBudgetWithManyMarks()
    {
        var shortNote = "A normal short note with a few words.";
        var longNote = Words(120, formulas: false);
        var withFormulas = Words(100, formulas: true);

        var a = Measure(shortNote, formatted: false, position => position.Middle);
        var b = Measure(longNote, formatted: false, position => position.Middle);
        var c = Measure(longNote, formatted: true, position => position.Middle);
        var dPlain = Measure(withFormulas, formatted: false, position => position.Middle);
        var d = Measure(withFormulas, formatted: true, position => position.Middle);
        // E: typing inside a formatted word; F: typing at many span boundaries (the end of a bold word).
        var e = Measure(longNote, formatted: true, position => position.Editor.Text.IndexOf("several", StringComparison.Ordinal) + 3);
        var f = Measure(longNote, formatted: true, position => position.Editor.Text.IndexOf("Line 60", StringComparison.Ordinal) + 4, typed: " ab cd ef");

        void Line(string name, (long Open, double Key, int Rebuilds, int Marks) measured) =>
            output.WriteLine($"{name}: open {measured.Open} ms, {measured.Key:0.0} ms/key, {measured.Rebuilds} paragraph rebuilds, {measured.Marks} marks");
        Line("A short, no formatting", a);
        Line("B long, no formatting", b);
        Line("C long, many marks", c);
        Line("D formulas, no formatting", dPlain);
        Line("D formulas + many marks", d);
        Line("E typing inside a formatted word", e);
        Line("F typing at span boundaries", f);

        Assert.Equal(0, a.Marks + b.Marks + dPlain.Marks);
        Assert.Equal(0, e.Rebuilds);                    // typing inside a run never rebuilds
        Assert.InRange(f.Rebuilds, 0, 9);               // at most one per typed character at a boundary
        // A busy machine slows every case alike: budgets also scale with the unformatted cost.
        Assert.InRange(c.Key, 0, Math.Max(60, b.Key * 3));
        Assert.InRange(d.Key, 0, Math.Max(80, dPlain.Key * 3));
        Assert.InRange(e.Key, 0, Math.Max(60, b.Key * 3));
        Assert.InRange(f.Key, 0, Math.Max(80, b.Key * 4));
        Assert.InRange(c.Open, 0, Math.Max(3000, b.Open * 4));
    }
}
