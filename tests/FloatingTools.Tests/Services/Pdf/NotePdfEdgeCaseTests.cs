using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Persistence;
using UglyToad.PdfPig.Actions;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>N8B: the corners of a note's content: line breaks, odd characters, very long words, and the block types that are not text.</summary>
[Collection(PdfExportCollection.Name)]
public sealed class NotePdfEdgeCaseTests
{
    [Fact]
    public void WindowsAndUnixLineBreaksGiveTheSameLines()
    {
        using var crlf = Open(Export(Note("Crlf", Text("one\r\ntwo\r\n\r\nthree"))));
        using var lf = Open(Export(Note("Lf", Text("one\ntwo\n\nthree"))));

        Assert.Equal(["one", "two", "three"], Lines(crlf.GetPage(1)).Select(line => line.Text));
        Assert.Equal(Lines(lf.GetPage(1)).Select(line => line.Text), Lines(crlf.GetPage(1)).Select(line => line.Text));
    }

    [Fact]
    public void CharactersOutsideTheBasicPlaneExportWithoutLosingTheirNeighbours()
    {
        using var document = Open(Export(Note("Astral", Text("Before 😀 𝒜 after"))));

        var text = LogicalText(document.GetPage(1));
        Assert.StartsWith("Before", text);
        Assert.EndsWith("after", text);
    }

    [Fact]
    public void ATabKeepsTheWordsAroundItApartAndInOrder()
    {
        using var document = Open(Export(Note("Tab", Text("Left\tRight"))));

        var text = LogicalText(document.GetPage(1));
        Assert.StartsWith("Left", text);
        Assert.EndsWith("Right", text);
    }

    [Fact]
    public void AVeryLongWordIsBrokenAtTheMarginNotDrawnOutsideThePage()
    {
        using var document = Open(Export(Note("Long word", Text(new string('W', 400)))));

        foreach (var letter in document.GetPage(1).Letters)
        {
            Assert.InRange(letter.BoundingBox.Left, Margin - 1, A4Width - Margin + 1);
            Assert.InRange(letter.BoundingBox.Right, Margin - 1, A4Width - Margin + 1);
        }

        Assert.Equal(400, document.GetPage(1).Letters.Count(letter => letter.Value == "W"));
    }

    [Fact]
    public void ABlockFromANewerBuildIsAPlaceholderLine()
    {
        var unknown = new UnknownNoteBlock(System.Text.Json.JsonDocument.Parse("""{ "$type": "documentV9", "id": "00000000-0000-0000-0000-000000000001" }""").RootElement);

        using var document = Open(Export(Note("Unknown", Text("Before"), unknown, Text("After"))));

        Assert.Equal(["Before", $"[{NotesCompatibility.ExportPlaceholder}]", "After"], Lines(document.GetPage(1)).Select(line => line.Text));
    }

    [Fact]
    public void ALinkListShowsItsNames_AndOnlySafeLinksAreClickable()
    {
        var list = new LinkListNoteBlock();
        list.Items.Add(new NoteLinkItem { Url = "https://example.com/one", DisplayName = "First link" });
        list.Items.Add(new NoteLinkItem { Url = "https://example.com/two" });
        list.Items.Add(new NoteLinkItem { Url = "ftp://example.com/three", DisplayName = "Not clickable" });
        list.Items.Add(new NoteLinkItem { Url = "https://example.com/he", DisplayName = "קישור בעברית" });

        using var document = Open(Export(Note("Links", list)));

        var page = document.GetPage(1);
        Assert.Equal(["First link", "https://example.com/two", "Not clickable", "קישור בעברית"], Lines(page).Select(line => line.Text));
        var uris = page.GetAnnotations().Select(annotation => Assert.IsType<UriAction>(annotation.Action).Uri).ToList();
        Assert.Equal(["https://example.com/one", "https://example.com/two", "https://example.com/he"], uris);
    }

    [Fact]
    public void ABlockWhoseFormattingIsStaleOrOpaqueExportsAsPlainText()
    {
        var block = Formatted("Plain after an edit", [NoteTextMark.Bold(0, 5)]);
        block.Text = "Plain after an edit, longer now"; // the formatting no longer describes the text and is dropped

        using var document = Open(Export(Note("Stale", block)));

        var line = Assert.Single(Lines(document.GetPage(1)));
        Assert.Equal("Plain after an edit, longer now", line.Text);
        Assert.All(line.Letters, letter => Assert.DoesNotContain("Bold", letter.FontName));
    }

    [Fact]
    public void ManyEmptyAndWhitespaceBlocksStillGiveAValidDocument()
    {
        using var document = Open(Export(Note("Blanks", Text(""), Text("   "), Text("\n\n"), new FormulaNoteBlock(), Text("x"))));

        Assert.True(document.NumberOfPages >= 1);
        Assert.Contains("x", LogicalText(document.GetPage(1)));
    }
}
