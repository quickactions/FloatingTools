using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Services;

// PDFsharp receives one bitmap per text block. The DrawingVisual positions each
// paragraph explicitly, so the PDF bitmap has the same right/left edge as the editor.
internal sealed class NotePdfTextLayout : IDisposable
{
    private readonly DrawingVisual _visual;

    private NotePdfTextLayout(DrawingVisual visual, IReadOnlyList<NotePdfTextLineLayout> lines, double height)
    {
        _visual = visual;
        Lines = lines;
        Height = height;
    }

    internal IReadOnlyList<NotePdfTextLineLayout> Lines { get; }
    internal double Height { get; }

    internal static NotePdfTextLayout Create(string text, double width, Typeface typeface, double fontSize) =>
        Create(text, EnumerateParagraphSlices(text).Select(slice => new FormattedParagraph(0, text[slice.Start..slice.End],
            slice.End > slice.Start ? [new FormattedSegment(text[slice.Start..slice.End], CharacterStyle.Plain)] : [],
            NoteParagraphAlignment.Auto)), width, typeface, fontSize);

    /// <summary>
    /// A text block with its formatting (N5): each line's segments as styled Runs, and an
    /// explicit alignment as a full-width line aligned physically; Auto lines keep the
    /// direction's start edge. <paramref name="directionText"/> decides the block direction.
    /// </summary>
    internal static NotePdfTextLayout Create(
        string directionText, IEnumerable<FormattedParagraph> paragraphs, double width, Typeface typeface, double fontSize)
    {
        var direction = ParagraphDirectionResolver.Resolve(directionText);
        var isRtl = direction == FlowDirection.RightToLeft;
        var visual = new DrawingVisual();
        var lines = new List<NotePdfTextLineLayout>();
        var y = 0d;

        using (var drawing = visual.RenderOpen())
        {
            foreach (var paragraph in paragraphs)
            {
                var textBlock = CreateTextBlock(paragraph, direction, typeface, fontSize);
                textBlock.Measure(new Size(width, double.PositiveInfinity));
                var aligned = paragraph.Alignment != NoteParagraphAlignment.Auto;
                var lineWidth = aligned ? width : Math.Min(width, Math.Max(1, textBlock.DesiredSize.Width));
                var lineHeight = Math.Max(textBlock.DesiredSize.Height, fontSize * 1.35);
                var x = aligned || !isRtl ? 0 : width - lineWidth;
                textBlock.Width = lineWidth;
                textBlock.Height = lineHeight;
                textBlock.Arrange(new Rect(0, 0, lineWidth, lineHeight));
                drawing.DrawRectangle(
                    new VisualBrush(textBlock)
                    {
                        ViewboxUnits = BrushMappingMode.Absolute,
                        Viewbox = new Rect(0, 0, lineWidth, lineHeight)
                    },
                    null,
                    new Rect(x, y, lineWidth, lineHeight));
                lines.Add(new NotePdfTextLineLayout(x, lineWidth, y, lineHeight, width));
                y += lineHeight;
            }
        }

        return new NotePdfTextLayout(visual, lines, y);
    }

    internal void RenderTo(RenderTargetBitmap bitmap) => bitmap.Render(_visual);

    public void Dispose()
    {
    }

    internal static TextBlock CreateTextBlock(
        FormattedParagraph paragraph,
        FlowDirection direction,
        Typeface typeface,
        double fontSize)
    {
        var rightToLeft = direction == FlowDirection.RightToLeft;
        var textBlock = new TextBlock
        {
            Padding = new Thickness(0),
            TextWrapping = TextWrapping.Wrap,
            FlowDirection = direction,
            // WPF mirrors TextAlignment inside RTL flow; Left is the physical right edge, so an
            // explicit (physical) alignment is converted.
            TextAlignment = paragraph.Alignment switch
            {
                NoteParagraphAlignment.Center => TextAlignment.Center,
                NoteParagraphAlignment.Left => rightToLeft ? TextAlignment.Right : TextAlignment.Left,
                NoteParagraphAlignment.Right => rightToLeft ? TextAlignment.Left : TextAlignment.Right,
                _ => TextAlignment.Left
            },
            FontFamily = typeface.FontFamily,
            FontStyle = typeface.Style,
            FontWeight = typeface.Weight,
            FontStretch = typeface.Stretch,
            FontSize = fontSize,
            Foreground = Brushes.Black,
            Language = XmlLanguage.GetLanguage(rightToLeft ? "he-IL" : "en-US")
        };

        foreach (var segment in paragraph.Segments)
        {
            if (segment.Text.Length > 0) textBlock.Inlines.Add(CreateRun(segment, typeface));
        }

        return textBlock;
    }

    private static readonly Brush LinkBrush = CreateLinkBrush();

    // Bold, italic, size (points), family (with the body font behind it) and links (blue,
    // underlined: the PDF text is a picture, so the URL itself is not clickable).
    private static Run CreateRun(FormattedSegment segment, Typeface typeface)
    {
        var run = new Run(segment.Text);
        var style = segment.Style;
        if (style.IsPlain) return run;
        if (style.Bold) run.FontWeight = FontWeights.Bold;
        if (style.Italic) run.FontStyle = FontStyles.Italic;
        if (style.Points is { } points) run.FontSize = NoteFontSizes.ToDips(points);
        if (style.Family is { } family) run.FontFamily = new FontFamily($"{family}, {typeface.FontFamily.Source}");
        if (style.Link is not null)
        {
            run.Foreground = LinkBrush;
            run.TextDecorations = TextDecorations.Underline;
        }

        return run;
    }

    private static Brush CreateLinkBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x05, 0x63, 0xC1));
        brush.Freeze();
        return brush;
    }

    private static IEnumerable<ParagraphSlice> EnumerateParagraphSlices(string text)
    {
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('\r' or '\n'))
            {
                continue;
            }

            yield return new ParagraphSlice(start, index);
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                index++;
            }

            start = index + 1;
        }

        yield return new ParagraphSlice(start, text.Length);
    }

    private readonly record struct ParagraphSlice(int Start, int End);
}

internal readonly record struct NotePdfTextLineLayout(double X, double Width, double Y, double Height, double AvailableWidth)
{
    internal double Right => X + Width;
}
