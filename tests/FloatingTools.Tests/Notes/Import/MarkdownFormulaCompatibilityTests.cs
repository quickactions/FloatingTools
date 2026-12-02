using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Direction;
using static FloatingTools.Tests.Notes.Import.MarkdownNoteConverterTests;

namespace FloatingTools.Tests.Notes.Import;

/// <summary>
/// N8A: Markdown math that Notes can draw becomes native formulas wherever it is — paragraphs,
/// table cells, Hebrew text, display math on its own line — through the real renderer, its
/// LaTeX kept exactly as written. Prices and malformed math stay text (synthetic fixtures).
/// </summary>
public sealed class MarkdownFormulaCompatibilityTests
{
    private static IReadOnlyList<string> AllFormulas(IReadOnlyList<NoteBlock> blocks) =>
        blocks.SelectMany(block => block switch
        {
            TextNoteBlock text => Formulas(text),
            FormulaNoteBlock formula => [formula.Source],
            TableNoteBlock table => (IReadOnlyList<string>)table.Cells.SelectMany(Formulas).ToList(),
            _ => []
        }).ToList();

    // ------------------------------------------------------------------ each construct, inline

    public static TheoryData<string> Constructs => LatexCompatibilityTests.Constructs;

    [Theory]
    [MemberData(nameof(Constructs))]
    public void EachConstruct_InAParagraph_IsANativeFormula_WithItsLatexAsWritten(string latex)
    {
        var block = SingleText($"Before ${latex}$ after.");

        Assert.Equal("Before ￼ after.", Visible(block));
        Assert.Equal([latex], Formulas(block));
        // The saved text reads back as the same formula (nothing rewritten in the note).
        Assert.Equal([latex], InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes).OfType<InlineFormulaSpan>().Select(span => span.Latex));
    }

    // ------------------------------------------------------------------ tables

    [Fact]
    public void FormulasInTableCells_AreNativeFormulas_LikeInParagraphs()
    {
        var table = Assert.IsType<TableNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import("""
            | # | formula |
            |---|---|
            | 1 | $n!$ |
            | 2 | $\dfrac{n!}{n_1!n_2!}$ |
            | 3 | $\dbinom{n}{r}$ |
            | 4 | $\dfrac{n!}{(n-r)!}=n(n-1)\cdots(n-r+1)$ |
            """)));

        Assert.Equal(["#", "formula", "1", "￼", "2", "￼", "3", "￼", "4", "￼"], table.Cells.Select(Visible));
        Assert.Equal([@"n!", @"\dfrac{n!}{n_1!n_2!}", @"\dbinom{n}{r}", @"\dfrac{n!}{(n-r)!}=n(n-1)\cdots(n-r+1)"], AllFormulas([table]));
    }

    // ------------------------------------------------------------------ Hebrew

    [Fact]
    public void FormulasInHebrewText_AreNativeFormulas_TheTextKeepsItsDirection()
    {
        var block = SingleText(@"מסדרים $n$ עצמים, וחלקם זהים: $\dfrac{n!}{n_1!\,n_2!\cdots n_r!}$, וגם $\dbinom{n}{r}=\dfrac{n!}{r!\,(n-r)!}$.");

        Assert.Equal("מסדרים ￼ עצמים, וחלקם זהים: ￼, וגם ￼.", Visible(block));
        Assert.Equal(3, Formulas(block).Count);
        Assert.Equal(TextDirection.RightToLeft, TextDirectionResolver.Resolve(Visible(block).Replace("￼", "")).Direction);
        Assert.Null(block.Formatting); // no direction or other metadata of its own
    }

    [Fact]
    public void HebrewInsideTextOfAFormula_IsKeptAsWritten()
    {
        var blocks = MarkdownNoteConverterTests.Import(@"$$(A\cup B)^C=A^C\cap B^C\qquad\text{(אף אחד לא קרה)}$$");

        var formula = Assert.IsType<FormulaNoteBlock>(Assert.Single(blocks));
        Assert.Equal(@"(A\cup B)^C=A^C\cap B^C\qquad\text{(אף אחד לא קרה)}", formula.Source); // drawn in visual order, saved in logical
    }

    [Fact]
    public void TheRightToLeftHtmlWrapper_DoesNotHideTheMath()
    {
        var blocks = MarkdownNoteConverterTests.Import("""
            <div dir="rtl" align="right">

            # כותרת

            | מה קורה | נוסחה |
            |---|---|
            | בוחרים $r$ מתוך $n$ | $\dbinom{n}{r}$ |

            $$P(A)=\frac{|A|}{|S|}$$

            </div>
            """);

        Assert.Equal([@"r", @"n", @"\dbinom{n}{r}", @"P(A)=\frac{|A|}{|S|}"], AllFormulas(blocks));
        Assert.All(blocks.OfType<TextNoteBlock>(), text => Assert.DoesNotContain("div", Visible(text)));
        Assert.Equal("כותרת", NoteTitlePolicy.AutomaticTitle(Note(blocks)));
    }

    // ------------------------------------------------------------------ display math

    [Fact]
    public void DisplayMathOnItsOwnLine_IsAFormulaBlock()
    {
        var blocks = MarkdownNoteConverterTests.Import("""
            Before.

            $$E[aX+b]=\sum_i(ax_i+b)p(x_i)=aE[X]+b$$

            $$Var(aX+b)=E\Big[\big(aX+b-(aE[X]+b)\big)^2\Big]=E\big[a^2(X-E[X])^2\big]=a^2Var(X)$$

            After.
            """);

        Assert.Equal(4, blocks.Count);
        Assert.Equal("Before.", Visible(Assert.IsType<TextNoteBlock>(blocks[0])));
        Assert.Equal(@"E[aX+b]=\sum_i(ax_i+b)p(x_i)=aE[X]+b", Assert.IsType<FormulaNoteBlock>(blocks[1]).Source);
        Assert.Equal(@"Var(aX+b)=E\Big[\big(aX+b-(aE[X]+b)\big)^2\Big]=E\big[a^2(X-E[X])^2\big]=a^2Var(X)", Assert.IsType<FormulaNoteBlock>(blocks[2]).Source);
        Assert.Equal("After.", Visible(Assert.IsType<TextNoteBlock>(blocks[3])));
    }

    [Fact]
    public void FencedDisplayMathOverSeveralLines_IsOneFormulaBlock()
    {
        var blocks = MarkdownNoteConverterTests.Import("""
            $$
            Var(aX+b)=E\Big[\big(aX+b-(aE[X]+b)\big)^2\Big]
            =E\big[a^2(X-E[X])^2\big]
            =a^2Var(X)
            $$
            """);

        Assert.Equal(@"Var(aX+b)=E\Big[\big(aX+b-(aE[X]+b)\big)^2\Big] =E\big[a^2(X-E[X])^2\big] =a^2Var(X)",
            Assert.IsType<FormulaNoteBlock>(Assert.Single(blocks)).Source);
    }

    [Fact]
    public void TwoDisplayFormulasInOneParagraph_AreTwoBlocks_DisplayMathAmongTextStaysInline()
    {
        var blocks = MarkdownNoteConverterTests.Import("$$a^2$$\n$$\\dbinom{n}{k}$$\n\nThen $$x^2$$ inside a sentence.");

        Assert.Equal(["a^2", @"\dbinom{n}{k}"], blocks.Take(2).Select(block => Assert.IsType<FormulaNoteBlock>(block).Source));
        var text = Assert.IsType<TextNoteBlock>(blocks[2]);
        Assert.Equal("Then ￼ inside a sentence.", Visible(text));
        Assert.Equal(["x^2"], Formulas(text));
    }

    [Fact]
    public void ADisplayParagraphWithAFormulaNotesCannotDraw_StaysText()
    {
        var block = SingleText(@"$$\mathbb{V}(X)=\sigma^2$$");

        Assert.Equal(@"$$\mathbb{V}(X)=\sigma^2$$", Visible(block)); // no known equivalent: kept readable
        Assert.Empty(Formulas(block));
    }

    // ------------------------------------------------------------------ never over-converted

    [Theory]
    [InlineData("It costs $20 and $30 today.")]
    [InlineData("Prices: $5, $10 or $15.")]
    [InlineData(@"Broken $\dfrac{a}{$ stays.")]
    [InlineData(@"Unclosed $\dbinom{n}{r} here.")]
    [InlineData(@"Unknown $\mathbb{V}(X)$ stays.")]
    [InlineData(@"Choose ${n \choose r}$ stays.")]
    public void PricesMalformedAndUnsupportedMath_StayText(string markdown)
    {
        var block = SingleText(markdown);

        Assert.Equal(markdown, Visible(block));
        Assert.Empty(Formulas(block));
        Assert.DoesNotContain(InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes), span => span is InlineFormulaSpan);
    }
}
