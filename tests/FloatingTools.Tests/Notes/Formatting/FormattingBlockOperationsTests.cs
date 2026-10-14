using System.Collections.ObjectModel;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using static FloatingTools.Tests.Notes.Formatting.TextFormattingModelTests;

namespace FloatingTools.Tests.Notes.Formatting;

/// <summary>N5: formatting through the structural operations that split, join and restore text blocks.</summary>
public sealed class FormattingBlockOperationsTests
{
    private static TextNoteBlock Formatted(string text, NoteTextMark[] marks, NoteParagraphFormat[]? paragraphs = null)
    {
        var block = new TextNoteBlock { Text = text };
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create(marks, paragraphs ?? [], TextUnits.FromBlock(block)), text, false);
        return block;
    }

    private static (NoteDocument Note, ActiveNoteEditor Editor) Open(params NoteBlock[] blocks)
    {
        var note = new NoteDocument { Id = Guid.NewGuid(), Title = "N5", Blocks = new ObservableCollection<NoteBlock>(blocks) };
        var editor = new ActiveNoteEditor(TimeSpan.FromHours(1));
        editor.Subscribe(note);
        return (note, editor);
    }

    private static ImageBlockData Image => new("asset.png", "C:\\missing\\asset.png", 10, 10);

    private static string Of(TextNoteBlock block) => Describe(TextBlockFormatting.Resolve(block));

    [Fact]
    public void CapturingIntoText_SplitsTheFormatting_AndDeletingTheImageJoinsItBack()
    {
        var text = Formatted("Hello brave world", [NoteTextMark.Bold(6, 5), NoteTextMark.Link(12, 5, "https://a.example/")]);
        var (note, editor) = Open(text);

        var inserted = editor.InsertImageIntoText(note, text, selectionStart: 8, selectionLength: 0, Image, 300, 50)!;

        var parts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(["Hello br", "ave world"], parts.Select(part => part.Text));
        Assert.Equal("bold[6,8)", Of(parts[0]));
        Assert.Equal("bold[0,3) link[4,9)https://a.example/", Of(parts[1]));

        editor.DeleteImage(note, inserted.ImageBlock, 50);
        var joined = Assert.Single(note.Blocks.OfType<TextNoteBlock>());
        Assert.Equal("Hello brave world", joined.Text);
        Assert.Equal("bold[6,11) link[12,17)https://a.example/", Of(joined));
    }

    [Fact]
    public void SplittingAtALineBreak_TheNextParagraphTakesItsAlignmentAlong()
    {
        var text = Formatted("first\r\nsecond", [NoteTextMark.Italic(7, 6)], [new NoteParagraphFormat { Index = 1, Align = "center" }]);
        var (note, editor) = Open(text);

        editor.InsertImageIntoText(note, text, selectionStart: 7, selectionLength: 0, Image, 300, 50);

        var parts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(["first", "second"], parts.Select(part => part.Text));
        Assert.Equal("", Of(parts[0]));
        Assert.Equal("italic[0,6)", Of(parts[1]));
        Assert.Equal(NoteParagraphAlignment.Center, TextBlockFormatting.Resolve(parts[1]).AlignmentOf(0));
    }

    [Fact]
    public void ASplitAroundAFormula_KeepsTheFormulaAndItsFormattingWhole()
    {
        var text = Formatted("a $x^{2}$ b", [NoteTextMark.Bold(0, 5)]);
        var (note, editor) = Open(text);

        editor.InsertImageIntoText(note, text, selectionStart: 9, selectionLength: 0, Image, 300, 50); // after the formula

        var parts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(["a $x^{2}$", " b"], parts.Select(part => part.Text));
        Assert.Equal("bold[0,3)", Of(parts[0]));
        Assert.Equal("bold[0,2)", Of(parts[1]));
    }

    [Fact]
    public void ReplacingASelectionWithAFormulaBlock_DropsOnlyTheSelectedFormatting()
    {
        var text = Formatted("keep REMOVE keep", [NoteTextMark.Bold(0, 16)]);
        var (note, editor) = Open(text);

        editor.InsertFormulaIntoText(note, text, selectionStart: 5, selectionLength: 7, 50);

        var parts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(["keep ", "keep"], parts.Select(part => part.Text));
        Assert.Equal("bold[0,5)", Of(parts[0]));
        Assert.Equal("bold[0,4)", Of(parts[1]));
    }

    [Fact]
    public void StructuralUndoAndRedo_RestoreTheFormattingWithTheText()
    {
        var text = Formatted("Hello world", [NoteTextMark.Bold(0, 5)]);
        var (note, editor) = Open(text);
        editor.InsertImageIntoText(note, text, 5, 0, Image, 300, 50);

        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        var restored = Assert.Single(note.Blocks.OfType<TextNoteBlock>());
        Assert.Equal("Hello world", restored.Text);
        Assert.Equal("bold[0,5)", Of(restored));

        Assert.True(editor.TryRedoDocumentOperation(note, _ => { }));
        Assert.Equal("bold[0,5)", Of(note.Blocks.OfType<TextNoteBlock>().First()));
    }

    [Fact]
    public void AFormattingChange_IsContent_SoAnOlderStructuralSnapshotNoLongerApplies()
    {
        var text = Formatted("Hello world", []);
        var (note, editor) = Open(text, new ImageNoteBlock { AssetFileName = "a.png" });
        editor.DeleteImage(note, note.Blocks.OfType<ImageNoteBlock>().Single(), 50);
        Assert.True(editor.CanUndoDocumentOperation(note));

        var block = note.Blocks.OfType<TextNoteBlock>().Single();
        block.Formatting = NoteTextFormatting.From(
            TextFormatting.Create([NoteTextMark.Bold(0, 5)], [], TextUnits.FromBlock(block)), block.Text, false);

        Assert.False(editor.CanUndoDocumentOperation(note)); // like a text edit since the snapshot
    }

    [Fact]
    public void Clones_CarryTheFormatting()
    {
        var text = Formatted("Clone me", [NoteTextMark.Italic(0, 5)]);
        var clone = (TextNoteBlock)new ActiveNoteEditor().CloneBlock(text);
        Assert.Same(text.Formatting, clone.Formatting);
        Assert.Equal("italic[0,5)", Of(clone));
    }

    [Fact]
    public void JoiningBlocks_WithFormulasAndBothFormatted_ShiftsTheSecondsRanges()
    {
        var first = Formatted("a $x$", [NoteTextMark.Bold(0, 3)]);
        var second = Formatted("$y$ b", [NoteTextMark.Italic(0, 3)]);

        TextBlockFormatting.Join(first, second);

        Assert.Equal(@"a $x$\(y\) b", first.Text); // the joined text keeps both formulas apart
        Assert.Equal("bold[0,3) italic[3,6)", Of(first));
        Assert.Equal(2, InlineMathText.Parse(first.Text, first.MathInputs, first.MathEscapes).OfType<InlineFormulaSpan>().Count());
    }

    [Fact]
    public void Join_IgnoresStaleFormatting_AndKeepsAllTheText()
    {
        var first = Formatted("one", [NoteTextMark.Bold(0, 3)]);
        var second = new TextNoteBlock { Text = "two" };
        second.Formatting = NoteTextFormatting.From(TextFormatting.Create([NoteTextMark.Italic(0, 3)], [], TextUnits.FromProse("xyz")), "xyz", false);

        TextBlockFormatting.Join(first, second);

        Assert.Equal("onetwo", first.Text);
        Assert.Equal("bold[0,3)", Of(first));
    }
}
