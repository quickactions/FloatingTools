using System.Windows;
using System.Windows.Media;
using FloatingTools.App.Models;
using WpfMath.Parsers;
using WpfMath.Rendering;
using XamlMath;

namespace FloatingTools.App.Notes;

/// <summary>
/// LaTeX through WpfMath (XAML-Math). The only place Notes touches the library; every
/// non-fatal parser or renderer failure becomes <see cref="FormulaRenderStatus.Invalid"/>.
/// </summary>
public sealed class WpfMathFormulaRenderer : IFormulaRenderer
{
    /// <summary>Typographic size of display math, a little larger than Notes body text.</summary>
    public const double Scale = 19;

    // The parser recurses per group; refuse sources that could exhaust the stack
    // (an uncatchable crash) long before typical math gets anywhere near it.
    internal const int MaximumSourceLength = 20_000;
    internal const int MaximumGroupDepth = 96;

    private readonly Func<string, TexFormula> _parse;

    public WpfMathFormulaRenderer()
        : this(source => WpfTeXFormulaParser.Instance.Parse(source))
    {
    }

    /// <summary>Test seam: a parser that fails in ways typed input rarely reaches.</summary>
    internal WpfMathFormulaRenderer(Func<string, TexFormula> parse) => _parse = parse;

    public FormulaRenderResult Render(string source, string syntax, Brush foreground)
    {
        ArgumentNullException.ThrowIfNull(foreground);
        if (!string.Equals(syntax, FormulaNoteBlock.LatexSyntax, StringComparison.OrdinalIgnoreCase))
            return FormulaRenderResult.Failed(FormulaRenderStatus.UnsupportedSyntax, syntax);
        if (string.IsNullOrWhiteSpace(source))
            return FormulaRenderResult.Failed(FormulaRenderStatus.Empty);
        if (source.Length > MaximumSourceLength || GroupDepth(source) > MaximumGroupDepth)
            return FormulaRenderResult.Failed(FormulaRenderStatus.Invalid, "The formula is too large or too deeply nested.");

        try
        {
            var formula = _parse(LatexCompatibility.ForRendering(source)); // the source itself stays as written
            var environment = WpfTeXEnvironment.Create(TexStyle.Display, Scale, "Segoe UI", foreground);
            var drawing = new DrawingGroup();
            using (var context = drawing.Open())
            {
                formula.RenderTo(context, environment, Scale);
            }

            var bounds = drawing.Bounds;
            if (bounds.IsEmpty || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
                return FormulaRenderResult.Failed(FormulaRenderStatus.Invalid, "The formula has nothing to draw.");

            // Place the ink at the origin so measuring and drawing agree.
            var placed = new DrawingGroup { Transform = new TranslateTransform(-bounds.X, -bounds.Y) };
            placed.Children.Add(drawing);
            placed.Freeze();
            return new FormulaRenderResult(FormulaRenderStatus.Rendered, placed, bounds.Size, null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Not every WpfMath failure derives from TexException (for example
            // SymbolNotFoundException), so the boundary catches every non-fatal error.
            return FormulaRenderResult.Failed(FormulaRenderStatus.Invalid, exception.Message);
        }
    }

    internal static int GroupDepth(string source)
    {
        int depth = 0, deepest = 0;
        for (var index = 0; index < source.Length; index++)
        {
            switch (source[index])
            {
                case '\\':
                    index++; // an escaped brace does not open a group
                    break;
                case '{':
                    deepest = Math.Max(deepest, ++depth);
                    break;
                case '}':
                    depth = Math.Max(0, depth - 1);
                    break;
            }
        }

        return deepest;
    }
}
