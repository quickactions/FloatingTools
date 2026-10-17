using System.Globalization;
using System.Windows.Media;
using WpfMath.Parsers;
using WpfMath.Rendering;
using XamlMath;
using XamlMath.Boxes;
using XamlMath.Rendering;
using XamlMath.Rendering.Transformations;

namespace FloatingTools.App.Notes;

/// <summary>
/// An inline formula's vector geometry placed at the origin, with the distance from its
/// top to the math baseline so it can sit on the surrounding text's baseline. Colour is
/// applied when drawing, so one result serves every brush.
/// </summary>
public sealed record InlineFormulaRenderResult(
    FormulaRenderStatus Status,
    Geometry? Geometry,
    double Width,
    double Height,
    double Baseline,
    string? Detail)
{
    public bool IsRendered => Status == FormulaRenderStatus.Rendered;
}

/// <summary>
/// WpfMath in text style for formulas inside prose. The root box's height (from a
/// recording renderer) gives the baseline. Results are cached by LaTeX and scale.
/// </summary>
public static class InlineFormulaRendering
{
    private const int CacheCapacity = 2048;
    private static readonly Dictionary<(string Latex, double Scale), LinkedListNode<CacheEntry>> Cache = new();
    private static readonly LinkedList<CacheEntry> Recent = new();
    private static readonly object Gate = new();

    private sealed record CacheEntry((string Latex, double Scale) Key, InlineFormulaRenderResult Result);

    /// <summary>Renders performed (not served from the cache): for tests and diagnostics.</summary>
    public static int RenderCount { get; private set; }

    public static InlineFormulaRenderResult Render(string latex, double scale)
    {
        ArgumentNullException.ThrowIfNull(latex);
        var key = (latex, scale);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var node))
            {
                Recent.Remove(node);
                Recent.AddFirst(node);
                return node.Value.Result;
            }
        }

        var result = RenderUncached(latex, scale);
        lock (Gate)
        {
            if (!Cache.ContainsKey(key))
            {
                Cache[key] = Recent.AddFirst(new CacheEntry(key, result));
                if (Cache.Count > CacheCapacity && Recent.Last is { } oldest)
                {
                    Recent.RemoveLast();
                    Cache.Remove(oldest.Value.Key);
                }
            }
        }

        return result;
    }

    private static InlineFormulaRenderResult RenderUncached(string latex, double scale)
    {
        RenderCount++;
        if (string.IsNullOrWhiteSpace(latex))
            return new InlineFormulaRenderResult(FormulaRenderStatus.Empty, null, 0, 0, 0, null);
        if (latex.Length > WpfMathFormulaRenderer.MaximumSourceLength
            || WpfMathFormulaRenderer.GroupDepth(latex) > WpfMathFormulaRenderer.MaximumGroupDepth)
            return new InlineFormulaRenderResult(FormulaRenderStatus.Invalid, null, 0, 0, 0, "The formula is too large or too deeply nested.");

        try
        {
            var formula = WpfTeXFormulaParser.Instance.Parse(LatexCompatibility.ForRendering(latex)); // the source itself stays as written
            var environment = WpfTeXEnvironment.Create(TexStyle.Text, scale, "Segoe UI", Brushes.Black);
            var geometry = new GeometryGroup();
            var recorder = new RootBoxRecorder(new GeometryElementRenderer(geometry, scale));
            formula.RenderTo(recorder, environment, 0, 0);
            if (recorder.Root is not { } root)
                return new InlineFormulaRenderResult(FormulaRenderStatus.Invalid, null, 0, 0, 0, "The formula has nothing to draw.");

            // The root box is drawn with its top at 0 and its baseline at y = height.
            var baseline = recorder.Y * scale;
            var ink = geometry.Bounds;
            var left = ink.IsEmpty ? 0 : Math.Min(0, ink.Left);
            var top = ink.IsEmpty ? 0 : Math.Min(0, ink.Top);
            var right = Math.Max(root.Width * scale, ink.IsEmpty ? 0 : ink.Right);
            var bottom = Math.Max((root.Height + root.Depth) * scale, ink.IsEmpty ? 0 : ink.Bottom);
            if (!double.IsFinite(right - left) || !double.IsFinite(bottom - top) || right - left <= 0)
                return new InlineFormulaRenderResult(FormulaRenderStatus.Invalid, null, 0, 0, 0, "The formula has nothing to draw.");
            geometry.Transform = new TranslateTransform(-left, -top);
            return new InlineFormulaRenderResult(FormulaRenderStatus.Rendered, Compact(geometry), right - left, bottom - top, baseline - top, null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // As for formula blocks: every non-fatal WpfMath failure is a controlled one.
            return new InlineFormulaRenderResult(FormulaRenderStatus.Invalid, null, 0, 0, 0, exception.Message);
        }
    }

    /// <summary>
    /// The same outline as one frozen StreamGeometry. A GeometryGroup of glyph paths costs
    /// WPF far more on every frame of a text editor holding many formulas (measured: 150 ms
    /// per key with 200 formulas, against 18 ms as stream geometry); still vector-drawn.
    /// </summary>
    private static Geometry Compact(Geometry geometry)
    {
        var path = PathGeometry.CreateFromGeometry(geometry);
        var compact = path.Figures.Count == 0
            ? Geometry.Empty
            : Geometry.Parse(path.ToString(CultureInfo.InvariantCulture));
        compact.Freeze();
        return compact;
    }

    private sealed class RootBoxRecorder(IElementRenderer inner) : IElementRenderer
    {
        public Box? Root { get; private set; }
        public double Y { get; private set; }

        public void RenderElement(Box box, double x, double y)
        {
            if (Root is null)
            {
                Root = box;
                Y = y;
            }

            inner.RenderElement(box, x, y);
        }

        public void RenderCharacter(CharInfo info, double x, double y, IBrush? foreground) =>
            inner.RenderCharacter(info, x, y, foreground);

        public void RenderLine(XamlMath.Rendering.Point point0, XamlMath.Rendering.Point point1, IBrush? foreground) =>
            inner.RenderLine(point0, point1, foreground);

        public void RenderRectangle(Rectangle rectangle, IBrush? foreground) => inner.RenderRectangle(rectangle, foreground);

        public void RenderTransformed(Box box, IEnumerable<Transformation> transforms, double x, double y) =>
            inner.RenderTransformed(box, transforms, x, y);

        public void FinishRendering() => inner.FinishRendering();
    }
}
