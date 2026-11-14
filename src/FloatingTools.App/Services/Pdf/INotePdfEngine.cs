using System.Windows;
using System.Windows.Media.Imaging;

namespace FloatingTools.App.Services.Pdf;

/// <summary>
/// Opens Notes-owned PDF copies for reading inside FloatingTools (N10). The engine parses,
/// renders and reads text only: it never runs scripts (the bundled PDFium has no JavaScript
/// engine), follows links, launches attachments or fetches anything. Native resources stay
/// behind this boundary; callers see sessions, page sizes, bitmaps and text.
/// </summary>
public interface INotePdfEngine
{
    /// <summary>
    /// Opens the PDF at <paramref name="assetPath"/>, a path the Notes document store resolved
    /// for a Notes-owned copy (never a path read from a note). The file stays shareable: other
    /// apps can open, rewrite or delete it while the session is open.
    /// </summary>
    /// <exception cref="PdfOpenException">The file is missing, unreadable, not a PDF, or password-protected.</exception>
    Task<IPdfDocumentSession> OpenAsync(string assetPath, CancellationToken cancellationToken = default);
}

/// <summary>One open PDF. Dispose it (or DisposeAsync) to release the file and every native page.</summary>
public interface IPdfDocumentSession : IDisposable, IAsyncDisposable
{
    int PageCount { get; }

    /// <summary>Every page's size as displayed (after its /Rotate), in PDF points (1/72 in), in document order.</summary>
    IReadOnlyList<PdfPageInfo> Pages { get; }

    bool IsDisposed { get; }

    /// <summary>The page's /Rotate (0, 90, 180, 270): rendering and text coordinates already apply it.</summary>
    Task<int> GetPageRotationAsync(int pageIndex, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders a page (or one region of it) on the PDF thread. A request cancelled before it
    /// starts never runs; one cancelled while rendering stops at PDFium's next pause point
    /// (between page objects — PDFium cannot interrupt a single object) and throws
    /// <see cref="OperationCanceledException"/>: nothing stale is returned.
    /// </summary>
    Task<PdfRenderResult> RenderAsync(PdfRenderRequest request, CancellationToken cancellationToken = default);

    /// <summary>The page's text, one UTF-16 unit per PDFium character index (logical order as PDFium reports it).</summary>
    Task<PdfPageText> GetPageTextAsync(int pageIndex, PdfTaskKind kind = PdfTaskKind.Interactive, CancellationToken cancellationToken = default);

    /// <summary>Rectangles covering characters [start, start+count), in page fractions (0–1, top-left origin, as displayed).</summary>
    Task<IReadOnlyList<Rect>> GetTextBoundsAsync(int pageIndex, int start, int count, CancellationToken cancellationToken = default);

    /// <summary>Rectangles covering several character ranges at once (one trip to the PDF thread).</summary>
    Task<IReadOnlyList<Rect>> GetTextBoundsAsync(int pageIndex, IReadOnlyList<PdfCharRange> ranges, CancellationToken cancellationToken = default);

    /// <summary>The character at (or near) a point given in page fractions, or -1.</summary>
    Task<int> HitTestCharacterAsync(int pageIndex, Point pageFraction, double tolerancePoints, CancellationToken cancellationToken = default);
}

/// <summary>PDFium characters [Start, Start + Length) of one page.</summary>
public readonly record struct PdfCharRange(int Start, int Length);

/// <summary>Whether text work is for the user right now or a background index.</summary>
public enum PdfTaskKind
{
    Interactive,
    Background
}

/// <summary>A page's size as displayed, in PDF points.</summary>
public readonly record struct PdfPageInfo(int Index, double WidthPoints, double HeightPoints)
{
    public double AspectRatio => HeightPoints / WidthPoints;
}

/// <summary>A pixel rectangle (device pixels) within a page rendered at some scale.</summary>
public readonly record struct PdfPixelRect(int X, int Y, int Width, int Height)
{
    public long PixelCount => (long)Width * Height;
}

/// <summary>
/// Render one page at <paramref name="PixelsPerPoint"/> device pixels per PDF point (so a
/// full page is WidthPoints × PixelsPerPoint pixels wide). With <paramref name="Region"/>, only
/// that part of the full-page bitmap is rendered (used for sharp detail at high zoom).
/// </summary>
public readonly record struct PdfRenderRequest(int PageIndex, double PixelsPerPoint, PdfPixelRect? Region = null, bool IsPrefetch = false);

/// <summary>A rendered page or region: a frozen, opaque Pbgra32 bitmap (white page background).</summary>
public sealed record PdfRenderResult(int PageIndex, double PixelsPerPoint, PdfPixelRect Region, int FullWidth, int FullHeight, BitmapSource Bitmap, TimeSpan Elapsed)
{
    public long ByteCount => Region.PixelCount * 4;
}

/// <summary>
/// A page's text. <see cref="Text"/>[i] is PDFium character i (U+FFFD for a character outside the
/// BMP), in PDFium's order. For a page with right-to-left letters, <see cref="ReadingText"/> is the
/// text rebuilt in reading order from the characters' positions (see <see cref="PdfReadingOrder"/>)
/// and <see cref="ReadingMap"/>[i] the PDFium index of its character i (-1 for an inserted space or line break).
/// </summary>
public sealed record PdfPageText(int PageIndex, string Text, string? ReadingText = null, int[]? ReadingMap = null)
{
    public bool HasReadingOrder => ReadingText is not null && ReadingMap is not null;
}

public enum PdfOpenError
{
    /// <summary>The Notes copy is gone.</summary>
    Missing,
    /// <summary>The file exists but cannot be read (locked, permissions, I/O).</summary>
    Unreadable,
    /// <summary>Not a PDF, or damaged beyond what PDFium repairs.</summary>
    Damaged,
    /// <summary>The PDF needs a password.</summary>
    PasswordRequired,
    /// <summary>An encryption scheme PDFium does not support, or a file too large to read.</summary>
    Unsupported,
    /// <summary>The PDF engine itself could not load (missing native library).</summary>
    EngineUnavailable
}

public sealed class PdfOpenException(PdfOpenError error, string message, Exception? inner = null) : Exception(message, inner)
{
    public PdfOpenError Error { get; } = error;
}

/// <summary>A page that could not be loaded, rendered or read (the rest of the document still works).</summary>
public sealed class PdfPageException(int pageIndex, string message, Exception? inner = null) : Exception(message, inner)
{
    public int PageIndex { get; } = pageIndex;
}
