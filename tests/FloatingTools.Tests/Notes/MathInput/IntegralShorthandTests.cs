using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.Tests.Controls.NoteRichText;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>
/// Integrals typed as one word convert while typing (High) and draw: indefinite and definite,
/// written bounds (מ…עד, from…to, a bare lower bound, _a^b), differentials, Hebrew and English,
/// and the bodies integrals really have (sin x, ln x, f(x), x e^x, 2x, 1/x). Readings allowed
/// inside an integral never leak out: sinx, f(x), xe^x and "פי" stay what they were elsewhere.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class IntegralShorthandTests
{
    public static TheoryData<string, string> Integrals() => new()
    {
        // indefinite
        { "אינטגרלxdx", @"\int x \, dx" },
        { "אינטגרלx^2dx", @"\int x^{2} \, dx" },
        { "אינטגרלsinxdx", @"\int \sin x \, dx" },
        { "אינטגרלlnxdx", @"\int \ln x \, dx" },
        { "אינטגרל1/xdx", @"\int \frac{1}{x} \, dx" },
        { "אינטגרלשל1חלקיxdx", @"\int \frac{1}{x} \, dx" },
        { "אינטגרלe^xdx", @"\int e^{x} \, dx" },
        { "intx^2dx", @"\int x^{2} \, dx" },
        { "intsin(x)dx", @"\int \sin\left(x\right) \, dx" },
        { "∫x^2dx", @"\int x^{2} \, dx" },
        // definite, Hebrew
        { "אינטגרלמ0עד1שלx^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "אינטגרלמ0עד1x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "אינטגרלמאפסעדאחדשלאיקסבריבועדאיקס", @"\int_{0}^{1} x^{2} \, dx" },
        { "אינטגרלמ-1עד1שלx^2dx", @"\int_{-1}^{1} x^{2} \, dx" },
        { "אינטגרלמ0עדאינסוףשלe^-xdx", @"\int_{0}^{\infty} e^{-x} \, dx" },
        { "אינטגרלמ0עדפישלsinxdx", @"\int_{0}^{\pi} \sin x \, dx" },
        { "אינטגרלמ0עד2פישלsinxdx", @"\int_{0}^{2 \pi} \sin x \, dx" },
        { "אינטגרלמ0עד1של2xdx", @"\int_{0}^{1} 2x \, dx" },
        { "אינטגרלמ0עד1של(x^2+1)dx", @"\int_{0}^{1} \left(x^{2} + 1\right) \, dx" },
        { "אינטגרלמ0עד1שלxe^xdx", @"\int_{0}^{1} x e^{x} \, dx" },
        { "אינטגרלמaעדbשלf(x)dx", @"\int_{a}^{b} f\left(x\right) \, dx" },
        { "אינטגרלמ1עדeשל1/xdx", @"\int_{1}^{e} \frac{1}{x} \, dx" },
        { "אינטגרלמ0עדxשלtdt", @"\int_{0}^{x} t \, dt" },
        { "אינטגרלמ0עד1שלsqrtxdx", @"\int_{0}^{1} \sqrt{x} \, dx" },
        { "אינטגרלמ0עד1שלאיקסבריבוע", @"\int_{0}^{1} x^{2}" },
        // definite, English and written limits
        { "intfrom0to1ofx^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "intfrom0to1x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "int0to1x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "integralfrom0to1ofx^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "intfrom0toinfofe^-xdx", @"\int_{0}^{\infty} e^{-x} \, dx" },
        { "intfromatobf(x)dx", @"\int_{a}^{b} f\left(x\right) \, dx" },
        { "int_0^1x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "int_0^{1}x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "int^1_0x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
        { "int_a^bf(x)dx", @"\int_{a}^{b} f\left(x\right) \, dx" },
        { "∫_0^1x^2dx", @"\int_{0}^{1} x^{2} \, dx" },
    };

    [Theory]
    [MemberData(nameof(Integrals))]
    public void AnIntegral_ConvertsWhileTyping_AndDraws(string typed, string latex) => WpfTestApplication.Run(() =>
    {
        var word = ShorthandMathInterpreter.Default.InterpretWord(typed);
        Assert.NotNull(word);
        Assert.Equal((0, typed.Length), (word!.Start, word.Length));
        Assert.Equal(MathConfidence.High, word.Interpretation.Confidence);
        Assert.Equal(latex, word.Interpretation.Latex);
        Assert.True(InlineFormulaRendering.Render(latex, 14).IsRendered, latex);
    });

    // Outside an integral these stay what they were: text, or not High.
    [Theory]
    [InlineData("int_0^1")]        // limits but nothing to integrate
    [InlineData("intx^2")]         // English "int" with no bounds, "of" or differential
    [InlineData("integer")] [InlineData("ints")] [InlineData("into")] [InlineData("info")] [InlineData("infant")] [InlineData("inference")]
    [InlineData("sinx")] [InlineData("lnx")] [InlineData("f(x)")] [InlineData("xe^x")] [InlineData("ab")] [InlineData("2פי")]
    [InlineData("אינטגרל")] [InlineData("אינטגרלים")] [InlineData("x²")]
    public void OutsideAnIntegral_NothingNewConverts(string typed) =>
        Assert.NotEqual(MathConfidence.High, ShorthandMathInterpreter.Default.InterpretWord(typed)?.Interpretation.Confidence);

    [Fact]
    public void HebrewPOutsideIntegralBounds_IsStillP()
    {
        var np = ShorthandMathInterpreter.Default.Interpret("פיבריבוע")?.Latex; // p²
        Assert.NotNull(np);
        Assert.DoesNotContain(@"\pi", np);
        Assert.Equal(@"\int p \, dx", ShorthandMathInterpreter.Default.Interpret("אינטגרלפידאיקס")?.Latex); // in the body, פי is p
    }

    [Theory]
    [InlineData("אינטגרלמ0עד1שלx^2dx", @"\int_{0}^{1} x^{2} \, dx")]
    [InlineData("אינטגרלsinxdx", @"\int \sin x \, dx")]
    [InlineData("int_0^1x^2dx", @"\int_{0}^{1} x^{2} \, dx")]
    public void TypedInANote_ConvertsOnSpace_AndBackspaceRestoresTheTyping(string typed, string latex) => WpfTestApplication.Run(() =>
    {
        using var host = new RichEditorHost("");
        host.TypeFast("ראו " + typed);
        host.Type(" ");
        var formula = Assert.Single(host.Formulas);
        Assert.Equal(latex, formula.Latex);
        Assert.Equal<InlineMathSpan>(
            [new InlineTextSpan("ראו "), new InlineFormulaSpan(latex, new InlineMathInput(latex, typed)), new InlineTextSpan(" ")],
            InlineMathText.Parse(host.Block.Text, host.Block.MathInputs, host.Block.MathEscapes));

        host.Key(Key.Back);
        Assert.Empty(host.Formulas);
        Assert.Equal("ראו " + typed + " ", host.Block.Text);
    });
}
