using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Notes.PdfReader;

namespace FloatingTools.App.Notes;

/// <summary>A match in a note's text: a range of its text block in saved-text offsets (the editor's offsets).</summary>
public sealed record NoteTextMatch(TextNoteBlock Block, int Start, int Length);

/// <summary>
/// Find in the current note (N17): its text blocks' prose, in document order, matched as the
/// PDF reader's search matches (<see cref="PdfTextSearch.Fold"/>: case-insensitive, whitespace
/// runs as one space, niqqud and accents ignored), so Hebrew, English and mixed text find the
/// same way everywhere. Inline formulas are not text here (a match never runs into one). Pure:
/// nothing is changed, nothing is written.
/// </summary>
public static class NoteTextSearch
{
    public const int MaximumMatches = 5000;

    // What an inline formula is while searching: one character no query contains.
    private const char FormulaPlaceholder = '￼';

    /// <summary>The text a note holds, in reading order: its text blocks, and each table's cells row by row.</summary>
    public static IEnumerable<TextNoteBlock> TextBlocks(IEnumerable<NoteBlock> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is TextNoteBlock text) yield return text;
            else if (block is TableNoteBlock table)
                foreach (var cell in table.Cells) yield return cell;
        }
    }

    public static IReadOnlyList<NoteTextMatch> Find(IEnumerable<NoteBlock> blocks, string? query)
    {
        var needle = PdfTextSearch.Fold(query ?? string.Empty).Text.Trim();
        var matches = new List<NoteTextMatch>();
        if (needle.Length == 0 || needle.Contains(FormulaPlaceholder)) return matches;
        foreach (var block in TextBlocks(blocks))
        {
            if (block.Text.Length == 0) continue;
            var (prose, saved) = Searchable(block);
            var (folded, map) = PdfTextSearch.Fold(prose);
            for (var at = folded.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            {
                var first = map[at];
                var last = map[at + needle.Length - 1];
                var start = saved[first];
                var end = saved[last + 1];
                if (end > start) matches.Add(new NoteTextMatch(block, start, end - start));
                if (matches.Count >= MaximumMatches) return matches;
            }
        }

        return matches;
    }

    // The block's prose as it reads (escapes resolved, each formula one placeholder), and for every
    // character boundary of it the saved-text offset.
    private static (string Prose, int[] Saved) Searchable(TextNoteBlock block)
    {
        var layout = InlineMathText.Locate(block.Text, block.MathInputs, block.MathEscapes);
        var prose = new System.Text.StringBuilder(block.Text.Length);
        var saved = new List<int>(block.Text.Length + 1);
        for (var span = 0; span < layout.Spans.Count; span++)
        {
            var offsets = layout.Offsets[span];
            if (layout.Spans[span] is InlineTextSpan text)
            {
                for (var character = 0; character < text.Text.Length; character++)
                {
                    prose.Append(text.Text[character]);
                    saved.Add(offsets[character]);
                }
            }
            else
            {
                prose.Append(FormulaPlaceholder);
                saved.Add(offsets[0]);
            }
        }

        saved.Add(block.Text.Length);
        return (prose.ToString(), [.. saved]);
    }
}
