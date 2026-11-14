using System.IO;
using System.Windows;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;
using PdfSharp.Drawing;

namespace FloatingTools.Tests.Services.Pdf.Reader;

/// <summary>
/// N13: what text the reader gets from real PDFs, Hebrew included. Measured with PDFium (not
/// assumed from PdfPig): PDFium returns its own heuristic order; on pages with right-to-left
/// letters the engine also rebuilds the reading order from character positions, which is what
/// search and selection use there.
/// </summary>
[Collection(PdfEngineCollection.Name)]
public sealed class PdfiumTextOrderTests : IDisposable
{
    private readonly PdfTempFolder _files = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose()
    {
        _engine.Dispose();
        _files.Dispose();
    }

    private PdfPageText Text(byte[] pdf, int page = 0)
    {
        using var session = _engine.OpenAsync(_files.Write($"{Guid.NewGuid():N}.pdf", pdf)).GetAwaiter().GetResult();
        return session.GetPageTextAsync(page).GetAwaiter().GetResult();
    }

    private static byte[] Notes(params string[] lines) =>
        PdfTestSupport.Export(PdfTestSupport.Note("Order", [.. lines.Select(PdfTestSupport.Text)])).Content;

    private static string[] Lines(PdfPageText text) => (text.ReadingText ?? text.Text).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void EnglishPages_KeepPdfiumsOrder_WithoutARebuild()
    {
        var text = Text(Notes("Paragraph 17: discrete probability and random variables, case 2026-17.", "Second line"));
        Assert.False(text.HasReadingOrder);
        Assert.Equal("Paragraph 17: discrete probability and random variables, case 2026-17.\r\nSecond line", text.Text);
    }

    [Theory]
    [InlineData("שלום עולם ומה שלומך")]
    [InlineData("פסקה 25: הסתברות בדידה ומשתנים מקריים.")]
    [InlineData("הסתברות בדידה 2026 ומספרים 3.14")]
    [InlineData("English and עברית mixed (in brackets) end")]
    public void NotesExportedHebrew_ReadsInLogicalOrder(string line)
    {
        // The Notes exporter stores right-to-left glyphs in logical order; PDFium alone splits
        // a Hebrew-majority line into reversed pieces. The rebuilt reading order is the text.
        var text = Text(Notes(line, "Second line"));
        Assert.True(text.HasReadingOrder);
        Assert.Equal([line, "Second line"], Lines(text));
    }

    [Fact]
    public void AnIndependentVisualOrderHebrewPdf_ReadsInLogicalOrder()
    {
        // PDFsharp draws glyphs left to right in the order given; given visual order (as many
        // writers store right-to-left text), the page looks right — and reads right.
        using var document = new PdfSharp.Pdf.PdfDocument();
        var page = document.AddPage();
        using (var graphics = XGraphics.FromPdfPage(page))
        {
            var font = new XFont("Arial", 16);
            graphics.DrawString(new string("שלום עולם".Reverse().ToArray()), font, XBrushes.Black, 72, 100);
            graphics.DrawString("Hello PDFsharp 77", font, XBrushes.Black, 72, 140);
        }

        using var stream = new MemoryStream();
        document.Save(stream, false);
        var text = Text(stream.ToArray());
        Assert.Contains("שלום עולם", text.Text); // PDFium alone gets this one right
        Assert.True(text.HasReadingOrder);
        Assert.Equal(["שלום עולם", "Hello PDFsharp 77"], Lines(text));
    }

    [Fact]
    public void EveryRebuiltCharacter_IsARealPdfiumCharacter_AtItsPlace()
    {
        var text = Text(Notes("שלום עולם ומה שלומך", "Second line"));
        var map = text.ReadingMap!;
        Assert.Equal(text.ReadingText!.Length, map.Length);
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] < 0) Assert.True(char.IsWhiteSpace(text.ReadingText[i]), $"inserted '{text.ReadingText[i]}' at {i}");
            else Assert.Equal(text.Text[map[i]], text.ReadingText[i]);
        }

        Assert.Equal(map.Where(index => index >= 0).Count(), map.Where(index => index >= 0).Distinct().Count());
    }
}

/// <summary>The reading-order rebuild on its own, with synthetic glyph boxes.</summary>
public sealed class PdfReadingOrderTests
{
    // Glyphs laid out left to right on one line (visual order), each 0.02 wide; ' ' leaves a gap.
    private static List<PdfPositionedChar> Line(string visual, double y = 0.1, int firstIndex = 0, bool reverseIndices = false)
    {
        var result = new List<PdfPositionedChar>();
        var x = 0.1;
        for (var i = 0; i < visual.Length; i++)
        {
            var index = reverseIndices ? firstIndex + visual.Length - 1 - i : firstIndex + i;
            if (visual[i] == ' ') { x += 0.01; continue; }
            result.Add(new PdfPositionedChar(index, visual[i], new Rect(x, y, 0.018, 0.02)));
            x += 0.02;
        }

        return result;
    }

    private static string Read(params List<PdfPositionedChar>[] lines) => PdfReadingOrder.Build([.. lines.SelectMany(line => line)]).Text;

    [Fact]
    public void LatinText_ReadsLeftToRight() => Assert.Equal("Hello world", Read(Line("Hello world")));

    [Fact]
    public void AHebrewLine_ReadsFromTheRight() => Assert.Equal("שלום עולם", Read(Line("םלוע םולש")));

    [Fact]
    public void NumbersInAHebrewLine_StayLeftToRight() => Assert.Equal("פרק 12 ועוד 3.5", Read(Line("3.5 דועו 12 קרפ")));

    [Fact]
    public void LatinInAHebrewLine_StaysLeftToRight() => Assert.Equal("שלום עוד PDF הנה עולם", Read(Line("םלוע הנה PDF דוע םולש")));

    [Fact]
    public void HebrewInALatinLine_ReadsFromItsRight_NumbersInsideItLeftToRight() =>
        Assert.Equal("Mixed עברית 42 טקסט line 2026-17", Read(Line("Mixed טסקט 42 תירבע line 2026-17")));

    [Fact]
    public void LinesAreOrderedTopToBottom_WhateverTheCharacterOrder() =>
        Assert.Equal("first\nsecond", Read(Line("second", y: 0.3, firstIndex: 0), Line("first", y: 0.1, firstIndex: 20)));

    [Fact]
    public void TheMap_PointsAtTheOriginalCharacters()
    {
        var (text, map) = PdfReadingOrder.Build(Line("םלוע", reverseIndices: true));
        Assert.Equal("עולם", text);
        Assert.Equal([0, 1, 2, 3], map); // stored in logical order: index 0 is the rightmost glyph
    }

    [Fact]
    public void OnlyPagesWithRightToLeftLetters_NeedARebuild()
    {
        Assert.False(PdfReadingOrder.NeedsRebuild("Plain English 123 (x)"));
        Assert.True(PdfReadingOrder.NeedsRebuild("שלום"));
        Assert.True(PdfReadingOrder.NeedsRebuild("مرحبا"));
    }
}
