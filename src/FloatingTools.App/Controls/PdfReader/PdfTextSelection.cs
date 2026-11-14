using System.Text;
using System.Windows;
using FloatingTools.App.Services.Pdf;

namespace FloatingTools.App.Controls.PdfReader;

/// <summary>
/// Text selection in the reader (N13), built only on what PDFium reports: the character at a
/// point (FPDFText_GetCharIndexAtPos), the rectangles of character ranges (FPDFText_GetRect)
/// and the page text. A drag selects from the character under the press to the one under the
/// pointer, across pages; a double-click selects a word. Positions are counted in each page's
/// reading text: PDFium's order, or — on a page with right-to-left text — the order rebuilt
/// from positions (<see cref="PdfReadingOrder"/>), so a drag over Hebrew selects the words it
/// passes, copied in logical order. The highlight is PDFium's own rectangles for exactly those
/// characters. Copying is plain text only. Hit tests run on the PDF thread one at a time; while
/// one is in flight only the newest pointer position waits.
/// </summary>
public sealed class PdfTextSelection
{
    private const double HitTolerancePoints = 6;
    private const int MaxHighlightedPages = 40;

    private readonly PdfPagesSurface _surface;
    private readonly Dictionary<int, IReadOnlyList<Rect>> _bounds = [];
    private Position? _anchor;
    private Position? _focus;
    private Point? _pendingPoint;
    private bool _hitTesting;
    private long _generation;
    private int _busy;
    private TaskCompletionSource _idle = Completed();

    public PdfTextSelection(PdfPagesSurface surface) => _surface = surface;

    public event EventHandler? Changed;

    public bool HasSelection => _anchor is not null && _focus is not null;

    /// <summary>A task that completes when queued hit tests and highlight bounds are done (tests).</summary>
    public Task Idle => _idle.Task;

    /// <summary>The selected range in reading positions: (first page, first position) – (last page, last position), inclusive.</summary>
    public (int StartPage, int Start, int EndPage, int End)? Range =>
        _anchor is { } a && _focus is { } f
            ? (Compare(a, f) <= 0 ? (a.Page, a.Order, f.Page, f.Order) : (f.Page, f.Order, a.Page, a.Order))
            : null;

    public IReadOnlyList<Rect> BoundsOn(int page) => _bounds.TryGetValue(page, out var rects) ? rects : [];

    public void Clear()
    {
        _generation++;
        var had = HasSelection || _bounds.Count > 0;
        _anchor = _focus = null;
        _pendingPoint = null;
        _bounds.Clear();
        if (had) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel() => Clear();

    public void BeginAt(Point column)
    {
        Clear();
        _ = BeginAsync(column, _generation);
    }

    private async Task BeginAsync(Point column, long generation)
    {
        Busy();
        try
        {
            var position = await HitTestAsync(column, extending: false);
            if (generation != _generation) return;
            _anchor = position;
            if (_pendingPoint is { } pending)
            {
                _pendingPoint = null;
                await ExtendAsync(pending, generation);
            }
        }
        finally
        {
            Settle();
        }
    }

    public void ExtendTo(Point column)
    {
        if (_hitTesting || _anchor is null)
        {
            _pendingPoint = column; // the newest point wins; older ones are never tested
            return;
        }

        _ = ExtendAsync(column, _generation);
    }

    private async Task ExtendAsync(Point column, long generation)
    {
        Busy();
        _hitTesting = true;
        try
        {
            while (generation == _generation)
            {
                var position = await HitTestAsync(column, extending: true);
                if (generation != _generation) break;
                if (position is { } focus && _anchor is not null && focus != _focus)
                {
                    _focus = focus;
                    await UpdateBoundsAsync(generation);
                }

                if (_pendingPoint is not { } next) break;
                _pendingPoint = null;
                column = next;
            }
        }
        finally
        {
            _hitTesting = false;
            Settle();
        }
    }

    public void SelectWordAt(Point column)
    {
        Clear();
        _ = SelectWordAsync(column, _generation);
    }

    private async Task SelectWordAsync(Point column, long generation)
    {
        Busy();
        try
        {
            if (await HitTestAsync(column, extending: false) is not { } hit || _surface.Session is not { } session) return;
            var text = ReadingText(await session.GetPageTextAsync(hit.Page));
            if (generation != _generation || hit.Order >= text.Length || !IsWordChar(text[hit.Order])) return;
            var start = hit.Order;
            var end = hit.Order;
            while (start > 0 && IsWordChar(text[start - 1])) start--;
            while (end + 1 < text.Length && IsWordChar(text[end + 1])) end++;
            _anchor = new Position(hit.Page, start);
            _focus = new Position(hit.Page, end);
            await UpdateBoundsAsync(generation);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
        }
        finally
        {
            Settle();
        }
    }

    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
        || c is '\'' or '’' or '-' or '_' or '״' or '׳';

    /// <summary>The selected text in reading order; pages separated by a line break. Empty without a selection.</summary>
    public async Task<string> GetTextAsync()
    {
        if (Range is not { } range || _surface.Session is not { IsDisposed: false } session) return string.Empty;
        var builder = new StringBuilder();
        for (var page = range.StartPage; page <= range.EndPage; page++)
        {
            var text = ReadingText(await session.GetPageTextAsync(page));
            var (from, to) = Span(range, page, text.Length);
            if (builder.Length > 0) builder.Append("\r\n");
            if (to >= from) builder.Append(text, from, to - from + 1);
        }

        return Clean(builder.ToString());
    }

    // What a page's positions count: the rebuilt reading order on a right-to-left page, else PDFium's.
    private static string ReadingText(PdfPageText text) => text.HasReadingOrder ? text.ReadingText! : text.Text;

    private static (int From, int To) Span((int StartPage, int Start, int EndPage, int End) range, int page, int length)
    {
        var from = page == range.StartPage ? range.Start : 0;
        var to = page == range.EndPage ? range.End : length - 1;
        return (Math.Clamp(from, 0, length), Math.Clamp(to, -1, length - 1));
    }

    // Plain text: no control characters other than line breaks and tabs; no replacement characters.
    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\r' or '\n' or '\t' || !char.IsControl(c) && c != '�' && c != '￾') builder.Append(c);
        }

        return builder.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n").Trim();
    }

    private async Task<Position?> HitTestAsync(Point column, bool extending)
    {
        if (_surface.Layout is not { } layout || _surface.Session is not { IsDisposed: false } session) return null;
        var (page, fraction) = layout.ToPage(column);
        if (page < 0) return null;
        try
        {
            var text = await session.GetPageTextAsync(page);
            var length = ReadingText(text).Length;
            if (extending)
            {
                // Above or below the page (or in the gap): the page's start or end.
                if (fraction.Y < 0) return length == 0 ? null : new Position(page, 0);
                if (fraction.Y > 1) return length == 0 ? null : new Position(page, length - 1);
            }
            else if (fraction.X is < 0 or > 1 || fraction.Y is < 0 or > 1)
            {
                return null;
            }

            var clamped = new Point(Math.Clamp(fraction.X, 0, 1), Math.Clamp(fraction.Y, 0, 1));
            var index = await session.HitTestCharacterAsync(page, clamped, HitTolerancePoints);
            if (index < 0) return null;
            if (!text.HasReadingOrder) return new Position(page, index);
            var order = Array.IndexOf(text.ReadingMap!, index);
            return order < 0 ? null : new Position(page, order);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return null;
        }
    }

    private async Task UpdateBoundsAsync(long generation)
    {
        if (Range is not { } range || _surface.Session is not { IsDisposed: false } session) return;
        var fresh = new Dictionary<int, IReadOnlyList<Rect>>();
        try
        {
            var lastPage = Math.Min(range.EndPage, range.StartPage + MaxHighlightedPages - 1);
            for (var page = range.StartPage; page <= lastPage; page++)
            {
                var text = await session.GetPageTextAsync(page);
                var (from, to) = Span(range, page, ReadingText(text).Length);
                if (to < from) continue;
                fresh[page] = await session.GetTextBoundsAsync(page, CharRanges(text, from, to));
                if (generation != _generation) return;
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return;
        }

        if (generation != _generation) return;
        _bounds.Clear();
        foreach (var (page, rects) in fresh) _bounds[page] = rects;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // The PDFium characters of reading positions [from, to], as contiguous ranges.
    private static IReadOnlyList<PdfCharRange> CharRanges(PdfPageText text, int from, int to)
    {
        if (!text.HasReadingOrder) return [new PdfCharRange(from, to - from + 1)];
        var chars = new List<int>(to - from + 1);
        for (var position = from; position <= to; position++)
            if (text.ReadingMap![position] >= 0) chars.Add(text.ReadingMap[position]);
        chars.Sort();
        var ranges = new List<PdfCharRange>();
        foreach (var index in chars)
        {
            if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Length == index) ranges[^1] = ranges[^1] with { Length = ranges[^1].Length + 1 };
            else if (ranges.Count == 0 || ranges[^1].Start + ranges[^1].Length < index) ranges.Add(new PdfCharRange(index, 1));
        }

        return ranges;
    }

    private static bool IsExpected(Exception exception) =>
        exception is ObjectDisposedException or OperationCanceledException or PdfPageException or ArgumentOutOfRangeException;

    private void Busy()
    {
        if (_busy++ == 0) _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void Settle()
    {
        if (_busy > 0 && --_busy == 0) _idle.TrySetResult();
    }

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }

    private static int Compare(Position a, Position b) => a.Page != b.Page ? a.Page.CompareTo(b.Page) : a.Order.CompareTo(b.Order);

    private readonly record struct Position(int Page, int Order);
}
