using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>N8B: formulas are the same WpfMath drawings Notes shows, written as vector geometry — never as raw LaTeX or pictures.</summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfFormulaTests
{
    private static readonly string[] InlineSources =
    [
        @"x^2",
        @"\frac{a}{b}",
        @"\dfrac{a}{b}",
        @"\binom{n}{k}",
        @"\dbinom{n}{k}",
        @"\text{שלום}+1",
        @"\sqrt{x^2+y^2}",
        @"\sum_{i=1}^{n} i"
    ];

    private static readonly string[] DisplaySources =
    [
        @"\frac{n!}{k!(n-k)!}",
        @"\dfrac{n!}{n_1!\,n_2!\cdots n_r!}",
        @"\dbinom{n+r-1}{n}=\dfrac{(n+r-1)!}{n!\,(r-1)!}",
        @"P(A\cup B)=P(A)+P(B)-P(A\cap B)",
        @"\overline{A\cup B}=\overline{A}\cap\overline{B}",
        @"\mathrm{Var}(X)=\sum_{x}(x-\mu)^2\,p(x)=\sum_{x}x^2p(x)-2\mu\sum_{x}xp(x)+\mu^2=E[X^2]-\mu^2"
    ];

    private static IEnumerable<PdfRectangle> PathBounds(Page page) =>
        page.Paths.Select(path => path.GetBoundingRectangle()).Where(bounds => bounds.HasValue).Select(bounds => bounds!.Value);

    private static void AssertNoRawLatex(string text)
    {
        Assert.DoesNotContain("$", text);
        foreach (var raw in new[] { @"\dfrac", @"\dbinom", @"\frac", @"\binom", @"\sqrt", @"\sum", @"\text", @"\mathrm", @"\overline", "{", "}" })
            Assert.DoesNotContain(raw, text);
    }

    [Fact]
    public void TheFixturesAreFormulasNotesCanDraw()
    {
        OnSta(() =>
        {
            foreach (var source in InlineSources)
                Assert.True(InlineFormulaRendering.Render(source, 12).IsRendered, source);
            foreach (var source in DisplaySources)
                Assert.True(FormulaRendering.Default.Render(source, FormulaNoteBlock.LatexSyntax, System.Windows.Media.Brushes.Black).IsRendered, source);
        });
    }

    [Fact]
    public void InlineFormulasAreVectorGeometryInsideTheirLine_NeverRawLatex()
    {
        var text = "Intro " + string.Join(" and ", InlineSources.Select(source => $"${source}$")) + " end";
        var block = Text(text);
        Assert.Equal(InlineSources.Length, InlineMathText.Parse(block.Text).OfType<InlineFormulaSpan>().Count());

        using var document = Open(Export(Note("Inline", block)));

        var page = document.GetPage(1);
        var lines = LogicalText(page);
        AssertNoRawLatex(lines);
        Assert.StartsWith("Intro", lines);
        Assert.Contains("end", lines);
        Assert.Empty(page.GetImages());
        Assert.True(page.Paths.Count >= InlineSources.Length, $"{page.Paths.Count} paths");
    }

    [Fact]
    public void AFormulaInsideHebrewTextSitsInTheLine()
    {
        var block = Text("הנוסחה $x^2+y^2=z^2$ מוכרת, וגם $\\dfrac{a}{b}$ כאן.");

        using var document = Open(Export(Note("Hebrew formula", block)));

        var page = document.GetPage(1);
        var line = Assert.Single(Lines(page));
        AssertNoRawLatex(line.Text);
        Assert.StartsWith("הנוסחה", line.Text);
        Assert.EndsWith("כאן.", line.Text);
        var formulaPaths = PathBounds(page).ToList();
        Assert.True(formulaPaths.Count >= 2);
        Assert.All(formulaPaths, bounds =>
        {
            Assert.InRange(bounds.Bottom, line.Bottom - 10, line.Top + 10);
            Assert.InRange(bounds.Left, Margin - 1, A4Width - Margin + 1);
        });
        Assert.Empty(page.GetImages());
    }

    [Fact]
    public void FormulaBlocksAreCenteredVectorGeometry_NotPictures()
    {
        var blocks = DisplaySources.SelectMany((source, index) => new NoteBlock[]
        {
            Text($"Formula {index + 1}"), new FormulaNoteBlock { Source = source }
        }).ToArray();

        using var document = Open(Export(Note("Display", blocks)));

        var text = AllText(document);
        AssertNoRawLatex(text);
        for (var index = 1; index <= DisplaySources.Length; index++) Assert.Contains($"Formula {index}", text);
        foreach (var page in Pages(document))
        {
            Assert.Empty(page.GetImages());
            Assert.NotEmpty(page.Paths);
            foreach (var bounds in PathBounds(page))
            {
                Assert.InRange(bounds.Left, Margin - 1, A4Width - Margin + 1);
                Assert.InRange(bounds.Right, Margin - 1, A4Width - Margin + 1);
            }
        }

        var firstFormula = PathBounds(document.GetPage(1)).ToList();
        var centre = (firstFormula.Min(bounds => bounds.Left) + firstFormula.Max(bounds => bounds.Right)) / 2;
        Assert.InRange(centre, A4Width / 2 - 25, A4Width / 2 + 25);
    }

    [Fact]
    public void AFormulaWiderThanThePageIsScaledToFit()
    {
        var wide = string.Join("+", Enumerable.Range(1, 60).Select(index => $"a_{{{index}}}b_{{{index}}}"));

        using var document = Open(Export(Note("Wide", new FormulaNoteBlock { Source = wide })));

        var bounds = PathBounds(document.GetPage(1)).ToList();
        Assert.NotEmpty(bounds);
        Assert.InRange(bounds.Min(item => item.Left), Margin - 1, A4Width);
        Assert.InRange(bounds.Max(item => item.Right), 0, A4Width - Margin + 1);
        Assert.True(bounds.Max(item => item.Right) - bounds.Min(item => item.Left) > (A4Width - 2 * Margin) * 0.9, "scaled down to the page width, not shrunk further");
    }

    [Fact]
    public void AFormulaThatCannotRenderKeepsItsSourceReadable()
    {
        const string broken = @"\frac{a}{\nosuchcommand";

        using var document = Open(Export(Note("Broken", Text("Before"), new FormulaNoteBlock { Source = broken }, Text("After"))));

        Assert.Equal(["Before", broken, "After"], LogicalText(document.GetPage(1)).Split('\n'));
    }

    [Fact]
    public void AnEmptyFormulaBlockDrawsNothing()
    {
        using var document = Open(Export(Note("Empty", new FormulaNoteBlock())));

        var page = document.GetPage(1);
        Assert.Empty(page.Letters);
        Assert.Empty(page.Paths);
        Assert.Empty(page.GetImages());
    }

    [Fact]
    public void FormulaSyntaxesNotesCannotDrawAreKeptAsSource()
    {
        using var document = Open(Export(Note("Syntax", new FormulaNoteBlock { Source = "1 + 2", Syntax = "asciimath" })));

        Assert.Equal("1 + 2", LogicalText(document.GetPage(1)));
    }

    [Fact]
    public void ExportingNeverChangesTheFormulas()
    {
        var formula = new FormulaNoteBlock { Source = DisplaySources[1] };
        var text = Text("A $\\dfrac{a}{b}$ B");
        var note = Note("Stable", text, formula);

        Export(note);

        Assert.Equal(DisplaySources[1], formula.Source);
        Assert.Equal("latex", formula.Syntax);
        Assert.Equal("A $\\dfrac{a}{b}$ B", text.Text);
    }
}
