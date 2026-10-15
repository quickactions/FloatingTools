using System.Collections.ObjectModel;
using System.IO;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using PdfSharp.Pdf.IO;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.Tests.Services;

/// <summary>
/// N7: Word and PDF draw text without its own font, size or alignment with the Notes defaults
/// the user set; explicit formatting still wins; at the built-in defaults the output is what
/// the exporters always wrote. Markdown carries no font preferences at all.
/// </summary>
public sealed class NotesDefaultExportTests
{
    private static readonly NoteTextDefaults Custom = new("Georgia", 14, NoteParagraphAlignment.Center);

    private static TextNoteBlock Formatted(string text, NoteTextMark[] marks, NoteParagraphFormat[]? paragraphs = null)
    {
        var block = new TextNoteBlock { Text = text };
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create(marks, paragraphs ?? [], TextUnits.FromBlock(block)), text, false);
        return block;
    }

    private static NoteDocument Note(params NoteBlock[] blocks) =>
        new() { Id = Guid.NewGuid(), Title = "Defaults export", HasManualTitle = true, Blocks = new ObservableCollection<NoteBlock>(blocks) };

    // "Plain text " unformatted, "Mono18" in Courier New 18 pt; the second line is explicitly right.
    private static NoteDocument Mixed() => Note(Formatted("Plain text Mono18\nRight line",
        [NoteTextMark.FontFamily(11, 6, "Courier New"), NoteTextMark.FontSize(11, 6, 18)],
        [new NoteParagraphFormat { Index = 1, Align = "right" }]));

    private static List<W.Paragraph> Body(byte[] docx, out WordprocessingDocument document)
    {
        document = WordprocessingDocument.Open(new MemoryStream(docx), false);
        return document.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().Skip(1).ToList(); // after the title
    }

    [Fact]
    public void Word_UnformattedTextUsesTheNotesDefaults_ExplicitFormattingWins()
    {
        var paragraphs = Body(NoteWordExporter.Create(Mixed(), Custom).Content, out var document);
        using (document)
        {
            Assert.Empty(new OpenXmlValidator().Validate(document));
            W.Run Run(string text) => paragraphs.SelectMany(paragraph => paragraph.Descendants<W.Run>()).Single(run => run.InnerText == text);
            Assert.Equal("Georgia", Run("Plain text ").RunProperties!.RunFonts!.Ascii!.Value);
            Assert.Equal("28", Run("Plain text ").RunProperties!.FontSize!.Val!.Value);   // 14 pt
            Assert.Equal("Courier New", Run("Mono18").RunProperties!.RunFonts!.Ascii!.Value);
            Assert.Equal("36", Run("Mono18").RunProperties!.FontSize!.Val!.Value);
            Assert.Equal(W.JustificationValues.Center, paragraphs[0].ParagraphProperties!.Justification!.Val!.Value); // the default
            Assert.Equal(W.JustificationValues.Right, paragraphs[1].ParagraphProperties!.Justification!.Val!.Value);  // its own
        }
    }

    [Fact]
    public void Word_AtTheBuiltInDefaults_IsExactlyWhatItAlwaysWrote()
    {
        string Xml(byte[] docx)
        {
            using var document = WordprocessingDocument.Open(new MemoryStream(docx), false);
            return document.MainDocumentPart!.Document!.OuterXml;
        }

        Assert.Equal(Xml(NoteWordExporter.Create(Mixed()).Content), Xml(NoteWordExporter.Create(Mixed(), NoteTextDefaults.BuiltIn).Content));
        var paragraphs = Body(NoteWordExporter.Create(Mixed(), NoteTextDefaults.BuiltIn).Content, out var document);
        using (document)
        {
            var plain = paragraphs[0].Descendants<W.Run>().First();
            Assert.Equal("Arial", plain.RunProperties!.RunFonts!.Ascii!.Value);
            Assert.Equal("22", plain.RunProperties!.FontSize!.Val!.Value);
            Assert.Equal(W.JustificationValues.Left, paragraphs[0].ParagraphProperties!.Justification!.Val!.Value);
        }
    }

    [Fact]
    public void Pdf_UnformattedTextIsDrawnAtTheDefaultSize() => RunInSta(() =>
    {
        var text = string.Join("\n", Enumerable.Range(0, 70).Select(index => $"Line {index} of plain text without formatting."));
        int Pages(NoteTextDefaults defaults)
        {
            using var document = PdfReader.Open(new MemoryStream(NotePdfExporter.Create(Note(new TextNoteBlock { Text = text }), defaults).Content), PdfDocumentOpenMode.Import);
            return document.PageCount;
        }

        var builtIn = Pages(NoteTextDefaults.BuiltIn);
        Assert.Equal(builtIn, Pages(new NoteTextDefaults("Segoe UI", 11.25, NoteParagraphAlignment.Center))); // alignment alone moves nothing down
        Assert.True(Pages(new NoteTextDefaults("Segoe UI", 24, NoteParagraphAlignment.Auto)) > builtIn, "a bigger default takes more pages");

    });

    [Fact]
    public void Markdown_CarriesNoFontPreferences()
    {
        var note = Mixed();
        var markdown = NoteMarkdownExporter.Create(note, "note");
        Assert.DoesNotContain("Georgia", System.Text.Encoding.UTF8.GetString(markdown.Content));
        Assert.DoesNotContain("Courier", System.Text.Encoding.UTF8.GetString(markdown.Content));
        Assert.Contains("Plain text Mono18", System.Text.Encoding.UTF8.GetString(markdown.Content));
    }

    private static void RunInSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
