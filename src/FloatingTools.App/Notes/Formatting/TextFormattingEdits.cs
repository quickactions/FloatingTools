namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// How formatting follows the content, and the formatting operations themselves. Pure:
/// every method takes formatting and content units and returns new formatting.
///
/// <para><b>Typing formatting (affinity).</b> Text inserted at a position takes the bold,
/// italic, size and family of the unit before it in the same paragraph: typing at the end of
/// a bold word continues bold. At the start of a non-empty paragraph it takes the formatting
/// of the paragraph's first unit; in an empty paragraph, that of the line break before it (so
/// Enter at the end of a bold line keeps typing bold). Links are never extended: inserted text
/// is part of a link only when the link continues on both sides of it. Replacing a selection
/// gives the new text the formatting of the first replaced unit (a link only when the link
/// continues on both sides). An explicit pending style (bold toggled at the caret) wins.</para>
///
/// <para><b>Paragraphs.</b> A new line break splits its paragraph; both parts keep its
/// formatting (Enter continues a centered paragraph). Deleting line breaks joins paragraphs
/// into the one where the deletion starts, unless the deletion starts at a paragraph's start,
/// when the paragraph after the deleted breaks keeps its formatting (deleting a whole line,
/// or an empty line before another, leaves the following paragraph as it was).</para>
/// </summary>
public static class TextFormattingEdits
{
    private static readonly string[] CharacterKinds =
        [NoteTextMark.BoldKind, NoteTextMark.ItalicKind, NoteTextMark.LinkKind, NoteTextMark.FontSizeKind, NoteTextMark.FontFamilyKind];

    // ------------------------------------------------------------------ content edits

    /// <summary>
    /// The formatting after <paramref name="edit"/> turned <paramref name="before"/> into
    /// <paramref name="after"/>. The inserted units take <paramref name="inserted"/> (formatting
    /// of the inserted content, as pasted), else <paramref name="pending"/>, else the typing
    /// formatting above. Properties of a newer build at the top level are dropped: they may
    /// describe the old text.
    /// </summary>
    public static TextFormatting ApplyEdit(
        TextFormatting formatting,
        TextUnits before,
        TextUnits after,
        TextEdit edit,
        TextFormatting? inserted = null,
        CharacterStyle? pending = null)
    {
        if (edit.IsEmpty) return formatting;
        if (formatting.IsEmpty && inserted is not { IsEmpty: false } && pending is not { IsPlain: false }) return TextFormatting.Empty;

        var (start, removed, count) = (edit.Start, edit.Removed, edit.Inserted);
        var typed = count > 0 && inserted is null ? pending ?? InheritedStyle(formatting, before, edit) : CharacterStyle.Plain;

        var marks = new List<NoteTextMark>(formatting.Marks.Count + 6);
        foreach (var mark in formatting.Marks)
        {
            // Deleted units leave the mark; positions after the deletion move back.
            var markStart = MapDeleted(mark.Start, start, removed);
            var markEnd = MapDeleted(mark.End, start, removed);
            if (count > 0)
            {
                if (markStart >= start) { markStart += count; markEnd += count; } // starts at or after: moves along
                else if (markEnd > start) markEnd += count;                         // strictly around: grows
            }

            if (markEnd > markStart) marks.Add(mark with { Start = markStart, Length = markEnd - markStart });
        }

        if (count > 0)
        {
            ClearCharacterKinds(marks, start, start + count);
            if (inserted is not null)
                marks.AddRange(inserted.Marks.Where(mark => mark.Start < count)
                    .Select(mark => mark with { Start = start + mark.Start, Length = Math.Min(mark.Length, count - mark.Start) }));
            else
                AddStyle(marks, start, start + count, typed);
        }

        var paragraphs = TransformParagraphs(formatting, before, after, edit, inserted);
        return TextFormatting.Create(marks, paragraphs, after);
    }

    /// <summary>The character formatting text inserted (or typed over a selection) at <paramref name="edit"/> gets.</summary>
    public static CharacterStyle InheritedStyle(TextFormatting formatting, TextUnits before, TextEdit edit)
    {
        var (start, removed) = (edit.Start, edit.Removed);
        if (formatting.Marks.Count == 0) return CharacterStyle.Plain;
        if (removed > 0)
        {
            var replaced = formatting.StyleAt(start).WithoutLink;
            return replaced with { Link = LinkAround(formatting, start, start + removed) };
        }

        int? source;
        if (start > 0 && !before.IsBreak(start - 1)) source = start - 1;               // within a paragraph
        else if (start < before.Length && !before.IsBreak(start)) source = start;       // a non-empty paragraph's start
        else if (start > 0) source = start - 1;                                         // an empty paragraph: the break before it
        else source = before.Length > 0 ? 0 : null;                                     // an empty first paragraph
        var style = source is { } unit ? formatting.StyleAt(unit).WithoutLink : CharacterStyle.Plain;
        return style with { Link = LinkAround(formatting, start, start) };
    }

    // A link continues across [start, end) only when it covers the unit before and the unit after.
    private static string? LinkAround(TextFormatting formatting, int start, int end)
    {
        foreach (var mark in formatting.Marks)
        {
            if (mark.Start >= start) break;
            if (mark.Type == NoteMarkKind.Link && mark.End > end) return mark.Url;
        }

        return null;
    }

    private static int MapDeleted(int position, int start, int removed) =>
        position <= start ? position : position >= start + removed ? position - removed : start;

    private static List<NoteParagraphFormat> TransformParagraphs(
        TextFormatting formatting, TextUnits before, TextUnits after, TextEdit edit, TextFormatting? inserted)
    {
        if (formatting.Paragraphs.Count == 0 && inserted is not { Paragraphs.Count: > 0 }) return [];
        var old = Dense(formatting, before.ParagraphCount);
        var first = before.ParagraphOf(edit.Start);
        var joined = before.BreaksStartingIn(edit.Start, edit.Start + edit.Removed);
        var merged = joined > 0 && before.IsParagraphStart(edit.Start) && first + joined < old.Length
            ? old[first + joined]
            : old[first];
        var created = after.BreaksStartingIn(edit.Start, edit.Start + edit.Inserted);

        var result = new List<NoteParagraphFormat?>(old.Length + created);
        result.AddRange(old.Take(first));
        result.Add(merged);
        for (var line = 1; line <= created; line++)
            result.Add(inserted is null ? merged : inserted.ParagraphFormat(line));
        result.AddRange(old.Skip(first + joined + 1));
        return Indexed(result, after.ParagraphCount);
    }

    // ------------------------------------------------------------------ blocks

    /// <summary>The formatting of units [start, end), rebased to start at 0 (copy, block split).</summary>
    public static TextFormatting Slice(TextFormatting formatting, TextUnits units, int start, int end)
    {
        start = Math.Clamp(start, 0, units.Length);
        end = Math.Clamp(end, start, units.Length);
        if (formatting.IsEmpty || end <= start && formatting.Paragraphs.Count == 0) return TextFormatting.Empty;
        var part = SliceUnits(units, start, end);
        var marks = new List<NoteTextMark>();
        foreach (var mark in formatting.Marks)
        {
            var markStart = Math.Max(mark.Start, start);
            var markEnd = Math.Min(mark.End, end);
            if (markEnd > markStart) marks.Add(mark with { Start = markStart - start, Length = markEnd - markStart });
        }

        var firstParagraph = units.ParagraphOf(start);
        var paragraphs = formatting.Paragraphs
            .Where(paragraph => paragraph.Index >= firstParagraph)
            .Select(paragraph => paragraph with { Index = paragraph.Index - firstParagraph });
        return TextFormatting.Create(marks, paragraphs, part);
    }

    /// <summary>
    /// The formatting of two contents joined end to end (adjacent text blocks merging). The
    /// first's last paragraph and the second's first become one, with the first's formatting
    /// unless that paragraph was empty.
    /// </summary>
    public static TextFormatting Concat(TextFormatting first, TextUnits firstUnits, TextFormatting second, TextUnits secondUnits)
    {
        if (first.IsEmpty && second.IsEmpty) return TextFormatting.Empty;
        var units = TextUnits.Concat(firstUnits, secondUnits);
        var marks = first.Marks.Concat(second.Marks.Select(mark => mark with { Start = mark.Start + firstUnits.Length }));

        var firstCount = firstUnits.ParagraphCount;
        var last = firstCount - 1;
        var (lastStart, lastEnd) = firstUnits.ParagraphRange(last);
        var seam = lastEnd > lastStart ? first.ParagraphFormat(last) : second.ParagraphFormat(0);
        var paragraphs = new List<NoteParagraphFormat?>();
        paragraphs.AddRange(Dense(first, firstCount).Take(last));
        paragraphs.Add(seam);
        paragraphs.AddRange(Dense(second, secondUnits.ParagraphCount).Skip(1));
        return TextFormatting.Create(marks, Indexed(paragraphs, units.ParagraphCount), units);
    }

    // ------------------------------------------------------------------ formatting operations

    /// <summary>
    /// Bold over [start, end): removed when every visible character already is bold,
    /// added otherwise. Formulas and line breaks are covered with their range but never
    /// decide (they cannot show bold). An empty range changes nothing.
    /// </summary>
    public static TextFormatting ToggleBold(TextFormatting formatting, TextUnits units, int start, int end) =>
        Toggle(formatting, units, start, end, NoteTextMark.BoldKind, style => style.Bold);

    public static TextFormatting ToggleItalic(TextFormatting formatting, TextUnits units, int start, int end) =>
        Toggle(formatting, units, start, end, NoteTextMark.ItalicKind, style => style.Italic);

    /// <summary>Bold on or off over the range, regardless of what is there.</summary>
    public static TextFormatting SetBold(TextFormatting formatting, TextUnits units, int start, int end, bool bold) =>
        SetKind(formatting, units, start, end, NoteTextMark.BoldKind, bold ? NoteTextMark.Bold(start, end - start) : null);

    public static TextFormatting SetItalic(TextFormatting formatting, TextUnits units, int start, int end, bool italic) =>
        SetKind(formatting, units, start, end, NoteTextMark.ItalicKind, italic ? NoteTextMark.Italic(start, end - start) : null);

    /// <summary>
    /// Makes [start, end) one link to <paramref name="url"/> (http/https only; otherwise
    /// nothing changes). Links never nest or overlap: any link inside the range is replaced,
    /// and links reaching into it keep only their parts outside it.
    /// </summary>
    public static TextFormatting SetLink(TextFormatting formatting, TextUnits units, int start, int end, string url)
    {
        var normalized = NoteLinkPolicy.Normalize(url);
        if (normalized is null || end <= start) return formatting;
        return SetKind(formatting, units, start, end, NoteTextMark.LinkKind, NoteTextMark.Link(start, end - start, normalized));
    }

    /// <summary>
    /// Removes links from [start, end); an empty range inside a link removes that whole link.
    /// </summary>
    public static TextFormatting RemoveLink(TextFormatting formatting, TextUnits units, int start, int end)
    {
        if (end <= start && LinkContaining(formatting, start) is { } link) (start, end) = (link.Start, link.End);
        return end <= start ? formatting : SetKind(formatting, units, start, end, NoteTextMark.LinkKind, null);
    }

    /// <summary>The link at a caret position (strictly inside it, or at its start).</summary>
    public static NoteTextMark? LinkContaining(TextFormatting formatting, int position) =>
        formatting.Marks.FirstOrDefault(mark => mark.Type == NoteMarkKind.Link && mark.Start <= position && position < mark.End)
        ?? formatting.Marks.FirstOrDefault(mark => mark.Type == NoteMarkKind.Link && mark.Start < position && position <= mark.End);

    /// <summary>A font size in points over the range (clamped to the safe range); null removes it.</summary>
    public static TextFormatting SetFontSize(TextFormatting formatting, TextUnits units, int start, int end, double? points)
    {
        if (points is { } value && !NoteFontSizes.IsUsable(value)) return formatting;
        return SetKind(formatting, units, start, end, NoteTextMark.FontSizeKind,
            points is { } size ? NoteTextMark.FontSize(start, end - start, NoteFontSizes.Normalize(size)) : null);
    }

    /// <summary>A font family by name over the range; null removes it; an unusable name changes nothing.</summary>
    public static TextFormatting SetFontFamily(TextFormatting formatting, TextUnits units, int start, int end, string? family)
    {
        var name = family is null ? null : NoteFontFamilies.Normalize(family);
        if (family is not null && name is null) return formatting;
        return SetKind(formatting, units, start, end, NoteTextMark.FontFamilyKind,
            name is null ? null : NoteTextMark.FontFamily(start, end - start, name));
    }

    /// <summary>
    /// Aligns every paragraph that [start, end] touches (the caret's paragraph for an empty
    /// range). Auto removes the override; properties of a newer build on the paragraph stay.
    /// </summary>
    public static TextFormatting SetAlignment(TextFormatting formatting, TextUnits units, int start, int end, NoteParagraphAlignment alignment)
    {
        var first = units.ParagraphOf(start);
        var last = units.ParagraphOf(Math.Max(start, end));
        var paragraphs = Dense(formatting, units.ParagraphCount);
        for (var index = first; index <= last; index++)
        {
            var current = paragraphs[index] ?? new NoteParagraphFormat { Index = index };
            paragraphs[index] = current with { Align = NoteParagraphFormat.Format(alignment) };
        }

        return TextFormatting.Create(formatting.Marks, Indexed(paragraphs, units.ParagraphCount), units, formatting.RootExtra);
    }

    /// <summary>The style a caret at <paramref name="position"/> would type with.</summary>
    public static CharacterStyle StyleForTypingAt(TextFormatting formatting, TextUnits units, int position) =>
        InheritedStyle(formatting, units, new TextEdit(position, 0, 1));

    /// <summary>
    /// What a formatting toolbar shows for [start, end): each kind on, off or mixed over the
    /// visible characters (all units when there are none); for an empty range, the typing
    /// formatting at the caret and the link around it.
    /// </summary>
    public static TextFormattingState StateOf(TextFormatting formatting, TextUnits units, int start, int end)
    {
        start = Math.Clamp(start, 0, units.Length);
        end = Math.Clamp(end, start, units.Length);
        var firstParagraph = units.ParagraphOf(start);
        var lastParagraph = units.ParagraphOf(end);
        NoteParagraphAlignment? sharedAlignment = formatting.AlignmentOf(firstParagraph);
        for (var paragraph = firstParagraph + 1; paragraph <= lastParagraph && sharedAlignment is not null; paragraph++)
            if (formatting.AlignmentOf(paragraph) != sharedAlignment) sharedAlignment = null;

        if (end == start)
        {
            var style = StyleForTypingAt(formatting, units, start);
            var link = LinkContaining(formatting, start)?.Url;
            return new TextFormattingState
            {
                Bold = style.Bold, Italic = style.Italic, Link = link, HasLink = link is not null,
                Points = style.Points, Family = style.Family, Alignment = sharedAlignment
            };
        }

        var runs = formatting.Runs(start, end);
        var visible = runs.Where(run => Enumerable.Range(run.Start, run.Length).Any(units.IsProse)).ToList();
        if (visible.Count == 0) visible = [.. runs];
        var styles = visible.Select(run => run.Style).ToList();
        bool? Shared(Func<CharacterStyle, bool> on) => styles.All(on) ? true : styles.Any(on) ? null : false;
        var sizes = styles.Select(style => style.Points).Distinct().ToList();
        var families = styles.Select(style => style.Family).Distinct().ToList();
        var links = styles.Select(style => style.Link).Distinct().ToList();
        return new TextFormattingState
        {
            Bold = Shared(style => style.Bold),
            Italic = Shared(style => style.Italic),
            Link = links.Count == 1 ? links[0] : null,
            HasLink = links.Any(link => link is not null),
            Points = sizes.Count == 1 ? sizes[0] : null,
            MixedPoints = sizes.Count > 1,
            Family = families.Count == 1 ? families[0] : null,
            MixedFamily = families.Count > 1,
            Alignment = sharedAlignment
        };
    }

    // ------------------------------------------------------------------ helpers

    private static TextFormatting Toggle(TextFormatting formatting, TextUnits units, int start, int end, string kind,
        Func<CharacterStyle, bool> isOn)
    {
        start = Math.Clamp(start, 0, units.Length);
        end = Math.Clamp(end, start, units.Length);
        if (end <= start) return formatting;
        var deciding = Enumerable.Range(start, end - start).Where(units.IsProse).ToList();
        if (deciding.Count == 0) deciding = [.. Enumerable.Range(start, end - start)];
        var allOn = deciding.All(unit => isOn(formatting.StyleAt(unit)));
        var mark = allOn ? null : new NoteTextMark { Kind = kind, Start = start, Length = end - start };
        return SetKind(formatting, units, start, end, kind, mark);
    }

    private static TextFormatting SetKind(TextFormatting formatting, TextUnits units, int start, int end, string kind, NoteTextMark? mark)
    {
        start = Math.Clamp(start, 0, units.Length);
        end = Math.Clamp(end, start, units.Length);
        if (end <= start) return formatting;
        var marks = formatting.Marks.ToList();
        ClearKind(marks, start, end, kind);
        if (mark is not null) marks.Add(mark with { Start = start, Length = end - start });
        return TextFormatting.Create(marks, formatting.Paragraphs, units, formatting.RootExtra);
    }

    private static void ClearCharacterKinds(List<NoteTextMark> marks, int start, int end)
    {
        foreach (var kind in CharacterKinds) ClearKind(marks, start, end, kind);
    }

    // Removes one kind (by name, valid or not) from [start, end), keeping the parts outside.
    private static void ClearKind(List<NoteTextMark> marks, int start, int end, string kind)
    {
        for (var index = marks.Count - 1; index >= 0; index--)
        {
            var mark = marks[index];
            if (mark.Kind != kind || mark.End <= start || mark.Start >= end) continue;
            marks.RemoveAt(index);
            if (mark.Start < start) marks.Add(mark with { Length = start - mark.Start });
            if (mark.End > end) marks.Add(mark with { Start = end, Length = mark.End - end });
        }
    }

    private static void AddStyle(List<NoteTextMark> marks, int start, int end, CharacterStyle style)
    {
        var length = end - start;
        if (style.Bold) marks.Add(NoteTextMark.Bold(start, length));
        if (style.Italic) marks.Add(NoteTextMark.Italic(start, length));
        if (style.Link is { } link) marks.Add(NoteTextMark.Link(start, length, link));
        if (style.Points is { } points) marks.Add(NoteTextMark.FontSize(start, length, points));
        if (style.Family is { } family) marks.Add(NoteTextMark.FontFamily(start, length, family));
    }

    private static NoteParagraphFormat?[] Dense(TextFormatting formatting, int count)
    {
        var dense = new NoteParagraphFormat?[Math.Max(1, count)];
        foreach (var paragraph in formatting.Paragraphs)
            if (paragraph.Index >= 0 && paragraph.Index < dense.Length) dense[paragraph.Index] = paragraph;
        return dense;
    }

    // Re-numbers a dense list; a list that does not match the content's paragraphs is cut or padded.
    private static List<NoteParagraphFormat> Indexed(IReadOnlyList<NoteParagraphFormat?> dense, int count)
    {
        var result = new List<NoteParagraphFormat>();
        for (var index = 0; index < Math.Min(dense.Count, count); index++)
            if (dense[index] is { } paragraph) result.Add(paragraph with { Index = index });
        return result;
    }

    private static TextUnits SliceUnits(TextUnits units, int start, int end) => units.Slice(start, end);
}
