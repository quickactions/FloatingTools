namespace FloatingTools.App.SharedUi.Text;

/// <summary>Rejects binding/command writes that merely follow a recent key event.</summary>
internal static class GroupedTextEditPlausibility
{
    internal static bool Matches(string before, string after, GroupedTextSelection selection,
        GroupedTextEditKind kind, bool composing = false)
    {
        if (before == after) return false;
        if (kind == GroupedTextEditKind.External) return true;
        if (composing && kind == GroupedTextEditKind.Typing) return true;
        if (selection.Start < 0 || selection.Length < 0
            || selection.Start + selection.Length > before.Length) return false;

        var start = selection.Start;
        var end = start + selection.Length;
        if (kind is GroupedTextEditKind.Typing or GroupedTextEditKind.Paste
            or GroupedTextEditKind.Enter)
        {
            var insertedLength = after.Length - (before.Length - selection.Length);
            if (insertedLength <= 0 || !after.AsSpan(0, start).SequenceEqual(before.AsSpan(0, start))
                || !after.AsSpan(start + insertedLength).SequenceEqual(before.AsSpan(end)))
                return false;
            var inserted = after.AsSpan(start, insertedLength);
            return kind != GroupedTextEditKind.Enter
                   || inserted.Contains('\r') || inserted.Contains('\n');
        }

        if (kind == GroupedTextEditKind.Cut)
            return selection.Length > 0
                && after.AsSpan().SequenceEqual(string.Concat(before.AsSpan(0, start),
                    before.AsSpan(end)).AsSpan());

        if (after.Length >= before.Length) return false;
        if (selection.Length > 0)
            return after.AsSpan().SequenceEqual(string.Concat(before.AsSpan(0, start),
                before.AsSpan(end)).AsSpan());

        if (kind == GroupedTextEditKind.Backspace)
        {
            var removed = before.Length - after.Length;
            return removed <= start
                && after.AsSpan(0, start - removed)
                    .SequenceEqual(before.AsSpan(0, start - removed))
                && after.AsSpan(start - removed).SequenceEqual(before.AsSpan(start));
        }

        if (kind == GroupedTextEditKind.Delete)
            return after.Length >= start
                && after.AsSpan(0, start).SequenceEqual(before.AsSpan(0, start))
                && after.AsSpan(start).SequenceEqual(before.AsSpan(
                    start + before.Length - after.Length));

        return false;
    }
}
