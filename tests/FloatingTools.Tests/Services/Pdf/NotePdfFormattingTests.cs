using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using UglyToad.PdfPig.Actions;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>N8B: the formatting a note shows (character styles, alignment, direction, links) is what the PDF draws.</summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfFormattingTests
{
    private const double BodyPoints = 11.25;
    private static readonly (double R, double G, double B) Ink = (0x20 / 255d, 0x21 / 255d, 0x24 / 255d);
    private static readonly (double R, double G, double B) LinkBlue = (0x05 / 255d, 0x63 / 255d, 0xC1 / 255d);

    private static IReadOnlyList<Letter> Slice(PdfLine line, string part)
    {
        var start = line.Text.IndexOf(part, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{part}' is not in '{line.Text}'");
        return line.Letters.Skip(start).Take(part.Length).ToList();
    }

    private static void AssertColor(Letter letter, (double R, double G, double B) expected)
    {
        var (r, g, b) = letter.Color.ToRGBValues();
        Assert.InRange(r, expected.R - 0.02, expected.R + 0.02);
        Assert.InRange(g, expected.G - 0.02, expected.G + 0.02);
        Assert.InRange(b, expected.B - 0.02, expected.B + 0.02);
    }

    // ------------------------------------------------------------------ character styles

    [Fact]
    public void BoldItalicSizeAndFamilyAreDrawnAsFormatted()
    {
        var block = Formatted("Bold Ital Big Serif plain",
        [
            NoteTextMark.Bold(0, 4), NoteTextMark.Italic(5, 4), NoteTextMark.FontSize(10, 3, 20), NoteTextMark.FontFamily(14, 5, "Georgia")
        ]);

        using var document = Open(Export(Note("Styles", block)));

        var line = Assert.Single(Lines(document.GetPage(1)));
        Assert.Equal("Bold Ital Big Serif plain", line.Text);
        Assert.All(Slice(line, "Bold"), letter =>
        {
            Assert.Contains("Bold", letter.FontName);
            Assert.DoesNotContain("Italic", letter.FontName);
            Assert.Equal(BodyPoints, letter.PointSize, 2);
        });
        Assert.All(Slice(line, "Ital"), letter =>
        {
            Assert.Contains("Italic", letter.FontName);
            Assert.DoesNotContain("Bold", letter.FontName);
        });
        Assert.All(Slice(line, "Big"), letter => Assert.Equal(20, letter.PointSize, 2));
        Assert.All(Slice(line, "Serif"), letter => Assert.Contains("Georgia", letter.FontName));
        Assert.All(Slice(line, "plain"), letter =>
        {
            Assert.Contains("SegoeUI", letter.FontName);
            Assert.DoesNotContain("Bold", letter.FontName);
            Assert.DoesNotContain("Italic", letter.FontName);
            Assert.Equal(BodyPoints, letter.PointSize, 2);
            AssertColor(letter, Ink);
        });
    }

    [Fact]
    public void UnformattedTextUsesTheNotesDefaults_ExplicitFormattingWins()
    {
        var block = Formatted("Plain text Mono18\nRight line",
            [NoteTextMark.FontFamily(11, 6, "Courier New"), NoteTextMark.FontSize(11, 6, 18)],
            [new NoteParagraphFormat { Index = 1, Align = "right" }]);
        var defaults = new NoteTextDefaults("Georgia", 14, NoteParagraphAlignment.Center);

        using var document = Open(Export(Note("Defaults", block), defaults));

        var lines = Lines(document.GetPage(1));
        Assert.Equal(["Plain text Mono18", "Right line"], lines.Select(line => line.Text));
        Assert.All(Slice(lines[0], "Plain text "), letter =>
        {
            Assert.Contains("Georgia", letter.FontName);
            Assert.Equal(14, letter.PointSize, 2);
        });
        Assert.All(Slice(lines[0], "Mono18"), letter =>
        {
            Assert.Contains("CourierNew", letter.FontName);
            Assert.Equal(18, letter.PointSize, 2);
        });
        Assert.InRange((lines[0].Left + lines[0].Right) / 2, A4Width / 2 - 4, A4Width / 2 + 4); // the default alignment
        Assert.InRange(lines[1].Right, A4Width - Margin - 4, A4Width - Margin + 1);              // its own
    }

    [Fact]
    public void BoldAndLinkAndSizeSurviveALineWrap()
    {
        var words = string.Join(" ", Enumerable.Repeat("wrapping", 40));
        var block = Formatted(words, [NoteTextMark.Bold(0, words.Length), NoteTextMark.FontSize(0, words.Length, 14)]);

        using var document = Open(Export(Note("Wrap", block)));

        var lines = Lines(document.GetPage(1));
        Assert.True(lines.Count >= 3);
        Assert.All(lines.SelectMany(line => line.Letters), letter =>
        {
            Assert.Contains("Bold", letter.FontName);
            Assert.Equal(14, letter.PointSize, 2);
        });
    }

    // ------------------------------------------------------------------ alignment and direction

    [Theory]
    [InlineData("English line of text", null, "left")]
    [InlineData("English line of text", "left", "left")]
    [InlineData("English line of text", "center", "center")]
    [InlineData("English line of text", "right", "right")]
    [InlineData("שורה בעברית עם טקסט", null, "right")]
    [InlineData("שורה בעברית עם טקסט", "left", "left")]
    [InlineData("שורה בעברית עם טקסט", "center", "center")]
    [InlineData("שורה בעברית עם טקסט", "right", "right")]
    [InlineData("שלום Firefox 123", null, "right")]
    [InlineData("Hello שלום", "right", "right")]
    public void ParagraphAlignmentIsPhysical_AutoFollowsTheTextDirection(string text, string? align, string expected)
    {
        var block = Formatted(text, [], align is null ? [] : [new NoteParagraphFormat { Index = 0, Align = align }]);

        using var document = Open(Export(Note("Alignment", block)));

        var line = Assert.Single(Lines(document.GetPage(1)));
        switch (expected)
        {
            case "left":
                Assert.InRange(line.Left, Margin - 1, Margin + 4);
                break;
            case "right":
                Assert.InRange(line.Right, A4Width - Margin - 4, A4Width - Margin + 1);
                break;
            default:
                Assert.InRange((line.Left + line.Right) / 2, A4Width / 2 - 4, A4Width / 2 + 4);
                break;
        }
    }

    [Fact]
    public void EachParagraphOfABlockKeepsItsOwnAlignment()
    {
        var block = Formatted("one\ntwo\nthree\nfour",
            [],
            [
                new NoteParagraphFormat { Index = 1, Align = "center" },
                new NoteParagraphFormat { Index = 2, Align = "right" },
                new NoteParagraphFormat { Index = 3, Align = "left" }
            ]);

        using var document = Open(Export(Note("Mixed", block)));

        var lines = Lines(document.GetPage(1));
        Assert.Equal(["one", "two", "three", "four"], lines.Select(line => line.Text));
        Assert.InRange(lines[0].Left, Margin - 1, Margin + 4);
        Assert.InRange((lines[1].Left + lines[1].Right) / 2, A4Width / 2 - 4, A4Width / 2 + 4);
        Assert.InRange(lines[2].Right, A4Width - Margin - 4, A4Width - Margin + 1);
        Assert.InRange(lines[3].Left, Margin - 1, Margin + 4);
    }

    [Theory]
    [InlineData("׳ Hello שלום\nAnother line", false)]
    [InlineData("é שלום Firefox\nEnglish continuation", true)]
    [InlineData("שלום Firefox 123\nhttps://example.com", true)]
    [InlineData("English שלום\nעברית", false)]
    [InlineData("שלום ראשון\n\nEnglish third", true)]
    public void EveryLineOfABlockFollowsItsDirection(string text, bool expectedRtl)
    {
        using var document = Open(Export(Note("Direction", Text(text))));

        var lines = Lines(document.GetPage(1));
        Assert.Equal(text.Split('\n').Count(line => line.Length > 0), lines.Count);
        foreach (var line in lines)
        {
            if (expectedRtl) Assert.InRange(line.Right, A4Width - Margin - 4, A4Width - Margin + 1);
            else Assert.InRange(line.Left, Margin - 1, Margin + 4);
        }
    }

    [Fact]
    public void AdjacentBlocksKeepIndependentDirections()
    {
        using var document = Open(Export(Note("Blocks", Text("עברית בבלוק ראשון"), Text("English in the second block"), Text("שוב עברית"))));

        var lines = Lines(document.GetPage(1));
        Assert.InRange(lines[0].Right, A4Width - Margin - 4, A4Width - Margin + 1);
        Assert.InRange(lines[1].Left, Margin - 1, Margin + 4);
        Assert.InRange(lines[2].Right, A4Width - Margin - 4, A4Width - Margin + 1);
    }

    // ------------------------------------------------------------------ links

    [Fact]
    public void ALinkIsBlueUnderlinedAndAUriAnnotationOverItsLetters()
    {
        var block = Formatted("Visit the site now", [NoteTextMark.Link(10, 4, "https://example.com/a?b=1")]);

        using var document = Open(Export(Note("Link", block)));

        var page = document.GetPage(1);
        var line = Assert.Single(Lines(page));
        var annotation = Assert.Single(page.GetAnnotations(), item => item.Type == AnnotationType.Link);
        Assert.Equal("https://example.com/a?b=1", Assert.IsType<UriAction>(annotation.Action).Uri);
        var linkLetters = Slice(line, "site");
        Assert.All(linkLetters, letter =>
        {
            AssertColor(letter, LinkBlue);
            Assert.True(Covers(annotation.Rectangle, letter.BoundingBox.Centroid), "the annotation covers the letter");
        });
        Assert.All(Slice(line, "Visit the "), letter => AssertColor(letter, Ink));
        Assert.All(Slice(line, " now"), letter => AssertColor(letter, Ink));
        Assert.NotEmpty(page.Paths); // the underline
    }

    [Fact]
    public void ANoteWithoutLinksHasNoAnnotations()
    {
        using var document = Open(Export(Note("Plain", Text("No links here, only https://example.com as text."))));

        Assert.Empty(document.GetPage(1).GetAnnotations());
    }

    [Fact]
    public void OnlyHttpAndHttpsLinksAreAnnotated()
    {
        var block = Formatted("first second third",
        [
            NoteTextMark.Link(0, 5, "https://example.com/one"), NoteTextMark.Link(6, 6, "ftp://example.com/two"),
            NoteTextMark.Link(13, 5, "javascript:alert(1)")
        ]);

        using var document = Open(Export(Note("Schemes", block)));

        var uris = document.GetPage(1).GetAnnotations().Select(item => Assert.IsType<UriAction>(item.Action).Uri).ToList();
        Assert.Equal(["https://example.com/one"], uris);
    }

    [Fact]
    public void AHebrewLinkInsideHebrewTextIsCoveredToo()
    {
        const string text = "ראו את האתר הרשמי עכשיו בבקשה";
        var start = text.IndexOf("האתר הרשמי", StringComparison.Ordinal);
        var block = Formatted(text, [NoteTextMark.Link(start, "האתר הרשמי".Length, "https://example.com/he")]);

        using var document = Open(Export(Note("Hebrew link", block)));

        var page = document.GetPage(1);
        var line = Assert.Single(Lines(page));
        Assert.Equal(text, line.Text);
        var annotation = Assert.Single(page.GetAnnotations());
        Assert.Equal("https://example.com/he", Assert.IsType<UriAction>(annotation.Action).Uri);
        var linkLetters = line.Letters.Where(letter => !letter.Value.Trim().Equals(string.Empty) && IsBlue(letter)).ToList();
        Assert.Equal("האתר הרשמי".Replace(" ", ""), string.Concat(linkLetters.Select(letter => letter.Value)));
        Assert.All(linkLetters, letter => Assert.True(Covers(annotation.Rectangle, letter.BoundingBox.Centroid)));
        Assert.All(line.Letters.Where(letter => letter.Value.Trim().Length > 0 && !IsBlue(letter)), letter =>
            Assert.False(Covers(annotation.Rectangle, letter.BoundingBox.Centroid)));
    }

    [Fact]
    public void ALongLinkThatWrapsIsCoveredLineByLine()
    {
        var link = string.Join(" ", Enumerable.Repeat("long-link-text", 30));
        var block = Formatted("Start " + link + " end", [NoteTextMark.Link(6, link.Length, "https://example.com/long")]);

        using var document = Open(Export(Note("Long link", block)));

        var page = document.GetPage(1);
        var annotations = page.GetAnnotations().ToList();
        Assert.True(annotations.Count >= 3, $"{annotations.Count} annotations");
        Assert.All(annotations, annotation => Assert.Equal("https://example.com/long", Assert.IsType<UriAction>(annotation.Action).Uri));
        AssertEveryBlueLetterIsCovered(page);
    }

    [Fact]
    public void ALinkThatContinuesOnTheNextPageIsCoveredOnBothPages()
    {
        var link = string.Join(" ", Enumerable.Repeat("link-across-pages", 40));
        var splitSomewhere = false;
        for (var before = 18; before <= 30; before++)
        {
            var text = string.Join("\n", Enumerable.Range(1, before).Select(index => $"Filler {index}")) + "\n" + link;
            var block = Formatted(text, [NoteTextMark.Link(text.Length - link.Length, link.Length, "https://example.com/pages")]);

            using var document = Open(Export(Note("Pages", block)));

            var pagesWithLink = Pages(document).Where(page => page.Letters.Any(IsBlue)).ToList();
            foreach (var page in pagesWithLink) AssertEveryBlueLetterIsCovered(page);
            splitSomewhere |= pagesWithLink.Count > 1;
        }

        Assert.True(splitSomewhere, "one of the layouts puts the link across a page break");
    }

    private static bool Covers(PdfRectangle rectangle, PdfPoint point) =>
        point.X >= rectangle.Left && point.X <= rectangle.Right && point.Y >= rectangle.Bottom && point.Y <= rectangle.Top;

    private static bool IsBlue(Letter letter)
    {
        var (r, _, b) = letter.Color.ToRGBValues();
        return b > 0.6 && r < 0.2;
    }

    private static void AssertEveryBlueLetterIsCovered(Page page)
    {
        var rectangles = page.GetAnnotations().Select(annotation => annotation.Rectangle).ToList();
        foreach (var letter in page.Letters.Where(letter => letter.Value.Trim().Length > 0 && IsBlue(letter)))
            Assert.Contains(rectangles, rectangle => Covers(rectangle, letter.BoundingBox.Centroid));
    }
}
