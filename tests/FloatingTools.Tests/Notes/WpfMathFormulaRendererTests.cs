using System.Diagnostics;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Notes;

/// <summary>Real WpfMath 2.1.0 rendering on net10.0-windows.</summary>
public sealed class WpfMathFormulaRendererTests(ITestOutputHelper output)
{
    private static readonly WpfMathFormulaRenderer Renderer = new();

    [Theory]
    [InlineData("x^2")]
    [InlineData("x_{i}")]
    [InlineData(@"\frac{a}{b}")]
    [InlineData(@"\sqrt{x}")]
    [InlineData(@"\sqrt[3]{x}")]
    [InlineData(@"\sum_{i=1}^{n} i")]
    [InlineData(@"\int_0^1 x\,dx")]
    [InlineData(@"\alpha + \beta")]
    [InlineData(@"\begin{pmatrix}1 & 2 \\ 3 & 4\end{pmatrix}")]
    [InlineData(@"x^2 + y^2 = z^2")]
    [InlineData(@"\left( \frac{1}{2} \right)")]
    public void CommonMath_RendersToAFrozenVectorDrawing(string source) => WpfTestApplication.Run(() =>
    {
        var result = Renderer.Render(source, "latex", Brushes.Black);

        Assert.True(result.IsRendered, result.Detail);
        Assert.Equal(FormulaRenderStatus.Rendered, result.Status);
        Assert.NotNull(result.Drawing);
        Assert.True(result.Drawing!.IsFrozen);
        Assert.True(result.Size.Width > 4 && result.Size.Height > 4, $"{result.Size}");
        // Ink is placed at the origin, so measuring and drawing agree.
        Assert.Equal(0, result.Drawing.Bounds.X, 3);
        Assert.Equal(0, result.Drawing.Bounds.Y, 3);
    });

    [Fact]
    public void LargerStructuresAreTallerThanPlainText() => WpfTestApplication.Run(() =>
    {
        var plain = Renderer.Render("x", "latex", Brushes.Black).Size;
        var fraction = Renderer.Render(@"\frac{a}{b}", "latex", Brushes.Black).Size;
        var matrix = Renderer.Render(@"\begin{pmatrix}1 \\ 2 \\ 3 \\ 4\end{pmatrix}", "latex", Brushes.Black).Size;

        Assert.True(fraction.Height > plain.Height, $"x {plain}, fraction {fraction}");
        Assert.True(matrix.Height > fraction.Height, $"fraction {fraction}, matrix {matrix}");
    });

    [Fact]
    public void MultiLineAlignDerivation_RendersTallerThanOneLine() => WpfTestApplication.Run(() =>
    {
        var oneLine = Renderer.Render("x = 1", "latex", Brushes.Black);
        var derivation = Renderer.Render(
            @"\begin{align}" + "\r\n" + @"x &= 1 \\" + "\r\n" + @"y &= 2 \\" + "\r\n" + @"z &= x + y" + "\r\n" + @"\end{align}",
            "latex", Brushes.Black);

        Assert.True(derivation.IsRendered, derivation.Detail);
        Assert.True(derivation.Size.Height > oneLine.Size.Height * 2, $"{oneLine.Size} -> {derivation.Size}");
    });

    [Theory]
    [InlineData(@"\unknowncommand", FormulaRenderStatus.Invalid)]
    [InlineData(@"\frac{a}", FormulaRenderStatus.Invalid)]
    [InlineData("x^", FormulaRenderStatus.Invalid)]
    [InlineData("{", FormulaRenderStatus.Invalid)]
    [InlineData(@"\begin{bmatrix}1\end{bmatrix}", FormulaRenderStatus.Invalid)]
    [InlineData(@"\mathbb{R}", FormulaRenderStatus.Invalid)]
    [InlineData("", FormulaRenderStatus.Empty)]
    [InlineData("   ", FormulaRenderStatus.Empty)]
    public void InvalidOrEmptySource_FailsInAControlledWay(string source, FormulaRenderStatus status) =>
        WpfTestApplication.Run(() =>
        {
            var result = Renderer.Render(source, "latex", Brushes.Black);

            Assert.Equal(status, result.Status);
            Assert.Null(result.Drawing);
            Assert.False(string.IsNullOrEmpty(result.Message));
            Assert.DoesNotContain("Exception", result.Message);
        });

    [Fact]
    public void HebrewInMathMode_NeverThrows() => WpfTestApplication.Run(() =>
    {
        var result = Renderer.Render("שלום + x", "latex", Brushes.Black);
        Assert.True(result.Status is FormulaRenderStatus.Rendered or FormulaRenderStatus.Invalid);
    });

    [Theory]
    [InlineData("asciimath")]
    [InlineData("mathml")]
    public void UnknownSyntax_IsUnsupportedWithoutParsing(string syntax) => WpfTestApplication.Run(() =>
    {
        var result = new WpfMathFormulaRenderer(_ => throw new InvalidOperationException("must not parse"))
            .Render("x^2", syntax, Brushes.Black);

        Assert.Equal(FormulaRenderStatus.UnsupportedSyntax, result.Status);
        Assert.Equal("Unsupported formula syntax", result.Message);
    });

    public static TheoryData<Exception> NonTexFailures => new()
    {
        new NullReferenceException(),
        new InvalidOperationException("renderer state"),
        // A real WpfMath failure that does not derive from TexException (internal constructor).
        (Exception)Activator.CreateInstance(typeof(XamlMath.SymbolNotFoundException),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
            null, ["nosymbol"], null)!,
        new IndexOutOfRangeException(),
    };

    [Theory]
    [MemberData(nameof(NonTexFailures))]
    public void NonTexExceptions_AreContainedAtTheAdapterBoundary(Exception failure) => WpfTestApplication.Run(() =>
    {
        var result = new WpfMathFormulaRenderer(_ => throw failure).Render("x", "latex", Brushes.Black);

        Assert.Equal(FormulaRenderStatus.Invalid, result.Status);
        Assert.Equal(failure.Message, result.Detail);
    });

    [Fact]
    public void ExtremeNesting_IsRejectedBeforeTheRecursiveParser() => WpfTestApplication.Run(() =>
    {
        var deep = new string('{', 5000) + "x" + new string('}', 5000);
        var parsed = false;

        var result = new WpfMathFormulaRenderer(source =>
        {
            parsed = true;
            return WpfMath.Parsers.WpfTeXFormulaParser.Instance.Parse(source);
        }).Render(deep, "latex", Brushes.Black);

        Assert.False(parsed);
        Assert.Equal(FormulaRenderStatus.Invalid, result.Status);
        Assert.Equal(0, WpfMathFormulaRenderer.GroupDepth(@"\{ \} x"));
        Assert.True(Renderer.Render(@"\frac{\frac{\frac{a}{b}}{c}}{d}", "latex", Brushes.Black).IsRendered);
    });

    [Fact]
    public void ExportBitmap_IsHighResolutionAndNullWhenInvalid() => WpfTestApplication.Run(() =>
    {
        var bitmap = FormulaRendering.RenderBitmap(new FormulaNoteBlock { Source = @"\frac{a}{b}" }, 300);
        var display = Renderer.Render(@"\frac{a}{b}", "latex", Brushes.Black).Size;

        Assert.NotNull(bitmap);
        Assert.Equal(300, bitmap!.DpiX, 1);
        Assert.True(bitmap.PixelWidth >= display.Width * 300 / 96);
        Assert.Null(FormulaRendering.RenderBitmap(new FormulaNoteBlock { Source = @"\nosuch" }, 300));
        Assert.Null(FormulaRendering.RenderBitmap(new FormulaNoteBlock { Source = "x", Syntax = "asciimath" }, 300));
    });

    [Fact]
    public void FiftyRepresentativeFormulas_RenderFastEnoughForLivePreview() => WpfTestApplication.Run(() =>
    {
        string[] samples =
        [
            "x^2 + y^2 = z^2", @"\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}", @"\sum_{i=1}^{n} i = \frac{n(n+1)}{2}",
            @"\int_0^1 x^2\,dx = \frac{1}{3}", @"\begin{pmatrix}a & b \\ c & d\end{pmatrix}",
            @"\alpha \beta \gamma \delta \epsilon", @"\lim_{x \to 0} \frac{\sin x}{x} = 1",
            @"e^{i\pi} + 1 = 0", @"\sqrt[3]{x^2 + 1}", @"\left( \frac{a}{b} \right)^{2}",
        ];
        Renderer.Render(samples[0], "latex", Brushes.Black); // first-use font and resource loading
        var times = new List<double>();
        var stopwatch = new Stopwatch();
        for (var index = 0; index < 50; index++)
        {
            stopwatch.Restart();
            Assert.True(Renderer.Render(samples[index % samples.Length], "latex", Brushes.Black).IsRendered);
            times.Add(stopwatch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        var total = times.Sum();
        output.WriteLine($"50 formulas: total {total:F1} ms, median {times[25]:F2} ms, max {times[^1]:F2} ms");
        // Measured alone: median ~3.5 ms, total ~230 ms. The bounds only catch a
        // pathological regression; the full suite runs other collections in parallel.
        Assert.True(times[25] < 50, $"median {times[25]:F2} ms");
        Assert.True(total < 5000, $"total {total:F1} ms");
    });
}
