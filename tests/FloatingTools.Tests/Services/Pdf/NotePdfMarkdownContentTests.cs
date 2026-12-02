using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Import;
using UglyToad.PdfPig.Actions;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>
/// N8B: what the Markdown importer makes (headings with size and weight, list and quote lines, table
/// rows, code, RTL headings, formulas) are ordinary Notes blocks, and export as such: the exporter
/// knows nothing about Markdown.
/// </summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfMarkdownContentTests
{
    private const double BodyPoints = 11.25;

    private const string Markdown = """
        # Heading One

        ## Heading Two

        ### Heading Three

        #### Heading Four

        Body with **bold**, *italic*, `code` and a [link](https://example.com/md).

        - first item
          - nested item

        1. one
        2. two

        > quoted text

        | # | Rule | Formula |
        |---|---|---|
        | 1 | Product | $a\cdot b$ |

        ```
        code line one
        code line two
        ```

        # כותרת בעברית

        פסקה בעברית עם נוסחה $x^2$ ו-$\dfrac{a}{b}$.

        $$
        \dbinom{n}{k}=\dfrac{n!}{k!(n-k)!}
        $$
        """;

    private static NoteDocument Import()
    {
        NoteDocument? note = null;
        OnSta(() =>
        {
            var blocks = MarkdownNoteConverter.Convert(
                Markdown.Replace("\r\n", "\n"),
                new MarkdownImportOptions(BodyPoints, latex => InlineFormulaRendering.Render(latex, 20).IsRendered)).Blocks;
            note = Note("Markdown", [.. blocks]);
        });
        return note!;
    }

    private static PdfLine LineStartingWith(IEnumerable<PdfLine> lines, string text) =>
        lines.First(line => line.Text.StartsWith(text, StringComparison.Ordinal));

    [Fact]
    public void HeadingsKeepTheirWeightAndSize_FromLargestToBodySize()
    {
        using var document = Open(Export(Import()));

        var lines = Pages(document).SelectMany(Lines).ToList();
        double Size(string text) => LineStartingWith(lines, text).Letters[0].PointSize;
        Assert.Equal(NoteHeadingStyle.PointsFor(1, BodyPoints)!.Value, Size("Heading One"), 2);
        Assert.Equal(NoteHeadingStyle.PointsFor(2, BodyPoints)!.Value, Size("Heading Two"), 2);
        Assert.Equal(NoteHeadingStyle.PointsFor(3, BodyPoints)!.Value, Size("Heading Three"), 2);
        Assert.Equal(BodyPoints, Size("Heading Four"), 2); // levels 4-6 are bold only
        Assert.True(Size("Heading One") > Size("Heading Two") && Size("Heading Two") > Size("Heading Three") && Size("Heading Three") > BodyPoints);
        foreach (var heading in new[] { "Heading One", "Heading Two", "Heading Three", "Heading Four" })
            Assert.All(LineStartingWith(lines, heading).Letters, letter => Assert.Contains("Bold", letter.FontName));
    }

    [Fact]
    public void ListQuoteAndTableLinesAreReadableText()
    {
        using var document = Open(Export(Import()));

        var text = string.Join("\n", Pages(document).SelectMany(Lines).Select(line => line.Text));
        Assert.Contains("• first item", text);
        Assert.Contains("nested item", text);
        Assert.Contains("1. one", text);
        Assert.Contains("2. two", text);
        Assert.Contains(MarkdownNoteConverter.QuotePrefix + "quoted text", text);
        // The table is a table: a row's cells read across one line, in column order.
        Assert.Contains(text.Split('\n'), line => line.IndexOf("Rule", StringComparison.Ordinal) is >= 0 and var rule
            && line.IndexOf("Formula", StringComparison.Ordinal) > rule);
        Assert.Contains("Product", text);
    }

    [Fact]
    public void CodeIsMonospaceAndMarkdownSyntaxIsGone()
    {
        using var document = Open(Export(Import()));

        var lines = Pages(document).SelectMany(Lines).ToList();
        var code = LineStartingWith(lines, "code line one");
        Assert.All(code.Letters, letter => Assert.Contains("Consolas", letter.FontName));
        var text = string.Join("\n", lines.Select(line => line.Text));
        foreach (var syntax in new[] { "**", "# Heading", "## ", "```", "$$", "$", "\\dfrac", "\\dbinom", "\\cdot" })
            Assert.DoesNotContain(syntax, text);
    }

    [Fact]
    public void AnRtlHeadingIsBoldAndAtTheRightEdge_ItsParagraphFollows()
    {
        using var document = Open(Export(Import()));

        var lines = Pages(document).SelectMany(Lines).ToList();
        var heading = LineStartingWith(lines, "כותרת בעברית");
        Assert.All(heading.Letters, letter => Assert.Contains("Bold", letter.FontName));
        Assert.InRange(heading.Right, A4Width - Margin - 5, A4Width - Margin + 1);
        var paragraph = LineStartingWith(lines, "פסקה בעברית עם נוסחה");
        Assert.InRange(paragraph.Right, A4Width - Margin - 5, A4Width - Margin + 1);
        Assert.StartsWith("כותרת", heading.Text);
    }

    [Fact]
    public void FormulasInTablesProseAndBlocksAreVectorGeometry()
    {
        using var document = Open(Export(Import()));

        Assert.All(Pages(document), page => Assert.Empty(page.GetImages()));
        Assert.True(Pages(document).Sum(page => page.Paths.Count) >= 6);
    }

    [Fact]
    public void AMarkdownLinkIsClickable()
    {
        using var document = Open(Export(Import()));

        var annotation = Assert.Single(Pages(document).SelectMany(page => page.GetAnnotations()));
        Assert.Equal("https://example.com/md", Assert.IsType<UriAction>(annotation.Action).Uri);
    }

    [Fact]
    public void TheRealStudyNoteFromTheEnvironmentExportsWithoutRawLatex()
    {
        var path = Environment.GetEnvironmentVariable("FLOATINGTOOLS_N8B_STUDY_NOTE");
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return; // a manual diagnostic: set the variable to a Markdown file

        NoteDocument? note = null;
        OnSta(() =>
        {
            var blocks = MarkdownNoteConverter.Convert(
                System.IO.File.ReadAllText(path),
                new MarkdownImportOptions(BodyPoints, latex => InlineFormulaRendering.Render(latex, 20).IsRendered)).Blocks;
            note = Note("Study note", [.. blocks]);
        });

        using var document = Open(Export(note!));

        var text = AllText(document);
        Assert.DoesNotContain("$", text);
        Assert.DoesNotContain("\\dfrac", text);
        Assert.DoesNotContain("\\dbinom", text);
        Assert.All(Pages(document), page => Assert.Empty(page.GetImages()));
    }
}
