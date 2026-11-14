using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.Services.Pdf;

namespace FloatingTools.App.Controls.PdfReader;

/// <summary>
/// The reader's continuous page column (N11). One element the size of the whole document,
/// inside a ScrollViewer, that draws only the pages near the viewport: a white page with a
/// subtle edge at its exact aspect ratio immediately (so nothing jumps when bitmaps arrive),
/// its bitmap once rendered, a sharper region at high zoom, search and selection highlights.
/// It never creates per-page elements, so a 1 000-page PDF costs the same as a 3-page one.
/// Bitmaps come from <see cref="PdfRenderCache"/>; text selection uses PDFium's character
/// positions (N13).
/// </summary>
public sealed class PdfPagesSurface : FrameworkElement
{
    private static readonly Brush PageBrush = Frozen(new SolidColorBrush(Colors.White));
    private static readonly Pen PageEdge = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0))), 1));
    private static readonly Brush ShadowBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x14, 0, 0, 0)));
    private static readonly Brush PlaceholderInk = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0x60, 0x60, 0x60)));
    private static readonly Brush FailureInk = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0x55, 0x00)));
    private static readonly Brush MatchBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xD5, 0x00)));
    private static readonly Brush CurrentMatchBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0x8C, 0x00)));
    private static readonly Pen CurrentMatchPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromRgb(0xE0, 0x6A, 0x00))), 1));
    private static readonly Brush SelectionBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x60, 0x1E, 0x78, 0xE6)));
    private static readonly Typeface PlaceholderFace = new("Segoe UI");

    private IPdfDocumentSession? _session;
    private PdfRenderCache? _cache;
    private PdfReaderLayout? _layout;
    private double _zoom = 1;
    private double _viewportWidth;
    private Rect _viewport;
    private bool _settled = true;
    private readonly Dictionary<PdfSearchMatch, IReadOnlyList<Rect>> _matchBounds = [];
    private readonly HashSet<PdfSearchMatch> _matchBoundsPending = [];
    private IReadOnlyList<PdfSearchMatch> _matches = [];
    private PdfSearchMatch? _currentMatch;
    private readonly PdfTextSelection _selection;

    public PdfPagesSurface()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        _selection = new PdfTextSelection(this);
        _selection.Changed += (_, _) => InvalidateVisual();
        Unloaded += (_, _) => _selection.Cancel();
    }

    public PdfReaderLayout? Layout => _layout;
    public PdfRenderCache? Cache => _cache;
    public IPdfDocumentSession? Session => _session;
    public PdfTextSelection Selection => _selection;
    public double Zoom => _zoom;

    /// <summary>Shows a document (or none). The previous cache is cancelled and dropped.</summary>
    public void SetSession(IPdfDocumentSession? session, PdfRenderPolicy? policy = null)
    {
        if (ReferenceEquals(session, _session)) return;
        _cache?.Dispose();
        _cache = null;
        _session = session;
        _matchBounds.Clear();
        _matchBoundsPending.Clear();
        _selection.Clear();
        if (session is not null)
        {
            _cache = new PdfRenderCache(session, policy);
            _cache.Changed += (_, _) => InvalidateVisual();
        }

        Relayout();
    }

    public void SetZoom(double zoom)
    {
        if (Math.Abs(zoom - _zoom) < 0.0001) return;
        _zoom = zoom;
        Relayout();
    }

    public void SetViewportWidth(double width)
    {
        if (Math.Abs(width - _viewportWidth) < 0.5) return;
        _viewportWidth = width;
        Relayout();
    }

    private void Relayout()
    {
        _layout = _session is { } session ? new PdfReaderLayout(session.Pages, _zoom, _viewportWidth) : null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>The part of the column on screen; <paramref name="settled"/> once scrolling and zooming pause.</summary>
    public void SetViewport(Rect viewport, bool settled)
    {
        _viewport = viewport;
        _settled = settled;
        Refresh();
    }

    public void Refresh()
    {
        if (_layout is null || _cache is null || _viewport.IsEmpty) return;
        _cache.Update(_layout, _viewport, DpiScale, _settled);
        RequestMatchBounds();
        InvalidateVisual();
    }

    internal double DpiScale => PresentationSource.FromVisual(this) is { CompositionTarget: { } target } ? target.TransformToDevice.M11 : VisualTreeHelper.GetDpi(this).DpiScaleX;

    protected override Size MeasureOverride(Size availableSize) =>
        _layout is null ? new Size(0, 0) : new Size(_layout.ExtentWidth, _layout.ExtentHeight);

    protected override Size ArrangeOverride(Size finalSize) => finalSize;

    // ------------------------------------------------------------------ search highlights

    public void SetMatches(IReadOnlyList<PdfSearchMatch> matches, PdfSearchMatch? current)
    {
        _matches = matches;
        _currentMatch = current;
        if (current is { } match && !_matchBounds.ContainsKey(match)) _ = FetchBoundsAsync(match);
        RequestMatchBounds();
        InvalidateVisual();
    }

    /// <summary>The current match's rectangles in column coordinates (empty until PDFium answers).</summary>
    public async Task<Rect?> CurrentMatchColumnBoundsAsync()
    {
        if (_currentMatch is not { } match || _layout is null) return null;
        var bounds = _matchBounds.TryGetValue(match, out var known) ? known : await FetchBoundsAsync(match);
        if (bounds.Count == 0 || _layout is null || match.PageIndex >= _layout.PageCount) return null;
        var page = _layout.PageRect(match.PageIndex);
        var union = Rect.Empty;
        foreach (var rect in bounds) union.Union(ToColumn(page, rect));
        return union;
    }

    private void RequestMatchBounds()
    {
        if (_layout is null || _matches.Count == 0 || _viewport.IsEmpty) return;
        var (first, last) = _layout.PagesBetween(_viewport.Top, _viewport.Bottom);
        if (first < 0) return;
        var fetched = 0;
        foreach (var match in _matches)
        {
            if (match.PageIndex < first || match.PageIndex > last || _matchBounds.ContainsKey(match) || _matchBoundsPending.Contains(match)) continue;
            _ = FetchBoundsAsync(match);
            if (++fetched >= 200) break;
        }
    }

    private async Task<IReadOnlyList<Rect>> FetchBoundsAsync(PdfSearchMatch match)
    {
        if (_session is not { IsDisposed: false } session) return [];
        _matchBoundsPending.Add(match);
        try
        {
            var bounds = await session.GetTextBoundsAsync(match.PageIndex, match.CharRanges);
            if (ReferenceEquals(session, _session))
            {
                _matchBounds[match] = bounds;
                InvalidateVisual();
            }

            return bounds;
        }
        catch (Exception exception) when (exception is ObjectDisposedException or OperationCanceledException or PdfPageException or ArgumentOutOfRangeException)
        {
            return [];
        }
        finally
        {
            _matchBoundsPending.Remove(match);
        }
    }

    // ------------------------------------------------------------------ drawing

    protected override void OnRender(DrawingContext dc)
    {
        // Transparent hit surface over the whole column: presses in the gaps still belong to the reader.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_layout is not { PageCount: > 0 } layout || _viewport.IsEmpty) return;
        var (first, last) = layout.PagesBetween(_viewport.Top - 200, _viewport.Bottom + 200);
        if (first < 0) return;
        var dpi = DpiScale;
        for (var index = first; index <= last; index++)
        {
            var rect = Snap(layout.PageRect(index), dpi);
            dc.DrawRectangle(ShadowBrush, null, new Rect(rect.X + 1, rect.Y + 2, rect.Width, rect.Height));
            dc.DrawRectangle(PageBrush, null, rect);
            var visual = _cache?.Get(index);
            if (visual?.Base is { } bitmap) dc.DrawImage(bitmap.Bitmap, rect);
            if (visual?.Detail is { } detail)
            {
                var scale = rect.Width / detail.FullWidth;
                dc.DrawImage(detail.Bitmap, new Rect(rect.X + detail.Region.X * scale, rect.Y + detail.Region.Y * scale,
                    detail.Region.Width * scale, detail.Region.Height * scale));
            }

            if (visual?.Failure is { } failure) DrawCentred(dc, failure, rect, FailureInk, 12);
            else if (visual?.Base is null) DrawCentred(dc, (index + 1).ToString(CultureInfo.InvariantCulture), rect, PlaceholderInk, Math.Clamp(rect.Width / 12, 10, 28));

            DrawMatches(dc, index, rect);
            foreach (var selected in _selection.BoundsOn(index)) dc.DrawRectangle(SelectionBrush, null, ToColumn(rect, selected));
            dc.DrawRectangle(null, PageEdge, rect);
        }
    }

    private void DrawMatches(DrawingContext dc, int page, Rect pageRect)
    {
        foreach (var (match, bounds) in _matchBounds)
        {
            if (match.PageIndex != page) continue;
            var isCurrent = _currentMatch == match;
            foreach (var rect in bounds)
            {
                var column = ToColumn(pageRect, rect);
                column.Inflate(1, 1);
                dc.DrawRectangle(isCurrent ? CurrentMatchBrush : MatchBrush, isCurrent ? CurrentMatchPen : null, column);
            }
        }
    }

    private void DrawCentred(DrawingContext dc, string text, Rect rect, Brush ink, double size)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, PlaceholderFace, size, ink,
            VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(10, rect.Width - 24), TextAlignment = TextAlignment.Center };
        dc.DrawText(formatted, new Point(rect.X + 12, rect.Y + (rect.Height - formatted.Height) / 2));
    }

    /// <summary>A page fraction rectangle (0–1) as a column rectangle.</summary>
    public static Rect ToColumn(Rect page, Rect fraction) =>
        new(page.X + fraction.X * page.Width, page.Y + fraction.Y * page.Height, fraction.Width * page.Width, fraction.Height * page.Height);

    // Whole device pixels, so a bitmap rendered at device resolution maps 1:1 (sharp text).
    private static Rect Snap(Rect rect, double dpi)
    {
        if (dpi <= 0) return rect;
        var x = Math.Round(rect.X * dpi) / dpi;
        var y = Math.Round(rect.Y * dpi) / dpi;
        return new Rect(x, y, Math.Round(rect.Width * dpi) / dpi, Math.Round(rect.Height * dpi) / dpi);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    // ------------------------------------------------------------------ pointer: text selection

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = _layout?.ToPage(e.GetPosition(this)) is { Page: >= 0, Fraction: var f } && f.X is >= 0 and <= 1 && f.Y is >= 0 and <= 1;
        Cursor = over ? Cursors.IBeam : null;
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) _selection.ExtendTo(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_layout is null) return;
        if (e.ClickCount == 2)
        {
            _selection.SelectWordAt(e.GetPosition(this));
        }
        else
        {
            _selection.BeginAt(e.GetPosition(this));
            CaptureMouse();
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
}
