using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace FloatingTools.App.Services;

public static class NotePdfExporter
{
    private const double PageMargin = 46;
    private const double BlockSpacing = 9;
    private const double BodyFontSize = 11;
    private const double RenderScale = 1.5;
    private static readonly Typeface BodyTypeface = new("Segoe UI");
    private static readonly Typeface TitleTypeface = new(
        new FontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);
    static NotePdfExporter()
    {
        GlobalFontSettings.UseWindowsFontsUnderWindows = true;
    }

    /// <summary>With the built-in Notes defaults (the app passes the user's own: WindowsNoteExportService).</summary>
    public static NoteExportResult Create(NoteDocument note) => Create(note, NoteTextDefaults.BuiltIn);

    /// <summary>
    /// The note as a PDF. Text without its own font, size or alignment uses the Notes
    /// <paramref name="defaults"/> (N7); at the built-in defaults the output is what this exporter
    /// always drew (Segoe UI 11 pt, the per-direction alignment).
    /// </summary>
    public static NoteExportResult Create(NoteDocument note, NoteTextDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(note);
        using var document = new PdfDocument();
        document.Info.Title = GetTitle(note);
        var context = AddPage(document);
        var hadImageError = false;

        using (var title = RenderText(
                   GetTitle(note),
                   context.ContentWidth,
                   18,
                   TitleTypeface))
        {
            DrawBitmapAcrossPages(document, ref context, title.Bitmap, title.PointHeight);
        }

        context.CursorY += 12;
        foreach (var block in note.Blocks)
        {
            switch (block)
            {
                case TextNoteBlock text when text.Text.Length > 0:
                    using (var rendered = RenderText(
                               text,
                               context.ContentWidth,
                               BodyFontSize,
                               BodyTypeface,
                               defaults))
                    {
                        EnsureBlockSpacing(document, ref context);
                        DrawBitmapAcrossPages(
                            document,
                            ref context,
                            rendered.Bitmap,
                            rendered.PointHeight);
                    }
                    break;

                case ImageNoteBlock image:
                    EnsureBlockSpacing(document, ref context);
                    if (!TryDrawImage(document, ref context, image))
                    {
                        hadImageError = true;
                        DrawImagePlaceholder(document, ref context);
                    }
                    break;

                case FormulaNoteBlock formula:
                    EnsureBlockSpacing(document, ref context);
                    if (!TryDrawFormula(document, ref context, formula)
                        && !string.IsNullOrWhiteSpace(formula.Source))
                    {
                        // A formula that cannot render keeps its source readable.
                        using var source = RenderText(formula.Source, context.ContentWidth, BodyFontSize, FormulaSourceTypeface);
                        DrawBitmapAcrossPages(document, ref context, source.Bitmap, source.PointHeight);
                    }
                    break;

                case LinkListNoteBlock links when links.Items.Count > 0:
                    using (var rendered = RenderText(
                               string.Join(Environment.NewLine, links.Items.Select(item => item.VisibleName)),
                               context.ContentWidth,
                               BodyFontSize,
                               BodyTypeface))
                    {
                        EnsureBlockSpacing(document, ref context);
                        DrawBitmapAcrossPages(document, ref context, rendered.Bitmap, rendered.PointHeight);
                    }
                    break;

                case UnknownNoteBlock:
                    using (var rendered = RenderText(
                               $"[{NotesCompatibility.ExportPlaceholder}]",
                               context.ContentWidth,
                               BodyFontSize,
                               BodyTypeface))
                    {
                        EnsureBlockSpacing(document, ref context);
                        DrawBitmapAcrossPages(document, ref context, rendered.Bitmap, rendered.PointHeight);
                    }
                    break;
            }
        }

        context.Dispose();
        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return new NoteExportResult(output.ToArray(), hadImageError);
    }

    private static PageContext AddPage(PdfDocument document)
    {
        var page = document.AddPage();
        page.Size = PageSize.A4;
        return new PageContext(
            XGraphics.FromPdfPage(page),
            page.Width.Point - (PageMargin * 2),
            PageMargin,
            page.Height.Point - PageMargin);
    }

    private static void EnsureBlockSpacing(PdfDocument document, ref PageContext context)
    {
        if (context.CursorY + BlockSpacing >= context.Bottom)
        {
            context.Dispose();
            context = AddPage(document);
            return;
        }

        context.CursorY += BlockSpacing;
    }

    private static void DrawBitmapAcrossPages(
        PdfDocument document,
        ref PageContext context,
        BitmapSource bitmap,
        double totalPointHeight)
    {
        var sourceY = 0;
        while (sourceY < bitmap.PixelHeight)
        {
            var availablePoints = context.Bottom - context.CursorY;
            if (availablePoints < 18)
            {
                context.Dispose();
                context = AddPage(document);
                availablePoints = context.Bottom - context.CursorY;
            }

            var remainingPixels = bitmap.PixelHeight - sourceY;
            var remainingPoints = totalPointHeight * remainingPixels / bitmap.PixelHeight;
            var drawPoints = Math.Min(availablePoints, remainingPoints);
            var pixelHeight = Math.Min(
                remainingPixels,
                Math.Max(1, (int)Math.Floor(drawPoints * bitmap.PixelHeight / totalPointHeight)));
            using var slice = XImage.FromBitmapSource(new CroppedBitmap(
                bitmap,
                new Int32Rect(0, sourceY, bitmap.PixelWidth, pixelHeight)));
            var sliceHeight = totalPointHeight * pixelHeight / bitmap.PixelHeight;
            context.Graphics.DrawImage(
                slice,
                PageMargin,
                context.CursorY,
                context.ContentWidth,
                sliceHeight);
            context.CursorY += sliceHeight;
            sourceY += pixelHeight;
        }
    }

    private static bool TryDrawImage(
        PdfDocument document,
        ref PageContext context,
        ImageNoteBlock image)
    {
        if (string.IsNullOrWhiteSpace(image.AssetPath) || !File.Exists(image.AssetPath))
        {
            return false;
        }

        try
        {
            using var source = XImage.FromFile(image.AssetPath);
            var requestedWidth = image.DisplayWidth > 0
                ? image.DisplayWidth * 72d / 96d
                : source.PointWidth;
            var scale = Math.Min(
                1,
                Math.Min(
                    context.ContentWidth / source.PointWidth,
                    requestedWidth / source.PointWidth));
            var width = source.PointWidth * scale;
            var height = source.PointHeight * scale;
            var pageHeight = context.Bottom - PageMargin;
            if (height > pageHeight)
            {
                scale *= pageHeight / height;
                width = source.PointWidth * scale;
                height = source.PointHeight * scale;
            }

            if (context.CursorY + height > context.Bottom)
            {
                context.Dispose();
                context = AddPage(document);
            }

            context.Graphics.DrawImage(
                source,
                CenterImageX(context.ContentWidth, width),
                context.CursorY,
                width,
                height);
            context.CursorY += height;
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

    internal static double CenterImageX(double contentWidth, double imageWidth) =>
        PageMargin + (contentWidth - imageWidth) / 2;

    private static void DrawImagePlaceholder(PdfDocument document, ref PageContext context)
    {
        const double height = 28;
        if (context.CursorY + height > context.Bottom)
        {
            context.Dispose();
            context = AddPage(document);
        }

        var font = new XFont("Segoe UI", 9, XFontStyleEx.Italic);
        context.Graphics.DrawString(
            "Image unavailable",
            font,
            XBrushes.Gray,
            new XRect(PageMargin, context.CursorY, context.ContentWidth, height),
            XStringFormats.CenterLeft);
        context.CursorY += height;
    }

    private const double FormulaExportDpi = 300;
    private static readonly Typeface FormulaSourceTypeface = new("Consolas");

    // A print-resolution bitmap of the formula, centered, at its on-screen size
    // (scaled down only to fit the page). Export-only; never stored in the note.
    private static bool TryDrawFormula(
        PdfDocument document,
        ref PageContext context,
        FormulaNoteBlock formula)
    {
        if (FormulaRendering.RenderBitmap(formula, FormulaExportDpi) is not { } bitmap) return false;

        using var image = XImage.FromBitmapSource(bitmap);
        var width = bitmap.PixelWidth * 72d / bitmap.DpiX;
        var height = bitmap.PixelHeight * 72d / bitmap.DpiY;
        var scale = Math.Min(1, Math.Min(context.ContentWidth / width, (context.Bottom - PageMargin) / height));
        width *= scale;
        height *= scale;
        if (context.CursorY + height > context.Bottom)
        {
            context.Dispose();
            context = AddPage(document);
        }

        context.Graphics.DrawImage(image, CenterImageX(context.ContentWidth, width), context.CursorY, width, height);
        context.CursorY += height;
        return true;
    }

    private static RenderedText RenderText(
        string text,
        double widthPoints,
        double fontSizePoints,
        Typeface typeface) =>
        Render(widthPoints, fontSizePoints, widthDips => NotePdfTextLayout.Create(text, widthDips, typeface, fontSizePoints * 96d / 72d));

    // A text block with its formatting (N5), and the Notes defaults for what has none (N7).
    private static RenderedText RenderText(
        TextNoteBlock block,
        double widthPoints,
        double fontSizePoints,
        Typeface typeface,
        NoteTextDefaults defaults)
    {
        var size = defaults.IsBuiltInSize ? fontSizePoints : defaults.Points;
        var face = defaults.IsBuiltInFontFamily
            ? typeface
            : new Typeface(new FontFamily($"{defaults.FontFamily}, {typeface.FontFamily.Source}"), typeface.Style, typeface.Weight, typeface.Stretch);
        var paragraphs = FormattedTextExport.Paragraphs(block).Select(paragraph => paragraph.Alignment == NoteParagraphAlignment.Auto
            ? paragraph with { Alignment = defaults.Alignment }
            : paragraph);
        return Render(widthPoints, size, widthDips => NotePdfTextLayout.Create(block.Text, paragraphs, widthDips, face, size * 96d / 72d));
    }

    private static RenderedText Render(double widthPoints, double fontSizePoints, Func<double, NotePdfTextLayout> createLayout)
    {
        const double pointsToDips = 96d / 72d;
        var widthDips = widthPoints * pointsToDips;
        var layout = createLayout(widthDips);
        var heightDips = Math.Max(layout.Height, fontSizePoints * pointsToDips * 1.35);
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(widthDips * RenderScale)),
            Math.Max(1, (int)Math.Ceiling(heightDips * RenderScale)),
            96 * RenderScale,
            96 * RenderScale,
            PixelFormats.Pbgra32);
        layout.RenderTo(bitmap);
        bitmap.Freeze();
        return new RenderedText(bitmap, heightDips * 72d / 96d);
    }

    private static string GetTitle(NoteDocument note) =>
        string.IsNullOrWhiteSpace(note.Title) ? "Untitled note" : note.Title.Trim();

    private sealed record RenderedText(BitmapSource Bitmap, double PointHeight) : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class PageContext(
        XGraphics graphics,
        double contentWidth,
        double cursorY,
        double bottom) : IDisposable
    {
        public XGraphics Graphics { get; } = graphics;
        public double ContentWidth { get; } = contentWidth;
        public double CursorY { get; set; } = cursorY;
        public double Bottom { get; } = bottom;
        public void Dispose() => Graphics.Dispose();
    }
}
