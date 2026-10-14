using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.Tests.Services;

/// <summary>N5: exports keep formatting where the destination can say it, and degrade to readable text where it cannot.</summary>
public sealed class FormattingExportTests
{
    private static TextNoteBlock Formatted(string text, NoteTextMark[] marks, NoteParagraphFormat[]? paragraphs = null)
    {
        var block = new TextNoteBlock { Text = text };
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create(marks, paragraphs ?? [], TextUnits.FromBlock(block)), text, false);
        return block;
    }

    private static NoteDocument Note(params NoteBlock[] blocks) =>
        new() { Id = Guid.NewGuid(), Title = "Formatted export", HasManualTitle = true, Blocks = new ObservableCollection<NoteBlock>(blocks) };

    private static TextNoteBlock EveryKind() => Formatted("Bold Ital Big Serif Link plain\nCentered line",
        [
            NoteTextMark.Bold(0, 4), NoteTextMark.Italic(5, 4), NoteTextMark.FontSize(10, 3, 20),
            NoteTextMark.FontFamily(14, 5, "Georgia"), NoteTextMark.Link(20, 4, "https://example.com/page")
        ],
        [new NoteParagraphFormat { Index = 1, Align = "center" }]);

    // ------------------------------------------------------------------ Word

    [Fact]
    public void Word_KeepsBoldItalicSizeFamilyLinksAndAlignment_AsValidOpenXml()
    {
        var result = NoteWordExporter.Create(Note(EveryKind()));
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var errors = new OpenXmlValidator().Validate(document).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(error => $"{error.Description} {error.Path?.XPath}")));

        var mainPart = document.MainDocumentPart!;
        var paragraphs = mainPart.Document!.Body!.Elements<W.Paragraph>().Skip(1).ToList(); // after the title
        W.Run Run(string text) => paragraphs[0].Descendants<W.Run>().Single(run => run.InnerText == text);

        Assert.NotNull(Run("Bold").RunProperties!.Bold);
        Assert.NotNull(Run("Ital").RunProperties!.Italic);
        Assert.Equal("40", Run("Big").RunProperties!.FontSize!.Val!.Value);               // 20pt in half-points
        Assert.Equal("Georgia", Run("Serif").RunProperties!.RunFonts!.Ascii!.Value);
        Assert.Equal("22", Run(" plain").RunProperties!.FontSize!.Val!.Value);            // Notes' own size
        Assert.Null(Run(" plain").RunProperties!.Bold);

        var hyperlink = paragraphs[0].Descendants<W.Hyperlink>().Single();
        Assert.Equal("Link", hyperlink.InnerText);
        var relationship = mainPart.HyperlinkRelationships.Single(link => link.Id == hyperlink.Id);
        Assert.Equal("https://example.com/page", relationship.Uri.ToString());
        Assert.True(relationship.IsExternal);

        Assert.Equal(W.JustificationValues.Left, paragraphs[0].ParagraphProperties!.Justification!.Val!.Value); // Auto, English
        Assert.Equal(W.JustificationValues.Center, paragraphs[1].ParagraphProperties!.Justification!.Val!.Value);
    }

    [Fact]
    public void Word_AnExplicitAlignmentOfHebrewTextIsPhysical_AutoKeepsTheValidatedDefault()
    {
        var hebrew = Formatted("שורה ראשונה\nשורה שנייה", [], [new NoteParagraphFormat { Index = 1, Align = "left" }]);
        var result = NoteWordExporter.Create(Note(hebrew));
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var paragraphs = document.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().Skip(1).ToList();

        Assert.Null(paragraphs[0].ParagraphProperties!.Justification);  // as N4 validated: no override
        Assert.Null(paragraphs[0].ParagraphProperties!.BiDi);
        Assert.Equal(W.JustificationValues.Left, paragraphs[1].ParagraphProperties!.Justification!.Val!.Value);
        Assert.All(paragraphs.SelectMany(paragraph => paragraph.Descendants<W.Run>()), run => Assert.NotNull(run.RunProperties!.RightToLeftText));
    }

    [Fact]
    public void Word_AnUnformattedBlock_IsExportedExactlyAsBefore()
    {
        var plain = new TextNoteBlock { Text = "Plain line\nSecond" };
        var result = NoteWordExporter.Create(Note(plain));
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var paragraphs = document.MainDocumentPart!.Document!.Body!.Elements<W.Paragraph>().Skip(1).ToList();
        Assert.Equal(["Plain line", "Second"], paragraphs.Select(paragraph => paragraph.InnerText));
        Assert.All(paragraphs, paragraph => Assert.Single(paragraph.Descendants<W.Run>()));
        Assert.Empty(document.MainDocumentPart.HyperlinkRelationships);
    }

    // ------------------------------------------------------------------ PDF

    [Fact]
    public void Pdf_LinesShowTheFormatting_AndAlignedLinesUseTheFullWidth() => RunInSta(() =>
    {
        var paragraphs = FormattedTextExport.Paragraphs(EveryKind());
        var first = NotePdfTextLayout.CreateTextBlock(paragraphs[0], FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14.6);
        Run Run(string text) => first.Inlines.OfType<Run>().Single(run => run.Text == text);

        Assert.Equal(FontWeights.Bold, Run("Bold").FontWeight);
        Assert.Equal(FontStyles.Italic, Run("Ital").FontStyle);
        Assert.Equal(20 * 96d / 72d, Run("Big").FontSize, 3);
        Assert.Equal("Georgia, Segoe UI", Run("Serif").FontFamily.Source);
        Assert.Equal(TextDecorations.Underline, Run("Link").TextDecorations);
        Assert.Equal(TextAlignment.Left, first.TextAlignment);
        Assert.Equal(TextAlignment.Center,
            NotePdfTextLayout.CreateTextBlock(paragraphs[1], FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14.6).TextAlignment);

        using var layout = NotePdfTextLayout.Create("English", paragraphs, 500, new Typeface("Segoe UI"), 14.6);
        Assert.True(layout.Lines[0].Width < 500);           // Auto: the text's own width, at the start edge
        Assert.Equal(500, layout.Lines[1].Width, 3);        // explicitly aligned: across the whole width
        Assert.Equal(0, layout.Lines[1].X, 3);

        var pdf = NotePdfExporter.Create(Note(EveryKind()));
        Assert.True(pdf.Content.Length > 1000);
        return 0;
    });

    // ------------------------------------------------------------------ Markdown

    private static string Markdown(params NoteBlock[] blocks) =>
        Encoding.UTF8.GetString(NoteMarkdownExporter.Create(Note(blocks), "note").Content);

    private static string Body(string markdown) =>
        string.Join(Environment.NewLine, markdown.Split(Environment.NewLine).Skip(2)).TrimEnd();

    [Fact]
    public void Markdown_BoldItalicAndLinks_AreStandardMarkdown()
    {
        var block = Formatted("Bold and italic and a link here",
            [NoteTextMark.Bold(0, 4), NoteTextMark.Italic(9, 6), NoteTextMark.Link(22, 4, "https://example.com/wiki/A_(b)")]);

        Assert.Equal(@"**Bold** and *italic* and a [link](https://example.com/wiki/A_\(b\)) here", Body(Markdown(block)));
    }

    [Fact]
    public void Markdown_OverlapsNest_AndWhitespaceStaysOutsideTheDelimiters()
    {
        var overlap = Formatted("aaaaa bbbbb ccccc", [NoteTextMark.Bold(0, 11), NoteTextMark.Italic(6, 11)]);
        Assert.Equal("**aaaaa *bbbbb*** *ccccc*", Body(Markdown(overlap)));

        var trailing = Formatted("word next", [NoteTextMark.Bold(0, 5)]);
        Assert.Equal("**word** next", Body(Markdown(trailing)));

        var linkInBold = Formatted("see the docs now", [NoteTextMark.Bold(0, 12), NoteTextMark.Link(8, 4, "https://d.example/")]);
        Assert.Equal("**see the** [**docs**](https://d.example/) now", Body(Markdown(linkInBold)));
    }

    [Fact]
    public void Markdown_FormattingAroundFormulas_AndOnSeveralLines()
    {
        var block = Formatted("a $x^{2}$ b\nplain *star*", [NoteTextMark.Bold(0, 5)]);
        Assert.Equal("**a $x^{2}$ b**  " + Environment.NewLine + "plain \\*star\\*", Body(Markdown(block)));
    }

    [Fact]
    public void Markdown_SizeFamilyAndAlignment_DegradeToThePlainReadableText()
    {
        var formatted = Formatted("Big serif 1. item", [NoteTextMark.FontSize(0, 3, 30), NoteTextMark.FontFamily(4, 5, "Georgia")],
            [new NoteParagraphFormat { Index = 0, Align = "center" }]);
        var plain = new TextNoteBlock { Text = "Big serif 1. item" };

        Assert.Equal(Body(Markdown(plain)), Body(Markdown(formatted)));
        Assert.DoesNotContain("Georgia", Markdown(formatted));
        Assert.DoesNotContain("<", Markdown(formatted));
    }

    private static T RunInSta<T>(Func<T> action)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception exception) { error = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
        return result!;
    }
}
