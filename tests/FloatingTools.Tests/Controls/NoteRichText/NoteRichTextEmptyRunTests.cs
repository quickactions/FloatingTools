using System.Windows.Documents;
using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Deleting the last characters of a note can leave an empty Run in the document. Mapping
/// it used to throw from TextChanged and close the app on the first Backspace in a new note.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextEmptyRunTests
{
    private static void With(string text, Action<RichEditorHost> test) =>
        WpfTestApplication.Run(() =>
        {
            using var host = new RichEditorHost(text);
            host.Editor.CaretIndex = text.Length;
            test(host);
        });

    [Theory]
    [InlineData("a", 1)]
    [InlineData("ab", 2)]
    [InlineData("a b", 3)]
    [InlineData("שלום", 4)]
    [InlineData("שלום עולם", 9)]
    public void TypingThenBackspacingEverything_LeavesAnEmptyNoteThatKeepsWorking(string typed, int backspaces) => With("", host =>
    {
        host.Type(typed);
        for (var index = 0; index < backspaces; index++) host.Key(Key.Back);

        Assert.Equal("", host.Block.Text);
        host.Type("x");
        Assert.Equal("x", host.Block.Text);
        Assert.Equal(1, host.Editor.CaretIndex);
    });

    [Fact]
    public void DeletingForwardToEmpty_KeepsWorking() => With("", host =>
    {
        host.Type("ab");
        host.Editor.CaretIndex = 0;
        host.Key(Key.Delete);
        host.Key(Key.Delete);

        Assert.Equal("", host.Block.Text);
        host.Type("c");
        Assert.Equal("c", host.Block.Text);
    });

    [Fact]
    public void SelectAllAndBackspace_ThenUndoAndRedo() => With("", host =>
    {
        host.Type("one two");
        host.Execute(ApplicationCommands.SelectAll);
        host.Key(Key.Back);
        Assert.Equal("", host.Block.Text);

        host.Execute(ApplicationCommands.Undo);
        Assert.Equal("one two", host.Block.Text);
        host.Execute(ApplicationCommands.Redo);
        Assert.Equal("", host.Block.Text);
        host.Type("z");
        Assert.Equal("z", host.Block.Text);
    });

    [Fact]
    public void BackspacingTheTextAfterAFormula_KeepsTheFormula() => With("", host =>
    {
        host.Type("אןבוחרקיי ab");
        host.Key(Key.Back);
        host.Key(Key.Back);
        host.Key(Key.Back);

        Assert.Single(host.Formulas);
        Assert.Equal<InlineMathSpan>(
            [new InlineFormulaSpan(@"\binom{n}{k}", new InlineMathInput(@"\binom{n}{k}", "אןבוחרקיי"))],
            InlineMathText.Parse(host.Block.Text, host.Block.MathInputs, host.Block.MathEscapes));
        host.Type("!");
        Assert.EndsWith("!", host.Block.Text);
    });

    [Fact]
    public void AnEmptyRunBeforeAFormula_MapsToTheFormulasStart() => With("", host =>
    {
        host.Type("אןבוחרקיי ");
        var paragraph = (Paragraph)host.Editor.Document.Blocks.FirstBlock;
        paragraph.Inlines.InsertBefore(paragraph.Inlines.FirstInline, new Run(""));
        host.Drain();

        host.Editor.CaretPosition = host.Editor.Document.ContentStart;
        host.Type("y");
        Assert.StartsWith("y", host.Block.Text);
        Assert.Single(host.Formulas);
    });
}
