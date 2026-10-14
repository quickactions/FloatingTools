using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// Formatting at the level of text blocks: reading a block's formatting safely, writing it,
/// and keeping it right when blocks are joined or split.
/// </summary>
public static class TextBlockFormatting
{
    /// <summary>
    /// The block's formatting for its current text: empty when it has none, when what it has
    /// was written for different text (stale), or when this build cannot read it (opaque).
    /// </summary>
    public static TextFormatting Resolve(TextNoteBlock block) => Resolve(block, out _);

    public static TextFormatting Resolve(TextNoteBlock block, out TextUnits units)
    {
        units = TextUnits.FromBlock(block);
        return block.Formatting is { } formatting && formatting.Describes(block.Text, block.MathEscapes)
            ? formatting.ToFormatting(units)
            : TextFormatting.Empty;
    }

    /// <summary>Formatting of a newer build that this one keeps but cannot read or change.</summary>
    public static bool HasOpaqueFormatting(TextNoteBlock block) => block.Formatting is { IsOpaque: true };

    /// <summary>
    /// What to store for <paramref name="formatting"/> once <paramref name="content"/> is the
    /// block's text: null for none. Opaque formatting of a newer build is kept as it is.
    /// </summary>
    public static NoteTextFormatting? ToStore(TextNoteBlock block, TextFormatting formatting, InlineMathContent content) =>
        HasOpaqueFormatting(block) ? block.Formatting : NoteTextFormatting.From(formatting, content.Text, content.Escapes);

    /// <summary>
    /// Appends <paramref name="second"/> to <paramref name="first"/> (adjacent text blocks
    /// merging), formatting included: the second's ranges move after the first's content.
    /// </summary>
    public static void Join(TextNoteBlock first, TextNoteBlock second)
    {
        var firstFormatting = Resolve(first, out var firstUnits);
        var secondFormatting = Resolve(second, out var secondUnits);
        InlineMathText.Join(first, second);
        if (firstFormatting.IsEmpty && secondFormatting.IsEmpty)
        {
            if (!HasOpaqueFormatting(first)) first.Formatting = null;
            return;
        }

        var joined = TextFormattingEdits.Concat(firstFormatting, firstUnits, secondFormatting, secondUnits);
        var units = TextUnits.FromBlock(first);
        // The joined text always reads as both contents in order; anything else means the
        // ranges cannot be trusted, and the text matters more than its formatting.
        first.Formatting = units.Length == firstUnits.Length + secondUnits.Length
            ? NoteTextFormatting.From(joined, first.Text, first.MathEscapes)
            : null;
    }

    /// <summary>
    /// The formatting of the two parts of a block split by <see cref="InlineMathText.Split"/>
    /// at saved offsets <paramref name="beforeEnd"/> and <paramref name="afterStart"/> (what lies
    /// between them is removed). A part whose content does not line up with the original's
    /// units (a cut inside a formula's source, only possible in the plain TextBox editor) gets
    /// no formatting rather than shifted formatting.
    /// </summary>
    public static (NoteTextFormatting? Before, NoteTextFormatting? After) Split(
        TextNoteBlock block, int beforeEnd, int afterStart, InlineMathContent before, InlineMathContent after)
    {
        var formatting = Resolve(block, out _);
        if (formatting.IsEmpty) return (null, null);
        var map = SavedUnitMap.FromBlock(block);
        var units = map.Units;
        var beforeUnits = map.ToUnit(beforeEnd);
        var afterUnits = map.ToUnit(afterStart);
        var beforeContent = TextUnits.From(InlineMathText.Parse(before.Text, before.Inputs, before.Escapes));
        var afterContent = TextUnits.From(InlineMathText.Parse(after.Text, after.Inputs, after.Escapes));
        var first = map.IsUnitBoundary(beforeEnd) && beforeContent.Length == beforeUnits
            ? NoteTextFormatting.From(TextFormattingEdits.Slice(formatting, units, 0, beforeUnits), before.Text, before.Escapes)
            : null;
        var second = map.IsUnitBoundary(afterStart) && afterContent.Length == units.Length - afterUnits
            ? NoteTextFormatting.From(TextFormattingEdits.Slice(formatting, units, afterUnits, units.Length), after.Text, after.Escapes)
            : null;
        return (first, second);
    }
}
