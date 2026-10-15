using System.Diagnostics;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.Tests.Notes.Formatting;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N7 budgets: a changed default re-renders the open note quickly (no formatting range is
/// touched, no note is written), and typing with unchanged defaults costs what it did.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesDefaultFormattingPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void ChangingADefault_ReRendersALongFormattedNoteQuickly_TypingCostsTheSame() => WpfTestApplication.Run(() =>
    {
        using var scope = new NotesDefaultsScope("Segoe UI", 11.25);
        var text = string.Join("\n", Enumerable.Range(0, 120).Select(index => $"Line {index} with several words that wrap here end."));
        var units = TextUnits.FromProse(text);
        var marks = Enumerable.Range(0, units.Length / 9).Select(index => index % 2 == 0
            ? NoteTextMark.Bold(index * 9, 4)
            : NoteTextMark.FontFamily(index * 9, 4, "Courier New")).ToArray();
        var block = NoteRichTextFormattingTests.Formatted(text, marks);
        using var f = new NotesRichEditorViewTests.Fixture([block], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        editor.CaretIndex = text.IndexOf("Line 60 ", StringComparison.Ordinal);
        f.Type(editor, "w"); // warm-up

        double PerKey()
        {
            var watch = Stopwatch.StartNew();
            f.Type(editor, "abcdefghij");
            return watch.Elapsed.TotalMilliseconds / 10;
        }

        var typingBefore = PerKey();
        var formatting = block.Formatting;
        var marksBefore = editor.Formatting.Marks;

        var font = Stopwatch.StartNew();
        scope.Set("Georgia", 11.25);
        f.Drain();
        font.Stop();
        var size = Stopwatch.StartNew();
        scope.Set("Georgia", 14);
        f.Drain();
        size.Stop();
        var alignment = Stopwatch.StartNew();
        scope.Set("Georgia", 14, NoteParagraphAlignment.Center);
        f.Drain();
        alignment.Stop();

        Assert.Same(formatting, block.Formatting);               // nothing written
        Assert.Same(marksBefore, editor.Formatting.Marks);       // no range touched
        scope.Set("Segoe UI", 11.25);
        f.Drain();
        var typingAfter = PerKey();

        output.WriteLine($"{marks.Length} marks, {units.Length} characters");
        output.WriteLine($"default font change: {font.ElapsedMilliseconds} ms; size: {size.ElapsedMilliseconds} ms; alignment: {alignment.ElapsedMilliseconds} ms");
        output.WriteLine($"typing: {typingBefore:0.0} ms/key before, {typingAfter:0.0} ms/key after");
        Assert.InRange(font.ElapsedMilliseconds, 0, 2000);
        Assert.InRange(size.ElapsedMilliseconds, 0, 2000);
        Assert.InRange(alignment.ElapsedMilliseconds, 0, 2000);
        Assert.InRange(typingAfter, 0, Math.Max(60, typingBefore * 2));
    });
}
