using System.IO;
using SkiaSharp;

namespace FloatingTools.App.Services.NotePdf;

internal sealed record PdfDocumentInfo(string Title, string Creator, string Producer);

/// <summary>
/// Writes recorded pages with Skia's PDF backend: text as real text in embedded subset fonts,
/// geometry as vector paths, images from their source bytes, links as URI annotations.
/// </summary>
internal static class SkiaPdfWriter
{
    private static readonly SKSamplingOptions ImageSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <summary>The thickening of a simulated bold face, in em (stroke width, half of it on each side of the outline).</summary>
    private const float SimulatedBoldStroke = 0.04f;

    public static byte[] Write(IReadOnlyList<PdfPage> pages, PdfFontBook fonts, PdfDocumentInfo info)
    {
        fonts.BuildTypefaces();
        // Start from Skia's defaults (72 dpi, lossless image encoding): a bare struct would ask for lossy images.
        var metadata = SKDocumentPdfMetadata.Default;
        metadata.Title = info.Title;
        metadata.Creator = info.Creator;
        metadata.Producer = info.Producer;
        metadata.Creation = DateTime.Now;
        metadata.Modified = DateTime.Now;

        using var stream = new MemoryStream();
        using var document = SKDocument.CreatePdf(stream, metadata);
        var skiaFonts = new Dictionary<(PdfFace Face, float Size), SKFont>();
        try
        {
            if (pages.Count == 0) WritePage(document, new PdfPage(), skiaFonts);
            foreach (var page in pages) WritePage(document, page, skiaFonts);
            document.Close();
        }
        catch
        {
            document.Abort();
            throw;
        }
        finally
        {
            foreach (var font in skiaFonts.Values) font.Dispose();
        }

        return stream.ToArray();
    }

    private static void WritePage(SKDocument document, PdfPage page, Dictionary<(PdfFace Face, float Size), SKFont> skiaFonts)
    {
        var canvas = document.BeginPage((float)NotePdfLayout.PageWidthPoints, (float)NotePdfLayout.PageHeightPoints);
        foreach (var operation in page.Operations)
        {
            var saved = canvas.Save();
            if (operation.Clips is { } clips)
            {
                canvas.SetMatrix(SKMatrix.Identity);
                foreach (var clip in clips) canvas.ClipPath(clip, SKClipOperation.Intersect, true);
            }

            canvas.SetMatrix(operation.Matrix);
            switch (operation)
            {
                case PdfGlyphsOperation glyphs:
                    DrawGlyphs(canvas, glyphs, skiaFonts);
                    break;
                case PdfPathOperation path:
                    DrawPath(canvas, path.Path, path.Fill, path.Stroke, path.StrokeWidth);
                    break;
                case PdfImageOperation image:
                    using (var paint = new SKPaint { IsAntialias = true })
                        canvas.DrawImage(image.Image, new SKRect(0, 0, image.Size.Width, image.Size.Height), ImageSampling, paint);
                    break;
            }

            canvas.RestoreToCount(saved);
        }

        canvas.SetMatrix(SKMatrix.Identity);
        foreach (var link in page.Links)
        {
            using var data = canvas.DrawUrlAnnotation(link.Bounds, link.Url);
        }

        document.EndPage();
    }

    private static void DrawGlyphs(SKCanvas canvas, PdfGlyphsOperation operation, Dictionary<(PdfFace Face, float Size), SKFont> skiaFonts)
    {
        if (operation.Face.Typeface is not { } typeface)
        {
            using var outline = PdfPageRecorder.ToPath(operation.Run.BuildGeometry());
            DrawPath(canvas, outline, operation.Color, null, 0);
            return;
        }

        var size = (float)operation.Run.FontRenderingEmSize;
        if (!skiaFonts.TryGetValue((operation.Face, size), out var font))
        {
            skiaFonts[(operation.Face, size)] = font = new SKFont(typeface, size)
            {
                Subpixel = true,
                Hinting = SKFontHinting.None,
                SkewX = operation.Face.IsItalic ? -0.25f : 0f
            };
        }

        using var builder = new SKTextBlobBuilder();
        if (operation.Utf8.Length > 0)
        {
            var buffer = builder.AllocatePositionedTextRun(font, operation.Glyphs.Length, operation.Utf8.Length);
            buffer.SetGlyphs(operation.Glyphs);
            buffer.SetPositions(operation.Positions);
            buffer.SetText(operation.Utf8);
            buffer.SetClusters(operation.Clusters);
        }
        else
        {
            var buffer = builder.AllocatePositionedRun(font, operation.Glyphs.Length);
            buffer.SetGlyphs(operation.Glyphs);
            buffer.SetPositions(operation.Positions);
        }

        using var blob = builder.Build();
        using var paint = new SKPaint { Color = operation.Color, IsAntialias = true };
        if (operation.Face.IsBold)
        {
            // WPF draws a font without a bold face emboldened; the PDF does the same with a fill-and-stroke text mode.
            paint.Style = SKPaintStyle.StrokeAndFill;
            paint.StrokeWidth = size * SimulatedBoldStroke;
        }

        canvas.DrawText(blob, 0, 0, paint);
    }

    private static void DrawPath(SKCanvas canvas, SKPath path, SKColor? fill, SKColor? stroke, float strokeWidth)
    {
        if (fill is { } fillColor)
        {
            using var paint = new SKPaint { Color = fillColor, IsAntialias = true, Style = SKPaintStyle.Fill };
            canvas.DrawPath(path, paint);
        }

        if (stroke is { } strokeColor)
        {
            using var paint = new SKPaint { Color = strokeColor, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = strokeWidth };
            canvas.DrawPath(path, paint);
        }
    }
}
