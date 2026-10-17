using System.Globalization;
using System.Text.Json;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>The character formatting in effect at one unit (what the editor and exports draw).</summary>
public readonly record struct CharacterStyle(bool Bold, bool Italic, string? Link, double? Points, string? Family)
{
    public static CharacterStyle Plain => default;

    public bool IsPlain => this == default;

    /// <summary>The same style without a link: what text typed next to a link gets.</summary>
    public CharacterStyle WithoutLink => this with { Link = null };

    // Printed as its own values only: WithoutLink is a style too, so the record's default
    // printing (every property) would print styles inside styles forever.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(CultureInfo.InvariantCulture, $"Bold = {Bold}, Italic = {Italic}, Link = {Link}, Points = {Points}, Family = {Family}");
        return true;
    }
}

/// <summary>A maximal range of one style.</summary>
public readonly record struct StyleRun(int Start, int End, CharacterStyle Style)
{
    public int Length => End - Start;
}

/// <summary>
/// A text block's formatting, independent of any editor: character marks and paragraph
/// formats in unit offsets (<see cref="TextUnits"/>), always in canonical form. Immutable;
/// every operation (<see cref="TextFormattingEdits"/>) returns a new instance.
///
/// Canonical form: ranges inside the content and never empty; bold and italic are merged
/// into disjoint ranges; links, font sizes and families are disjoint per kind (where two
/// overlapped, the later one won) with touching equal values joined; marks this build does
/// not understand are kept as they are; everything sorted by position. Paragraph formats
/// are sorted by index, within the content, and only kept when not the default.
/// </summary>
public sealed class TextFormatting
{
    private TextFormatting(IReadOnlyList<NoteTextMark> marks, IReadOnlyList<NoteParagraphFormat> paragraphs,
        IReadOnlyDictionary<string, JsonElement>? rootExtra)
    {
        Marks = marks;
        Paragraphs = paragraphs;
        RootExtra = rootExtra is { Count: > 0 } ? rootExtra : null;
    }

    public static TextFormatting Empty { get; } = new([], [], null);

    public IReadOnlyList<NoteTextMark> Marks { get; }

    /// <summary>Paragraphs with something to say (an alignment, or properties of a newer build).</summary>
    public IReadOnlyList<NoteParagraphFormat> Paragraphs { get; }

    /// <summary>
    /// Top-level properties of a newer build. They may describe the text, so they survive only
    /// while the text is unchanged: any content edit drops them (see <see cref="TextFormattingEdits.ApplyEdit"/>).
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement>? RootExtra { get; }

    public bool IsEmpty => Marks.Count == 0 && Paragraphs.Count == 0 && RootExtra is null;

    /// <summary>True when anything would be drawn differently from plain text.</summary>
    public bool HasVisibleFormatting =>
        Marks.Any(mark => mark.Type != NoteMarkKind.Unknown) || Paragraphs.Any(paragraph => paragraph.Alignment != NoteParagraphAlignment.Auto);

    // ------------------------------------------------------------------ creating

    /// <summary>Normalized formatting for content <paramref name="units"/>.</summary>
    public static TextFormatting Create(
        IEnumerable<NoteTextMark> marks,
        IEnumerable<NoteParagraphFormat> paragraphs,
        TextUnits units,
        IReadOnlyDictionary<string, JsonElement>? rootExtra = null)
    {
        ArgumentNullException.ThrowIfNull(units);
        var normalizedMarks = NormalizeMarks(marks, units.Length);
        var normalizedParagraphs = NormalizeParagraphs(paragraphs, units.ParagraphCount);
        return normalizedMarks.Count == 0 && normalizedParagraphs.Count == 0 && rootExtra is not { Count: > 0 }
            ? Empty
            : new TextFormatting(normalizedMarks, normalizedParagraphs, rootExtra);
    }

    /// <summary>The same formatting with <see cref="RootExtra"/> dropped (after a content edit).</summary>
    public TextFormatting WithoutRootExtra() =>
        RootExtra is null ? this : Marks.Count == 0 && Paragraphs.Count == 0 ? Empty : new TextFormatting(Marks, Paragraphs, null);

    // ------------------------------------------------------------------ reading

    public CharacterStyle StyleAt(int unit)
    {
        var style = CharacterStyle.Plain;
        foreach (var marks in ByKind)
        {
            var index = FirstEndingAfter(marks, unit);
            if (index < marks.Length && marks[index].Start <= unit) style = Apply(style, marks[index]);
        }

        return style;
    }

    // For reading (built on first use): each known kind's marks. In canonical form they are
    // disjoint and in order, so the one covering a unit is found by binary search — reading a
    // long, richly formatted note costs no more per paragraph than reading a short one (N8).
    // Unknown marks never change a style, so they need no place here.
    private NoteTextMark[][]? _byKind;

    private NoteTextMark[][] ByKind => _byKind ??= IndexByKind(Marks);

    private static NoteTextMark[][] IndexByKind(IReadOnlyList<NoteTextMark> marks)
    {
        var kinds = new List<NoteTextMark>[(int)NoteMarkKind.Unknown];
        for (var kind = 0; kind < kinds.Length; kind++) kinds[kind] = [];
        foreach (var mark in marks)
            if (mark.Type != NoteMarkKind.Unknown) kinds[(int)mark.Type].Add(mark);
        return kinds.Where(list => list.Count > 0).Select(list => list.ToArray()).ToArray();
    }

    // The first mark (of one kind, in order) ending after unit: the one covering it, if any.
    private static int FirstEndingAfter(NoteTextMark[] marks, int unit)
    {
        var (low, high) = (0, marks.Length);
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (marks[middle].End > unit) high = middle;
            else low = middle + 1;
        }

        return low;
    }

    /// <summary>The maximal style runs covering [start, end).</summary>
    public IReadOnlyList<StyleRun> Runs(int start, int end)
    {
        var runs = new List<StyleRun>();
        if (end <= start) return runs;
        if (Marks.Count == 0)
        {
            runs.Add(new StyleRun(start, end, CharacterStyle.Plain));
            return runs;
        }

        // Every place a style may change, within the range.
        var boundaries = new SortedSet<int> { start, end };
        foreach (var marks in ByKind)
        {
            for (var index = FirstEndingAfter(marks, start); index < marks.Length && marks[index].Start < end; index++)
            {
                if (marks[index].Start > start) boundaries.Add(marks[index].Start);
                if (marks[index].End < end) boundaries.Add(marks[index].End);
            }
        }

        var points = boundaries.ToList();
        for (var index = 0; index + 1 < points.Count; index++)
        {
            var style = StyleAt(points[index]);
            if (runs.Count > 0 && runs[^1].Style == style && runs[^1].End == points[index])
                runs[^1] = runs[^1] with { End = points[index + 1] };
            else
                runs.Add(new StyleRun(points[index], points[index + 1], style));
        }

        return runs;
    }

    public NoteParagraphFormat? ParagraphFormat(int paragraph)
    {
        foreach (var format in Paragraphs)
        {
            if (format.Index == paragraph) return format;
            if (format.Index > paragraph) break;
        }

        return null;
    }

    public NoteParagraphAlignment AlignmentOf(int paragraph) => ParagraphFormat(paragraph)?.Alignment ?? NoteParagraphAlignment.Auto;

    private static CharacterStyle Apply(CharacterStyle style, NoteTextMark mark) => mark.Type switch
    {
        NoteMarkKind.Bold => style with { Bold = true },
        NoteMarkKind.Italic => style with { Italic = true },
        NoteMarkKind.Link => style with { Link = mark.Url },
        NoteMarkKind.FontSize => style with { Points = NoteFontSizes.Normalize(mark.Points!.Value) },
        NoteMarkKind.FontFamily => style with { Family = mark.Family },
        _ => style
    };

    // ------------------------------------------------------------------ normalizing

    private static List<NoteTextMark> NormalizeMarks(IEnumerable<NoteTextMark> marks, int unitCount)
    {
        var bold = new List<NoteTextMark>();
        var italic = new List<NoteTextMark>();
        var valued = new Dictionary<NoteMarkKind, List<NoteTextMark>>();
        var reaches = new Dictionary<NoteMarkKind, int>();
        var unknown = new List<NoteTextMark>();
        foreach (var raw in marks)
        {
            var start = Math.Clamp(raw.Start, 0, unitCount);
            var end = Math.Clamp((long)raw.Start + Math.Max(0, raw.Length), start, unitCount);
            if (end <= start || raw.Length <= 0) continue;
            var mark = raw.Start == start && raw.Length == end - start ? raw : raw with { Start = start, Length = (int)end - start };
            switch (mark.Type)
            {
                case NoteMarkKind.Bold: bold.Add(mark); break;
                case NoteMarkKind.Italic: italic.Add(mark); break;
                case NoteMarkKind.Unknown: unknown.Add(mark); break;
                case var kind:
                    if (kind == NoteMarkKind.FontSize) mark = mark with { Points = NoteFontSizes.Normalize(mark.Points!.Value) };
                    if (!valued.TryGetValue(kind, out var list)) valued[kind] = list = [];
                    reaches.TryGetValue(kind, out var reach);
                    Overwrite(list, mark, ref reach);
                    reaches[kind] = reach;
                    break;
            }
        }

        var result = new List<NoteTextMark>();
        result.AddRange(Union(bold));
        result.AddRange(Union(italic));
        foreach (var list in valued.Values) result.AddRange(JoinTouching(list));
        result.AddRange(unknown);
        result.Sort(CompareMarks);
        return result;
    }

    // Disjoint ranges of one boolean kind (the first contributing mark keeps its extra properties).
    private static IEnumerable<NoteTextMark> Union(List<NoteTextMark> marks)
    {
        if (marks.Count == 0) yield break;
        marks.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var current = marks[0];
        foreach (var mark in marks.Skip(1))
        {
            if (mark.Start <= current.End)
            {
                if (mark.End > current.End) current = current with { Length = mark.End - current.Start };
                continue;
            }

            yield return current;
            current = mark;
        }

        yield return current;
    }

    // One valued kind: the new mark wins where it overlaps the ones before it. reach: no mark
    // in the list ends after it, so a mark starting there overlaps nothing — saved formatting
    // arrives that way, in order, and is added without looking back (N8: thousands of links).
    private static void Overwrite(List<NoteTextMark> list, NoteTextMark mark, ref int reach)
    {
        if (mark.Start >= reach)
        {
            list.Add(mark);
            reach = mark.End;
            return;
        }

        reach = Math.Max(reach, mark.End);
        for (var index = list.Count - 1; index >= 0; index--)
        {
            var existing = list[index];
            if (existing.End <= mark.Start || existing.Start >= mark.End) continue;
            list.RemoveAt(index);
            if (existing.Start < mark.Start) list.Add(existing with { Length = mark.Start - existing.Start });
            if (existing.End > mark.End) list.Add(existing with { Start = mark.End, Length = existing.End - mark.End });
        }

        list.Add(mark);
    }

    private static IEnumerable<NoteTextMark> JoinTouching(List<NoteTextMark> marks)
    {
        if (marks.Count == 0) yield break;
        marks.Sort((a, b) => a.Start.CompareTo(b.Start));
        var current = marks[0];
        foreach (var mark in marks.Skip(1))
        {
            if (mark.Start == current.End && SameValue(current, mark))
            {
                current = current with { Length = mark.End - current.Start };
                continue;
            }

            yield return current;
            current = mark;
        }

        yield return current;
    }

    internal static bool SameValue(NoteTextMark first, NoteTextMark second) =>
        first.Kind == second.Kind && first.Url == second.Url && first.Points == second.Points && first.Family == second.Family;

    private static int CompareMarks(NoteTextMark a, NoteTextMark b)
    {
        if (a.Start != b.Start) return a.Start.CompareTo(b.Start);
        if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
        var kind = KindOrder(a).CompareTo(KindOrder(b));
        if (kind != 0) return kind;
        var name = string.CompareOrdinal(a.Kind, b.Kind);
        if (name != 0) return name;
        return string.CompareOrdinal(ValueKey(a), ValueKey(b));
    }

    private static int KindOrder(NoteTextMark mark) => mark.Type switch
    {
        NoteMarkKind.Bold => 0,
        NoteMarkKind.Italic => 1,
        NoteMarkKind.Link => 2,
        NoteMarkKind.FontSize => 3,
        NoteMarkKind.FontFamily => 4,
        _ => 5
    };

    private static string ValueKey(NoteTextMark mark) =>
        mark.Url ?? mark.Family ?? mark.Points?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty;

    private static List<NoteParagraphFormat> NormalizeParagraphs(IEnumerable<NoteParagraphFormat> paragraphs, int paragraphCount)
    {
        var byIndex = new SortedDictionary<int, NoteParagraphFormat>();
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Index < 0 || paragraph.Index >= paragraphCount) continue;
            // An explicit "auto" is the default; only real alignments and unknown values are kept.
            var normalized = paragraph.Align is { } align && NoteParagraphFormat.Parse(align) == NoteParagraphAlignment.Auto
                             && string.Equals(align, "auto", StringComparison.Ordinal)
                ? paragraph with { Align = null }
                : paragraph;
            if (normalized.IsDefault) byIndex.Remove(paragraph.Index);
            else byIndex[paragraph.Index] = normalized;
        }

        return [.. byIndex.Values];
    }
}
