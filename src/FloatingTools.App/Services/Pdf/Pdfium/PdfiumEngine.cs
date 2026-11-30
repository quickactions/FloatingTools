using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FloatingTools.App.Services.Pdf.Pdfium;

/// <summary>
/// <see cref="INotePdfEngine"/> on PDFium (N10). Nothing native happens until the first
/// <see cref="OpenAsync"/>: then the PDFium thread starts and initializes the library.
/// Every call for every document runs on that one thread (PDFium is not thread-safe).
/// When the last document closes and none opens for <see cref="DefaultIdleRelease"/>, the
/// library is destroyed on that thread (its font and page caches go with it); the next open
/// initializes it again. An open document is never affected: the release runs on the PDF
/// thread after everything queued before it and re-checks that no document is loaded.
/// <see cref="Dispose"/> (app exit) closes the open documents, then destroys the library.
/// </summary>
public sealed class PdfiumEngine : INotePdfEngine, IDisposable
{
    /// <summary>
    /// How long the library stays initialized with no document open. Re-initializing costs a
    /// few milliseconds, so the delay only avoids churn while the user flips between PDFs.
    /// </summary>
    public static readonly TimeSpan DefaultIdleRelease = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly HashSet<PdfiumDocumentSession> _sessions = [];
    private readonly IdleReleaseTimer _idleRelease;
    private PdfiumThread? _thread;
    private volatile bool _libraryInitialized;
    private int _libraryLoadCount;
    private int _loadedDocuments; // PDF thread only: documents whose native handle is open
    private bool _disposed;

    public PdfiumEngine()
        : this(DefaultIdleRelease)
    {
    }

    internal PdfiumEngine(TimeSpan idleRelease, TimeProvider? time = null)
    {
        _idleRelease = new IdleReleaseTimer(idleRelease, RequestIdleRelease, time);
    }

    /// <summary>True once the PDFium thread exists (the first open). Nothing starts at app startup.</summary>
    public bool IsStarted
    {
        get { lock (_gate) return _thread is not null; }
    }

    internal int OpenSessionCount
    {
        get { lock (_gate) return _sessions.Count; }
    }

    internal bool IsLibraryInitialized => _libraryInitialized;

    internal int LibraryLoadCount => Volatile.Read(ref _libraryLoadCount);

    internal bool IsIdleReleaseScheduled => _idleRelease.IsScheduled;

    internal int ThreadId => _thread?.ManagedThreadId ?? -1;

    public Task<IPdfDocumentSession> OpenAsync(string assetPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetPath);
        if (!Path.IsPathFullyQualified(assetPath))
            throw new PdfOpenException(PdfOpenError.Missing, "The document copy could not be found.");
        var thread = EnsureThread();
        _idleRelease.Cancel();
        var open = thread.InvokeAsync<IPdfDocumentSession>(() => OpenOnPdfThread(thread, assetPath, cancellationToken),
            PdfWorkPriority.Interactive, cancellationToken);
        // A failed or cancelled open leaves the library idle again.
        open.ContinueWith(static (task, state) => ((PdfiumEngine)state!).ScheduleIdleReleaseIfUnused(),
            this, CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion, TaskScheduler.Default);
        return open;
    }

    private void ScheduleIdleReleaseIfUnused()
    {
        lock (_gate)
        {
            if (_disposed || _thread is null || _sessions.Count > 0) return;
        }

        _idleRelease.Restart();
    }

    private void RequestIdleRelease()
    {
        PdfiumThread? thread;
        lock (_gate)
        {
            if (_disposed || _sessions.Count > 0) return;
            thread = _thread;
        }

        try
        {
            // Lowest priority: everything already queued (a close's native cleanup, an open) runs first.
            _ = thread?.InvokeAsync(ReleaseLibraryIfIdleOnPdfThread, PdfWorkPriority.Background);
        }
        catch (ObjectDisposedException)
        {
            // Shutting down: Dispose destroys the library.
        }
    }

    /// <summary>Destroys the library now if nothing is open (tests and measurements).</summary>
    internal Task<bool> TryReleaseIdleLibraryAsync()
    {
        PdfiumThread? thread;
        lock (_gate) thread = _disposed ? null : _thread;
        return thread is null
            ? Task.FromResult(false)
            : thread.InvokeAsync(ReleaseLibraryIfIdleOnPdfThread, PdfWorkPriority.Background);
    }

    private bool ReleaseLibraryIfIdleOnPdfThread()
    {
        lock (_gate)
        {
            if (_disposed || _sessions.Count > 0) return false;
        }

        if (_loadedDocuments > 0 || !_libraryInitialized) return false;
        DestroyLibraryOnPdfThread();
        return true;
    }

    private PdfiumThread EnsureThread()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _thread ??= new PdfiumThread(onStop: DestroyLibraryOnPdfThread);
        }
    }

    private void EnsureLibraryOnPdfThread()
    {
        if (_libraryInitialized) return;
        try
        {
            PdfiumNative.InitLibrary();
            _libraryInitialized = true;
            Interlocked.Increment(ref _libraryLoadCount);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new PdfOpenException(PdfOpenError.EngineUnavailable, "The PDF reader is not available.", exception);
        }
    }

    private void DestroyLibraryOnPdfThread()
    {
        if (!_libraryInitialized) return;
        _libraryInitialized = false;
        PdfiumNative.DestroyLibrary();
    }

    private PdfiumDocumentSession OpenOnPdfThread(PdfiumThread thread, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureLibraryOnPdfThread();
        PdfiumFileSource source;
        try
        {
            source = PdfiumFileSource.Open(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new PdfOpenException(PdfOpenError.Missing, "The document copy could not be found.", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new PdfOpenException(PdfOpenError.Unreadable, "The document could not be read.", exception);
        }

        try
        {
            if (source.Length == 0)
                throw new PdfOpenException(PdfOpenError.Damaged, "The document is empty or damaged.");
            if (source.Length > uint.MaxValue)
                throw new PdfOpenException(PdfOpenError.Unsupported, "The document is too large to read here.");
            var session = PdfiumDocumentSession.Open(this, thread, source);
            lock (_gate) _sessions.Add(session);
            return session;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    internal void Forget(PdfiumDocumentSession session)
    {
        bool idle;
        lock (_gate) idle = _sessions.Remove(session) && _sessions.Count == 0 && !_disposed;
        if (idle) _idleRelease.Restart();
    }

    /// <summary>Called on the PDF thread when a session's native document has been closed.</summary>
    internal void DocumentOpenedOnPdfThread() => _loadedDocuments++;

    internal void DocumentClosedOnPdfThread()
    {
        if (_loadedDocuments > 0) _loadedDocuments--;
    }

    /// <summary>Closes every open document, destroys the library and stops the PDFium thread.</summary>
    public void Dispose()
    {
        PdfiumThread? thread;
        PdfiumDocumentSession[] sessions;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            thread = _thread;
            sessions = [.. _sessions];
        }

        _idleRelease.Dispose();
        foreach (var session in sessions) session.Dispose();
        thread?.Dispose();
    }
}

/// <summary>One open PDF on the PDFium thread. Pages and text pages are cached (bounded LRU).</summary>
internal sealed unsafe class PdfiumDocumentSession : IPdfDocumentSession
{
    /// <summary>Most device pixels per PDF point a render may use (400 % zoom at a 300 % display is 16).</summary>
    public const double MaxPixelsPerPoint = 24;

    /// <summary>Largest full-page bitmap side, in pixels, that coordinates may describe.</summary>
    public const int MaxFullPageSide = 60_000;

    /// <summary>
    /// Largest bitmap one render may allocate: 48 MP (192 MB of BGRA). Measured: a 40 MP
    /// render of a text page takes ~0.4 s; the reader itself never asks for more than
    /// <c>PdfReaderRenderPolicy.MaxTilePixels</c>. This guards against hostile page sizes.
    /// </summary>
    public const long MaxRenderPixels = 48_000_000;

    private const int PageCacheCapacity = 8;
    private const double PointsMin = 1;
    private const double PointsMax = 100_000;

    private readonly PdfiumEngine _engine;
    private readonly PdfiumThread _thread;
    private readonly PdfiumFileSource _source;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly LinkedList<int> _pageOrder = new();
    private readonly Dictionary<int, PageEntry> _pageCache = [];
    private readonly Dictionary<int, PdfPageText> _texts = [];
    private GCHandle _sourceHandle;
    private PdfiumNative.FileAccess* _access;
    private nint _document;
    private Task? _closing;
    private bool _counted;
    private int _disposed;

    private PdfiumDocumentSession(PdfiumEngine engine, PdfiumThread thread, PdfiumFileSource source)
    {
        _engine = engine;
        _thread = thread;
        _source = source;
    }

    public int PageCount => Pages.Count;

    public IReadOnlyList<PdfPageInfo> Pages { get; private set; } = [];

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal int CachedPageCount => _pageCache.Count;

    public static PdfiumDocumentSession Open(PdfiumEngine engine, PdfiumThread thread, PdfiumFileSource source)
    {
        var session = new PdfiumDocumentSession(engine, thread, source);
        try
        {
            session.Load();
            session._counted = true;
            engine.DocumentOpenedOnPdfThread();
            return session;
        }
        catch
        {
            session.CloseOnPdfThread(disposeSource: false);
            throw;
        }
    }

    private void Load()
    {
        _sourceHandle = GCHandle.Alloc(_source);
        _access = (PdfiumNative.FileAccess*)NativeMemory.AllocZeroed((nuint)sizeof(PdfiumNative.FileAccess));
        _access->FileLength = (uint)_source.Length;
        _access->GetBlock = &PdfiumNative.ReadBlock;
        _access->Param = GCHandle.ToIntPtr(_sourceHandle);
        _document = PdfiumNative.LoadCustomDocument(_access, null);
        if (_document == 0)
        {
            throw PdfiumNative.GetLastError() switch
            {
                PdfiumNative.ErrPassword => new PdfOpenException(PdfOpenError.PasswordRequired, "This PDF is password-protected."),
                PdfiumNative.ErrSecurity => new PdfOpenException(PdfOpenError.Unsupported, "This PDF uses protection the reader does not support."),
                PdfiumNative.ErrFile => new PdfOpenException(PdfOpenError.Unreadable, "The document could not be read."),
                _ => new PdfOpenException(PdfOpenError.Damaged, "The document is damaged or is not a PDF.")
            };
        }

        var count = PdfiumNative.GetPageCount(_document);
        if (count <= 0) throw new PdfOpenException(PdfOpenError.Damaged, "The document has no readable pages.");
        var pages = new PdfPageInfo[count];
        for (var index = 0; index < count; index++)
        {
            PdfiumNative.SizeF size;
            var known = PdfiumNative.GetPageSizeByIndexF(_document, index, &size) != 0;
            pages[index] = new PdfPageInfo(index,
                known ? ClampPoints(size.Width) : 612,
                known ? ClampPoints(size.Height) : 792);
        }

        Pages = pages;
    }

    private static double ClampPoints(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, PointsMin, PointsMax) : 612;

    // ------------------------------------------------------------------ queued API

    public Task<int> GetPageRotationAsync(int pageIndex, CancellationToken cancellationToken = default)
    {
        ValidatePage(pageIndex);
        return Invoke(() => Page(pageIndex).Rotation, PdfWorkPriority.Interactive, cancellationToken);
    }

    public Task<PdfRenderResult> RenderAsync(PdfRenderRequest request, CancellationToken cancellationToken = default)
    {
        var region = Validate(request, out var fullWidth, out var fullHeight);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var task = Invoke(() => RenderOnPdfThread(request, region, fullWidth, fullHeight, linked.Token),
            request.IsPrefetch ? PdfWorkPriority.Prefetch : PdfWorkPriority.Visible, linked.Token);
        task.ContinueWith(static (_, state) => ((CancellationTokenSource)state!).Dispose(), linked, TaskScheduler.Default);
        return task;
    }

    public Task<PdfPageText> GetPageTextAsync(int pageIndex, PdfTaskKind kind = PdfTaskKind.Interactive, CancellationToken cancellationToken = default)
    {
        ValidatePage(pageIndex);
        return Invoke(() => TextOnPdfThread(pageIndex),
            kind == PdfTaskKind.Background ? PdfWorkPriority.Background : PdfWorkPriority.Interactive, cancellationToken);
    }

    public Task<IReadOnlyList<System.Windows.Rect>> GetTextBoundsAsync(int pageIndex, int start, int count, CancellationToken cancellationToken = default)
    {
        ValidatePage(pageIndex);
        return Invoke(() => BoundsOnPdfThread(pageIndex, start, count), PdfWorkPriority.Interactive, cancellationToken);
    }

    public Task<IReadOnlyList<System.Windows.Rect>> GetTextBoundsAsync(int pageIndex, IReadOnlyList<PdfCharRange> ranges, CancellationToken cancellationToken = default)
    {
        ValidatePage(pageIndex);
        var copy = ranges.ToArray();
        return Invoke<IReadOnlyList<System.Windows.Rect>>(() => [.. copy.SelectMany(range => BoundsOnPdfThread(pageIndex, range.Start, range.Length))],
            PdfWorkPriority.Interactive, cancellationToken);
    }

    public Task<int> HitTestCharacterAsync(int pageIndex, System.Windows.Point pageFraction, double tolerancePoints, CancellationToken cancellationToken = default)
    {
        ValidatePage(pageIndex);
        if (!double.IsFinite(pageFraction.X) || !double.IsFinite(pageFraction.Y) || !double.IsFinite(tolerancePoints))
            throw new ArgumentOutOfRangeException(nameof(pageFraction));
        return Invoke(() => HitTestOnPdfThread(pageIndex, pageFraction, Math.Clamp(tolerancePoints, 0, 72)),
            PdfWorkPriority.Interactive, cancellationToken);
    }

    private Task<T> Invoke<T>(Func<T> work, PdfWorkPriority priority, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return _thread.InvokeAsync(() =>
        {
            ObjectDisposedException.ThrowIf(_document == 0, this);
            return work();
        }, priority, cancellationToken);
    }

    private void ValidatePage(int pageIndex)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if ((uint)pageIndex >= (uint)Pages.Count) throw new ArgumentOutOfRangeException(nameof(pageIndex));
    }

    /// <summary>Checks a render request before it is queued: page, scale, sizes, total pixels.</summary>
    internal PdfPixelRect Validate(PdfRenderRequest request, out int fullWidth, out int fullHeight)
    {
        ValidatePage(request.PageIndex);
        var scale = request.PixelsPerPoint;
        if (!double.IsFinite(scale) || scale <= 0 || scale > MaxPixelsPerPoint)
            throw new ArgumentOutOfRangeException(nameof(request), $"Pixels per point must be in (0, {MaxPixelsPerPoint}].");
        var page = Pages[request.PageIndex];
        var width = Math.Round(page.WidthPoints * scale);
        var height = Math.Round(page.HeightPoints * scale);
        if (width > MaxFullPageSide || height > MaxFullPageSide)
            throw new ArgumentOutOfRangeException(nameof(request), "The page would be too large at this scale.");
        fullWidth = Math.Max(1, (int)width);
        fullHeight = Math.Max(1, (int)height);
        var region = request.Region ?? new PdfPixelRect(0, 0, fullWidth, fullHeight);
        if (region.Width <= 0 || region.Height <= 0 || region.X < 0 || region.Y < 0
            || (long)region.X + region.Width > fullWidth || (long)region.Y + region.Height > fullHeight)
            throw new ArgumentOutOfRangeException(nameof(request), "The region must lie within the page.");
        if (region.PixelCount > MaxRenderPixels)
            throw new ArgumentOutOfRangeException(nameof(request), $"A render may not exceed {MaxRenderPixels:N0} pixels.");
        return region;
    }

    // ------------------------------------------------------------------ on the PDF thread

    private PageEntry Page(int index)
    {
        if (_pageCache.TryGetValue(index, out var entry))
        {
            _pageOrder.Remove(entry.Node);
            _pageOrder.AddFirst(entry.Node);
            return entry;
        }

        var page = PdfiumNative.LoadPage(_document, index);
        if (page == 0) throw new PdfPageException(index, "This page could not be read.");
        entry = new PageEntry(page, PdfiumNative.GetPageRotation(page) is var rotation and >= 0 ? rotation * 90 : 0, new LinkedListNode<int>(index));
        _pageCache[index] = entry;
        _pageOrder.AddFirst(entry.Node);
        while (_pageCache.Count > PageCacheCapacity && _pageOrder.Last is { } last)
        {
            _pageOrder.RemoveLast();
            if (_pageCache.Remove(last.Value, out var evicted)) evicted.Close();
        }

        return entry;
    }

    private nint TextPage(int index)
    {
        var entry = Page(index);
        if (entry.TextPage == 0)
        {
            entry.TextPage = PdfiumNative.TextLoadPage(entry.Page);
            if (entry.TextPage == 0) throw new PdfPageException(index, "This page's text could not be read.");
        }

        return entry.TextPage;
    }

    private PdfRenderResult RenderOnPdfThread(PdfRenderRequest request, PdfPixelRect region, int fullWidth, int fullHeight, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var watch = Stopwatch.StartNew();
        var page = Page(request.PageIndex).Page;
        var stride = region.Width * 4;
        var bytes = (nuint)((long)stride * region.Height);
        void* buffer;
        try
        {
            buffer = NativeMemory.Alloc(bytes);
        }
        catch (OutOfMemoryException exception)
        {
            throw new PdfPageException(request.PageIndex, "Not enough memory to show this page.", exception);
        }

        var bitmap = (nint)0;
        var pauseState = GCHandle.Alloc(new PdfiumPauseState(token));
        try
        {
            bitmap = PdfiumNative.BitmapCreateEx(region.Width, region.Height, PdfiumNative.BitmapBgra, buffer, stride);
            if (bitmap == 0) throw new PdfPageException(request.PageIndex, "Not enough memory to show this page.");
            PdfiumNative.BitmapFillRect(bitmap, 0, 0, region.Width, region.Height, 0xFFFFFFFF);
            var pause = new PdfiumNative.Pause { Version = 1, NeedToPauseNow = &PdfiumNative.NeedToPauseNow, User = GCHandle.ToIntPtr(pauseState) };
            var status = PdfiumNative.RenderPageBitmapStart(bitmap, page, -region.X, -region.Y, fullWidth, fullHeight, 0,
                PdfiumNative.RenderAnnotations, &pause);
            while (status == PdfiumNative.RenderToBeContinued && !token.IsCancellationRequested)
                status = PdfiumNative.RenderPageContinue(page, &pause);
            PdfiumNative.RenderPageClose(page);
            token.ThrowIfCancellationRequested();
            if (status != PdfiumNative.RenderDone) throw new PdfPageException(request.PageIndex, "This page could not be shown.");

            var image = System.Windows.Media.Imaging.BitmapSource.Create(region.Width, region.Height, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32, null, (nint)buffer, (int)bytes, stride);
            image.Freeze();
            return new PdfRenderResult(request.PageIndex, request.PixelsPerPoint, region, fullWidth, fullHeight, image, watch.Elapsed);
        }
        finally
        {
            pauseState.Free();
            if (bitmap != 0) PdfiumNative.BitmapDestroy(bitmap);
            NativeMemory.Free(buffer);
        }
    }

    private PdfPageText TextOnPdfThread(int index)
    {
        if (_texts.TryGetValue(index, out var cached)) return cached;
        var textPage = TextPage(index);
        var count = Math.Max(0, PdfiumNative.TextCountChars(textPage));
        var text = string.Create(count, textPage, static (span, handle) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var code = PdfiumNative.TextGetUnicode(handle, i);
                span[i] = code is > 0 and <= 0xFFFF && !char.IsSurrogate((char)code) ? (char)code : code == 0 ? ' ' : '�';
            }
        });
        var result = new PdfPageText(index, text);
        if (PdfReadingOrder.NeedsRebuild(text))
        {
            // Right-to-left text: PDFium's order is heuristic; rebuild the reading order from positions.
            var page = Pages[index];
            var characters = new List<PdfPositionedChar>(count);
            for (var i = 0; i < count; i++)
            {
                PdfiumNative.RectF box;
                if (PdfiumNative.TextGetLooseCharBox(textPage, i, &box) == 0) continue;
                var a = ToFraction(index, page, box.Left, box.Top);
                var b = ToFraction(index, page, box.Right, box.Bottom);
                characters.Add(new PdfPositionedChar(i, text[i], new System.Windows.Rect(a, b)));
            }

            var (reading, map) = PdfReadingOrder.Build(characters);
            result = result with { ReadingText = reading, ReadingMap = map };
        }

        _texts[index] = result;
        return result;
    }

    private IReadOnlyList<System.Windows.Rect> BoundsOnPdfThread(int index, int start, int count)
    {
        var textPage = TextPage(index);
        var total = PdfiumNative.TextCountChars(textPage);
        if (start < 0 || count <= 0 || start >= total) return [];
        count = Math.Min(count, total - start);
        var rects = PdfiumNative.TextCountRects(textPage, start, count);
        var page = Pages[index];
        var result = new List<System.Windows.Rect>(Math.Max(0, rects));
        for (var i = 0; i < rects; i++)
        {
            double left, top, right, bottom;
            if (PdfiumNative.TextGetRect(textPage, i, &left, &top, &right, &bottom) == 0) continue;
            var a = ToFraction(index, page, left, top);
            var b = ToFraction(index, page, right, bottom);
            var rect = new System.Windows.Rect(a, b);
            if (rect.Width > 0 && rect.Height > 0) result.Add(rect);
        }

        return result;
    }

    private int HitTestOnPdfThread(int index, System.Windows.Point fraction, double tolerance)
    {
        var textPage = TextPage(index);
        var (width, height) = DeviceBox(Pages[index]);
        double x, y;
        if (PdfiumNative.DeviceToPage(Page(index).Page, 0, 0, width, height, 0,
                (int)Math.Round(Math.Clamp(fraction.X, 0, 1) * width), (int)Math.Round(Math.Clamp(fraction.Y, 0, 1) * height), &x, &y) == 0)
            return -1;
        var hit = PdfiumNative.TextGetCharIndexAtPos(textPage, x, y, tolerance, tolerance);
        return hit >= 0 ? hit : -1;
    }

    // A fine device box (1/100 pt) for converting between user space and page fractions.
    private static (int Width, int Height) DeviceBox(PdfPageInfo page) =>
        ((int)Math.Min(int.MaxValue / 4, Math.Round(page.WidthPoints * 100)), (int)Math.Min(int.MaxValue / 4, Math.Round(page.HeightPoints * 100)));

    private System.Windows.Point ToFraction(int index, PdfPageInfo info, double x, double y)
    {
        var (width, height) = DeviceBox(info);
        int deviceX, deviceY;
        PdfiumNative.PageToDevice(Page(index).Page, 0, 0, width, height, 0, x, y, &deviceX, &deviceY);
        return new System.Windows.Point(Math.Clamp((double)deviceX / width, 0, 1), Math.Clamp((double)deviceY / height, 0, 1));
    }

    // ------------------------------------------------------------------ lifetime

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _engine.Forget(this);
        try
        {
            _closing = _thread.InvokeAsync(() => CloseOnPdfThread(disposeSource: true), PdfWorkPriority.Interactive);
        }
        catch (ObjectDisposedException)
        {
            // The PDFium thread already stopped (app exit): the process is going away.
            _closing = Task.CompletedTask;
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return _closing is { } closing ? new ValueTask(closing) : ValueTask.CompletedTask;
    }

    private void CloseOnPdfThread(bool disposeSource)
    {
        foreach (var entry in _pageCache.Values) entry.Close();
        _pageCache.Clear();
        _pageOrder.Clear();
        _texts.Clear();
        if (_document != 0)
        {
            PdfiumNative.CloseDocument(_document);
            _document = 0;
            if (_counted) _engine.DocumentClosedOnPdfThread();
        }

        if (_access is not null)
        {
            NativeMemory.Free(_access);
            _access = null;
        }

        if (_sourceHandle.IsAllocated) _sourceHandle.Free();
        if (disposeSource) _source.Dispose();
        _lifetime.Dispose();
    }

    private sealed class PageEntry(nint page, int rotation, LinkedListNode<int> node)
    {
        public nint Page { get; private set; } = page;
        public nint TextPage { get; set; }
        public int Rotation { get; } = rotation;
        public LinkedListNode<int> Node { get; } = node;

        public void Close()
        {
            if (TextPage != 0)
            {
                PdfiumNative.TextClosePage(TextPage);
                TextPage = 0;
            }

            if (Page != 0)
            {
                PdfiumNative.ClosePage(Page);
                Page = 0;
            }
        }
    }
}
