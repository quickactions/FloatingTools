using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>N8B: A4 pages, explicit margins, and pagination by WPF: nothing cut, nothing clipped, nothing split that must stay whole.</summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfPaginationTests
{
    private const double Tolerance = 4;

    private static IEnumerable<PdfRectangle> PathBounds(Page page) =>
        page.Paths.Select(path => path.GetBoundingRectangle()).Where(bounds => bounds.HasValue).Select(bounds => bounds!.Value);

    private static bool IsBold(PdfLine line) => line.Letters.All(letter => (letter.FontName ?? "").Contains("Bold"));

    [Fact]
    public void EveryPageIsA4Portrait()
    {
        var text = string.Join("\n", Enumerable.Range(1, 120).Select(index => $"Line {index}"));
        using var document = Open(Export(Note("A4", Text(text))));

        Assert.True(document.NumberOfPages >= 2);
        foreach (var page in Pages(document))
        {
            Assert.Equal(A4Width, (double)page.Width, 0.6);
            Assert.Equal(A4Height, (double)page.Height, 0.6);
        }
    }

    [Fact]
    public void TheContentBeginsAtTheTopMargin_AndNothingLeavesTheMargins()
    {
        var text = string.Join("\n", Enumerable.Range(1, 150).Select(index => $"Line {index} of the exported note with a little more text"));
        using var document = Open(Export(Note("Margins", Text(text))));

        Assert.True(document.NumberOfPages >= 3);
        var first = Lines(document.GetPage(1))[0];
        Assert.InRange(first.Top, A4Height - Margin - 14, A4Height - Margin + 1);
        foreach (var page in Pages(document))
        {
            foreach (var letter in page.Letters)
            {
                var box = letter.BoundingBox;
                Assert.InRange(box.Left, Margin - 1, A4Width - Margin + 1);
                Assert.InRange(box.Right, Margin - 1, A4Width - Margin + 1);
                Assert.InRange(box.Bottom, Margin - 5, A4Height - Margin + 1);
                Assert.InRange(box.Top, Margin - 1, A4Height - Margin + 5);
            }
        }
    }

    [Fact]
    public void LongTextBreaksBetweenLines_EveryLineWholeAndInOrder()
    {
        var lines = Enumerable.Range(1, 200).Select(index => $"Line {index}: " + string.Join(" ", Enumerable.Repeat("word", 5 + index % 9))).ToList();
        using var document = Open(Export(Note("Lines", Text(string.Join("\n", lines)))));

        Assert.True(document.NumberOfPages >= 4);
        var extracted = Pages(document).SelectMany(page => Lines(page).Select(line => line.Text)).ToList();
        Assert.Equal(lines, extracted);
    }

    [Fact]
    public void AParagraphWrapsAcrossPagesWithoutLosingOrRepeatingAWord()
    {
        var words = Enumerable.Range(1, 1500).Select(index => $"w{index}").ToList();
        using var document = Open(Export(Note("Wrap", Text(string.Join(" ", words)))));

        Assert.True(document.NumberOfPages >= 2);
        var extracted = string.Join(" ", Pages(document).SelectMany(page => Lines(page).Select(line => line.Text.Trim())));
        Assert.Equal(string.Join(" ", words), extracted);
    }

    [Fact]
    public void FormulaBlocksAreNeverSplitByAPageBreak()
    {
        const string formula = @"\dfrac{a+b}{c+d}=\dbinom{n}{k}";
        int PathsOf(params NoteBlock[] blocks)
        {
            using var single = Open(Export(Note("One", blocks)));
            return Pages(single).Sum(page => page.Paths.Count);
        }

        var one = PathsOf(new FormulaNoteBlock { Source = formula });
        var blocks = Enumerable.Range(1, 40).SelectMany(index => new NoteBlock[]
        {
            Text($"Before {index}\nsecond line {index}"), new FormulaNoteBlock { Source = formula }
        }).ToArray();

        using var document = Open(Export(Note("Formulas", blocks)));

        Assert.True(document.NumberOfPages >= 3);
        Assert.Equal(one * 40, Pages(document).Sum(page => page.Paths.Count));
        foreach (var page in Pages(document))
        {
            foreach (var bounds in PathBounds(page))
            {
                Assert.InRange(bounds.Bottom, Margin - Tolerance, A4Height - Margin);
                Assert.InRange(bounds.Top, Margin, A4Height - Margin + Tolerance);
            }
        }
    }

    [Fact]
    public void AFormulaTooTallForTheRestOfThePageMovesToTheNextOne()
    {
        const string tall = @"\dfrac{\dfrac{\dfrac{a}{b}}{\dfrac{c}{d}}}{\dfrac{\dfrac{e}{f}}{\dfrac{g}{h}}}";
        var shown = new List<(int Page, double Bottom, double Top)>();
        for (var fillers = 20; fillers <= 30; fillers++)
        {
            var text = string.Join("\n", Enumerable.Range(1, fillers).Select(index => $"Filler {index}"));
            using var document = Open(Export(Note("Tall", Text(text), new FormulaNoteBlock { Source = tall })));
            foreach (var page in Pages(document))
            {
                foreach (var bounds in PathBounds(page))
                {
                    Assert.InRange(bounds.Bottom, Margin - Tolerance, A4Height - Margin);
                    Assert.InRange(bounds.Top, Margin, A4Height - Margin + Tolerance);
                }
            }

            shown.Add((document.NumberOfPages, 0, 0));
        }

        Assert.Contains(shown, item => item.Page == 2); // at least one layout needed the next page
        Assert.Contains(shown, item => item.Page == 1);
    }

    [Fact]
    public void AHeadingIsNeverLeftAloneAtTheBottomOfAPage()
    {
        var pagesWithHeadingNext = 0;
        for (var fillers = 18; fillers <= 30; fillers++)
        {
            var filler = string.Join("\n", Enumerable.Range(1, fillers).Select(index => $"Filler {index}"));
            var heading = Formatted("The heading", [NoteTextMark.Bold(0, 11), NoteTextMark.FontSize(0, 11, 16)]);
            var body = Text("Body line one\nBody line two");

            using var document = Open(Export(Note("Heading", Text(filler), heading, body)));

            Assert.True(document.NumberOfPages >= 1);
            foreach (var page in Pages(document).Take(document.NumberOfPages - 1))
            {
                var last = Lines(page)[^1];
                Assert.False(IsBold(last) && last.Text.Contains("The heading"), $"the heading ends page {page.Number} (after {fillers} lines)");
            }

            if (Pages(document).Any(page => Lines(page).Any(line => line.Text.StartsWith("The heading")) && page.Number > 1)) pagesWithHeadingNext++;
        }

        Assert.True(pagesWithHeadingNext > 0, "some layouts do push the heading to the next page");
    }

    [Fact]
    public void AMultiLineParagraphIsNeverSplitLeavingASingleLineOnAPage()
    {
        // Fillers advance two lines at a time; a larger first line shifts where the paragraph meets
        // the page end by less than that, so that a single line would fit (the orphan case) or be left over.
        var paragraph = string.Join(" ", Enumerable.Repeat("zzzword", 110));
        var splits = 0;
        foreach (var fillers in new[] { 21, 22, 23 })
        foreach (var firstLinePoints in new[] { 12d, 15d, 19d, 22d })
        {
            var text = string.Join("\n", Enumerable.Range(1, fillers).Select(index => $"Filler {index}")) + "\n" + paragraph;
            var block = Formatted(text, [NoteTextMark.FontSize(0, 8, firstLinePoints)]);

            using var document = Open(Export(Note("Widows", block)));

            var counts = Pages(document).Select(page => Lines(page).Count(line => line.Text.Contains("zzzword"))).ToList();
            Assert.All(counts, count => Assert.NotEqual(1, count));
            if (counts.Count(count => count > 0) > 1) splits++;
        }

        Assert.True(splits > 0, "the paragraph is split across pages in some layouts");
    }

    [Fact]
    public void ANoteAsLongAsAFewHundredLinesPaginatesAndKeepsItsText()
    {
        var text = string.Join("\n", Enumerable.Range(1, 600).Select(index => $"שורה {index} / line {index}"));
        using var document = Open(Export(Note("Long", Text(text))));

        var extracted = Pages(document).SelectMany(page => Lines(page).Select(line => line.Text)).ToList();
        Assert.Equal(600, extracted.Count);
        Assert.Equal("שורה 1 / line 1", extracted[0]);
        Assert.Equal("שורה 600 / line 600", extracted[^1]);
    }
}
