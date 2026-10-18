using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.NoteRichText;
using SkiaSharp;

namespace FloatingTools.App.Services.NotePdf;

/// <summary>
/// Reads what WPF drew on one laid-out page (its visual tree: glyph runs, geometry, embedded
/// elements) into a <see cref="PdfPage"/>. WPF stays the authority for everything visual: line
/// breaks, bidi order, fallback fonts, baselines, formula placement. Text is kept as text (the
/// exact glyphs WPF chose, at the exact places WPF put them, in WPF's logical order, with the
/// Unicode they stand for); formulas and other geometry are kept as paths.
/// </summary>
internal sealed class PdfPageRecorder(PdfFontBook fonts, IReadOnlyDictionary<System.Windows.Media.Brush, string> linkBrushes)
{
    private static readonly Matrix DipsToPoints = new(NotePdfLayout.PointsPerDip, 0, 0, NotePdfLayout.PointsPerDip, 0, 0);

    public PdfPage Record(Visual root)
    {
        var page = new PdfPage();
        try
        {
            Visit(root, new PageState(page), Matrix.Identity, 1, null, false);
        }
        catch
        {
            page.Dispose();
            throw;
        }

        return page;
    }

    private sealed class PageState(PdfPage page)
    {
        public PdfPage Page { get; } = page;
        public Dictionary<string, int> LastLinkArea { get; } = new(StringComparer.Ordinal);
    }

    private void Visit(Visual visual, PageState page, Matrix parent, double opacity, List<SKPath>? clips, bool inFormula)
    {
        var matrix = VisualTreeHelper.GetTransform(visual)?.Value ?? Matrix.Identity;
        var offset = VisualTreeHelper.GetOffset(visual);
        matrix.Translate(offset.X, offset.Y);
        matrix *= parent;
        opacity *= VisualTreeHelper.GetOpacity(visual);
        if (VisualTreeHelper.GetClip(visual) is { } clipGeometry) clips = AddClip(clips, clipGeometry, matrix);

        if (visual is NotePdfImageElement image)
        {
            page.Page.Operations.Add(new PdfImageOperation(
                ToSkia(matrix * DipsToPoints), clips, image.Image, new SKSize((float)image.RenderSize.Width, (float)image.RenderSize.Height)));
            return;
        }

        // Formulas are geometry, whatever WPF draws them with: their fonts are never embedded.
        inFormula |= visual is InlineFormulaElement or FormulaView;
        if (VisualTreeHelper.GetDrawing(visual) is { } drawing) VisitDrawing(drawing, page, matrix, opacity, clips, inFormula);
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(visual); index++)
        {
            if (VisualTreeHelper.GetChild(visual, index) is Visual child) Visit(child, page, matrix, opacity, clips, inFormula);
        }
    }

    private void VisitDrawing(Drawing drawing, PageState page, Matrix matrix, double opacity, List<SKPath>? clips, bool inFormula)
    {
        switch (drawing)
        {
            case DrawingGroup group:
                var groupMatrix = (group.Transform?.Value ?? Matrix.Identity) * matrix;
                if (group.ClipGeometry is { } clipGeometry) clips = AddClip(clips, clipGeometry, groupMatrix);
                foreach (var child in group.Children)
                    VisitDrawing(child, page, groupMatrix, opacity * group.Opacity, clips, inFormula);
                break;

            case GeometryDrawing geometry when geometry.Geometry is { } shape:
                var fill = ToColor(geometry.Brush, opacity);
                var stroke = geometry.Pen is { } pen ? ToColor(pen.Brush, opacity) : null;
                if (fill is null && stroke is null) break;
                var path = ToPath(shape);
                if (path.IsEmpty)
                {
                    path.Dispose();
                    break;
                }

                page.Page.Operations.Add(new PdfPathOperation(
                    ToSkia(matrix * DipsToPoints), clips, path, fill, stroke, (float)(geometry.Pen?.Thickness ?? 0)));
                break;

            case GlyphRunDrawing glyphs:
                AddGlyphRun(glyphs, page, matrix, opacity, clips, inFormula);
                break;
        }
    }

    private void AddGlyphRun(GlyphRunDrawing drawing, PageState page, Matrix matrix, double opacity, List<SKPath>? clips, bool inFormula)
    {
        var run = drawing.GlyphRun;
        var count = run.GlyphIndices.Count;
        if (count == 0 || ToColor(drawing.ForegroundBrush, opacity) is not { } color) return;
        var toPoints = ToSkia(matrix * DipsToPoints);

        if (drawing.ForegroundBrush is { } brush && linkBrushes.TryGetValue(brush, out var url))
            AddLinkArea(page, run, matrix * DipsToPoints, url);

        var face = inFormula || run.IsSideways ? null : fonts.FaceFor(run.GlyphTypeface);
        if (face is null)
        {
            page.Page.Operations.Add(new PdfPathOperation(toPoints, clips, ToPath(run.BuildGeometry()), color, null, 0));
            return;
        }

        // WPF keeps a run's glyphs in logical order; a right-to-left run's origin is its right
        // edge and its glyphs advance leftwards (and a positive vertical offset moves a glyph up).
        var rightToLeft = (run.BidiLevel & 1) != 0;
        var glyphIds = new ushort[count];
        var positions = new SKPoint[count];
        var x = run.BaselineOrigin.X;
        for (var index = 0; index < count; index++)
        {
            glyphIds[index] = run.GlyphIndices[index];
            var advance = run.AdvanceWidths[index];
            double glyphX;
            if (rightToLeft)
            {
                x -= advance;
                glyphX = x;
            }
            else
            {
                glyphX = x;
                x += advance;
            }

            var glyphOffset = run.GlyphOffsets is { } offsets ? offsets[index] : default;
            positions[index] = new SKPoint((float)(glyphX + glyphOffset.X), (float)(run.BaselineOrigin.Y - glyphOffset.Y));
        }

        var text = GlyphTextMap.Create(run, count);
        if (!rightToLeft) text?.JoinWhenGlyphsAreUnmapped(run.GlyphTypeface.CharacterToGlyphMap, glyphIds);
        var flipped = rightToLeft && text is not null ? FindMirroredGlyphs(run, text, glyphIds) : null;
        var segmentStart = 0;
        for (var index = 0; index <= count; index++)
        {
            var isFlipped = index < count && flipped is not null && flipped[index];
            if (index < count && !isFlipped) continue;
            if (index > segmentStart) AddGlyphs(segmentStart, index, toPoints);
            if (isFlipped)
            {
                var centre = positions[index].X + run.AdvanceWidths[index] / 2;
                var flip = new Matrix(-1, 0, 0, 1, 2 * centre, 0);
                AddGlyphs(index, index + 1, ToSkia(flip * matrix * DipsToPoints));
            }

            segmentStart = index + 1;
        }

        void AddGlyphs(int from, int to, SKMatrix glyphsToPoints)
        {
            var ids = glyphIds[from..to];
            var (utf8, clusters) = text is null ? ([], new uint[to - from]) : text.Slice(from, to);
            foreach (var id in ids) face.Glyphs.Add(id);
            page.Page.Operations.Add(new PdfGlyphsOperation(glyphsToPoints, clips, face, run, ids, positions[from..to], utf8, clusters, color));
        }
    }

    // Glyphs WPF substituted by the mirrored counterpart's glyph for a paired character in a
    // right-to-left run: the replacement id (the character's own glyph) is put in glyphIds.
    private static bool[]? FindMirroredGlyphs(GlyphRun run, GlyphTextMap text, ushort[] glyphIds)
    {
        var map = run.GlyphTypeface.CharacterToGlyphMap;
        bool[]? flipped = null;
        for (var glyph = 0; glyph < glyphIds.Length; glyph++)
        {
            if (!text.TrySingleCharacter(glyph, out var character)
                || !PdfBidiMirroring.TryGetMirror(character, out var mirror)
                || !map.TryGetValue(character, out var own)
                || !map.TryGetValue(mirror, out var counterpart)
                || counterpart != glyphIds[glyph]
                || own == counterpart) continue;
            glyphIds[glyph] = own;
            (flipped ??= new bool[glyphIds.Length])[glyph] = true;
        }

        return flipped;
    }

    /// <summary>
    /// A glyph run's text, and which text each glyph stands for: a glyph's cluster is the
    /// characters from its first character up to the next cluster's (a cluster may have several
    /// glyphs, or one glyph several characters). Skia writes the PDF's text mapping from the
    /// UTF-8 text and the byte offset of every glyph's cluster in it.
    /// </summary>
    internal sealed class GlyphTextMap
    {
        private readonly int[] _firstCharacter;
        private readonly int[] _byteStart;

        private GlyphTextMap(string text, int[] firstCharacter, int[] byteStart)
        {
            Text = text;
            _firstCharacter = firstCharacter;
            _byteStart = byteStart;
        }

        public string Text { get; }

        /// <summary>Null when the run has no usable character mapping: its glyphs then carry no text.</summary>
        public static GlyphTextMap? Create(GlyphRun run, int glyphCount)
        {
            var characters = run.Characters;
            if (characters is not { Count: > 0 }) return null;

            var text = new string(characters.ToArray());
            var map = run.ClusterMap;
            if (map is { Count: > 0 } ? map.Count != text.Length : text.Length != glyphCount) return null;

            var firstCharacter = new int[glyphCount];
            Array.Fill(firstCharacter, -1);
            var previousGlyph = -1;
            for (var character = 0; character < text.Length; character++)
            {
                int glyph = map is { Count: > 0 } ? map[character] : character;
                if (glyph < previousGlyph || glyph >= glyphCount) return null;
                previousGlyph = glyph;
                if (firstCharacter[glyph] < 0) firstCharacter[glyph] = character;
            }

            for (var glyph = 0; glyph < glyphCount; glyph++)
            {
                if (firstCharacter[glyph] < 0) firstCharacter[glyph] = glyph == 0 ? 0 : firstCharacter[glyph - 1];
            }

            var byteStart = new int[text.Length + 1];
            var bytes = 0;
            for (var character = 0; character < text.Length;)
            {
                byteStart[character] = bytes;
                if (Rune.TryGetRuneAt(text, character, out var rune))
                {
                    if (rune.Utf16SequenceLength == 2) byteStart[character + 1] = bytes;
                    bytes += rune.Utf8SequenceLength;
                    character += rune.Utf16SequenceLength;
                }
                else
                {
                    bytes += 3;
                    character++;
                }
            }

            byteStart[text.Length] = bytes;
            return new GlyphTextMap(text, firstCharacter, byteStart);
        }

        /// <summary>
        /// When a glyph of the run is one the font does not reach from its character (an alternate, a
        /// swash, a contextual form), the PDF's font has no Unicode for it and that text would be lost.
        /// The run then becomes one cluster: Skia writes its whole text explicitly, which viewers use
        /// for search and copy. (One cluster per run, not per glyph: viewers separate spans.)
        /// </summary>
        public void JoinWhenGlyphsAreUnmapped(IDictionary<int, ushort> characterToGlyph, ushort[] glyphIds)
        {
            var unmapped = false;
            for (var glyph = 0; glyph < glyphIds.Length && !unmapped; glyph++)
            {
                if (!TrySingleCharacter(glyph, out var character) || char.IsWhiteSpace(character) || char.IsControl(character)) continue;
                unmapped = !characterToGlyph.TryGetValue(character, out var own) || own != glyphIds[glyph];
            }

            if (unmapped) Array.Fill(_firstCharacter, _firstCharacter[0]);
        }

        /// <summary>The glyph is the only one of its cluster, and the cluster is one character.</summary>
        public bool TrySingleCharacter(int glyph, out char character)
        {
            character = default;
            var first = _firstCharacter[glyph];
            if (glyph > 0 && _firstCharacter[glyph - 1] == first) return false;
            var end = glyph + 1 < _firstCharacter.Length ? _firstCharacter[glyph + 1] : Text.Length;
            if (end - first != 1 || char.IsSurrogate(Text[first])) return false;
            character = Text[first];
            return true;
        }

        /// <summary>The text of glyphs [from, to) (whole clusters) as UTF-8, with each glyph's cluster offset in it.</summary>
        public (byte[] Utf8, uint[] Clusters) Slice(int from, int to)
        {
            var startCharacter = _firstCharacter[from];
            var endCharacter = to < _firstCharacter.Length ? _firstCharacter[to] : Text.Length;
            var baseOffset = _byteStart[startCharacter];
            var utf8 = Encoding.UTF8.GetBytes(Text[startCharacter..endCharacter]);
            var clusters = new uint[to - from];
            for (var glyph = from; glyph < to; glyph++) clusters[glyph - from] = (uint)(_byteStart[_firstCharacter[glyph]] - baseOffset);
            return (utf8, clusters);
        }
    }

    // The clickable area of text drawn in a link's brush: the run's line box, joined with the
    // run before it when that sits on the same line right next to it.
    private static void AddLinkArea(PageState page, GlyphRun run, Matrix toPoints, string url)
    {
        var box = run.ComputeAlignmentBox();
        var local = new Rect(run.BaselineOrigin.X + box.X, run.BaselineOrigin.Y + box.Y, box.Width, box.Height);
        var transformed = Rect.Transform(local, toPoints);
        if (transformed.IsEmpty || transformed.Width <= 0 || transformed.Height <= 0) return;
        var area = new SKRect((float)transformed.Left, (float)transformed.Top, (float)transformed.Right, (float)transformed.Bottom);

        var areas = page.Page.Links;
        if (page.LastLinkArea.TryGetValue(url, out var last))
        {
            var previous = areas[last].Bounds;
            var height = Math.Min(previous.Height, area.Height);
            var overlap = Math.Min(previous.Bottom, area.Bottom) - Math.Max(previous.Top, area.Top);
            var gap = Math.Max(previous.Left, area.Left) - Math.Min(previous.Right, area.Right);
            if (overlap >= height * 0.5f && gap <= height * 0.35f)
            {
                areas[last] = new PdfLinkArea(SKRect.Union(previous, area), url);
                return;
            }
        }

        page.LastLinkArea[url] = areas.Count;
        areas.Add(new PdfLinkArea(area, url));
    }

    private static List<SKPath> AddClip(List<SKPath>? clips, Geometry geometry, Matrix matrix)
    {
        var path = ToPath(geometry);
        path.Transform(ToSkia(matrix * DipsToPoints));
        return [.. clips ?? [], path];
    }

    internal static SKColor? ToColor(System.Windows.Media.Brush? brush, double opacity)
    {
        switch (brush)
        {
            case SolidColorBrush solid:
                return WithAlpha(solid.Color, solid.Opacity * opacity);
            case GradientBrush { GradientStops.Count: > 0 } gradient:
                return WithAlpha(gradient.GradientStops[0].Color, gradient.Opacity * opacity);
            default:
                return null;
        }

        static SKColor? WithAlpha(Color color, double opacity)
        {
            var alpha = color.A * opacity;
            return alpha < 0.5 ? null : new SKColor(color.R, color.G, color.B, (byte)Math.Round(Math.Min(255, alpha)));
        }
    }

    internal static SKMatrix ToSkia(Matrix matrix) => new()
    {
        ScaleX = (float)matrix.M11,
        SkewY = (float)matrix.M12,
        SkewX = (float)matrix.M21,
        ScaleY = (float)matrix.M22,
        TransX = (float)matrix.OffsetX,
        TransY = (float)matrix.OffsetY,
        Persp2 = 1
    };

    internal static SKPath ToPath(Geometry geometry)
    {
        // CreateFromGeometry also applies the geometry's own transform, which a PathGeometry's figures do not carry.
        var source = geometry is PathGeometry { Transform.Value.IsIdentity: true } pathGeometry
            ? pathGeometry
            : PathGeometry.CreateFromGeometry(geometry);
        var path = new SKPath
        {
            FillType = source.FillRule == FillRule.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding
        };

        foreach (var figure in source.Figures)
        {
            path.MoveTo(ToPoint(figure.StartPoint));
            foreach (var segment in figure.Segments)
            {
                switch (segment)
                {
                    case LineSegment line:
                        path.LineTo(ToPoint(line.Point));
                        break;
                    case PolyLineSegment lines:
                        foreach (var point in lines.Points) path.LineTo(ToPoint(point));
                        break;
                    case BezierSegment bezier:
                        path.CubicTo(ToPoint(bezier.Point1), ToPoint(bezier.Point2), ToPoint(bezier.Point3));
                        break;
                    case PolyBezierSegment beziers:
                        for (var index = 0; index + 2 < beziers.Points.Count; index += 3)
                            path.CubicTo(ToPoint(beziers.Points[index]), ToPoint(beziers.Points[index + 1]), ToPoint(beziers.Points[index + 2]));
                        break;
                    case QuadraticBezierSegment quadratic:
                        path.QuadTo(ToPoint(quadratic.Point1), ToPoint(quadratic.Point2));
                        break;
                    case PolyQuadraticBezierSegment quadratics:
                        for (var index = 0; index + 1 < quadratics.Points.Count; index += 2)
                            path.QuadTo(ToPoint(quadratics.Points[index]), ToPoint(quadratics.Points[index + 1]));
                        break;
                    case ArcSegment arc:
                        path.ArcTo(
                            (float)arc.Size.Width,
                            (float)arc.Size.Height,
                            (float)arc.RotationAngle,
                            arc.IsLargeArc ? SKPathArcSize.Large : SKPathArcSize.Small,
                            arc.SweepDirection == SweepDirection.Clockwise ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise,
                            (float)arc.Point.X,
                            (float)arc.Point.Y);
                        break;
                }
            }

            if (figure.IsClosed) path.Close();
        }

        return path;
    }

    private static SKPoint ToPoint(Point point) => new((float)point.X, (float)point.Y);
}
