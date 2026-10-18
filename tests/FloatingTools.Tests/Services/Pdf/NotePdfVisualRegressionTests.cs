using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using Xunit.Abstractions;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>
/// N8B: the PDF, rendered by Windows (Windows.Data.Pdf), is compared with the same pages as WPF draws
/// them. Not pixel for pixel (the two antialias differently): the ink in every 8x8 square must agree.
/// This catches missing runs, reversed text, misplaced formulas, wrong alignment and clipping.
/// </summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfVisualRegressionTests(ITestOutputHelper output)
{
    private const double MeanLimit = 0.012;
    private const double InkRatioLow = 0.85;
    private const double InkRatioHigh = 1.1;
    private const double DifferentBlocksLimit = 0.004;

    private static NoteDocument Representative() => Note("Visual",
        Formatted("A heading in bold\nPlain, bold, italic and a link here.\nCentered line\nRight aligned line",
        [
            NoteTextMark.Bold(0, 17), NoteTextMark.FontSize(0, 17, 18), NoteTextMark.Bold(26, 4), NoteTextMark.Italic(32, 6),
            NoteTextMark.Link(44, 4, "https://example.com/visual")
        ],
        [new NoteParagraphFormat { Index = 2, Align = "center" }, new NoteParagraphFormat { Index = 3, Align = "right" }]),
        Text("שלום עולם, זו פסקה בעברית עם English ומספרים 123 ו-$x^2$ בסוף (עם סוגריים).\nשורה שנייה בעברית עם $\\dfrac{a}{b}$ ונוסחה."),
        new FormulaNoteBlock { Source = @"\dbinom{n}{k}=\dfrac{n!}{k!(n-k)!}" },
        Text("Inline $\\sum_{i=1}^{n} i=\\dfrac{n(n+1)}{2}$ and more text after the formulas, wrapping onto a second line " +
             "because it is long enough to need it, with a final sentence to finish."),
        new FormulaNoteBlock { Source = @"\overline{A\cup B}=\overline{A}\cap\overline{B}" },
        Text("Last paragraph.\n\nAfter a blank line."));

    private static NoteDocument MultiPage()
    {
        var lines = Enumerable.Range(1, 90).Select(index => index % 3 == 0
            ? $"שורה {index} בעברית עם טקסט ארוך מספיק כדי להתעטף לשורה שנייה בעמוד {index}"
            : $"Line {index}: some readable English prose that is long enough to wrap onto a second line of the page.");
        return Note("Pages",
            Text(string.Join("\n", lines)),
            new FormulaNoteBlock { Source = @"\dfrac{n!}{k!(n-k)!}" },
            Text("The end."));
    }

    private void AssertPagesMatch(NoteDocument note, NoteTextDefaults defaults)
    {
        var result = Export(note, defaults);
        var rendered = PdfRaster.RenderPdf(result.Content);
        var reference = PdfRaster.RenderReference(note, defaults);

        Assert.Equal(reference.Count, rendered.Count);
        for (var index = 0; index < reference.Count; index++)
        {
            var comparison = PdfRaster.Compare(reference[index], rendered[index]);
            PdfRaster.SaveDiagnostic($"{note.Title}-{index + 1}", reference[index], rendered[index]);
            output.WriteLine($"page {index + 1}: mean={comparison.MeanBlockDifference:0.00000} worst={comparison.WorstBlockDifference:0.000} ink={comparison.InkRatio:0.000} different={comparison.DifferentBlocks:0.00000}");
            Assert.True(comparison.MeanBlockDifference < MeanLimit, $"page {index + 1}: mean block difference {comparison.MeanBlockDifference}");
            Assert.InRange(comparison.InkRatio, InkRatioLow, InkRatioHigh);
            Assert.True(comparison.DifferentBlocks < DifferentBlocksLimit, $"page {index + 1}: {comparison.DifferentBlocks:P2} of the squares differ");
        }
    }

    [Fact]
    public void ARepresentativeNoteLooksTheSameAsWpfDrawsIt() => AssertPagesMatch(Representative(), NoteTextDefaults.BuiltIn);

    [Fact]
    public void EveryPageOfALongMixedNoteLooksTheSame() => AssertPagesMatch(MultiPage(), NoteTextDefaults.BuiltIn);

    [Fact]
    public void TheNotesDefaultsLookTheSameToo() =>
        AssertPagesMatch(Representative(), new NoteTextDefaults("Georgia", 13, NoteParagraphAlignment.Center));

    [Fact]
    public void TheComparisonNoticesWhatItIsMeantToCatch()
    {
        var defaults = NoteTextDefaults.BuiltIn;
        var reference = PdfRaster.RenderReference(Representative(), defaults)[0];
        var rendered = PdfRaster.RenderPdf(Export(Representative(), defaults).Content)[0];
        var same = PdfRaster.Compare(reference, rendered);

        // A line missing, a formula missing, text moved to another edge, reversed words.
        var damaged = Note("Visual",
            Text("Only this first paragraph is left"),
            Text("Hebrew reversed: םולש םלוע"),
            Formatted("Moved to the right edge", [], [new NoteParagraphFormat { Index = 0, Align = "right" }]));
        var different = PdfRaster.Compare(reference, PdfRaster.RenderPdf(Export(damaged, defaults).Content)[0]);

        output.WriteLine($"same: mean={same.MeanBlockDifference:0.00000}; damaged: mean={different.MeanBlockDifference:0.00000}");
        Assert.True(different.MeanBlockDifference > same.MeanBlockDifference * 3, "a damaged page is far from the reference");
        Assert.True(different.MeanBlockDifference > MeanLimit || different.DifferentBlocks > DifferentBlocksLimit);
    }
}
