using System.Diagnostics;
using System.Windows.Documents;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// N6 budgets: the toolbar costs nothing while the caret only moves, keyboard selection and
/// scrolling with the toolbar shown stay cheap in a long note with many formatting ranges,
/// and a selection change never rebuilds the document.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteFormattingToolbarPerformanceTests(ITestOutputHelper output)
{
    private static TextNoteBlock LongFormatted()
    {
        var text = string.Join("\n", Enumerable.Range(0, 120).Select(index => $"Line {index} with several words that wrap here end."));
        var block = new TextNoteBlock { Text = text };
        var units = TextUnits.FromBlock(block);
        var marks = new List<NoteTextMark>();
        for (var start = 0; start + 4 < units.Length; start += 9)
            marks.Add((start / 9 % 3) switch
            {
                0 => NoteTextMark.Bold(start, 4),
                1 => NoteTextMark.Italic(start, 4),
                _ => NoteTextMark.FontSize(start, 4, 14),
            });
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create(marks, [], units), text, false);
        return block;
    }

    [Fact]
    public void KeyboardSelectionAndScrolling_WithTheToolbar_StayWithinBudget() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([LongFormatted()], rich: null, 460);
        var editor = f.Editor(f.First);
        f.FocusEditor(editor);
        var toolbar = editor.FormattingToolbar;
        var middle = editor.Text.IndexOf("Line 60 ", StringComparison.Ordinal);

        // Caret moves with no selection: the toolbar does no work at all.
        editor.CaretIndex = middle;
        f.Drain();
        var rebuilds = editor.FormattingRebuilds;
        var moves = Stopwatch.StartNew();
        for (var step = 0; step < 20; step++)
        {
            EditingCommands.MoveRightByCharacter.Execute(null, editor);
            f.Drain();
        }

        moves.Stop();
        Assert.False(toolbar.HasSession);

        // Shift+Right, one character at a time: the toolbar appears and follows each step.
        editor.CaretIndex = middle;
        f.Drain();
        var selecting = Stopwatch.StartNew();
        for (var step = 0; step < 20; step++)
        {
            EditingCommands.SelectRightByCharacter.Execute(null, editor);
            f.Drain();
        }

        selecting.Stop();
        Assert.True(toolbar.IsShown, $"after Shift+Right: selection {editor.SelectionStart},{editor.SelectionLength}, focus {editor.IsKeyboardFocusWithin}, session {toolbar.HasSession}");
        Assert.Equal(rebuilds, editor.FormattingRebuilds); // a selection never rebuilds the document

        // The toolbar's own share of a selection change: reading the selection's formatting and placing itself.
        var refresh = Stopwatch.StartNew();
        for (var step = 0; step < 20; step++) toolbar.Refresh();
        refresh.Stop();

        // Scrolling with the toolbar shown: it moves with its selection at every step.
        f.Scroll.ScrollToVerticalOffset(NoteFormattingToolbarTests.FirstLineOffset(f, editor) - f.Scroll.ViewportHeight / 2);
        f.Drain();
        var scrolling = Stopwatch.StartNew();
        for (var step = 0; step < 20; step++)
        {
            f.Scroll.ScrollToVerticalOffset(f.Scroll.VerticalOffset + 3);
            f.Drain();
        }

        scrolling.Stop();
        Assert.True(toolbar.IsShown, $"after scrolling: {toolbar.StripBounds}, offset {f.Scroll.VerticalOffset}, focus {editor.IsKeyboardFocusWithin}, session {toolbar.HasSession}");

        // The same scrolling without a toolbar.
        editor.CaretIndex = middle;
        f.Drain();
        var plainScrolling = Stopwatch.StartNew();
        for (var step = 0; step < 20; step++)
        {
            f.Scroll.ScrollToVerticalOffset(f.Scroll.VerticalOffset - 3);
            f.Drain();
        }

        plainScrolling.Stop();

        // Opening the font list: the installed fonts are read once per session.
        editor.Select(middle, 6);
        f.Drain();
        var fontList = Stopwatch.StartNew();
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        fontList.Stop();
        var fontListAgain = Stopwatch.StartNew();
        toolbar.CloseFlyout(refocus: true);
        toolbar.Open(NoteFormattingToolbar.ToolbarFlyout.Font);
        f.Drain();
        fontListAgain.Stop();

        double Per(Stopwatch watch) => watch.Elapsed.TotalMilliseconds / 20;
        output.WriteLine($"{editor.Formatting.Marks.Count} marks");
        output.WriteLine($"caret move (no selection): {Per(moves):0.0} ms/step");
        output.WriteLine($"Shift+Right with the toolbar: {Per(selecting):0.0} ms/step (the toolbar's own update: {Per(refresh):0.00} ms)");
        output.WriteLine($"scroll step with the toolbar: {Per(scrolling):0.0} ms; without: {Per(plainScrolling):0.0} ms");
        output.WriteLine($"font list: first open {fontList.ElapsedMilliseconds} ms, again {fontListAgain.ElapsedMilliseconds} ms ({NoteFontCatalog.InstalledFamilies.Count} fonts)");

        // A busy machine slows every case alike: the budgets also scale with the toolbar-free cost.
        Assert.InRange(Per(selecting), 0, Math.Max(40, Per(moves) * 4));
        Assert.InRange(Per(refresh), 0, Math.Max(8, Per(moves)));
        Assert.InRange(Per(scrolling), 0, Math.Max(40, Per(plainScrolling) * 4));
        Assert.InRange(fontListAgain.ElapsedMilliseconds, 0, 400);
    });
}
