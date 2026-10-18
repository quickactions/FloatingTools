using System.Windows.Media;
using SkiaSharp;

namespace FloatingTools.App.Services.NotePdf;

/// <summary>
/// What one page draws, resolved out of WPF: every operation carries its full transform (into
/// PDF points) and clips, so writing needs no WPF visual tree and the glyphs every font must
/// hold are known before any page is written.
/// </summary>
internal sealed class PdfPage : IDisposable
{
    public List<PdfOperation> Operations { get; } = [];

    /// <summary>The clickable areas of links on this page (PDF points, top-left origin).</summary>
    public List<PdfLinkArea> Links { get; } = [];

    public void Dispose()
    {
        foreach (var operation in Operations) operation.Dispose();
        Operations.Clear();
    }
}

internal readonly record struct PdfLinkArea(SKRect Bounds, string Url);

internal abstract class PdfOperation : IDisposable
{
    protected PdfOperation(SKMatrix matrix, IReadOnlyList<SKPath>? clips)
    {
        Matrix = matrix;
        Clips = clips;
    }

    /// <summary>The operation's coordinates to PDF points.</summary>
    public SKMatrix Matrix { get; }

    /// <summary>Clip paths already in PDF points; null when unclipped.</summary>
    public IReadOnlyList<SKPath>? Clips { get; }

    public virtual void Dispose()
    {
    }
}

/// <summary>Real text: glyph ids of an embedded font, placed one by one, with the Unicode text they stand for.</summary>
internal sealed class PdfGlyphsOperation(
    SKMatrix matrix,
    IReadOnlyList<SKPath>? clips,
    PdfFace face,
    GlyphRun run,
    ushort[] glyphs,
    SKPoint[] positions,
    byte[] utf8,
    uint[] clusters,
    SKColor color) : PdfOperation(matrix, clips)
{
    public PdfFace Face { get; } = face;

    /// <summary>The WPF run, for drawing it as outlines when its font cannot be embedded after all.</summary>
    public GlyphRun Run { get; } = run;

    public ushort[] Glyphs { get; } = glyphs;
    public SKPoint[] Positions { get; } = positions;
    public byte[] Utf8 { get; } = utf8;
    public uint[] Clusters { get; } = clusters;
    public SKColor Color { get; } = color;
}

/// <summary>Vector geometry: formulas, rules, underlines, and text whose font may not be embedded.</summary>
internal sealed class PdfPathOperation(
    SKMatrix matrix,
    IReadOnlyList<SKPath>? clips,
    SKPath path,
    SKColor? fill,
    SKColor? stroke,
    float strokeWidth) : PdfOperation(matrix, clips)
{
    public SKPath Path { get; } = path;
    public SKColor? Fill { get; } = fill;
    public SKColor? Stroke { get; } = stroke;
    public float StrokeWidth { get; } = strokeWidth;

    public override void Dispose() => Path.Dispose();
}

/// <summary>An image drawn from its source, filling (0,0)-(width,height) of its own coordinates.</summary>
internal sealed class PdfImageOperation(
    SKMatrix matrix,
    IReadOnlyList<SKPath>? clips,
    SKImage image,
    SKSize size) : PdfOperation(matrix, clips)
{
    /// <summary>Owned by the export document.</summary>
    public SKImage Image { get; } = image;

    public SKSize Size { get; } = size;
}
