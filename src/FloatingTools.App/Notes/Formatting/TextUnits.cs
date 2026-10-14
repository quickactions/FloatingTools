using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// The coordinate system of formatting: a text block's content as
/// <see cref="InlineMathText.Parse"/> reads it, where every prose UTF-16 code unit counts one
/// and every inline formula counts one (an atom: a range can contain a formula but never
/// split it). Unlike saved-text offsets, unit offsets do not move when the saved text is
/// written differently (escapes, <c>\(…\)</c> or <c>$…$</c>), only when the content changes.
///
/// Paragraphs are the lines of the prose: a line ends at "\r\n", "\n" or "\r" (the break
/// characters are units of the paragraph they end).
/// </summary>
public sealed class TextUnits
{
    /// <summary>What <see cref="Text"/> holds for a formula.</summary>
    public const char FormulaPlaceholder = '￼';

    private readonly InlineFormulaSpan?[]? _formulas;
    private int[]? _paragraphStarts;

    private TextUnits(string text, InlineFormulaSpan?[]? formulas)
    {
        Text = text;
        _formulas = formulas;
    }

    public static TextUnits Empty { get; } = new(string.Empty, null);

    /// <summary>Prose characters, and <see cref="FormulaPlaceholder"/> for each formula.</summary>
    public string Text { get; }

    public int Length => Text.Length;

    public static TextUnits From(IReadOnlyList<InlineMathSpan> spans)
    {
        var text = new StringBuilder();
        List<(int Index, InlineFormulaSpan Formula)>? formulas = null;
        foreach (var span in spans)
        {
            if (span is InlineFormulaSpan formula)
            {
                (formulas ??= []).Add((text.Length, formula));
                text.Append(FormulaPlaceholder);
            }
            else if (span is InlineTextSpan prose)
            {
                text.Append(prose.Text);
            }
        }

        InlineFormulaSpan?[]? array = null;
        if (formulas is not null)
        {
            array = new InlineFormulaSpan?[text.Length];
            foreach (var (index, formula) in formulas) array[index] = formula;
        }

        return new TextUnits(text.ToString(), array);
    }

    public static TextUnits FromBlock(TextNoteBlock block) =>
        From(InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes));

    /// <summary>Plain prose without formulas (tests, and plain-text sources).</summary>
    public static TextUnits FromProse(string text) => new(text, null);

    /// <summary>Units [start, end).</summary>
    public TextUnits Slice(int start, int end)
    {
        start = Math.Clamp(start, 0, Text.Length);
        end = Math.Clamp(end, start, Text.Length);
        var formulas = _formulas?[start..end];
        return new TextUnits(Text[start..end], formulas is not null && Array.Exists(formulas, formula => formula is not null) ? formulas : null);
    }

    /// <summary>Two contents end to end.</summary>
    public static TextUnits Concat(TextUnits first, TextUnits second)
    {
        if (first._formulas is null && second._formulas is null) return new TextUnits(first.Text + second.Text, null);
        var formulas = new InlineFormulaSpan?[first.Length + second.Length];
        first._formulas?.CopyTo(formulas, 0);
        second._formulas?.CopyTo(formulas, first.Length);
        return new TextUnits(first.Text + second.Text, formulas);
    }

    public bool IsFormula(int unit) => _formulas is not null && (uint)unit < (uint)_formulas.Length && _formulas[unit] is not null;

    public InlineFormulaSpan? FormulaAt(int unit) => _formulas is not null && (uint)unit < (uint)_formulas.Length ? _formulas[unit] : null;

    /// <summary>A line-break character (part of "\r\n", "\n" or "\r").</summary>
    public bool IsBreak(int unit) => (uint)unit < (uint)Text.Length && Text[unit] is '\r' or '\n' && !IsFormula(unit);

    /// <summary>Visible text: neither a line break nor a formula.</summary>
    public bool IsProse(int unit) => (uint)unit < (uint)Text.Length && !IsBreak(unit) && !IsFormula(unit);

    /// <summary>Same character, or the same formula (LaTeX and original input).</summary>
    public bool UnitEquals(int unit, TextUnits other, int otherUnit)
    {
        if (Text[unit] != other.Text[otherUnit]) return false;
        var formula = FormulaAt(unit);
        var otherFormula = other.FormulaAt(otherUnit);
        return formula is null ? otherFormula is null : otherFormula is not null && formula.Equals(otherFormula);
    }

    // ------------------------------------------------------------------ paragraphs

    /// <summary>The unit offset where each paragraph starts; the first is always 0.</summary>
    public IReadOnlyList<int> ParagraphStarts => _paragraphStarts ??= FindParagraphStarts();

    public int ParagraphCount => ParagraphStarts.Count;

    /// <summary>A paragraph's content, without its line break.</summary>
    public (int Start, int End) ParagraphRange(int paragraph)
    {
        var starts = ParagraphStarts;
        var start = starts[paragraph];
        var end = paragraph + 1 < starts.Count ? starts[paragraph + 1] : Text.Length;
        while (end > start && IsBreak(end - 1)) end--;
        return (start, end);
    }

    /// <summary>
    /// The paragraph a position belongs to: a position just after a line break is the start
    /// of the next paragraph; one inside a break (between "\r" and "\n") still ends the first.
    /// </summary>
    public int ParagraphOf(int position)
    {
        var starts = ParagraphStarts;
        var index = BinarySearchLastAtOrBefore(starts, Math.Clamp(position, 0, Text.Length));
        return Math.Max(0, index);
    }

    public bool IsParagraphStart(int position)
    {
        var starts = ParagraphStarts;
        var index = BinarySearchLastAtOrBefore(starts, position);
        return index >= 0 && starts[index] == position;
    }

    /// <summary>How many line breaks start within [start, end) (a "\r\n" counts once).</summary>
    public int BreaksStartingIn(int start, int end)
    {
        var count = 0;
        for (var unit = Math.Max(0, start); unit < Math.Min(end, Text.Length); unit++)
        {
            if (!IsBreak(unit)) continue;
            // The "\n" of a "\r\n" belongs to the break its "\r" started.
            if (Text[unit] == '\n' && unit > 0 && Text[unit - 1] == '\r' && !IsFormula(unit - 1)) continue;
            count++;
        }

        return count;
    }

    private int[] FindParagraphStarts()
    {
        var starts = new List<int> { 0 };
        for (var unit = 0; unit < Text.Length; unit++)
        {
            if (!IsBreak(unit)) continue;
            if (Text[unit] == '\r' && unit + 1 < Text.Length && Text[unit + 1] == '\n' && !IsFormula(unit + 1)) unit++;
            starts.Add(unit + 1);
        }

        return [.. starts];
    }

    private static int BinarySearchLastAtOrBefore(IReadOnlyList<int> sorted, int value)
    {
        int low = 0, high = sorted.Count - 1, result = -1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (sorted[middle] <= value)
            {
                result = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }
}

/// <summary>
/// Saved-text offsets (what editors and block splitting use) and unit offsets of one text,
/// read from its <see cref="InlineMathLayout"/> (stored text as located, or as serialized).
/// </summary>
public sealed class SavedUnitMap
{
    private readonly int[] _unitStarts; // saved offset where each unit starts
    private readonly int _textLength;

    private SavedUnitMap(int[] unitStarts, int textLength, TextUnits units)
    {
        _unitStarts = unitStarts;
        _textLength = textLength;
        Units = units;
    }

    public TextUnits Units { get; }

    public static SavedUnitMap From(InlineMathLayout layout)
    {
        var starts = new List<int>();
        for (var index = 0; index < layout.Spans.Count; index++)
        {
            var offsets = layout.Offsets[index];
            if (layout.Spans[index] is InlineTextSpan prose)
                for (var character = 0; character < prose.Text.Length; character++) starts.Add(offsets[character]);
            else
                starts.Add(offsets[0]);
        }

        return new SavedUnitMap([.. starts], layout.Content.Text.Length, TextUnits.From(layout.Spans));
    }

    public static SavedUnitMap FromBlock(TextNoteBlock block) =>
        From(InlineMathText.Locate(block.Text, block.MathInputs, block.MathEscapes));

    /// <summary>
    /// The unit at or before a saved offset: inside a formula's delimited text or an escape,
    /// the unit it belongs to starts the range.
    /// </summary>
    public int ToUnit(int savedOffset)
    {
        if (savedOffset >= _textLength) return _unitStarts.Length;
        int low = 0, high = _unitStarts.Length - 1, result = 0;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (_unitStarts[middle] <= savedOffset)
            {
                result = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return _unitStarts.Length == 0 ? 0 : result;
    }

    /// <summary>True when the saved offset is exactly where a unit starts (or the end).</summary>
    public bool IsUnitBoundary(int savedOffset) =>
        savedOffset >= _textLength ? savedOffset == _textLength : _unitStarts.Length > 0 && _unitStarts[ToUnit(savedOffset)] == savedOffset;

    public int ToSaved(int unit) => unit >= _unitStarts.Length ? _textLength : _unitStarts[Math.Max(0, unit)];
}
