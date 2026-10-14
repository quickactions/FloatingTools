namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// One contiguous content change in unit offsets: <see cref="Removed"/> units at
/// <see cref="Start"/> were replaced by <see cref="Inserted"/> new ones.
/// </summary>
public readonly record struct TextEdit(int Start, int Removed, int Inserted)
{
    public bool IsEmpty => Removed == 0 && Inserted == 0;

    /// <summary>True when the units outside the edit are the same before and after it.</summary>
    public bool Fits(TextUnits before, TextUnits after)
    {
        if (Start < 0 || Removed < 0 || Inserted < 0 || Start + Removed > before.Length
            || before.Length - Removed + Inserted != after.Length) return false;
        for (var unit = 0; unit < Start; unit++)
            if (!before.UnitEquals(unit, after, unit)) return false;
        for (var unit = Start + Removed; unit < before.Length; unit++)
            if (!before.UnitEquals(unit, after, unit - Removed + Inserted)) return false;
        return true;
    }

    /// <summary>
    /// The edit that turned <paramref name="before"/> into <paramref name="after"/>. Identical
    /// units can make several edits fit ("a|a" losing one "a"); an editor knows where its
    /// caret ended up, which picks the right one: typing, Backspace, Delete, Enter, paste and
    /// an IME composition all leave the caret at the end of what they inserted. Without a
    /// usable caret the smallest edit after the common prefix is taken.
    /// </summary>
    public static TextEdit Infer(TextUnits before, TextUnits after, int? caretAfter = null)
    {
        var shorter = Math.Min(before.Length, after.Length);
        var prefix = 0;
        while (prefix < shorter && before.UnitEquals(prefix, after, prefix)) prefix++;
        var suffix = 0;
        while (suffix < shorter && before.UnitEquals(before.Length - 1 - suffix, after, after.Length - 1 - suffix)) suffix++;
        var delta = after.Length - before.Length;

        if (caretAfter is { } caret && caret >= 0 && caret <= after.Length && after.Length - caret <= suffix)
        {
            // The edit ends at the caret: the fewest inserted units that the common prefix allows.
            var inserted = Math.Max(Math.Max(0, delta), caret - prefix);
            var start = caret - inserted;
            var removed = inserted - delta;
            if (start >= 0 && removed >= 0 && start + removed <= before.Length)
                return new TextEdit(start, removed, inserted);
        }

        var tail = Math.Min(suffix, shorter - prefix);
        return new TextEdit(prefix, before.Length - prefix - tail, after.Length - prefix - tail);
    }
}
