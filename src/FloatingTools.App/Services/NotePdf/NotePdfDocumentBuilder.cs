using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.SharedUi.Direction;
using SkiaSharp;

namespace FloatingTools.App.Services.NotePdf;

/// <summary>
/// A note as one WPF FlowDocument sized to the PDF page, plus what the writer needs besides
/// what WPF draws: which brush stands for which link, and the images it has to draw itself.
/// </summary>
internal sealed class NotePdfDocument : IDisposable
{
    private readonly List<SKImage> _images;

    public NotePdfDocument(
        FlowDocument document,
        IReadOnlyDictionary<Brush, string> linkBrushes,
        List<SKImage> images,
        bool hasMissingOrUnreadableImages)
    {
        Document = document;
        LinkBrushes = linkBrushes;
        _images = images;
        HasMissingOrUnreadableImages = hasMissingOrUnreadableImages;
    }

    public FlowDocument Document { get; }

    /// <summary>Link text is drawn with one frozen brush per URL (same color as any link): the brush says which URL a drawn run links to.</summary>
    public IReadOnlyDictionary<Brush, string> LinkBrushes { get; }

    public bool HasMissingOrUnreadableImages { get; }

    public void Dispose()
    {
        foreach (var image in _images) image.Dispose();
        _images.Clear();
    }
}

/// <summary>
/// Builds the export document from the note's blocks, in order, with the rules the Notes editor
/// draws its content by (<see cref="NoteContentPresentation"/>): per-block direction and
/// alignment, character styles, inline formulas, the Notes defaults. WPF lays it out, shapes
/// and paginates it; nothing here is editor chrome, and the note's title is not content.
/// Spacing between paragraphs and blocks is WPF's own (Auto margins: one line of the block's
/// font), which is also what the editor shows.
/// </summary>
internal sealed class NotePdfDocumentBuilder
{
    private const string FormulaSourceFont = "Cascadia Mono, Consolas, Courier New";
    private const double FormulaSourceDips = 13;
    private const double NonTextBlockMargin = 10;
    private const int MaximumHeadingCharacters = 160;
    private const int MaximumKeptHeadings = 3;
    private const int ParagraphLinesToKeep = 2;

    private readonly NoteTextDefaults _defaults;
    private readonly FontFamily _family;
    private readonly FlowDocument _document;
    private readonly Dictionary<string, Brush> _brushByUrl = new(StringComparer.Ordinal);
    private readonly Dictionary<Brush, string> _urlByBrush = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, FontFamily> _families = new(StringComparer.Ordinal);
    private readonly List<SKImage> _images = [];
    private bool _hasImageError;
    private int _consecutiveHeadings;

    private NotePdfDocumentBuilder(NoteTextDefaults defaults)
    {
        _defaults = defaults;
        _family = defaults.CreateFontFamily();
        _document = new FlowDocument
        {
            PageWidth = NotePdfLayout.PageWidthDips,
            PageHeight = NotePdfLayout.PageHeightDips,
            PagePadding = new Thickness(NotePdfLayout.MarginDips),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = _family,
            FontSize = defaults.Dips,
            Foreground = NoteContentPresentation.InkBrush
        };
    }

    public static NotePdfDocument Build(NoteDocument note, NoteTextDefaults defaults)
    {
        var builder = new NotePdfDocumentBuilder(defaults);
        try
        {
            foreach (var block in note.Blocks) builder.Add(block);
        }
        catch
        {
            foreach (var image in builder._images) image.Dispose();
            throw;
        }

        return new NotePdfDocument(builder._document, builder._urlByBrush, builder._images, builder._hasImageError);
    }

    private void Add(NoteBlock block)
    {
        switch (block)
        {
            case TextNoteBlock text:
                AddText(text);
                break;
            case FormulaNoteBlock formula:
                AddFormula(formula);
                break;
            case ImageNoteBlock image:
                AddImage(image);
                break;
            case LinkListNoteBlock links:
                AddLinks(links);
                break;
            case UnknownNoteBlock:
                AddPlain($"[{NotesCompatibility.ExportPlaceholder}]");
                break;
            case DocumentNoteBlock document:
                // N9: the document itself is not embedded; its name says what was there.
                AddPlain(NoteDocumentExport.Placeholder(document));
                break;
            case TableNoteBlock table when table.Rows.Count > 0:
                AddTable(table);
                break;
        }
    }

    // ------------------------------------------------------------------ text

    private void AddText(TextNoteBlock block)
    {
        if (block.Text.Length == 0) return;
        foreach (var (paragraph, isHeading) in TextParagraphs(block))
        {
            paragraph.MinOrphanLines = ParagraphLinesToKeep;
            paragraph.MinWidowLines = ParagraphLinesToKeep;
            KeepHeadingWithNext(paragraph, isHeading);
            _document.Blocks.Add(paragraph);
        }
    }

    // A text block's paragraphs as the editor draws them (direction, alignment, styles, formulas).
    private List<(Paragraph Paragraph, bool IsHeading)> TextParagraphs(TextNoteBlock block)
    {
        var result = new List<(Paragraph, bool)>();
        var spans = InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes);
        var formatting = TextBlockFormatting.Resolve(block, out var units);
        var resolution = TextDirectionResolver.Resolve(NoteContentPresentation.ProseOf(spans));
        var rightToLeft = resolution.Direction == TextDirection.RightToLeft;
        var flowDirection = NoteContentPresentation.FlowDirectionOf(resolution);
        var blockAlignment = NoteContentPresentation.BlockAlignment(resolution);
        var paragraphs = NoteRichTextDocumentBuilder.CreateParagraphs(
            spans,
            formula => NoteContentPresentation.WrapFormula(new InlineFormulaElement(formula.Latex, formula.Input, _defaults.Dips)),
            formatting,
            CreateRun);

        for (var index = 0; index < paragraphs.Count; index++)
        {
            var paragraph = paragraphs[index];
            paragraph.FlowDirection = flowDirection;
            paragraph.TextAlignment = NoteContentPresentation.ParagraphAlignment(
                formatting.AlignmentOf(index), _defaults.Alignment, rightToLeft) ?? blockAlignment;
            result.Add((paragraph, IsHeadingLike(formatting, units, index)));
        }

        return result;
    }

    private Run CreateRun(string text, CharacterStyle style)
    {
        var run = new Run(text);
        NoteContentPresentation.ApplyCharacterStyle(run, style, FamilyFor, NoteContentPresentation.LinkBrush);
        if (style.Link is not null && NoteLinkPolicy.Normalize(style.Link) is { } url) run.Foreground = BrushFor(url);
        return run;
    }

    private FontFamily FamilyFor(string name)
    {
        if (!_families.TryGetValue(name, out var family))
            _families[name] = family = NoteContentPresentation.FamilyWithFallback(name, _family);
        return family;
    }

    // Looks like any link, but is its own object per URL: the drawn text then says where it links to.
    private Brush BrushFor(string url)
    {
        if (_brushByUrl.TryGetValue(url, out var brush)) return brush;
        brush = NoteContentPresentation.CreateFrozenBrush(NoteContentPresentation.LinkColor);
        _brushByUrl[url] = brush;
        _urlByBrush[brush] = url;
        return brush;
    }

    // A short line that is all bold (what a heading is, however it came to be) stays with what follows it.
    private static bool IsHeadingLike(TextFormatting formatting, TextUnits units, int paragraph)
    {
        if (formatting.Marks.Count == 0) return false;
        var (start, end) = units.ParagraphRange(paragraph);
        if (end <= start || end - start > MaximumHeadingCharacters) return false;
        var bold = false;
        foreach (var run in formatting.Runs(start, end))
        {
            if (run.Style.Bold)
            {
                bold = true;
                continue;
            }

            for (var unit = run.Start; unit < run.End; unit++)
            {
                if (units.IsFormula(unit) || !char.IsWhiteSpace(units.Text[unit])) return false;
            }
        }

        return bold;
    }

    private void KeepHeadingWithNext(Paragraph paragraph, bool isHeading)
    {
        _consecutiveHeadings = isHeading ? _consecutiveHeadings + 1 : 0;
        paragraph.KeepWithNext = isHeading && _consecutiveHeadings <= MaximumKeptHeadings;
    }

    // ------------------------------------------------------------------ tables

    /// <summary>
    /// A table as a WPF flow table, drawn and paginated by WPF like the rest of the note: the
    /// page width shared by its columns, cell text wrapped (never cut), thin borders (vector
    /// lines in the PDF), the header row bold on a light shade. Pages break between rows; a
    /// Hebrew table runs right to left.
    /// </summary>
    private void AddTable(TableNoteBlock table)
    {
        _consecutiveHeadings = 0;
        var border = NoteContentPresentation.CreateFrozenBrush(Color.FromRgb(0xBF, 0xC3, 0xC8));
        var header = NoteContentPresentation.CreateFrozenBrush(Color.FromRgb(0xF1, 0xF3, 0xF4));
        const double Line = 0.75;
        var flowTable = new Table
        {
            CellSpacing = 0,
            BorderBrush = border,
            BorderThickness = new Thickness(Line, Line, 0, 0),
            FlowDirection = Notes.Tables.NoteTables.IsRightToLeft(table) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Margin = new Thickness(0, 4, 0, 10)
        };
        var columns = table.ColumnCount;
        // The page width is fixed: with many columns the default text (not text with its own
        // size) gets smaller, down to three quarters, so ordinary words still fit their cells.
        if (columns > 5) flowTable.FontSize = _defaults.Dips * Math.Max(0.75, 5.5 / columns);
        for (var column = 0; column < columns; column++)
            flowTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

        var rows = new TableRowGroup();
        for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            var isHeader = rowIndex == 0 && table.HasHeaderRow;
            var row = new TableRow();
            if (isHeader)
            {
                row.Background = header;
                row.FontWeight = FontWeights.SemiBold;
            }

            var cells = table.Rows[rowIndex].Cells;
            for (var column = 0; column < columns; column++)
            {
                var cell = new TableCell
                {
                    BorderBrush = border,
                    BorderThickness = new Thickness(0, 0, Line, Line),
                    Padding = new Thickness(5, 3, 5, 3)
                };
                if (column < cells.Count && cells[column].Text.Length > 0)
                {
                    foreach (var (paragraph, _) in TextParagraphs(cells[column]))
                    {
                        paragraph.Margin = new Thickness(0);
                        cell.Blocks.Add(paragraph);
                    }
                }

                if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph { Margin = new Thickness(0) });
                row.Cells.Add(cell);
            }

            rows.Rows.Add(row);
        }

        flowTable.RowGroups.Add(rows);
        _document.Blocks.Add(flowTable);
    }

    // ------------------------------------------------------------------ other blocks

    private void AddFormula(FormulaNoteBlock formula)
    {
        _consecutiveHeadings = 0;
        if (string.IsNullOrWhiteSpace(formula.Source)) return;
        var view = new FormulaView
        {
            Source = formula.Source,
            Syntax = formula.Syntax,
            Foreground = NoteContentPresentation.InkBrush,
            Margin = new Thickness(0, 2, 0, 2)
        };

        if (view.Result.IsRendered)
        {
            var box = new Viewbox
            {
                Child = view,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _document.Blocks.Add(new BlockUIContainer(box)
            {
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Thickness(0, NonTextBlockMargin, 0, NonTextBlockMargin)
            });
            return;
        }

        // A formula that cannot render keeps its source readable, as it does in Notes.
        _document.Blocks.Add(new Paragraph(new Run(formula.Source))
        {
            FontFamily = new FontFamily(FormulaSourceFont),
            FontSize = FormulaSourceDips,
            FlowDirection = FlowDirection.LeftToRight,
            TextAlignment = TextAlignment.Left
        });
    }

    private void AddImage(ImageNoteBlock image)
    {
        _consecutiveHeadings = 0;
        var element = TryCreateImage(image);
        if (element is null)
        {
            _hasImageError = true;
            _document.Blocks.Add(new Paragraph(new Run("Image unavailable") { FontStyle = FontStyles.Italic })
            {
                TextAlignment = TextAlignment.Center,
                FontSize = _defaults.Dips * 0.85,
                Foreground = Brushes.Gray
            });
            return;
        }

        _document.Blocks.Add(new BlockUIContainer(element)
        {
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Thickness(0, NonTextBlockMargin, 0, NonTextBlockMargin)
        });
    }

    // The source file's own bytes, at the size the note shows the image (never larger than the
    // source, never wider than the page, never taller than a page, aspect ratio kept).
    private NotePdfImageElement? TryCreateImage(ImageNoteBlock block)
    {
        if (string.IsNullOrWhiteSpace(block.AssetPath) || !File.Exists(block.AssetPath)) return null;
        SKImage? image = null;
        try
        {
            image = SKImage.FromEncodedData(File.ReadAllBytes(block.AssetPath));
            if (image is null || image.Width <= 0 || image.Height <= 0)
            {
                image?.Dispose();
                return null;
            }

            double naturalWidth = image.Width, naturalHeight = image.Height;
            // N15: a chosen size is relative to the page; an older one is exported as it always was.
            var width = Math.Min(FloatingTools.App.Notes.NoteImageLayout.ExportWidth(block, NotePdfLayout.ContentWidthDips, naturalWidth), NotePdfLayout.ContentWidthDips);
            var height = width * naturalHeight / naturalWidth;
            if (height > NotePdfLayout.ContentHeightDips)
            {
                height = NotePdfLayout.ContentHeightDips;
                width = height * naturalWidth / naturalHeight;
            }

            _images.Add(image);
            return new NotePdfImageElement(image, width, height);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            image?.Dispose();
            return null;
        }
    }

    private void AddLinks(LinkListNoteBlock block)
    {
        _consecutiveHeadings = 0;
        foreach (var item in block.Items)
        {
            var name = item.VisibleName;
            if (string.IsNullOrWhiteSpace(name)) continue;
            var run = new Run(name);
            if (NoteLinkPolicy.Normalize(item.Url) is { } url)
            {
                run.Foreground = BrushFor(url);
                run.TextDecorations = TextDecorations.Underline;
            }

            var resolution = TextDirectionResolver.Resolve(name);
            _document.Blocks.Add(new Paragraph(run)
            {
                FlowDirection = NoteContentPresentation.FlowDirectionOf(resolution),
                TextAlignment = NoteContentPresentation.BlockAlignment(resolution)
            });
        }
    }

    private void AddPlain(string text)
    {
        _consecutiveHeadings = 0;
        var resolution = TextDirectionResolver.Resolve(text);
        _document.Blocks.Add(new Paragraph(new Run(text))
        {
            FlowDirection = NoteContentPresentation.FlowDirectionOf(resolution),
            TextAlignment = NoteContentPresentation.BlockAlignment(resolution)
        });
    }
}
