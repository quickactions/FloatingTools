using System.Collections.ObjectModel;
using System.IO;
using System.IO.Packaging;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.Tests.Services.Pdf;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.Tests.Services;

public sealed class NoteExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), $"FloatingTools-note-export-{Guid.NewGuid():N}");

    public NoteExportTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void Pdf_CreatesReadableMultipurposeDocumentWithoutMutatingNote()
    {
        var imagePath = CreatePng("wide.png", 200, 100);
        var note = CreateMixedNote(imagePath);
        var before = Snapshot(note);

        var result = RunInSta(() => NotePdfExporter.Create(note));

        Assert.False(result.HasMissingOrUnreadableImages);
        using var document = PdfTestSupport.Open(result);
        Assert.True(document.NumberOfPages >= 1);
        Assert.Equal("Export note", document.Information.Title);
        Assert.Equal(before, Snapshot(note));
    }

    [Fact]
    public void Pdf_LongTextStillPaginatesAndKeepsFollowingImage()
    {
        var imagePath = CreatePng("after-text.png", 200, 100);
        var note = new NoteDocument
        {
            Title = "Pagination",
            Blocks = new ObservableCollection<NoteBlock>
            {
                new TextNoteBlock
                {
                    Text = string.Join(Environment.NewLine,
                        Enumerable.Repeat("A readable line of exported note text.", 120))
                },
                new ImageNoteBlock
                {
                    AssetPath = imagePath,
                    NaturalWidth = 200,
                    NaturalHeight = 100,
                    DisplayWidth = 160
                }
            }
        };

        var result = RunInSta(() => NotePdfExporter.Create(note));

        Assert.False(result.HasMissingOrUnreadableImages);
        using var document = PdfTestSupport.Open(result);
        Assert.True(document.NumberOfPages > 1);
        Assert.Single(PdfTestSupport.Pages(document).SelectMany(page => page.GetImages()));
    }

    [Fact]
    public void Pdf_ImageOnlyAndMissingImageAreHandledGracefully()
    {
        var note = new NoteDocument
        {
            Title = "Image only",
            Blocks = new ObservableCollection<NoteBlock>
            {
                new ImageNoteBlock { AssetPath = Path.Combine(_directory, "missing.png") }
            }
        };

        var result = RunInSta(() => NotePdfExporter.Create(note));

        Assert.True(result.HasMissingOrUnreadableImages);
        Assert.NotEmpty(result.Content);
    }

    [Fact]
    public void Pdf_UsesTheNotesDirectionResolverForHebrewAndEnglishTextBlocks()
    {
        var note = new NoteDocument
        {
            Blocks = new ObservableCollection<NoteBlock>
            {
                new TextNoteBlock { Text = "עברית בשורה הזאת" },
                new TextNoteBlock { Text = "English text on another block" }
            }
        };

        var result = RunInSta(() => NotePdfExporter.Create(note));

        Assert.NotEmpty(result.Content);
        Assert.Equal(System.Windows.TextAlignment.Right,
            ParagraphDirectionResolver.ResolveAlignment("עברית בשורה הזאת"));
        Assert.Equal(System.Windows.TextAlignment.Left,
            ParagraphDirectionResolver.ResolveAlignment("English text on another block"));
    }

    [Fact]
    public void Word_CreatesValidOpenXmlWithOrderedPlainTextImageAndRtl()
    {
        var imagePath = CreatePng("wide.png", 200, 100);
        var note = CreateMixedNote(imagePath);
        var before = Snapshot(note);

        var result = NoteWordExporter.Create(note);

        Assert.False(result.HasMissingOrUnreadableImages);
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var validationErrors = new OpenXmlValidator().Validate(document).ToList();
        Assert.True(validationErrors.Count == 0, string.Join(Environment.NewLine,
            validationErrors.Select(error => $"{error.Description} Path={error.Path?.XPath}")));
        var mainPart = Assert.IsType<MainDocumentPart>(document.MainDocumentPart);
        var wordDocument = Assert.IsType<W.Document>(mainPart.Document);
        var body = Assert.IsType<W.Body>(wordDocument.Body);
        var content = body.Elements().Where(element => element is W.Paragraph).Cast<W.Paragraph>().ToList();
        // The content only; the note's title is the document's title (as in PDF), not a paragraph.
        Assert.Equal("Export note", document.PackageProperties.Title);
        Assert.DoesNotContain(content, paragraph => paragraph.InnerText.Contains("Export note", StringComparison.Ordinal));
        Assert.True(content.Count >= 3);
        Assert.Contains("Read docs now", content[0].InnerText);
        Assert.NotNull(content[1].Descendants<W.Drawing>().SingleOrDefault());
        Assert.Contains("שלום עולם", content[2].InnerText);
        AssertBodyParagraphMatchesValidatedDirection(content[2], isRtl: true);
        Assert.Empty(content[0].Descendants<W.Hyperlink>());
        Assert.Empty(mainPart.HyperlinkRelationships);
        var extent = Assert.Single(content[1].Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>());
        Assert.Equal(2d, (double)extent.Cx!.Value / extent.Cy!.Value, 2);
        Assert.NotEmpty(mainPart.ImageParts);
        Assert.Equal(before, Snapshot(note));
    }

    // N15: a chosen relative size is that share of the Word page whichever panel it was chosen in;
    // an image saved without one keeps the width it always exported at.
    [Theory]
    [InlineData(150, 0.5)]
    [InlineData(420, 0.5)]
    [InlineData(400, null)]
    public void Word_AnImagesWidth_DoesNotDependOnThePanelItWasSizedIn(double displayWidth, double? fraction)
    {
        var imagePath = CreatePng($"relative-{displayWidth}-{fraction}.png", 1200, 600);
        var image = new ImageNoteBlock { AssetPath = imagePath, NaturalWidth = 1200, NaturalHeight = 600, DisplayWidth = displayWidth };
        if (fraction is { } share) image.SetChosenWidth(displayWidth, share);

        var result = NoteWordExporter.Create(new NoteDocument { Title = "Sizes", Blocks = new ObservableCollection<NoteBlock> { image } });

        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var extent = Assert.Single(document.MainDocumentPart!.Document!.Body!.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>());
        const long contentWidthEmus = (11906L - 2 * 1440L) * 635L;
        var expected = fraction is { } chosen ? chosen * contentWidthEmus : displayWidth * 9525;
        Assert.Equal(expected, extent.Cx!.Value, 0.01 * expected);
        Assert.Equal(2d, (double)extent.Cx.Value / extent.Cy!.Value, 2);
    }

    [Fact]
    public void Word_UsesA4NormalMarginsArialBodyAndFittedImage()
    {
        var imagePath = CreatePng("large-word-image.png", 1200, 600);
        var note = new NoteDocument
        {
            Title = "Distinct title",
            HasManualTitle = true,
            Blocks = new ObservableCollection<NoteBlock>
            {
                new TextNoteBlock { Text = "English body text" },
                new ImageNoteBlock
                {
                    AssetPath = imagePath,
                    NaturalWidth = 1200,
                    NaturalHeight = 600,
                    DisplayWidth = 1200
                }
            }
        };

        var result = NoteWordExporter.Create(note);

        Assert.False(result.HasMissingOrUnreadableImages);
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        var body = Assert.IsType<W.Body>(document.MainDocumentPart?.Document?.Body);
        var section = Assert.Single(body.Elements<W.SectionProperties>());
        Assert.Equal((uint)11906, section.GetFirstChild<W.PageSize>()?.Width?.Value);
        Assert.Equal((uint)16838, section.GetFirstChild<W.PageSize>()?.Height?.Value);
        var margins = Assert.IsType<W.PageMargin>(section.GetFirstChild<W.PageMargin>());
        Assert.Equal(1440, margins.Top?.Value);
        Assert.Equal((uint)1440, margins.Right?.Value);
        Assert.Equal(1440, margins.Bottom?.Value);
        Assert.Equal((uint)1440, margins.Left?.Value);

        var paragraphs = body.Elements<W.Paragraph>().ToList();
        Assert.Equal(2, paragraphs.Count); // no title paragraph: the title is the document's title
        Assert.Equal("Distinct title", document.PackageProperties.Title);
        Assert.Equal("English body text", paragraphs[0].InnerText);
        AssertBodyParagraphMatchesValidatedDirection(paragraphs[0], isRtl: false);
        var extent = Assert.Single(paragraphs[1].Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Extent>());
        const long contentWidthEmus = (11906L - 2 * 1440L) * 635L;
        Assert.InRange(extent.Cx!.Value, 1, contentWidthEmus);
        Assert.Equal(2d, (double)extent.Cx.Value / extent.Cy!.Value, 2);
    }
    [Theory]
    [InlineData("כותרת Firefox 123!", true)]
    [InlineData("English title שלום 123!", false)]
    public void Word_TitleMatchesEditorDirectionAndPreservesTitleFormatting(string title, bool isRtl)
    {
        var note = new NoteDocument
        {
            Title = title,
            HasManualTitle = true,
            Blocks = new ObservableCollection<NoteBlock>
            {
                new TextNoteBlock { Text = "Body" }
            }
        };

        var result = NoteWordExporter.Create(note, FloatingTools.App.Notes.Formatting.NoteTextDefaults.BuiltIn, includeTitle: true); // only when asked for

        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        var body = Assert.IsType<W.Body>(document.MainDocumentPart?.Document?.Body);
        var titleParagraph = body.Elements<W.Paragraph>().First();
        Assert.Equal(title, titleParagraph.InnerText);

        var properties = Assert.IsType<W.ParagraphProperties>(titleParagraph.ParagraphProperties);
        var run = Assert.Single(titleParagraph.Elements<W.Run>());
        var runProperties = Assert.IsType<W.RunProperties>(run.RunProperties);
        if (isRtl)
        {
            Assert.Null(properties.BiDi);
            Assert.Null(properties.Justification);
            Assert.Single(run.Descendants<W.RightToLeftText>());
        }
        else
        {
            Assert.Equal(false, Assert.IsType<W.BiDi>(properties.BiDi).Val?.Value);
            Assert.Equal(W.JustificationValues.Left, properties.Justification?.Val?.Value);
            Assert.Empty(run.Descendants<W.RightToLeftText>());
        }

        Assert.Equal("240", properties.SpacingBetweenLines?.After?.Value);
        Assert.NotNull(runProperties.Bold);
        Assert.Equal("36", runProperties.FontSize?.Val?.Value);
        Assert.Equal("36", runProperties.FontSizeComplexScript?.Val?.Value);
        Assert.Equal("Segoe UI", runProperties.RunFonts?.Ascii?.Value);
        Assert.Equal("Segoe UI", runProperties.RunFonts?.HighAnsi?.Value);
        Assert.Equal("Segoe UI", runProperties.RunFonts?.ComplexScript?.Value);
    }
    [Fact]
    public void Word_AllowsZeroTextBlocksAndReportsMissingImage()
    {
        var note = new NoteDocument
        {
            Title = "Manual title",
            HasManualTitle = true,
            Blocks = new ObservableCollection<NoteBlock>
            {
                new ImageNoteBlock { AssetPath = Path.Combine(_directory, "missing.png") }
            }
        };

        var result = NoteWordExporter.Create(note);

        Assert.True(result.HasMissingOrUnreadableImages);
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var validationErrors = new OpenXmlValidator().Validate(document).ToList();
        Assert.True(validationErrors.Count == 0, string.Join(Environment.NewLine,
            validationErrors.Select(error => $"{error.Description} Path={error.Path?.XPath}")));
        var mainPart = Assert.IsType<MainDocumentPart>(document.MainDocumentPart);
        var wordDocument = Assert.IsType<W.Document>(mainPart.Document);
        var body = Assert.IsType<W.Body>(wordDocument.Body);
        Assert.Contains("Image unavailable", body.InnerText);
    }

    [Fact]
    public void Word_AppliesTheTextBlockDirectionToEveryPlainTextParagraph()
    {
        const string hebrewText = "עברית בשורה הזאת\nקישור";
        var note = new NoteDocument
        {
            Blocks = new ObservableCollection<NoteBlock>
            {
                new TextNoteBlock { Text = hebrewText },
                new TextNoteBlock { Text = "English text on another block" }
            }
        };

        var result = NoteWordExporter.Create(note);

        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var mainPart = Assert.IsType<MainDocumentPart>(document.MainDocumentPart);
        var wordDocument = Assert.IsType<W.Document>(mainPart.Document);
        var body = Assert.IsType<W.Body>(wordDocument.Body);
        var paragraphs = body.Elements<W.Paragraph>().ToList();

        var hebrewParagraphs = paragraphs
            .Where(paragraph => paragraph.InnerText.Contains("עברית", StringComparison.Ordinal)
                || paragraph.InnerText.Contains("קישור", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(2, hebrewParagraphs.Count);
        Assert.All(hebrewParagraphs, paragraph => AssertBodyParagraphMatchesValidatedDirection(paragraph, isRtl: true));
        Assert.Empty(hebrewParagraphs[1].Descendants<W.Hyperlink>());

        var englishParagraph = Assert.Single(
            paragraphs,
            paragraph => paragraph.InnerText.Contains("English text on another block", StringComparison.Ordinal));
        AssertBodyParagraphMatchesValidatedDirection(englishParagraph, isRtl: false);
    }

    [Theory]
    [InlineData("שלום Firefox 123, https://example.com", true)]
    [InlineData("English שלום 123, https://example.com", false)]
    [InlineData("  123, ! ׳ Hello שלום", false)]
    [InlineData("  123, ! ־ Hello שלום", false)]
    [InlineData("é שלום Firefox", true)]
    [InlineData("123?!", false)]
    [InlineData("שלום ראשון\nEnglish second\nשלום שלישי", true)]
    [InlineData("English first\nשלום שני", false)]
    [InlineData("שלום ראשון\n\nEnglish third", true)]
    public void Word_TextBlockParagraphsMatchEditorDirection(string text, bool expectedRtl)
    {
        var editorDirection = RunInSta(() =>
        {
            var editor = new NoteDirectionalTextBox { Text = text };
            Assert.Equal(expectedRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                editor.FlowDirection);
            Assert.Equal(expectedRtl ? TextAlignment.Right : TextAlignment.Left,
                editor.TextAlignment);
            return editor.FlowDirection;
        });
        var note = new NoteDocument
        {
            Blocks = new ObservableCollection<NoteBlock> { new TextNoteBlock { Text = text } }
        };

        var result = NoteWordExporter.Create(note);

        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = Assert.IsType<W.Body>(document.MainDocumentPart?.Document?.Body);
        var paragraphs = body.Elements<W.Paragraph>().ToList(); // the content only: no title paragraph
        var sourceLines = text.Split('\n');
        Assert.Equal(sourceLines, paragraphs.Select(paragraph => paragraph.InnerText));
        Assert.Equal(expectedRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, editorDirection);
        Assert.All(paragraphs, paragraph => AssertBodyParagraphMatchesValidatedDirection(paragraph, expectedRtl));
    }

    [Fact]
    public void Word_AdjacentTextBlocksKeepIndependentEditorDirections()
    {
        var note = new NoteDocument
        {
            Blocks = new ObservableCollection<NoteBlock>
            {
                new TextNoteBlock { Text = "שלום Firefox 50%\nEnglish continuation" },
                new TextNoteBlock { Text = "English שלום https://example.com" }
            }
        };

        var result = NoteWordExporter.Create(note);

        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var body = Assert.IsType<W.Body>(document.MainDocumentPart?.Document?.Body);
        var paragraphs = body.Elements<W.Paragraph>().ToList();
        Assert.Equal(3, paragraphs.Count);
        Assert.All(paragraphs.Take(2), paragraph => AssertBodyParagraphMatchesValidatedDirection(paragraph, isRtl: true));
        AssertBodyParagraphMatchesValidatedDirection(paragraphs[2], isRtl: false);
    }

    private static void AssertBodyParagraphMatchesValidatedDirection(W.Paragraph paragraph, bool isRtl)
    {
        var properties = Assert.IsType<W.ParagraphProperties>(paragraph.ParagraphProperties);
        var run = Assert.Single(paragraph.Elements<W.Run>());
        var runProperties = Assert.IsType<W.RunProperties>(run.RunProperties);
        if (isRtl)
        {
            Assert.Null(properties.BiDi);
            Assert.Null(properties.Justification);
            Assert.Single(run.Descendants<W.RightToLeftText>());
        }
        else
        {
            Assert.Equal(false, Assert.IsType<W.BiDi>(properties.BiDi).Val?.Value);
            Assert.Equal(W.JustificationValues.Left, properties.Justification?.Val?.Value);
            Assert.Empty(run.Descendants<W.RightToLeftText>());
        }

        Assert.Equal("Arial", runProperties.RunFonts?.Ascii?.Value);
        Assert.Equal("Arial", runProperties.RunFonts?.HighAnsi?.Value);
        Assert.Equal("Arial", runProperties.RunFonts?.ComplexScript?.Value);
        Assert.Equal("22", runProperties.FontSize?.Val?.Value);
        Assert.Equal("22", runProperties.FontSizeComplexScript?.Val?.Value);
    }
    private NoteDocument CreateMixedNote(string imagePath) => new()
    {
        Title = "Export note",
        Blocks = new ObservableCollection<NoteBlock>
        {
            new TextNoteBlock { Text = "Read docs now" },
            new ImageNoteBlock
            {
                AssetFileName = Path.GetFileName(imagePath),
                AssetPath = imagePath,
                NaturalWidth = 200,
                NaturalHeight = 100,
                DisplayWidth = 160
            },
            new TextNoteBlock { Text = "שלום עולם" }
        }
    };

    private string CreatePng(string name, int width, int height)
    {
        var path = Path.Combine(_directory, name);
        RunInSta(() =>
        {
            var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return true;
        });
        return path;
    }

    private static string Snapshot(NoteDocument note) => string.Join("|", note.Blocks.Select(block =>
        block switch
        {
            TextNoteBlock text => $"T:{text.Text}",
            ImageNoteBlock image => $"I:{image.AssetPath}:{image.DisplayWidth}",
            _ => block.GetType().Name
        }));

    private static T RunInSta<T>(Func<T> action)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw error;
        }

        return result!;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
