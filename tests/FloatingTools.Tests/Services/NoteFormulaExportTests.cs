using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.Tests.Services;

/// <summary>Formula blocks in Markdown, Word, and PDF exports.</summary>
public sealed class NoteFormulaExportTests
{
    private const string Fraction = @"\frac{a}{b} + \sqrt{x}";
    private const string Broken = @"\frac{a}{\nosuchcommand";

    [Theory]
    [InlineData(Fraction)]
    [InlineData(Broken)]
    [InlineData("a_1 \\\\ b_2 * [x](y) # not a heading")]
    public void Markdown_ExportsTheExactSourceAsDisplayMath(string source)
    {
        var note = Note(new TextNoteBlock { Text = "Before" }, new FormulaNoteBlock { Source = source },
            new TextNoteBlock { Text = "After", PreserveBoundaryBefore = true });

        var markdown = Encoding.UTF8.GetString(NoteMarkdownExporter.Create(note, "Formula").Content);

        var newline = Environment.NewLine;
        Assert.Contains($"{newline}{newline}$${newline}{source}{newline}$${newline}{newline}", markdown);
        Assert.True(markdown.IndexOf("Before", StringComparison.Ordinal) < markdown.IndexOf("$$", StringComparison.Ordinal));
        Assert.True(markdown.IndexOf("$$", StringComparison.Ordinal) < markdown.IndexOf("After", StringComparison.Ordinal));
    }

    [Fact]
    public void Markdown_SkipsEmptyFormulas() =>
        Assert.DoesNotContain("$$", Encoding.UTF8.GetString(
            NoteMarkdownExporter.Create(Note(new FormulaNoteBlock()), "Empty").Content));

    [Fact]
    public void Word_EmbedsAPrintResolutionPictureWithTheLatexAsAltText() => WpfTestApplication.Run(() =>
    {
        var note = Note(new TextNoteBlock { Text = "Before" }, new FormulaNoteBlock { Source = Fraction });

        var result = NoteWordExporter.Create(note);

        Assert.False(result.HasMissingOrUnreadableImages);
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Content), false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        var mainPart = document.MainDocumentPart!;
        var paragraph = mainPart.Document!.Body!.Elements<W.Paragraph>()
            .Single(item => item.Descendants<W.Drawing>().Any());
        Assert.Equal(W.JustificationValues.Center, paragraph.ParagraphProperties!.Justification!.Val!.Value);
        var properties = Assert.Single(paragraph.Descendants<DW.DocProperties>());
        Assert.Equal("Formula", properties.Name!.Value);
        Assert.Equal(Fraction, properties.Description!.Value);

        var image = Assert.Single(mainPart.ImageParts);
        Assert.Equal("image/png", image.ContentType);
        // The package stream is not seekable; WPF decodes PNG reliably from memory.
        using var png = new MemoryStream();
        using (var part = image.GetStream()) part.CopyTo(png);
        png.Position = 0;
        var frame = BitmapDecoder.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var extent = Assert.Single(paragraph.Descendants<DW.Extent>());
        // Print resolution: the picture carries ~300 pixels per placed inch.
        Assert.InRange(frame.PixelWidth / (extent.Cx!.Value / 914400d), 290, 310);
        Assert.Equal((double)frame.PixelWidth / frame.PixelHeight, (double)extent.Cx!.Value / extent.Cy!.Value, 2);
    });

    [Theory]
    [InlineData(Broken, "latex")]
    [InlineData("1 + 2", "asciimath")]
    public void Word_FormulaThatCannotRender_ExportsItsSourceAsText(string source, string syntax) =>
        WpfTestApplication.Run(() =>
        {
            var note = Note(new FormulaNoteBlock { Source = source, Syntax = syntax });

            var result = NoteWordExporter.Create(note);

            Assert.False(result.HasMissingOrUnreadableImages);
            using var document = WordprocessingDocument.Open(new MemoryStream(result.Content), false);
            Assert.Empty(new OpenXmlValidator().Validate(document));
            var mainPart = document.MainDocumentPart!;
            Assert.Empty(mainPart.ImageParts);
            var paragraph = mainPart.Document!.Body!.Elements<W.Paragraph>().Last();
            Assert.Equal(source, paragraph.InnerText);
            Assert.Equal("Consolas", paragraph.Descendants<W.RunFonts>().Single().Ascii!.Value);
        });

    [Fact]
    public void Pdf_DrawsTheFormulaAndKeepsUnrenderableSourceReadable() => WpfTestApplication.Run(() =>
    {
        var withoutFormula = ImageCount(Note(new TextNoteBlock { Text = "Before" }));
        var rendered = ImageCount(Note(new TextNoteBlock { Text = "Before" }, new FormulaNoteBlock { Source = Fraction }));
        var fallback = ImageCount(Note(new TextNoteBlock { Text = "Before" }, new FormulaNoteBlock { Source = Broken }));
        var empty = ImageCount(Note(new TextNoteBlock { Text = "Before" }, new FormulaNoteBlock()));

        Assert.Equal(withoutFormula + 1, rendered);
        Assert.Equal(withoutFormula + 1, fallback);
        Assert.Equal(withoutFormula, empty);
    });

    [Fact]
    public void Exports_NeverPersistDerivedFormulaData() => WpfTestApplication.Run(() =>
    {
        var formula = new FormulaNoteBlock { Source = Fraction };
        var note = Note(formula);

        NoteWordExporter.Create(note);
        NotePdfExporter.Create(note);

        Assert.Equal(Fraction, formula.Source);
        Assert.Equal("latex", formula.Syntax);
        Assert.Single(note.Blocks.OfType<FormulaNoteBlock>());
    });

    private static int ImageCount(NoteDocument note)
    {
        var result = NotePdfExporter.Create(note);
        using var document = PdfReader.Open(new MemoryStream(result.Content), PdfDocumentOpenMode.Import);
        return document.Pages.Cast<PdfPage>().Sum(page =>
            page.Elements.GetDictionary("/Resources")?.Elements.GetDictionary("/XObject")?.Elements.Count ?? 0);
    }

    private static NoteDocument Note(params NoteBlock[] blocks) => new()
    {
        Id = Guid.NewGuid(),
        Title = "Formula export",
        Blocks = new ObservableCollection<NoteBlock>(blocks)
    };
}
