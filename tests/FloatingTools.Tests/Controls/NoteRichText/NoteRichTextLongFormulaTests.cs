using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>Typing long space-less formulas into a note, and Backspace right after a conversion restoring the typing.</summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteRichTextLongFormulaTests
{
    private const string Course = "הסתברותשלאיקסשווהלאישווהלטורK=0עדאןשלאןבוחרקייכפול1חלקיאןבריבוע";
    private const string CourseLatex = @"P\left(X = i\right) = \sum_{K = 0}^{n} \binom{n}{k} \cdot \frac{1}{n^{2}}";

    private static void With(string text, Action<RichEditorHost> test) =>
        WpfTestApplication.Run(() =>
        {
            using var host = new RichEditorHost(text);
            host.Editor.CaretIndex = text.Length;
            test(host);
        });

    private static IReadOnlyList<InlineMathSpan> Saved(RichEditorHost host) =>
        InlineMathText.Parse(host.Block.Text, host.Block.MathInputs, host.Block.MathEscapes);

    [Theory]
    [InlineData(Course, CourseLatex)]
    [InlineData("שונותאיקסשווהתוחלתאיקסבריבועמינוסתוחלתאיקסכולובריבוע",
        @"\mathrm{Var}\left(X\right) = E\left[X^{2}\right] - \left(E\left[X\right]\right)^{2}")]
    [InlineData("איקסמתפלגנורמליעםתוחלתמיוושונותסיגמהבריבוע", @"X \sim N\left(\mu, \sigma^{2}\right)")]
    [InlineData("אינטגרלמאפסעדאינסוףשלאיבחזקתמינוסאיקסדאיקס", @"\int_{0}^{\infty} e^{-x} \, dx")]
    public void ALongFormula_ConvertsOnSpaceAsOneFormula(string typed, string latex) => With("", host =>
    {
        host.TypeFast(typed);
        host.Type(" ");

        var formula = Assert.Single(host.Formulas);
        Assert.Equal(latex, formula.Latex);
        Assert.Equal<InlineMathSpan>([new InlineFormulaSpan(latex, new InlineMathInput(latex, typed)), new InlineTextSpan(" ")], Saved(host));
    });

    [Fact]
    public void TheArticleBeforeAFormula_StaysText() => With("", host =>
    {
        host.Type("ראינו שה" + "הסתברותשלאיקסשווהקיי ");

        Assert.Equal<InlineMathSpan>(
        [
            new InlineTextSpan("ראינו שה"),
            new InlineFormulaSpan(@"P\left(X = k\right)", new InlineMathInput(@"P\left(X = k\right)", "הסתברותשלאיקסשווהקיי")),
            new InlineTextSpan(" "),
        ], Saved(host));
    });

    [Fact]
    public void BackspaceRightAfterAConversion_RestoresTheTypedText() => With("", host =>
    {
        host.Type("ראו אןבוחרקיי ");
        Assert.Single(host.Formulas);

        host.Key(Key.Back);

        Assert.Empty(host.Formulas);
        Assert.Equal("ראו אןבוחרקיי ", host.Block.Text);
        Assert.Equal(host.Block.Text.Length, host.Editor.CaretIndex); // the caret stays after the space

        host.Key(Key.Back); // the next Backspace is an ordinary one
        Assert.Equal("ראו אןבוחרקיי", host.Block.Text);
        host.Type(" ");     // and the word the user turned back is not converted again
        Assert.Empty(host.Formulas);
        Assert.Equal("ראו אןבוחרקיי ", host.Block.Text);
    });

    [Fact]
    public void BackspaceAfterTypingOn_IsAnOrdinaryBackspace() => With("", host =>
    {
        host.Type("אןבוחרקיי ו");
        Assert.Single(host.Formulas);

        host.Key(Key.Back);

        Assert.Single(host.Formulas); // only the "ו" is gone
        Assert.EndsWith(" ", host.Block.Text);
        host.Key(Key.Back);
        Assert.Single(host.Formulas); // and then the space: the conversion is no longer revertible
    });

    [Fact]
    public void CtrlZ_StillUndoesAConversion() => With("", host =>
    {
        host.Type("סכוםk=1עדאןשלקיי ");
        Assert.Single(host.Formulas);

        host.Execute(ApplicationCommands.Undo);

        Assert.Empty(host.Formulas);
        Assert.Equal("סכוםk=1עדאןשלקיי ", host.Block.Text);
    });

    [Theory]
    [InlineData("שלום ")]
    [InlineData("קיים ")]
    [InlineData("השווה ")]
    [InlineData("בערך ")]
    [InlineData("תוחלת ")]
    [InlineData("נורמלי ")]
    public void OrdinaryWords_StayText(string typed) => With("", host =>
    {
        host.Type(typed);

        Assert.Empty(host.Formulas);
        Assert.Equal(typed, host.Block.Text);
    });
}
