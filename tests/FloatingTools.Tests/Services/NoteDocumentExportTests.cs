using System.IO;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using FloatingTools.Tests.Services.Pdf;
using static FloatingTools.Tests.Services.Pdf.PdfTestSupport;

namespace FloatingTools.Tests.Services;

/// <summary>
/// N9: every export shows a document block as one readable line, "Document: name.pdf", in its
/// place among the note's blocks — the PDF itself is never embedded, and no path (the
/// original's or the Notes copy's) is ever written.
/// </summary>
[Collection(PdfExportCollection.Name)]
public sealed class NoteDocumentExportTests
{
    private const string AssetName = "0123456789abcdef0123456789abcdef.pdf";

    private static NoteDocument Sample(string fileName = "Probability Lecture.pdf") => Note("Exported",
        Text("Before the document"),
        new DocumentNoteBlock { AssetFileName = AssetName, FileName = fileName, Size = 12345, AssetPath = $@"C:\Users\someone\AppData\Local\FloatingTools\notes-assets\{AssetName}" },
        Text("After the document"));

    private static void AssertNoPaths(string text)
    {
        Assert.DoesNotContain(AssetName, text);
        Assert.DoesNotContain("notes-assets", text);
        Assert.DoesNotContain(@"C:\", text);
        Assert.DoesNotContain("AppData", text);
    }

    [Fact]
    public void Pdf_ShowsTheDocumentAsVectorText_InItsPlace()
    {
        using var document = Open(Export(Sample()));

        var text = AllText(document);
        Assert.Contains("Document: Probability Lecture.pdf", text);
        Assert.True(text.IndexOf("Before the document", StringComparison.Ordinal) < text.IndexOf("Document:", StringComparison.Ordinal));
        Assert.True(text.IndexOf("Document:", StringComparison.Ordinal) < text.IndexOf("After the document", StringComparison.Ordinal));
        AssertNoPaths(text);
        Assert.Empty(Pages(document).SelectMany(page => page.GetImages())); // the PDF is not embedded as anything
    }

    [Fact]
    public void Pdf_AHebrewFileName_IsText()
    {
        using var document = Open(Export(Sample("סיכום Lecture 3.pdf")));

        var text = AllText(document);
        Assert.Contains("Document:", text);
        Assert.Contains("Lecture 3.pdf", text);
    }

    [Fact]
    public void Word_ShowsTheDocumentAsAParagraph_InItsPlace()
    {
        var result = NoteWordExporter.Create(Sample(), NoteTextDefaults.BuiltIn);
        using var stream = new MemoryStream(result.Content);
        using var word = WordprocessingDocument.Open(stream, false);

        var paragraphs = word.MainDocumentPart!.Document!.Body!.Elements<DocumentFormat.OpenXml.Wordprocessing.Paragraph>().Select(paragraph => paragraph.InnerText).ToList();
        var index = paragraphs.IndexOf("Document: Probability Lecture.pdf");
        Assert.True(index > 0, string.Join(" | ", paragraphs));
        Assert.Equal("Before the document", paragraphs[index - 1]);
        Assert.Equal("After the document", paragraphs[index + 1]);
        AssertNoPaths(string.Join("\n", paragraphs));
        Assert.Empty(word.MainDocumentPart!.ImageParts);
        Assert.Empty(word.MainDocumentPart.EmbeddedPackageParts);
    }

    [Fact]
    public void Markdown_ShowsTheDocumentAsALine_InItsPlace()
    {
        var result = NoteMarkdownExporter.Create(Sample(), "exported");
        var markdown = Encoding.UTF8.GetString(result.Content);

        Assert.Contains("Document: Probability Lecture.pdf", markdown);
        Assert.True(markdown.IndexOf("Before the document", StringComparison.Ordinal) < markdown.IndexOf("Document:", StringComparison.Ordinal));
        Assert.True(markdown.IndexOf("Document:", StringComparison.Ordinal) < markdown.IndexOf("After the document", StringComparison.Ordinal));
        AssertNoPaths(markdown);
        Assert.False(IsZip(result.Content)); // plain Markdown: no files go with it
    }

    private static bool IsZip(byte[] content)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
