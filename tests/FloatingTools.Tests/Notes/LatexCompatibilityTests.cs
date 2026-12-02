using System.Windows.Media;
using FloatingTools.App.Notes;
using WpfMath.Parsers;

namespace FloatingTools.Tests.Notes;

/// <summary>
/// N8A: what Notes hands WpfMath for common LaTeX spellings it does not know — the same
/// mathematics, drawn by the real renderer — while the formula's own source never changes.
/// </summary>
public sealed class LatexCompatibilityTests
{
    // ------------------------------------------------------------------ the rules

    [Theory]
    [InlineData(@"\dfrac{a}{b}", @"\frac{a}{b}")]
    [InlineData(@"\tfrac{a}{b}", @"\frac{a}{b}")]
    [InlineData(@"\dfrac12", @"\frac12")]
    [InlineData(@"\dbinom{n}{r}", @"\binom{n}{r}")]
    [InlineData(@"\tbinom{n}{r}", @"\binom{n}{r}")]
    [InlineData(@"a\quad b", @"a\;\;\;\, b")]
    [InlineData(@"a\qquad b", @"a\;\;\;\,\;\;\;\, b")]
    [InlineData(@"a\qquad\text{x}", @"a\;\;\;\,\;\;\;\,\text{x}")]
    [InlineData(@"E\big[(X-E[X])^2\big]", @"E[(X-E[X])^2]")]
    [InlineData(@"E\Big[\big(a\big)^2\Big]", @"E[(a)^2]")]
    [InlineData(@"\bigl(a\bigr)\Bigl[b\Bigr]\biggl\{c\biggr\}\Biggl|d\Biggr|", @"(a)[b]\{c\}|d|")]
    [InlineData(@"a\bigm|b", @"a|b")]
    [InlineData(@"a\big. b", @"a b")]   // an empty delimiter goes with its size
    [InlineData(@"\dbinom{n}{r}=\dfrac{n!}{r!\,(n-r)!}", @"\binom{n}{r}=\frac{n!}{r!\,(n-r)!}")]
    [InlineData(@"\cfrac{1}{x}", @"\frac{1}{x}")]
    [InlineData(@"a,\ b", @"a,\;b")]                    // the control space
    [InlineData(@"a~b", @"a\;b")]                       // a tie
    [InlineData(@"a\>b\medspace c", @"a\:b\: c")]
    [InlineData(@"a\thinspace b\thickspace c\enspace d\negthinspace e", @"a\, b\; c\;\;\, d\! e")]
    [InlineData(@"\lvert x\rvert+\lVert v\rVert", @"| x|+\| v\|")]
    [InlineData(@"1,\dots,n;\ 1+\dotsb+n", @"1,\ldots,n;\;1+\cdots+n")]
    [InlineData(@"p\implies q\iff r\impliedby s", @"p\;\Rightarrow\; q\;\Leftrightarrow\; r\;\Leftarrow\; s")]
    [InlineData(@"x\notin\varnothing", @"x\not\in\emptyset")]
    [InlineData(@"\operatorname{Var}(X)+\operatorname*{arg\,max}_x f", @"\mathrm{Var}(X)+\mathrm{arg\,max}_x f")]
    [InlineData(@"\displaystyle\int\limits_0^1 x\,dx\nonumber", @"\int_0^1 x\,dx")]
    public void KnownCommands_BecomeTheirEquivalents(string latex, string expected) =>
        Assert.Equal(expected, LatexCompatibility.ForRendering(latex));

    [Theory]
    [InlineData(@"\frac{a}{b}")]
    [InlineData(@"\binom{n}{r}")]
    [InlineData(@"a\\dfrac b")]         // a line break, then the letters "dfrac"
    [InlineData(@"\dfracx{a}")]         // another command
    [InlineData(@"\bigcup_i A_i")]      // not a size
    [InlineData(@"\biggest")]
    [InlineData(@"\text{plain words}")]
    [InlineData(@"\text{a \textbf{שלום}}")] // not plain text: its order is not known
    [InlineData(@"20 \$ and \{x\}")]
    [InlineData(@"a\,b\;c\:d\!e")]         // spaces WpfMath has
    [InlineData(@"\text{a\~b}")]           // an escaped tie is not a tie
    [InlineData(@"\dotsx \operatornamex")]  // other commands
    [InlineData(@"x^2")]
    [InlineData(@"\")]
    [InlineData("")]
    public void EverythingElse_IsPassedThroughExactly(string latex) =>
        Assert.Same(latex, LatexCompatibility.ForRendering(latex));

    // ------------------------------------------------------------------ right-to-left text

    [Theory]
    [InlineData("שלום עולם", "םלוע םולש")]
    [InlineData("(אף אחד לא קרה)", "(הרק אל דחא ףא)")]                // brackets mirrored
    [InlineData("k מסוימים קיבלו", "k ולביק םימיוסמ")]                 // starts left-to-right
    [InlineData("(\"A ולא B\")", "(\"A אלו B\")")]
    [InlineData("2 כדורים", "םירודכ 2")]                              // the number keeps its order
    [InlineData("בדיוק 12 תאים", "םיאת 12 קוידב")]
    [InlineData("plain", "plain")]
    public void VisualOrder_ReadsRightToLeftTextCorrectlyWhenDrawnLeftToRight(string text, string visual)
    {
        Assert.Equal(visual, LatexCompatibility.VisualOrder(text));
    }

    [Fact]
    public void VisualOrder_KeepsMarksWithTheirLettersAndPairsWhole()
    {
        Assert.Equal("בא\u05B8", LatexCompatibility.VisualOrder("א\u05B8ב"));       // the mark stays after its letter
        Assert.Equal("🎉 םולש", LatexCompatibility.VisualOrder("שלום 🎉"));
    }

    [Fact]
    public void RightToLeftText_InsideText_IsGivenInVisualOrder()
    {
        Assert.Equal(@"P(\text{k ולביק})=1", LatexCompatibility.ForRendering(@"P(\text{k קיבלו})=1"));
        Assert.Equal(@"A\;\;\;\,\;\;\;\,\text{(הרק אל)}", LatexCompatibility.ForRendering(@"A\qquad\text{(לא קרה)}"));
        Assert.Equal(@"\text{םולש}", LatexCompatibility.ForRendering(@"\text {שלום}"));
    }

    // ------------------------------------------------------------------ the real renderer

    public static TheoryData<string> Constructs => new()
    {
        @"\frac{n!}{(n-r)!}",                                  // 1
        @"\dfrac{n!}{n_1!\,n_2!\cdots n_r!}",                  // 2
        @"\binom{n}{r}",                                       // 3
        @"\dbinom{n+r-1}{n}",                                  // 4
        @"a\cdot b",                                           // 5
        @"n(n-1)\cdots(n-r+1)",                                // 6
        @"P(A^C)=1-P(A)\qquad P(\emptyset)=0",                 // 7
        @"(A\cup B)^C=A^C\cap B^C\qquad\text{(אף אחד לא קרה)}", // 8
        @"Var(X)=E\big[(X-E[X])^2\big]",                       // 9
        @"E\Big[\big(aX+b-(aE[X]+b)\big)^2\Big]=a^2Var(X)",    // 10
        @"1-\left(\frac{9}{10}\right)^3",                      // 11
        @"\sum_{i:\,x_i\le x}P\{X=x_i\}",                      // 12
        @"A\cap B=\emptyset",                                  // 13
        @"B\subseteq A\Rightarrow P(B)\le P(A)",               // 14
        @"P(A\cap B)\le\min\{P(A),P(B)\}",                     // 15
        @"\dfrac{\binom{6}{2}(2^4-2)}{6^4}=\dfrac{35}{216}",   // 16 nested
        @"P(A\cap B^C)=P(A)-P(A\cap B)\quad\text{(""A ולא B"")}",
        @"\tfrac{1}{2}+\tbinom{4}{2}",
        // Quick Chat answers: integrals, logarithms, spacing and conditions as models write them.
        @"\int \frac{1}{x}\,dx = \ln|x| + C,\ x \neq 0",
        @"\int \frac{dx}{x\ln x} = \ln\left|\ln x\right| + C, \qquad x>0,\ x\neq 1",
        @"\int \frac{1}{x}\, dx = \ln\lvert x\rvert + C \quad (x \neq 0)",
        @"\log_a x = \frac{\ln x}{\ln a},\quad a>0,\; a\neq 1,\ x>0",
        @"\int_{1}^{e} \frac{\ln x}{x}\,dx = \left.\frac{(\ln x)^2}{2}\right|_{1}^{e} = \tfrac{1}{2}",
        @"f(x) = \frac{1}{x}~\text{for}~x \ne 0",
        @"\displaystyle\int\limits_0^{\infty} e^{-x}\,\mathrm{d}x = 1",
        @"x \notin \varnothing \implies P(x) \iff Q(x), \quad 1,\dots,n",
        @"\operatorname{sgn}(x) = \frac{x}{\lvert x \rvert},\ x \neq 0",
    };

    [Theory]
    [MemberData(nameof(Constructs))]
    public void EveryConstruct_DrawsInlineAndAsAFormulaBlock(string latex) => WpfTestApplication.Run(() =>
    {
        var inline = InlineFormulaRendering.Render(latex, 20);
        Assert.True(inline.IsRendered, $"{latex}: {inline.Detail}");
        var block = FormulaRendering.Default.Render(latex, "latex", Brushes.Black);
        Assert.True(block.IsRendered, $"{latex}: {block.Detail}");
    });

    [Theory]
    [InlineData(@"\dfrac{a}{b}", @"\frac{a}{b}")]
    [InlineData(@"\text{שלום}", @"\text{םולש}")]
    public void TheBlockRenderer_GivesWpfMathTheCompatibleForm_TheSourceStaysAsWritten(string source, string drawn) => WpfTestApplication.Run(() =>
    {
        string? parsed = null;
        var renderer = new WpfMathFormulaRenderer(text =>
        {
            parsed = text;
            return WpfTeXFormulaParser.Instance.Parse(text);
        });

        Assert.True(renderer.Render(source, "latex", Brushes.Black).IsRendered);
        Assert.Equal(drawn, parsed);
    });

    [Theory]
    [InlineData(@"\mathbb{R}")]              // no known equivalent: not rewritten, still unsupported
    [InlineData(@"\begin{cases} a & b \end{cases}")]
    [InlineData(@"{n \choose r}")]
    [InlineData(@"\frac{a}{")]              // malformed
    [InlineData(@"\dfrac{a}{")]
    [InlineData(@"\big")]
    public void UnsupportedOrMalformed_StillDoNotDraw(string latex) => WpfTestApplication.Run(() =>
        Assert.False(InlineFormulaRendering.Render(latex, 20).IsRendered, latex));
}
