using System.Globalization;
using System.Text;
using FloatingTools.App.Services.Pdf;

namespace FloatingTools.App.Notes.PdfReader;

/// <summary>
/// A match on a page: from PDFium character <see cref="Start"/> over <see cref="Length"/> characters
/// in PDFium's order, or — found in a rebuilt right-to-left reading order — the exact PDFium
/// characters as <see cref="Ranges"/>. Highlights use <see cref="CharRanges"/>.
/// </summary>
public sealed record PdfSearchMatch(int PageIndex, int Start, int Length)
{
    public IReadOnlyList<PdfCharRange> Ranges { get; init; } = [];

    public IReadOnlyList<PdfCharRange> CharRanges => Ranges.Count > 0 ? Ranges : [new PdfCharRange(Start, Length)];
}

/// <summary>
/// Plain text search over a PDF's own text (N13, not OCR). Each page's text is read from PDFium
/// once per session, lazily, at background priority, and kept in folded form: case-insensitive,
/// whitespace runs (and PDFium's generated line breaks) as one space, compatibility forms
/// decomposed (ligatures, Hebrew presentation forms) and combining marks (niqqud, accents)
/// ignored. Each folded character remembers its PDFium character index, so a match maps back to
/// exact characters for highlighting. Nothing is written anywhere; no regex.
/// </summary>
public sealed class PdfTextSearch
{
    private readonly IPdfDocumentSession _session;
    private readonly FoldedPage?[] _pages;

    public PdfTextSearch(IPdfDocumentSession session)
    {
        _session = session;
        _pages = new FoldedPage?[session.PageCount];
    }

    /// <summary>Pages whose text has been read so far.</summary>
    public int IndexedPageCount => _pages.Count(page => page is not null);

    /// <summary>
    /// Every match of <paramref name="query"/>, in document order. <paramref name="progress"/>
    /// hears each page's matches as soon as that page is searched (so the first result can be
    /// shown before the whole document is read). A cancelled search stops between pages.
    /// </summary>
    public async Task<IReadOnlyList<PdfSearchMatch>> FindAllAsync(string query, IProgress<PdfSearchProgress>? progress = null,
        CancellationToken cancellationToken = default, int startPage = 0)
    {
        var needle = Fold(query).Text.Trim();
        var results = new List<PdfSearchMatch>();
        if (needle.Length == 0) return results;
        var count = _pages.Length;
        startPage = Math.Clamp(startPage, 0, Math.Max(0, count - 1));
        var perPage = new List<PdfSearchMatch>?[count];
        // From the current page to the end, then the beginning: the nearest matches come first.
        for (var step = 0; step < count; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = (startPage + step) % count;
            var page = await PageAsync(index, cancellationToken).ConfigureAwait(false);
            var found = page.Find(index, needle);
            perPage[index] = found;
            progress?.Report(new PdfSearchProgress(index, found, step + 1, count));
        }

        foreach (var found in perPage)
            if (found is not null) results.AddRange(found);
        return results;
    }

    private async Task<FoldedPage> PageAsync(int index, CancellationToken cancellationToken)
    {
        if (_pages[index] is { } cached) return cached;
        FoldedPage page;
        try
        {
            var text = await _session.GetPageTextAsync(index, PdfTaskKind.Background, cancellationToken).ConfigureAwait(false);
            // A page with right-to-left text is searched in its rebuilt reading order (PDFium's own order splits such lines).
            page = text.HasReadingOrder ? FoldedPage.From(text.ReadingText!, text.ReadingMap) : FoldedPage.From(text.Text, null);
        }
        catch (PdfPageException)
        {
            page = FoldedPage.Empty; // an unreadable page simply has no matches
        }

        return _pages[index] = page;
    }

    /// <summary>Folds text for matching; Map[i] is the source index of folded character i.</summary>
    public static (string Text, int[] Map) Fold(string text)
    {
        var builder = new StringBuilder(text.Length);
        var map = new List<int>(text.Length);
        var lastWasSpace = true; // drop leading whitespace
        Span<char> one = stackalloc char[1];
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (char.IsWhiteSpace(c) || c is '­' or '￾' or '￿')
            {
                if (c == '­') continue; // soft hyphen: invisible
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    map.Add(index);
                    lastWasSpace = true;
                }

                continue;
            }

            var decomposed = c < 0x80 ? null : c.ToString().Normalize(NormalizationForm.FormKD);
            if (decomposed is null)
            {
                builder.Append(char.ToLowerInvariant(c));
                map.Add(index);
            }
            else
            {
                foreach (var part in decomposed)
                {
                    var category = CharUnicodeInfo.GetUnicodeCategory(part);
                    if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) continue;
                    if (char.IsWhiteSpace(part))
                    {
                        if (lastWasSpace) continue;
                        builder.Append(' ');
                        map.Add(index);
                        lastWasSpace = true;
                        continue;
                    }

                    builder.Append(char.ToLowerInvariant(part));
                    map.Add(index);
                }
            }

            lastWasSpace = false;
        }

        return (builder.ToString(), [.. map]);
    }

    // Folded text; map[i] is the index in the searched text of folded character i; charMap (reading
    // order only) turns that into a PDFium index.
    private sealed class FoldedPage(string text, int[] map, int[]? charMap)
    {
        public static FoldedPage Empty { get; } = new(string.Empty, [], null);

        public static FoldedPage From(string text, int[]? charMap)
        {
            var (folded, map) = Fold(text);
            return new FoldedPage(folded, map, charMap);
        }

        public List<PdfSearchMatch> Find(int page, string needle)
        {
            var matches = new List<PdfSearchMatch>();
            for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + 1, StringComparison.Ordinal))
            {
                var start = map[at];
                var end = map[at + needle.Length - 1];
                matches.Add(charMap is null ? new PdfSearchMatch(page, start, end - start + 1) : FromReadingOrder(page, start, end));
                if (matches.Count >= 10_000) break;
            }

            return matches;
        }

        // The PDFium characters of reading-order positions [start, end], as contiguous ranges.
        private PdfSearchMatch FromReadingOrder(int page, int start, int end)
        {
            var chars = new List<int>(end - start + 1);
            for (var position = start; position <= end; position++)
                if (charMap![position] >= 0) chars.Add(charMap[position]);
            chars.Sort();
            var ranges = new List<PdfCharRange>();
            foreach (var index in chars)
            {
                if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Length == index) ranges[^1] = ranges[^1] with { Length = ranges[^1].Length + 1 };
                else if (ranges.Count == 0 || ranges[^1].Start + ranges[^1].Length <= index) ranges.Add(new PdfCharRange(index, 1));
            }

            var first = chars.Count > 0 ? chars[0] : 0;
            var last = chars.Count > 0 ? chars[^1] : 0;
            return new PdfSearchMatch(page, first, last - first + 1) { Ranges = ranges };
        }
    }
}

/// <summary>One page searched: its matches, and how far the search is.</summary>
public sealed record PdfSearchProgress(int PageIndex, IReadOnlyList<PdfSearchMatch> Matches, int PagesSearched, int PageCount);
