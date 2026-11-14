using System.Windows;
using FloatingTools.App.Services.Pdf;

namespace FloatingTools.App.Notes.PdfReader;

/// <summary>
/// Where every page sits in the reader's continuous column, in WPF DIPs (1/96 in). Units:
/// a page is measured in PDF points (1/72 in); at zoom 1.0 ("100 %", actual size) one point
/// is 96/72 DIP; device pixels are DIPs × the display scale, applied only when rendering.
/// Pages are stacked top to bottom with a small gap, each centred in the column; the column is
/// at least as wide as the viewport, wider when a zoomed page is (then it scrolls sideways).
/// </summary>
public sealed class PdfReaderLayout
{
    public const double DipsPerPoint = 96d / 72d;
    public const double PageGap = 10;
    public const double SideMargin = 12;
    public const double TopMargin = 12;
    public const double BottomMargin = 16;

    private readonly double[] _tops;

    public PdfReaderLayout(IReadOnlyList<PdfPageInfo> pages, double zoom, double viewportWidth)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (!double.IsFinite(zoom) || zoom <= 0) throw new ArgumentOutOfRangeException(nameof(zoom));
        Pages = pages;
        Zoom = zoom;
        ViewportWidth = double.IsFinite(viewportWidth) && viewportWidth > 0 ? viewportWidth : 0;
        var widest = pages.Count == 0 ? 0 : pages.Max(page => page.WidthPoints) * DipsPerPoint * zoom;
        ExtentWidth = Math.Max(ViewportWidth, widest + 2 * SideMargin);
        _tops = new double[pages.Count];
        var y = TopMargin;
        for (var index = 0; index < pages.Count; index++)
        {
            _tops[index] = y;
            y += PageHeight(index) + (index + 1 < pages.Count ? PageGap : 0);
        }

        ExtentHeight = y + BottomMargin;
    }

    public IReadOnlyList<PdfPageInfo> Pages { get; }
    public double Zoom { get; }
    public double ViewportWidth { get; }
    public double ExtentWidth { get; }
    public double ExtentHeight { get; }
    public int PageCount => Pages.Count;

    public double PageWidth(int index) => Pages[index].WidthPoints * DipsPerPoint * Zoom;
    public double PageHeight(int index) => Pages[index].HeightPoints * DipsPerPoint * Zoom;

    /// <summary>The page's rectangle in the column (DIPs).</summary>
    public Rect PageRect(int index)
    {
        var width = PageWidth(index);
        return new Rect((ExtentWidth - width) / 2, _tops[index], width, PageHeight(index));
    }

    /// <summary>The zoom at which the widest page fills the viewport (less the side margins), within the zoom range.</summary>
    public static double FitWidthZoom(IReadOnlyList<PdfPageInfo> pages, double viewportWidth)
    {
        if (pages.Count == 0 || !double.IsFinite(viewportWidth) || viewportWidth <= 2 * SideMargin) return 1;
        var widest = pages.Max(page => page.WidthPoints) * DipsPerPoint;
        return PdfReaderZoom.Clamp((viewportWidth - 2 * SideMargin) / widest);
    }

    /// <summary>The page at (or nearest above) a vertical position in the column.</summary>
    public int PageAt(double y)
    {
        if (_tops.Length == 0) return -1;
        var index = Array.BinarySearch(_tops, y);
        if (index < 0) index = ~index - 1;
        return Math.Clamp(index, 0, _tops.Length - 1);
    }

    /// <summary>The pages that intersect [top, bottom] (DIPs), as an inclusive range; (-1, -1) for none.</summary>
    public (int First, int Last) PagesBetween(double top, double bottom)
    {
        if (_tops.Length == 0 || bottom < top) return (-1, -1);
        var first = PageAt(top);
        if (first >= 0 && _tops[first] + PageHeight(first) < top && first + 1 < _tops.Length) first++; // in the gap below it
        var last = PageAt(bottom);
        return first > last ? (-1, -1) : (first, last);
    }

    /// <summary>A column position as (page, fraction of that page's width and height); fractions may lie outside 0–1 in gaps.</summary>
    public (int Page, Point Fraction) ToPage(Point column)
    {
        var page = PageAt(column.Y);
        if (page < 0) return (-1, default);
        var rect = PageRect(page);
        return (page, new Point((column.X - rect.X) / rect.Width, (column.Y - rect.Y) / rect.Height));
    }

    /// <summary>The column position of a point given as a fraction of a page.</summary>
    public Point ToColumn(int page, Point fraction)
    {
        var rect = PageRect(page);
        return new Point(rect.X + fraction.X * rect.Width, rect.Y + fraction.Y * rect.Height);
    }
}

/// <summary>
/// The zoom range and its steps. 1.0 is "100 %" (actual size). The range, 25 %–400 %, is
/// what the render policy keeps sharp within its memory budget (high zoom renders only the
/// visible part of a page at full resolution).
/// </summary>
public static class PdfReaderZoom
{
    public const double Min = 0.25;
    public const double Max = 4.0;

    /// <summary>The stable steps of +/− and of each Ctrl+wheel notch (or touchpad pinch, which Windows sends as Ctrl+wheel).</summary>
    public static IReadOnlyList<double> Steps { get; } =
        [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0];

    public static double Clamp(double zoom) => double.IsFinite(zoom) ? Math.Clamp(zoom, Min, Max) : 1;

    /// <summary>The next step above the zoom (a fitted zoom between steps goes to the step above it).</summary>
    public static double StepIn(double zoom)
    {
        foreach (var step in Steps)
            if (step > zoom + 0.005) return step;
        return Max;
    }

    public static double StepOut(double zoom)
    {
        for (var index = Steps.Count - 1; index >= 0; index--)
            if (Steps[index] < zoom - 0.005) return Steps[index];
        return Min;
    }

    public static int Percent(double zoom) => (int)Math.Round(zoom * 100);
}
