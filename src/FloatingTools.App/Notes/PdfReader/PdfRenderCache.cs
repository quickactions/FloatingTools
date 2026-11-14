using System.Windows;
using System.Windows.Media.Imaging;
using FloatingTools.App.Services.Pdf;

namespace FloatingTools.App.Notes.PdfReader;

/// <summary>
/// The reader's render budget (N11). A page is rendered whole up to <see cref="BaseMaxPixels"/>;
/// beyond that (high zoom on a high-DPI display) the whole page is rendered at the capped
/// resolution and, once scrolling settles, only the visible part is rendered sharp, up to
/// <see cref="MaxTilePixels"/>. All bitmaps together stay within <see cref="MaxCacheBytes"/>,
/// minus whatever the pages on screen need.
/// </summary>
public sealed record PdfRenderPolicy(
    long BaseMaxPixels = 6_000_000,
    long MaxTilePixels = 12_000_000,
    long MaxCacheBytes = 160L * 1024 * 1024,
    int PrefetchAfter = 2,
    int PrefetchBefore = 1,
    int KeepAround = 3,
    double DetailMarginDips = 200)
{
    public static PdfRenderPolicy Default { get; } = new();
}

/// <summary>What to draw for a page: its whole-page bitmap (perhaps from an older zoom, stretched), a sharp region, or a failure.</summary>
public sealed record PdfPageVisual(PdfRenderResult? Base, PdfRenderResult? Detail, string? Failure);

/// <summary>
/// Decides, for the current layout and viewport, which page bitmaps should exist; renders the
/// missing ones (visible pages first, then a few around them), cancels requests that went stale
/// (scrolled away, zoom changed) so they never publish, and evicts bitmaps far from the viewport
/// or over budget. Called on the UI thread; results come back on it.
/// </summary>
public sealed class PdfRenderCache : IDisposable
{
    private readonly IPdfDocumentSession _session;
    private readonly Dictionary<int, Entry> _entries = [];
    private readonly SynchronizationContext? _context;
    private PdfReaderLayout? _layout;
    private Rect _viewport;
    private double _dpiScale = 1;
    private bool _disposed;

    public PdfRenderCache(IPdfDocumentSession session, PdfRenderPolicy? policy = null)
    {
        _session = session;
        Policy = policy ?? PdfRenderPolicy.Default;
        _context = SynchronizationContext.Current;
    }

    public PdfRenderPolicy Policy { get; }

    /// <summary>A bitmap arrived (or a page failed): redraw.</summary>
    public event EventHandler? Changed;

    public long CachedBytes => _entries.Values.Sum(entry => entry.Bytes);
    public int CachedPageCount => _entries.Values.Count(entry => entry.Base is not null);
    public int PendingCount => _entries.Values.Sum(entry => (entry.BaseRequest is null ? 0 : 1) + (entry.DetailRequest is null ? 0 : 1));
    public int RenderedCount { get; private set; }
    public int CancelledCount { get; private set; }
    public IEnumerable<int> CachedPages => _entries.Where(pair => pair.Value.Base is not null).Select(pair => pair.Key);

    public PdfPageVisual? Get(int page) =>
        _entries.TryGetValue(page, out var entry) && (entry.Base is not null || entry.Detail is not null || entry.Failure is not null)
            ? new PdfPageVisual(entry.Base, entry.Detail, entry.Failure)
            : null;

    /// <summary>The device pixels per point a page is drawn at, for a zoom and display scale.</summary>
    public static double TargetPixelsPerPoint(double zoom, double dpiScale) =>
        Math.Min(zoom * PdfReaderLayout.DipsPerPoint * dpiScale, 16);

    /// <summary>The whole-page resolution: the target, unless the page would exceed the base budget.</summary>
    public double BasePixelsPerPoint(int page, double target)
    {
        var info = _session.Pages[page];
        var pixels = info.WidthPoints * target * info.HeightPoints * target;
        return pixels <= Policy.BaseMaxPixels ? target : Math.Sqrt(Policy.BaseMaxPixels / (info.WidthPoints * info.HeightPoints));
    }

    /// <summary>
    /// Brings the cache in line with what is on screen. <paramref name="settled"/> is false
    /// while scrolling or zooming quickly: then only whole-page bitmaps are requested.
    /// </summary>
    public void Update(PdfReaderLayout layout, Rect viewport, double dpiScale, bool settled)
    {
        if (_disposed || layout.PageCount == 0) return;
        _layout = layout;
        _viewport = viewport;
        _dpiScale = dpiScale > 0 && double.IsFinite(dpiScale) ? dpiScale : 1;
        var (first, last) = layout.PagesBetween(viewport.Top, viewport.Bottom);
        if (first < 0) return;
        var target = TargetPixelsPerPoint(layout.Zoom, _dpiScale);
        var wantFrom = Math.Max(0, first - Policy.PrefetchBefore);
        var wantTo = Math.Min(layout.PageCount - 1, last + Policy.PrefetchAfter);
        var keepFrom = Math.Max(0, first - Policy.KeepAround);
        var keepTo = Math.Min(layout.PageCount - 1, last + Policy.KeepAround);

        // Far pages go, and anything they were waiting for is cancelled.
        foreach (var page in _entries.Keys.Where(page => page < keepFrom || page > keepTo).ToList()) Drop(page);

        for (var page = first; page <= last; page++) EnsureBase(page, target, prefetch: false);
        for (var page = wantFrom; page <= wantTo; page++)
            if (page < first || page > last) EnsureBase(page, target, prefetch: true);
        for (var page = keepFrom; page <= keepTo; page++)
            if ((page < wantFrom || page > wantTo) && _entries.TryGetValue(page, out var idle)) idle.CancelBase(this); // kept only if already there

        for (var page = first; page <= last; page++)
        {
            if (settled) EnsureDetail(page, target);
            else if (_entries.TryGetValue(page, out var moving)) moving.CancelDetail(this);
        }

        for (var page = keepFrom; page <= keepTo; page++)
            if ((page < first || page > last) && _entries.TryGetValue(page, out var offScreen)) offScreen.DropDetail(this);

        EnforceBudget(first, last);
    }

    private Entry EntryFor(int page)
    {
        if (!_entries.TryGetValue(page, out var entry)) _entries[page] = entry = new Entry();
        return entry;
    }

    private void EnsureBase(int page, double target, bool prefetch)
    {
        var entry = EntryFor(page);
        if (entry.Failure is not null) return;
        var wanted = BasePixelsPerPoint(page, target);
        if (entry.Base is { } current && Near(current.PixelsPerPoint, wanted)) { entry.CancelBase(this); return; }
        if (entry.BaseRequest is { } pending && Near(pending.PixelsPerPoint, wanted)) return;
        entry.CancelBase(this);
        entry.BaseRequest = Start(page, new PdfRenderRequest(page, wanted, IsPrefetch: prefetch), detail: false);
    }

    private void EnsureDetail(int page, double target)
    {
        var entry = EntryFor(page);
        if (entry.Failure is not null || _layout is null) return;
        var basePpp = BasePixelsPerPoint(page, target);
        if (basePpp >= target * 0.97) { entry.DropDetail(this); return; } // the whole page is already sharp
        var region = DetailRegion(page, target);
        if (region is not { } wanted) { entry.DropDetail(this); return; }
        if (entry.Detail is { } current && Near(current.PixelsPerPoint, target) && Contains(current.Region, wanted)) { entry.CancelDetail(this); return; }
        if (entry.DetailRequest is { } pending && Near(pending.PixelsPerPoint, target) && Contains(pending.Region, wanted)) return;
        entry.CancelDetail(this);
        var expanded = Expand(page, target, wanted);
        entry.DetailRequest = Start(page, new PdfRenderRequest(page, target, expanded), detail: true);
    }

    // The visible part of the page, in device pixels of the full page at the target scale.
    private PdfPixelRect? DetailRegion(int page, double target)
    {
        var rect = _layout!.PageRect(page);
        var visible = Rect.Intersect(rect, _viewport);
        if (visible.IsEmpty || visible.Width < 1 || visible.Height < 1) return null;
        var pixelsPerDip = target / (PdfReaderLayout.DipsPerPoint * _layout.Zoom);
        var info = _session.Pages[page];
        var fullWidth = (int)Math.Round(info.WidthPoints * target);
        var fullHeight = (int)Math.Round(info.HeightPoints * target);
        var x = (int)Math.Floor((visible.X - rect.X) * pixelsPerDip);
        var y = (int)Math.Floor((visible.Y - rect.Y) * pixelsPerDip);
        var right = (int)Math.Ceiling((visible.Right - rect.X) * pixelsPerDip);
        var bottom = (int)Math.Ceiling((visible.Bottom - rect.Y) * pixelsPerDip);
        x = Math.Clamp(x, 0, fullWidth - 1);
        y = Math.Clamp(y, 0, fullHeight - 1);
        right = Math.Clamp(right, x + 1, fullWidth);
        bottom = Math.Clamp(bottom, y + 1, fullHeight);
        return new PdfPixelRect(x, y, right - x, bottom - y);
    }

    // The visible region plus a margin (so small scrolls stay sharp), within the tile budget.
    private PdfPixelRect Expand(int page, double target, PdfPixelRect region)
    {
        var info = _session.Pages[page];
        var fullWidth = (int)Math.Round(info.WidthPoints * target);
        var fullHeight = (int)Math.Round(info.HeightPoints * target);
        var margin = (int)(Policy.DetailMarginDips * _dpiScale);
        while (margin > 0)
        {
            var x = Math.Max(0, region.X - margin);
            var y = Math.Max(0, region.Y - margin);
            var expanded = new PdfPixelRect(x, y,
                Math.Min(fullWidth, region.X + region.Width + margin) - x,
                Math.Min(fullHeight, region.Y + region.Height + margin) - y);
            if (expanded.PixelCount <= Policy.MaxTilePixels) return expanded;
            margin /= 2;
        }

        if (region.PixelCount <= Policy.MaxTilePixels) return region;
        // A giant viewport at extreme zoom: keep the region's top-left part within budget.
        var height = (int)Math.Max(1, Policy.MaxTilePixels / region.Width);
        return region with { Height = Math.Min(region.Height, height) };
    }

    private Request Start(int page, PdfRenderRequest request, bool detail)
    {
        var cancel = new CancellationTokenSource();
        var pending = new Request(request.PixelsPerPoint, request.Region ?? default, cancel);
        _ = RunAsync(page, request, pending, detail);
        return pending;
    }

    private async Task RunAsync(int page, PdfRenderRequest request, Request pending, bool detail)
    {
        PdfRenderResult? result = null;
        string? failure = null;
        try
        {
            result = await _session.RenderAsync(request, pending.Cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (PdfPageException exception)
        {
            failure = exception.Message;
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or OutOfMemoryException)
        {
            failure = "This page could not be shown.";
        }

        Post(() => Complete(page, pending, detail, result, failure));
    }

    private void Post(Action action)
    {
        if (_context is null) action();
        else _context.Post(static state => ((Action)state!)(), action);
    }

    private void Complete(int page, Request pending, bool detail, PdfRenderResult? result, string? failure)
    {
        var current = _entries.TryGetValue(page, out var entry) && ReferenceEquals(detail ? entry.DetailRequest : entry.BaseRequest, pending);
        if (_disposed || !current || pending.Cancel.IsCancellationRequested)
        {
            // Stale: scrolled away, zoom changed or the reader closed. Never published.
            if (result is not null || pending.Cancel.IsCancellationRequested) CancelledCount++;
            pending.Cancel.Dispose();
            return;
        }

        pending.Cancel.Dispose();
        if (detail) entry!.DetailRequest = null; else entry!.BaseRequest = null;
        if (failure is not null)
        {
            entry.Failure = failure;
        }
        else if (result is not null)
        {
            RenderedCount++;
            if (detail) entry.Detail = result; else entry.Base = result;
        }

        if (_layout is { } layout && result is not null)
        {
            var (first, last) = layout.PagesBetween(_viewport.Top, _viewport.Bottom);
            EnforceBudget(first, last);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void EnforceBudget(int first, int last)
    {
        if (first < 0) return;
        var centre = (first + last) / 2.0;
        // Farthest from the viewport first; pages on screen are never evicted.
        foreach (var page in _entries.Keys.OrderByDescending(page => Math.Abs(page - centre)).ToList())
        {
            if (CachedBytes <= Policy.MaxCacheBytes) return;
            if (page >= first && page <= last)
            {
                continue;
            }

            Drop(page);
        }

        // Still over (huge visible pages): drop the sharp regions of visible pages last.
        foreach (var page in _entries.Keys.ToList())
        {
            if (CachedBytes <= Policy.MaxCacheBytes) return;
            _entries[page].DropDetail(this);
        }
    }

    private void Drop(int page)
    {
        if (!_entries.Remove(page, out var entry)) return;
        entry.CancelBase(this);
        entry.CancelDetail(this);
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= b * 0.03;

    private static bool Contains(PdfPixelRect outer, PdfPixelRect inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.X + inner.Width <= outer.X + outer.Width && inner.Y + inner.Height <= outer.Y + outer.Height;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var page in _entries.Keys.ToList()) Drop(page);
    }

    private sealed record Request(double PixelsPerPoint, PdfPixelRect Region, CancellationTokenSource Cancel);

    private sealed class Entry
    {
        public PdfRenderResult? Base { get; set; }
        public PdfRenderResult? Detail { get; set; }
        public Request? BaseRequest { get; set; }
        public Request? DetailRequest { get; set; }
        public string? Failure { get; set; }
        public long Bytes => (Base?.ByteCount ?? 0) + (Detail?.ByteCount ?? 0);

        public void CancelBase(PdfRenderCache cache)
        {
            if (BaseRequest is null) return;
            BaseRequest.Cancel.Cancel();
            BaseRequest = null;
        }

        public void CancelDetail(PdfRenderCache cache)
        {
            if (DetailRequest is null) return;
            DetailRequest.Cancel.Cancel();
            DetailRequest = null;
        }

        public void DropDetail(PdfRenderCache cache)
        {
            CancelDetail(cache);
            Detail = null;
        }
    }
}
