using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// A piece of a paragraph in one character style: prose (its text as shown, escapes resolved),
/// or one inline formula (<see cref="Latex"/>; <see cref="Text"/> is then its saved $…$ form).
/// </summary>
public sealed record FormattedSegment(string Text, CharacterStyle Style, string? Latex = null)
{
    public bool IsFormula => Latex is not null;
}

/// <summary>One paragraph (a line of the saved text) for an export.</summary>
public sealed record FormattedParagraph(int Index, string Text, IReadOnlyList<FormattedSegment> Segments, NoteParagraphAlignment Alignment);

/// <summary>
/// A text block as Word and PDF export it: its saved text exactly as before, by lines (a
/// line ends at "\r\n", "\n" or "\r"), each line in segments of one character style. A
/// character of the saved text has the style of the unit it belongs to (an inline formula's
/// delimited source has the formula's style). Without formatting there is one plain segment
/// per line, so an unformatted note exports exactly as it always did.
/// </summary>
public static class FormattedTextExport
{
    public static IReadOnlyList<FormattedParagraph> Paragraphs(TextNoteBlock block)
    {
        var text = block.Text;
        var formatting = TextBlockFormatting.Resolve(block, out var units);
        var styles = formatting.Marks.Count > 0 ? SavedStyles(block, formatting, units) : null;
        var paragraphs = new List<FormattedParagraph>();
        foreach (var (start, end) in Lines(text))
        {
            var index = paragraphs.Count;
            var segments = new List<FormattedSegment>();
            if (styles is null)
            {
                if (end > start) segments.Add(new FormattedSegment(text[start..end], CharacterStyle.Plain));
            }
            else
            {
                var segmentStart = start;
                for (var position = start + 1; position <= end; position++)
                {
                    if (position < end && styles[position] == styles[segmentStart]) continue;
                    segments.Add(new FormattedSegment(text[segmentStart..position], styles[segmentStart]));
                    segmentStart = position;
                }
            }

            paragraphs.Add(new FormattedParagraph(index, text[start..end], segments, formatting.AlignmentOf(index)));
        }

        return paragraphs;
    }

    /// <summary>
    /// As <see cref="Paragraphs"/>, with every inline formula a segment of its own (its LaTeX in
    /// <see cref="FormattedSegment.Latex"/>) and prose as it reads (escapes resolved): what an
    /// export that draws formulas natively needs (Word's equations).
    /// </summary>
    public static IReadOnlyList<FormattedParagraph> ParagraphsWithFormulas(TextNoteBlock block)
    {
        var formatting = TextBlockFormatting.Resolve(block, out var units);
        var unitStyles = new CharacterStyle[units.Length];
        if (formatting.Marks.Count > 0)
            foreach (var run in formatting.Runs(0, units.Length))
                for (var unit = run.Start; unit < run.End; unit++) unitStyles[unit] = run.Style;
        CharacterStyle StyleOf(int unit) => formatting.Marks.Count > 0 && unit < unitStyles.Length ? unitStyles[unit] : CharacterStyle.Plain;

        var lines = Lines(block.Text).ToList();
        var paragraphs = new List<FormattedParagraph>();
        var segments = new List<FormattedSegment>();
        var prose = new System.Text.StringBuilder();
        CharacterStyle proseStyle = default;
        void FlushProse()
        {
            if (prose.Length > 0) segments.Add(new FormattedSegment(prose.ToString(), proseStyle));
            prose.Clear();
        }

        void EndParagraph()
        {
            FlushProse();
            var index = paragraphs.Count;
            var (start, end) = index < lines.Count ? lines[index] : (block.Text.Length, block.Text.Length);
            paragraphs.Add(new FormattedParagraph(index, block.Text[start..end], segments, formatting.AlignmentOf(index)));
            segments = [];
        }

        var spans = InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes);
        var next = 0;
        for (var spanIndex = 0; spanIndex < spans.Count; spanIndex++)
        {
            switch (spans[spanIndex])
            {
                case InlineTextSpan text:
                    for (var character = 0; character < text.Text.Length; character++, next++)
                    {
                        var value = text.Text[character];
                        if (value is '\r' or '\n')
                        {
                            if (value == '\r' && character + 1 < text.Text.Length && text.Text[character + 1] == '\n') { character++; next++; }
                            EndParagraph();
                            continue;
                        }

                        var style = StyleOf(next);
                        if (prose.Length > 0 && style != proseStyle) FlushProse();
                        proseStyle = style;
                        prose.Append(value);
                    }

                    break;

                case InlineFormulaSpan formula:
                    FlushProse();
                    segments.Add(new FormattedSegment(InlineMathText.WriteFormula(spans, spanIndex), StyleOf(next), formula.Latex));
                    next++;
                    break;
            }
        }

        EndParagraph();
        return paragraphs;
    }

    /// <summary>The lines of a saved text: (start, end) without the line break.</summary>
    public static IEnumerable<(int Start, int End)> Lines(string text)
    {
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('\r' or '\n')) continue;
            yield return (start, index);
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            start = index + 1;
        }

        yield return (start, text.Length);
    }

    // The style of every saved character, from the unit it belongs to.
    private static CharacterStyle[] SavedStyles(TextNoteBlock block, TextFormatting formatting, TextUnits units)
    {
        var unitStyles = new CharacterStyle[units.Length];
        foreach (var run in formatting.Runs(0, units.Length))
            for (var unit = run.Start; unit < run.End; unit++) unitStyles[unit] = run.Style;

        var layout = InlineMathText.Locate(block.Text, block.MathInputs, block.MathEscapes);
        var saved = new CharacterStyle[block.Text.Length];
        var next = 0;
        for (var span = 0; span < layout.Spans.Count; span++)
        {
            var offsets = layout.Offsets[span];
            if (layout.Spans[span] is InlineTextSpan prose)
            {
                for (var character = 0; character < prose.Text.Length; character++, next++)
                    Fill(saved, offsets[character], offsets[character + 1], next < unitStyles.Length ? unitStyles[next] : default);
            }
            else
            {
                Fill(saved, offsets[0], offsets[1], next < unitStyles.Length ? unitStyles[next] : default);
                next++;
            }
        }

        return saved;

        static void Fill(CharacterStyle[] target, int from, int to, CharacterStyle style)
        {
            for (var index = Math.Max(0, from); index < Math.Min(to, target.Length); index++) target[index] = style;
        }
    }
}
