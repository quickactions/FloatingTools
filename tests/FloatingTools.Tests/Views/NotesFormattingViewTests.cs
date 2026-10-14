using System.Windows;
using System.Windows.Documents;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.Tests.Controls.NoteRichText;

namespace FloatingTools.Tests.Views;

/// <summary>N5 in the Notes view: the default editor shows formatting; the legacy fallback never shows stale formatting.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesFormattingViewTests
{
    private static TextNoteBlock Formatted(string text, params NoteTextMark[] marks) =>
        NoteRichTextFormattingTests.Formatted(text, marks);

    [Fact]
    public void TheDefaultNotesView_ShowsTheBlocksFormatting() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([Formatted("Bold then plain", NoteTextMark.Bold(0, 4))], rich: null, 380);
        var editor = Assert.IsType<NoteRichTextEditor>(f.TextEditors().Single());
        var bold = editor.Document.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().First();
        Assert.Equal("Bold", bold.Text);
        Assert.Equal(FontWeights.Bold, bold.FontWeight);
    });

    [Fact]
    public void CapturingAnImageIntoFormattedText_KeepsEachPartsFormatting() => WpfTestApplication.Run(() =>
    {
        using var f = new NotesRichEditorViewTests.Fixture([Formatted("Hello brave world", NoteTextMark.Italic(6, 5))], rich: null, 380);
        var editor = Assert.IsType<NoteRichTextEditor>(f.TextEditors().Single());
        f.FocusEditor(editor);
        editor.CaretIndex = 8;

        Assert.NotNull(f.Capture(new NotesImageInsertionTarget.Text(f.First, editor.SelectionStart, editor.SelectionLength)));

        var texts = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(["Hello br", "ave world"], texts.Select(text => text.Text));
        Assert.True(TextBlockFormatting.Resolve(texts[0]).StyleAt(7).Italic);
        Assert.True(TextBlockFormatting.Resolve(texts[1]).StyleAt(1).Italic);
        Assert.False(TextBlockFormatting.Resolve(texts[1]).StyleAt(4).Italic);
        foreach (var rich in f.TextEditors().OfType<NoteRichTextEditor>())
            Assert.Equal(TextBlockFormatting.Resolve((TextNoteBlock)rich.DataContext).Marks, rich.Formatting.Marks);
    });

    [Fact]
    public void TheLegacyFallback_ShowsThePlainText_AndAnEditThereDropsTheFormatting() => WpfTestApplication.Run(() =>
    {
        var block = Formatted("Bold words", NoteTextMark.Bold(0, 4));
        using var f = new NotesRichEditorViewTests.Fixture([block], rich: false, 380);
        var editor = Assert.IsType<NoteDirectionalTextBox>(f.TextEditors().Single());
        Assert.Equal("Bold words", editor.Text);
        Assert.NotNull(block.Formatting); // untouched until the text changes

        f.Window.Activate();
        editor.Focus();
        editor.CaretIndex = editor.Text.Length;
        f.Type(editor, " more");

        Assert.Equal("Bold words more", block.Text);
        Assert.Null(block.Formatting); // never applied later to text it was not made for
    });
}
