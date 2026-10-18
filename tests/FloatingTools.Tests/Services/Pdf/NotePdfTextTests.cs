using System.Text.RegularExpressions;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.App.Services.NotePdf;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>N8B: the PDF holds the note's real, searchable, logically ordered text — and no title the note did not contain.</summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfTextTests
{
    [Fact]
    public void TheNoteTitleIsMetadataOnly_TheFirstBlockStartsTheContent()
    {
        var result = Export(Note("Marker Title 9137", Text("First body line\nSecond body line")));

        using var document = Open(result);
        Assert.Equal("Marker Title 9137", document.Information.Title);
        var text = AllText(document);
        Assert.DoesNotContain("Marker Title", text);
        Assert.StartsWith("First body line", text);
        Assert.Equal("FloatingTools", document.Information.Creator);
    }

    [Fact]
    public void ANoteWithoutBlocksIsOneBlankPage_WithItsTitleInTheMetadata()
    {
        using var document = Open(Export(Note("Empty note")));

        Assert.Equal(1, document.NumberOfPages);
        Assert.Equal("Empty note", document.Information.Title);
        Assert.Empty(document.GetPage(1).Letters);
    }

    [Fact]
    public void AHebrewTitleSurvivesInTheMetadata()
    {
        using var document = Open(Export(Note("דף חוקים", Text("תוכן"))));

        Assert.Equal("דף חוקים", document.Information.Title);
    }

    [Theory]
    [InlineData("Plain English sentence for search.")]
    [InlineData("Total: 3 + 4 = 7; ratio 3/4, 50% done (really)!")]
    [InlineData("שלום עולם")]
    [InlineData("שלום Firefox 123, עולם!")]
    [InlineData("הסכום הוא 12.5% (שנים-עשר וחצי) — \"בסדר\" ו-3/4.")]
    [InlineData("English then עברית then English again")]
    [InlineData("(א) [ב] {ג} <ד> «ה» ‹ו› ≤ז≥")]
    [InlineData("שלום (hello) עולם [world] ו-{x}")]
    [InlineData("English (parens) [brackets] {braces} <angles>")]
    public void ExtractedTextIsLogical_EnglishHebrewAndMixed(string line)
    {
        using var document = Open(Export(Note("Text", Text("Before\n" + line + "\nAfter"))));

        var text = LogicalText(document.GetPage(1));
        Assert.Equal(["Before", line, "After"], text.Split('\n'));
    }

    [Fact]
    public void HebrewWithVowelMarksIsTheSameTextInLogicalOrder()
    {
        // The font maps its precomposed letter+mark glyphs to the Hebrew presentation forms, which
        // are canonically equivalent to the written marks: compared as normalized text.
        const string expected = "לפני שָׁלוֹם אחרי";
        using var document = Open(Export(Note("Niqqud", Text(expected))));

        var actual = Assert.Single(Lines(document.GetPage(1))).Text;
        Assert.Equal(expected.Normalize(System.Text.NormalizationForm.FormD), actual.Normalize(System.Text.NormalizationForm.FormD));
    }

    [Fact]
    public void HebrewWordsAreNeverStoredReversed()
    {
        using var document = Open(Export(Note("Hebrew", Text("שלום עולם ושוב שלום"))));

        var text = AllText(document);
        Assert.Contains("שלום", text);
        Assert.DoesNotContain(Reverse("שלום"), text);
        Assert.DoesNotContain(Reverse("עולם"), text);
    }

    [Fact]
    public void WrappedParagraphsKeepTheirWordsInLogicalOrder()
    {
        string[] hebrewWords = ["שלום", "עולם", "בדיקה", "טקסט", "ארוך", "מאוד", "עוד", "מילה", "נוספת", "לסיום"];
        string[] englishWords = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "kappa"];
        var hebrew = string.Join(" ", Enumerable.Range(0, 70).Select(index => hebrewWords[index * 3 % hebrewWords.Length]));
        var english = string.Join(" ", Enumerable.Range(0, 70).Select(index => englishWords[index * 7 % englishWords.Length]));
        using var document = Open(Export(Note("Wrapped", Text(hebrew), Text(english))));

        var lines = Lines(document.GetPage(1));
        Assert.True(lines.Count > 4, "both paragraphs wrap");
        var joined = string.Join(" ", lines.Select(line => line.Text.Trim()));
        Assert.True(joined.Contains(hebrew), joined);
        Assert.True(joined.Contains(english), joined);
    }

    [Fact]
    public void BlankLinesAreKept()
    {
        using var document = Open(Export(Note("Blanks", Text("Top\n\nBottom\nNext"))));

        var lines = Lines(document.GetPage(1));
        Assert.Equal(["Top", "Bottom", "Next"], lines.Select(line => line.Text));
        var gapWithBlank = lines[0].Baseline - lines[1].Baseline;
        var gapWithout = lines[1].Baseline - lines[2].Baseline;
        Assert.True(gapWithBlank > gapWithout * 1.8, $"{gapWithBlank} against {gapWithout}");
    }

    [Fact]
    public void PunctuationAndSymbolsAreKeptExactly()
    {
        const string line = "“Quote” — 100% ‘x’ … ½ © €5 #tag @name a_b *c*";
        using var document = Open(Export(Note("Punctuation", Text(line))));

        Assert.Equal(line, Assert.Single(Lines(document.GetPage(1))).Text);
    }

    [Fact]
    public void Text_IsRealTextInEmbeddedSubsetFonts_NotPictures()
    {
        using var document = Open(Export(Note("Fonts", Text("A paragraph\nשורה בעברית"), Text("More text in a second block."))));

        foreach (var page in Pages(document))
        {
            Assert.Empty(page.GetImages());
            Assert.NotEmpty(page.Letters);
            Assert.All(page.Letters, letter => Assert.Matches("^[A-Z]{6}\\+", letter.FontName));
        }
    }

    [Fact]
    public void OnlyTheRunWhoseFontCannotBeEmbedded_IsDrawnAsOutlines()
    {
        var block = Formatted("Alpha Beta Gamma", [NoteTextMark.FontFamily(6, 4, "Georgia")]);
        NotePdfRender? render = null;
        OnSta(() => render = NotePdfRenderer.Render(
            Note("Outlines", block), NoteTextDefaults.BuiltIn,
            glyphTypeface => !glyphTypeface.FamilyNames.Values.Any(name => name.Contains("Georgia"))));

        using var document = Open(render!.Result);
        var page = document.GetPage(1);
        var line = Assert.Single(Lines(page));
        Assert.Equal("Alpha  Gamma", line.Text); // "Beta" is outlines: not text, but still drawn
        Assert.Empty(page.GetImages());
        Assert.NotEmpty(page.Paths);
        Assert.DoesNotContain(page.Letters, letter => (letter.FontName ?? "").Contains("Georgia"));
    }

    [Fact]
    public void ARenderingFailureIsOneConciseError_AndTheNoteIsUntouched()
    {
        var note = Note("Boom", Text("Fine"));
        NoteExportResult? result = null;

        var exception = Assert.Throws<InvalidOperationException>(() => OnSta(() =>
            result = NotePdfExporter.Create(note, NoteTextDefaults.BuiltIn, _ => throw new NotSupportedException("font policy failed"))));

        Assert.Null(result);
        Assert.Contains("PDF", exception.Message);
        Assert.IsType<NotSupportedException>(exception.InnerException);
        Assert.Equal("Fine", Assert.IsType<TextNoteBlock>(note.Blocks[0]).Text);
        Assert.Equal("Boom", note.Title);
    }

    [Fact]
    public void TheExporterRefusesNothingButNull()
    {
        Assert.Throws<ArgumentNullException>(() => NotePdfExporter.Create(null!));
        Assert.Throws<ArgumentNullException>(() => NotePdfExporter.Create(Note("x"), null!));
    }

    [Fact]
    public void PageFontsAreSubsetsOfTheFontsWpfUsed()
    {
        using var document = Open(Export(Note("Subset", Text("Hello world"), Formatted("Bold words here", [NoteTextMark.Bold(0, 4)]))));

        var names = Pages(document).SelectMany(page => page.Letters).Select(letter => Regex.Replace(letter.FontName ?? "", "^[A-Z]{6}\\+", "")).Distinct().ToList();
        Assert.Contains("SegoeUI", names);
        Assert.Contains("SegoeUI-Bold", names);
    }
}
