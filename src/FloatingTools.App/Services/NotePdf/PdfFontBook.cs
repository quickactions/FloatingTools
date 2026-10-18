using System.Windows.Media;
using SkiaSharp;

namespace FloatingTools.App.Services.NotePdf;

/// <summary>One WPF font face used by the document, and every glyph of it that gets drawn.</summary>
internal sealed class PdfFace(GlyphTypeface glyphTypeface) : IDisposable
{
    private SKData? _data;

    public GlyphTypeface GlyphTypeface { get; } = glyphTypeface;

    /// <summary>The glyph ids drawn from this face (WPF's own ids; the subset keeps them).</summary>
    public HashSet<ushort> Glyphs { get; } = [];

    /// <summary>The subset font; null when it could not be made (those glyphs are then drawn as outlines).</summary>
    public SKTypeface? Typeface { get; private set; }

    public bool IsBold => (GlyphTypeface.StyleSimulations & StyleSimulations.BoldSimulation) != 0;

    public bool IsItalic => (GlyphTypeface.StyleSimulations & StyleSimulations.ItalicSimulation) != 0;

    public void BuildTypeface()
    {
        if (Glyphs.Count == 0) return;
        try
        {
            // WPF's own subset: the glyph ids WPF positioned stay valid, every font table WPF keeps stays.
            _data = SKData.CreateCopy(GlyphTypeface.ComputeSubset([.. Glyphs]));
            Typeface = SKTypeface.FromData(_data);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A font WPF cannot subset (or Skia cannot read) is drawn as outlines instead.
            Typeface = null;
            _data?.Dispose();
            _data = null;
        }
    }

    public void Dispose()
    {
        Typeface?.Dispose();
        Typeface = null;
        _data?.Dispose();
        _data = null;
    }
}

/// <summary>
/// The fonts of one export. A font whose license lets it be embedded (and subset) is embedded:
/// its text stays real, searchable text. One that does not is drawn as outlines — only that
/// text, never the page.
/// </summary>
internal sealed class PdfFontBook(Func<GlyphTypeface, bool>? canEmbed = null) : IDisposable
{
    private readonly Func<GlyphTypeface, bool> _canEmbed = canEmbed ?? AllowsEmbedding;
    private readonly Dictionary<(string Source, StyleSimulations Simulations), PdfFace?> _faces = [];

    public IEnumerable<PdfFace> Faces => _faces.Values.OfType<PdfFace>();

    /// <summary>The face to draw glyphs of <paramref name="glyphTypeface"/> from; null when its text has to be outlines.</summary>
    public PdfFace? FaceFor(GlyphTypeface glyphTypeface)
    {
        var key = (glyphTypeface.FontUri.AbsoluteUri, glyphTypeface.StyleSimulations);
        if (_faces.TryGetValue(key, out var face)) return face;
        face = _canEmbed(glyphTypeface) ? new PdfFace(glyphTypeface) : null;
        _faces[key] = face;
        return face;
    }

    public void BuildTypefaces()
    {
        foreach (var face in Faces) face.BuildTypeface();
    }

    /// <summary>
    /// Fonts that may be embedded and subset: installable, editable, and preview-and-print.
    /// Anything restricted, or that may only be embedded whole (or as bitmaps), is not.
    /// </summary>
    public static bool AllowsEmbedding(GlyphTypeface glyphTypeface) => glyphTypeface.EmbeddingRights is
        FontEmbeddingRight.Installable or FontEmbeddingRight.Editable or FontEmbeddingRight.PreviewAndPrint;

    public void Dispose()
    {
        foreach (var face in Faces) face.Dispose();
        _faces.Clear();
    }
}
