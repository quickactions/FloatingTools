using System.Windows;
using System.Windows.Media;
using FloatingTools.App.Models;

namespace FloatingTools.App.Notes;

public enum FormulaRenderStatus
{
    Rendered,
    Empty,
    UnsupportedSyntax,
    Invalid
}

/// <summary>
/// A formula rendered from its source: a frozen vector <see cref="Drawing"/> placed at
/// the origin with its <see cref="Size"/>, or a controlled failure. Never persisted.
/// </summary>
public sealed record FormulaRenderResult(
    FormulaRenderStatus Status,
    Drawing? Drawing,
    Size Size,
    string? Detail)
{
    public bool IsRendered => Status == FormulaRenderStatus.Rendered;

    /// <summary>A short message for the Notes UI; the detail stays out of normal view.</summary>
    public string Message => Status switch
    {
        FormulaRenderStatus.Rendered => string.Empty,
        FormulaRenderStatus.Empty => "Empty formula",
        FormulaRenderStatus.UnsupportedSyntax => "Unsupported formula syntax",
        _ => "Can't render this formula"
    };

    public static FormulaRenderResult Failed(FormulaRenderStatus status, string? detail = null) =>
        new(status, null, Size.Empty, detail);
}

/// <summary>Turns formula source into a drawing. Implementations never throw for bad input.</summary>
public interface IFormulaRenderer
{
    FormulaRenderResult Render(string source, string syntax, Brush foreground);
}

public static class FormulaRendering
{
    /// <summary>The renderer used by the Notes surface and exports.</summary>
    public static IFormulaRenderer Default { get; } = new WpfMathFormulaRenderer();

    /// <summary>
    /// A bitmap for export at <paramref name="dpi"/>, on white; null when the formula
    /// cannot render so the caller can fall back to its source text.
    /// </summary>
    public static System.Windows.Media.Imaging.BitmapSource? RenderBitmap(
        FormulaNoteBlock formula,
        double dpi,
        IFormulaRenderer? renderer = null)
    {
        var result = (renderer ?? Default).Render(formula.Source, formula.Syntax, Brushes.Black);
        if (!result.IsRendered || result.Drawing is null) return null;

        const double padding = 2;
        var width = result.Size.Width + padding * 2;
        var height = result.Size.Height + padding * 2;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            context.PushTransform(new TranslateTransform(padding, padding));
            context.DrawDrawing(result.Drawing);
            context.Pop();
        }

        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(width * dpi / 96)),
            Math.Max(1, (int)Math.Ceiling(height * dpi / 96)),
            dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
