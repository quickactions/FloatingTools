using System.IO;
using System.Windows.Media.Imaging;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;
using M = DocumentFormat.OpenXml.Math;
using FloatingTools.App.Services.NoteWord;

namespace FloatingTools.App.Services;

public static class NoteWordExporter
{
    private const long EmusPerDip = 9525;
    private const uint PageWidthTwips = 11906;
    private const uint PageHeightTwips = 16838;
    private const uint PageMarginTwips = 1440;
    private const long PrintableWidthEmus = (PageWidthTwips - (PageMarginTwips * 2L)) * 635L;

    /// <summary>With the built-in Notes defaults (the app passes the user's own: WindowsNoteExportService).</summary>
    public static NoteExportResult Create(NoteDocument note) => Create(note, NoteTextDefaults.BuiltIn);

    /// <summary>
    /// The note as a Word document: its content only. The note's title is the document's title
    /// (File → Info), not a paragraph of it, as in PDF export; <paramref name="includeTitle"/>
    /// writes it as a first heading too. Text without its own font, size or alignment uses the
    /// Notes <paramref name="defaults"/> (N7). Inline formulas and formula blocks are Word
    /// equations (editable); a formula Word's equations cannot represent here is a picture of
    /// it with its LaTeX as alt text, and one that cannot even be drawn is its LaTeX source.
    /// </summary>
    public static NoteExportResult Create(NoteDocument note, NoteTextDefaults defaults, bool includeTitle = false)
    {
        ArgumentNullException.ThrowIfNull(note);
        using var output = new MemoryStream();
        var hadImageError = false;
        using (var document = WordprocessingDocument.Create(
                   output,
                   WordprocessingDocumentType.Document,
                   autoSave: true))
        {
            document.PackageProperties.Title = GetTitle(note);
            var mainPart = document.AddMainDocumentPart();
            var body = new W.Body();
            mainPart.Document = new W.Document(body);
            if (includeTitle) body.Append(CreateTitleParagraph(GetTitle(note)));

            var ids = new DrawingIds();
            foreach (var block in note.Blocks)
            {
                switch (block)
                {
                    case TextNoteBlock text:
                        var isRtl = ParagraphDirectionResolver.Resolve(text.Text)
                            == System.Windows.FlowDirection.RightToLeft;
                        foreach (var line in FormattedTextExport.ParagraphsWithFormulas(text))
                        {
                            body.Append(CreateFormattedParagraph(mainPart, line, isRtl, defaults, ids));
                        }
                        break;

                    case ImageNoteBlock image:
                        if (TryCreateImageParagraph(mainPart, image, ImageTitlePolicy.GetDisplayTitle(note, image), ids.Next(), out var paragraph))
                        {
                            body.Append(paragraph);
                        }
                        else
                        {
                            hadImageError = true;
                            body.Append(CreateImagePlaceholder());
                        }
                        break;

                    case FormulaNoteBlock formula:
                        if (CreateFormulaParagraph(mainPart, formula, ids.Next()) is { } formulaParagraph)
                        {
                            body.Append(formulaParagraph);
                        }
                        break;

                    case LinkListNoteBlock links when links.Items.Count > 0:
                        var linkText = string.Join(Environment.NewLine, links.Items.Select(item => item.VisibleName));
                        foreach (var slice in EnumerateParagraphs(linkText))
                        {
                            var text = new TextNoteBlock { Text = linkText };
                            body.Append(CreateTextParagraph(mainPart, text, slice, isRtl: false));
                        }
                        break;

                    case UnknownNoteBlock:
                        body.Append(CreatePlaceholder(NotesCompatibility.ExportPlaceholder));
                        break;

                    case DocumentNoteBlock attachedDocument:
                        body.Append(CreateDocumentParagraph(attachedDocument));
                        break;

                    case TableNoteBlock table when table.Rows.Count > 0:
                        body.Append(CreateTable(mainPart, table, defaults, ids));
                        // Two tables in a row would merge into one in Word: a paragraph keeps them apart.
                        body.Append(new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "0" })));
                        break;
                }
            }

            body.Append(new W.SectionProperties(
                new W.PageSize { Width = PageWidthTwips, Height = PageHeightTwips },
                new W.PageMargin
                {
                    Top = (int)PageMarginTwips,
                    Right = PageMarginTwips,
                    Bottom = (int)PageMarginTwips,
                    Left = PageMarginTwips,
                    Header = 0,
                    Footer = 0,
                    Gutter = 0
                }));
            mainPart.Document.Save();
        }

        return new NoteExportResult(output.ToArray(), hadImageError);
    }

    private static W.Paragraph CreateTitleParagraph(string title)
    {
        var isRtl = ParagraphDirectionResolver.Resolve(title) == System.Windows.FlowDirection.RightToLeft;
        var properties = CreateTitleParagraphProperties(isRtl);
        var runProperties = CreateRunProperties(isRtl, isBold: true, fontSize: "36", fontFamily: "Segoe UI");
        return new W.Paragraph(
            properties,
            new W.Run(runProperties, CreateText(title)));
    }

    // A text block paragraph with its formatting (N5): bold, italic, size (half-points),
    // family, links (a hyperlink relationship each) and an explicit physical alignment.
    // An unformatted paragraph is exactly what this exporter always wrote.
    private static W.Paragraph CreateFormattedParagraph(
        MainDocumentPart mainPart,
        FormattedParagraph source,
        bool isRtl,
        NoteTextDefaults defaults,
        DrawingIds ids)
    {
        var alignment = source.Alignment == NoteParagraphAlignment.Auto ? defaults.Alignment : source.Alignment;
        var paragraph = new W.Paragraph(CreateBodyParagraphProperties(isRtl, alignment));
        W.Hyperlink? link = null;
        string? linkUrl = null;
        foreach (var segment in source.Segments)
        {
            if (segment.Latex is { } latex)
            {
                // An inline formula: a Word equation in the line (never inside a hyperlink).
                link = null;
                paragraph.Append(CreateInlineFormula(mainPart, latex, segment.Style, defaults, ids));
                continue;
            }

            var run = new W.Run(CreateRunProperties(isRtl, segment.Style, defaults), CreateText(segment.Text));
            if (segment.Style.Link is not { } url)
            {
                link = null;
                paragraph.Append(run);
                continue;
            }

            // Consecutive pieces of one link stay one hyperlink.
            if (link is null || linkUrl != url)
            {
                var relationship = mainPart.AddHyperlinkRelationship(new Uri(url, UriKind.Absolute), true);
                link = new W.Hyperlink { Id = relationship.Id, History = true };
                linkUrl = url;
                paragraph.Append(link);
            }

            link.Append(run);
        }

        if (!paragraph.Descendants<W.Run>().Any() && !paragraph.Elements<M.OfficeMath>().Any())
        {
            paragraph.Append(new W.Run(CreateRunProperties(isRtl), CreateText(string.Empty)));
        }

        return paragraph;
    }

    /// <summary>
    /// A note table as a native Word table: the page's width shared by its columns, thin
    /// borders, the header row bold on a light shade and repeated on each page. Cells hold
    /// their paragraphs as body text does (formatting, links, equations). A Hebrew table runs
    /// right to left (w:bidiVisual), so its first column is on the right as in Notes.
    /// </summary>
    private static W.Table CreateTable(MainDocumentPart mainPart, TableNoteBlock table, NoteTextDefaults defaults, DrawingIds ids)
    {
        const string BorderColor = "BFC3C8";
        var columns = table.ColumnCount;
        var printableTwips = (int)(PageWidthTwips - (PageMarginTwips * 2));
        var columnTwips = printableTwips / columns;
        var rightToLeft = Notes.Tables.NoteTables.IsRightToLeft(table);

        var properties = new W.TableProperties();
        if (rightToLeft) properties.Append(new W.BiDiVisual());
        properties.Append(
            new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Pct },
            new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single, Size = 4, Color = BorderColor },
                new W.LeftBorder { Val = W.BorderValues.Single, Size = 4, Color = BorderColor },
                new W.BottomBorder { Val = W.BorderValues.Single, Size = 4, Color = BorderColor },
                new W.RightBorder { Val = W.BorderValues.Single, Size = 4, Color = BorderColor },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4, Color = BorderColor },
                new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4, Color = BorderColor }),
            new W.TableLayout { Type = W.TableLayoutValues.Fixed },
            new W.TableCellMarginDefault(
                new W.TopMargin { Width = "40", Type = W.TableWidthUnitValues.Dxa },
                new W.TableCellLeftMargin { Width = 100, Type = W.TableWidthValues.Dxa },
                new W.BottomMargin { Width = "40", Type = W.TableWidthUnitValues.Dxa },
                new W.TableCellRightMargin { Width = 100, Type = W.TableWidthValues.Dxa }));

        var grid = new W.TableGrid();
        for (var column = 0; column < columns; column++) grid.Append(new W.GridColumn { Width = columnTwips.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        var result = new W.Table(properties, grid);

        for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            var isHeader = rowIndex == 0 && table.HasHeaderRow;
            var row = new W.TableRow();
            if (isHeader) row.Append(new W.TableRowProperties(new W.TableHeader()));
            var cells = table.Rows[rowIndex].Cells;
            for (var column = 0; column < columns; column++)
            {
                var cellProperties = new W.TableCellProperties(
                    new W.TableCellWidth { Width = columnTwips.ToString(System.Globalization.CultureInfo.InvariantCulture), Type = W.TableWidthUnitValues.Dxa });
                if (isHeader) cellProperties.Append(new W.Shading { Val = W.ShadingPatternValues.Clear, Color = "auto", Fill = "F1F3F4" });
                var cell = new W.TableCell(cellProperties);
                var source = column < cells.Count ? cells[column] : new TextNoteBlock();
                var isRtl = ParagraphDirectionResolver.Resolve(source.Text) == System.Windows.FlowDirection.RightToLeft;
                foreach (var line in FormattedTextExport.ParagraphsWithFormulas(source))
                {
                    var paragraph = CreateFormattedParagraph(mainPart, line, isRtl, defaults, ids);
                    if (paragraph.ParagraphProperties?.GetFirstChild<W.SpacingBetweenLines>() is { } spacing) spacing.After = "0";
                    if (isHeader) MakeBold(paragraph);
                    cell.Append(paragraph);
                }

                // A cell always holds a paragraph.
                if (!cell.Elements<W.Paragraph>().Any())
                    cell.Append(new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "0" })));
                row.Append(cell);
            }

            result.Append(row);
        }

        return result;
    }

    // Header cells are bold, whatever their own formatting says (the order inside w:rPr matters).
    private static void MakeBold(W.Paragraph paragraph)
    {
        foreach (var run in paragraph.Descendants<W.Run>())
        {
            var properties = run.RunProperties ??= new W.RunProperties();
            if (properties.GetFirstChild<W.Bold>() is not null) continue;
            var index = properties.GetFirstChild<W.RunFonts>() is null ? 0 : 1;
            properties.InsertAt(new W.BoldComplexScript(), index);
            properties.InsertAt(new W.Bold(), index);
        }
    }

    /// <summary>Drawing ids, unique in the document (pictures and formula pictures).</summary>
    private sealed class DrawingIds
    {
        private uint _next = 1;

        public uint Next() => _next++;
    }

    /// <summary>
    /// An inline formula: a Word equation; when Word's equations cannot represent it here, a
    /// picture of it at the line's size (its LaTeX as the alt text); when it cannot even be
    /// drawn, its LaTeX source in a monospace font, so nothing is ever silently wrong or lost.
    /// </summary>
    private static OpenXmlElement CreateInlineFormula(MainDocumentPart mainPart, string latex, CharacterStyle style, NoteTextDefaults defaults, DrawingIds ids)
    {
        if (LatexOfficeMath.Convert(latex) is { } math) return math;
        if (FormulaRendering.RenderBitmap(new FormulaNoteBlock { Source = latex }, FormulaExportDpi) is { } bitmap)
        {
            var imagePart = mainPart.AddImagePart(ImagePartType.Png);
            using (var png = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(png);
                png.Position = 0;
                imagePart.FeedData(png);
            }

            // Drawn at display size (WpfMathFormulaRenderer.Scale); shown at the line's size.
            var points = style.Points ?? defaults.Points;
            var scale = points * 96 / 72 / WpfMathFormulaRenderer.Scale;
            var widthEmus = Math.Min(PrintableWidthEmus, Math.Max(1, (long)Math.Round(bitmap.PixelWidth * 96d / bitmap.DpiX * scale * EmusPerDip)));
            var heightEmus = Math.Max(1, (long)Math.Round(widthEmus * (double)bitmap.PixelHeight / bitmap.PixelWidth));
            return new W.Run(CreateDrawing(mainPart.GetIdOfPart(imagePart), "Formula", ids.Next(), widthEmus, heightEmus, latex));
        }

        return new W.Run(CreateRunProperties(isRtl: false, fontFamily: "Consolas"), CreateText("$" + latex + "$"));
    }

    private static W.Paragraph CreateTextParagraph(
        MainDocumentPart mainPart,
        TextNoteBlock block,
        ParagraphSlice slice,
        bool isRtl)
    {
        var paragraph = new W.Paragraph(CreateBodyParagraphProperties(isRtl));
        AppendPlainRun(paragraph, block.Text, slice.Start, slice.End - slice.Start, isRtl);
        if (!paragraph.Elements<W.Run>().Any())
        {
            paragraph.Append(new W.Run(CreateRunProperties(isRtl), CreateText(string.Empty)));
        }

        return paragraph;
    }

    private static void AppendPlainRun(
        W.Paragraph paragraph,
        string source,
        int start,
        int length,
        bool isRtl)
    {
        if (length <= 0)
        {
            return;
        }

        paragraph.Append(new W.Run(
            CreateRunProperties(isRtl),
            CreateText(source.Substring(start, length))));
    }


    private static bool TryCreateImageParagraph(
        MainDocumentPart mainPart,
        ImageNoteBlock image,
        string title,
        uint imageId,
        out W.Paragraph paragraph)
    {
        paragraph = null!;
        if (string.IsNullOrWhiteSpace(image.AssetPath) || !File.Exists(image.AssetPath))
        {
            return false;
        }

        try
        {
            var imageType = ResolveImageType(Path.GetExtension(image.AssetPath));
            var imagePart = mainPart.AddImagePart(imageType);
            using (var stream = File.OpenRead(image.AssetPath))
            {
                imagePart.FeedData(stream);
            }

            var (naturalWidth, naturalHeight) = ReadImageDimensions(image.AssetPath);
            // N15: a chosen size is relative to the page; an older one is exported as it always was.
            var requestedWidth = NoteImageLayout.ExportWidth(image, PrintableWidthEmus / (double)EmusPerDip, naturalWidth);
            var widthEmus = Math.Min(
                PrintableWidthEmus,
                Math.Max(1, (long)Math.Round(requestedWidth * EmusPerDip)));
            var heightEmus = Math.Max(
                1,
                (long)Math.Round(widthEmus * naturalHeight / naturalWidth));
            var relationshipId = mainPart.GetIdOfPart(imagePart);
            paragraph = new W.Paragraph(
                new W.ParagraphProperties(
                    new W.SpacingBetweenLines { After = "120" },
                    new W.Justification { Val = W.JustificationValues.Center }),
                new W.Run(CreateDrawing(
                    relationshipId,
                    title,
                    imageId,
                    widthEmus,
                    heightEmus)));
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            return false;
        }
    }

    // Formulas are rendered once at print resolution (export-only data, never stored);
    // the LaTeX source travels as the picture's alt text. A formula that cannot render
    // exports its source as readable monospace text instead.
    private const double FormulaExportDpi = 300;

    private static W.Paragraph? CreateFormulaParagraph(
        MainDocumentPart mainPart,
        FormulaNoteBlock formula,
        uint imageId)
    {
        // A formula block is a display equation, editable in Word; a picture when Word's
        // equations cannot represent its LaTeX here.
        if (string.Equals(formula.Syntax, FormulaNoteBlock.LatexSyntax, StringComparison.OrdinalIgnoreCase)
            && LatexOfficeMath.ConvertDisplay(formula.Source) is { } equation)
        {
            return new W.Paragraph(
                new W.ParagraphProperties(
                    new W.BiDi { Val = false },
                    new W.SpacingBetweenLines { After = "120" },
                    new W.Justification { Val = W.JustificationValues.Center }),
                equation);
        }

        if (FormulaRendering.RenderBitmap(formula, FormulaExportDpi) is not { } bitmap)
        {
            return string.IsNullOrWhiteSpace(formula.Source) ? null : CreateFormulaSourceParagraph(formula.Source);
        }

        var imagePart = mainPart.AddImagePart(ImagePartType.Png);
        using (var png = new MemoryStream())
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(png);
            png.Position = 0;
            imagePart.FeedData(png);
        }

        var widthDips = bitmap.PixelWidth * 96d / bitmap.DpiX;
        var heightDips = bitmap.PixelHeight * 96d / bitmap.DpiY;
        var widthEmus = Math.Min(PrintableWidthEmus, Math.Max(1, (long)Math.Round(widthDips * EmusPerDip)));
        var heightEmus = Math.Max(1, (long)Math.Round(widthEmus * heightDips / widthDips));
        return new W.Paragraph(
            new W.ParagraphProperties(
                new W.BiDi { Val = false },
                new W.SpacingBetweenLines { After = "120" },
                new W.Justification { Val = W.JustificationValues.Center }),
            new W.Run(CreateDrawing(
                mainPart.GetIdOfPart(imagePart),
                "Formula",
                imageId,
                widthEmus,
                heightEmus,
                formula.Source)));
    }

    private static W.Paragraph CreateFormulaSourceParagraph(string source)
    {
        var paragraph = new W.Paragraph(new W.ParagraphProperties(
            new W.BiDi { Val = false },
            new W.SpacingBetweenLines { After = "120" },
            new W.Justification { Val = W.JustificationValues.Left }));
        var run = new W.Run(CreateRunProperties(isRtl: false, fontSize: "20", fontFamily: "Consolas"));
        var lines = source.Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0) run.Append(new W.Break());
            run.Append(CreateText(lines[index]));
        }

        paragraph.Append(run);
        return paragraph;
    }

    private static W.Drawing CreateDrawing(
        string relationshipId,
        string name,
        uint imageId,
        long widthEmus,
        long heightEmus,
        string? description = null) =>
        new(
            new DW.Inline(
                new DW.Extent { Cx = widthEmus, Cy = heightEmus },
                new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new DW.DocProperties { Id = imageId, Name = name, Description = description ?? name },
                new DW.NonVisualGraphicFrameDrawingProperties(
                    new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = imageId, Name = name, Description = description ?? name },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip
                                {
                                    Embed = relationshipId,
                                    CompressionState = A.BlipCompressionValues.Print
                                },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0, Y = 0 },
                                    new A.Extents { Cx = widthEmus, Cy = heightEmus }),
                                new A.PresetGeometry(new A.AdjustValueList())
                                {
                                    Preset = A.ShapeTypeValues.Rectangle
                                })))
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture"
                    }))
            {
                DistanceFromTop = 0,
                DistanceFromBottom = 0,
                DistanceFromLeft = 0,
                DistanceFromRight = 0
            });

    private static W.Paragraph CreateImagePlaceholder() => CreatePlaceholder("Image unavailable");

    // N9: a document block as one readable line ("Document: Lecture.pdf") — the file itself is
    // not embedded, and no path is written.
    private static W.Paragraph CreateDocumentParagraph(DocumentNoteBlock document)
    {
        var text = NoteDocumentExport.Placeholder(document);
        var isRtl = ParagraphDirectionResolver.Resolve(text) == System.Windows.FlowDirection.RightToLeft;
        return new W.Paragraph(CreateBodyParagraphProperties(isRtl), new W.Run(CreateRunProperties(isRtl), CreateText(text)));
    }

    private static W.Paragraph CreatePlaceholder(string message) =>
        new(
            new W.ParagraphProperties(new W.SpacingBetweenLines { After = "120" }),
            new W.Run(
                new W.RunProperties(
                    new W.Italic(),
                    new W.Color { Val = "777777" },
                    new W.FontSize { Val = "18" }),
                CreateText(message)));

    private static W.ParagraphProperties CreateBodyParagraphProperties(bool isRtl) =>
        CreateBodyParagraphProperties(isRtl, NoteParagraphAlignment.Auto);

    // Body paragraphs are never w:bidi, so an explicit alignment is physical left/center/right
    // in either direction; Auto keeps the validated per-direction defaults.
    private static W.ParagraphProperties CreateBodyParagraphProperties(bool isRtl, NoteParagraphAlignment alignment)
    {
        var properties = new W.ParagraphProperties();
        if (!isRtl)
        {
            properties.Append(new W.BiDi { Val = false });
        }

        properties.Append(new W.SpacingBetweenLines { After = "120" });
        W.JustificationValues? justification = alignment switch
        {
            NoteParagraphAlignment.Left => W.JustificationValues.Left,
            NoteParagraphAlignment.Center => W.JustificationValues.Center,
            NoteParagraphAlignment.Right => W.JustificationValues.Right,
            _ => isRtl ? null : W.JustificationValues.Left
        };
        if (justification is { } value)
        {
            properties.Append(new W.Justification { Val = value });
        }

        return properties;
    }

    private static W.ParagraphProperties CreateTitleParagraphProperties(bool isRtl)
    {
        var properties = new W.ParagraphProperties();
        if (!isRtl)
        {
            properties.Append(new W.BiDi { Val = false });
        }

        properties.Append(new W.SpacingBetweenLines { After = "240" });
        if (!isRtl)
        {
            properties.Append(new W.Justification { Val = W.JustificationValues.Left });
        }

        return properties;
    }

    // Formatted text: Notes' own size and family unless the text has its own; links are
    // shown as links (color and underline, in the hyperlink element).
    private static W.RunProperties CreateRunProperties(bool isRtl, CharacterStyle style, NoteTextDefaults defaults)
    {
        var family = style.Family ?? (defaults.IsBuiltInFontFamily ? "Arial" : defaults.FontFamily);
        var size = style.Points is { } points
            ? ((int)Math.Round(NoteFontSizes.Normalize(points) * 2)).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : defaults.IsBuiltInSize ? "22" : ((int)Math.Round(defaults.Points * 2)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var properties = new W.RunProperties(new W.RunFonts { Ascii = family, HighAnsi = family, ComplexScript = family });
        if (style.Bold) properties.Append(new W.Bold(), new W.BoldComplexScript());
        if (style.Italic) properties.Append(new W.Italic(), new W.ItalicComplexScript());
        if (style.Link is not null) properties.Append(new W.Color { Val = "0563C1" });
        properties.Append(new W.FontSize { Val = size }, new W.FontSizeComplexScript { Val = size });
        if (style.Link is not null) properties.Append(new W.Underline { Val = W.UnderlineValues.Single });
        if (isRtl) properties.Append(new W.RightToLeftText());
        return properties;
    }

    private static W.RunProperties CreateRunProperties(
        bool isRtl,
        bool isBold = false,
        string fontSize = "22",
        string fontFamily = "Arial")
    {
        var properties = new W.RunProperties(
            new W.RunFonts
            {
                Ascii = fontFamily,
                HighAnsi = fontFamily,
                ComplexScript = fontFamily
            });
        if (isBold)
        {
            properties.Append(new W.Bold(), new W.BoldComplexScript());
        }

        properties.Append(
            new W.FontSize { Val = fontSize },
            new W.FontSizeComplexScript { Val = fontSize });
        if (isRtl)
        {
            properties.Append(new W.RightToLeftText());
        }

        return properties;
    }

    private static W.Text CreateText(string value) =>
        new(value) { Space = SpaceProcessingModeValues.Preserve };

    private static IReadOnlyList<ParagraphSlice> EnumerateParagraphs(string text)
    {
        var result = new List<ParagraphSlice>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\r' && text[index] != '\n')
            {
                continue;
            }

            result.Add(new ParagraphSlice(start, index - start));
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                index++;
            }

            start = index + 1;
        }

        result.Add(new ParagraphSlice(start, text.Length - start));
        return result;
    }

    private static PartTypeInfo ResolveImageType(string extension) =>
        extension.ToLowerInvariant() switch
        {
            ".png" => ImagePartType.Png,
            ".jpg" or ".jpeg" => ImagePartType.Jpeg,
            ".bmp" => ImagePartType.Bmp,
            _ => throw new NotSupportedException("Unsupported note image format.")
        };

    private static (double Width, double Height) ReadImageDimensions(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var dpiX = frame.DpiX > 0 ? frame.DpiX : 96;
        var dpiY = frame.DpiY > 0 ? frame.DpiY : 96;
        return (
            frame.PixelWidth * 96d / dpiX,
            frame.PixelHeight * 96d / dpiY);
    }

    private static string GetTitle(NoteDocument note) =>
        string.IsNullOrWhiteSpace(note.Title) ? "Untitled note" : note.Title.Trim();

    private readonly record struct ParagraphSlice(int Start, int Length)
    {
        public int End => Start + Length;
    }
}
