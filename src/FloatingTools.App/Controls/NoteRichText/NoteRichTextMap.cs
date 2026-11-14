using System.Text;
using System.Windows.Documents;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// The editor's FlowDocument read back into inline-math spans, serialized through
/// <see cref="InlineMathText"/>, with every document position's saved-text offset.
///
/// The document is a view: Paragraphs of Runs and formula InlineUIContainers, one
/// Paragraph per saved line (its line break, "\r\n" or "\n", kept in Paragraph.Tag).
/// The saved text is the source of truth; positions are saved-text offsets.
///
/// Snap rules for offsets that are not a document position: inside a formula's saved
/// span → the nearer side of the formula (the start on a tie); inside an escape sequence
/// or a "\r\n" → the character boundary before it.
/// </summary>
internal sealed class NoteRichTextMap
{
    private readonly List<ParagraphEntry> _paragraphs;

    private NoteRichTextMap(InlineMathLayout layout, List<ParagraphEntry> paragraphs)
    {
        Layout = layout;
        _paragraphs = paragraphs;
    }

    public InlineMathLayout Layout { get; }
    public InlineMathContent Content => Layout.Content;
    public IReadOnlyList<InlineMathSpan> Spans => Layout.Spans;

    private SavedUnitMap? _units;

    /// <summary>Saved-text offsets and formatting units of this content (built on first use).</summary>
    public SavedUnitMap Units => _units ??= SavedUnitMap.From(Layout);

    /// <summary>The formatting unit of a document position.</summary>
    public int UnitOf(TextPointer position) => Units.ToUnit(OffsetOf(position));

    /// <summary>The document position of a formatting unit offset.</summary>
    public TextPointer PointerAtUnit(int unit, FlowDocument document) => PointerAt(Units.ToSaved(unit), document);

    private abstract record Entry;
    private sealed record TextEntry(TextElement Element, int[] Offsets) : Entry;
    private sealed record FormulaEntry(InlineUIContainer Container, int Start, int End) : Entry;
    private sealed record ParagraphEntry(Paragraph Paragraph, int Start, int End, List<Entry> Entries);

    private sealed record Piece(TextElement Element, int Span, int Char, int Length, bool IsFormula);

    // ------------------------------------------------------------------ reading

    public static NoteRichTextMap Read(FlowDocument document, string defaultLineBreak, InlineMathContent? stored = null)
    {
        var spans = new List<InlineMathSpan>();
        var text = new StringBuilder();
        var paragraphs = new List<(Paragraph Paragraph, (int Span, int Char) Start, (int Span, int Char) End, List<Piece> Pieces)>();
        var blocks = document.Blocks.OfType<Paragraph>().ToList();

        void Flush()
        {
            if (text.Length == 0) return;
            spans.Add(new InlineTextSpan(text.ToString()));
            text.Clear();
        }

        (int Span, int Char) Cursor() => (spans.Count, text.Length);

        void AddInlines(InlineCollection inlines, List<Piece> pieces)
        {
            foreach (var inline in inlines)
            {
                switch (inline)
                {
                    case InlineUIContainer { Child: InlineFormulaElement formula } container:
                        Flush();
                        pieces.Add(new Piece(container, spans.Count, 0, 0, true));
                        spans.Add(new InlineFormulaSpan(formula.Latex, formula.Input));
                        break;
                    case Run run:
                        pieces.Add(new Piece(run, spans.Count, text.Length, run.Text.Length, false));
                        text.Append(run.Text);
                        break;
                    case Span span:
                        AddInlines(span.Inlines, pieces);
                        break;
                    default:
                        // Anything else (a LineBreak from an outside source) keeps its text.
                        var content = new TextRange(inline.ContentStart, inline.ContentEnd).Text;
                        if (inline is LineBreak) content = defaultLineBreak;
                        pieces.Add(new Piece(inline, spans.Count, text.Length, content.Length, false));
                        text.Append(content);
                        break;
                }
            }
        }

        for (var index = 0; index < blocks.Count; index++)
        {
            var paragraph = blocks[index];
            var pieces = new List<Piece>();
            var start = Cursor();
            AddInlines(paragraph.Inlines, pieces);
            var end = Cursor();
            paragraphs.Add((paragraph, start, end, pieces));
            if (index < blocks.Count - 1) text.Append(paragraph.Tag as string ?? defaultLineBreak);
        }

        Flush();
        var layout = InlineMathText.Layout(spans);
        if (layout.Spans.Count != spans.Count) throw new InvalidOperationException("The editor produced uncoalesced spans.");
        // While the document still means the stored text, map to the stored characters (which
        // may differ from what Serialize writes, e.g. \(x\) for $x$): every offset the editor
        // gives Notes must index TextNoteBlock.Text itself.
        if (stored is not null && !SameContent(layout.Content, stored))
        {
            var located = InlineMathText.Locate(stored.Text, stored.Inputs, stored.Escapes);
            if (located.Spans.SequenceEqual(layout.Spans)) layout = located;
        }

        int Resolve((int Span, int Char) cursor)
        {
            if (cursor.Span >= layout.Offsets.Count) return layout.Content.Text.Length;
            var offsets = layout.Offsets[cursor.Span];
            return layout.Spans[cursor.Span] is InlineTextSpan ? offsets[cursor.Char] : offsets[0];
        }

        var entries = paragraphs.Select(paragraph => new ParagraphEntry(
            paragraph.Paragraph,
            Resolve(paragraph.Start),
            Resolve(paragraph.End),
            paragraph.Pieces.Select(piece => piece.IsFormula
                ? (Entry)new FormulaEntry((InlineUIContainer)piece.Element, layout.Offsets[piece.Span][0], layout.Offsets[piece.Span][1])
                // An empty Run (Backspace over the last character of a formatted run leaves one) has
                // no text span of its own when nothing follows it, or comes just before a formula:
                // it sits at that one offset.
                : piece.Length == 0 && (piece.Span >= layout.Spans.Count || layout.Spans[piece.Span] is not InlineTextSpan)
                    ? new TextEntry(piece.Element, [Resolve((piece.Span, piece.Char))])
                    : new TextEntry(piece.Element, layout.Offsets[piece.Span][piece.Char..(piece.Char + piece.Length + 1)])).ToList())).ToList();
        return new NoteRichTextMap(layout, entries);
    }

    private static bool SameContent(InlineMathContent first, InlineMathContent second) =>
        first.Text == second.Text && first.Escapes == second.Escapes && first.Inputs.SequenceEqual(second.Inputs);

    // ------------------------------------------------------------------ mapping

    /// <summary>The saved-text offset of a document position.</summary>
    public int OffsetOf(TextPointer position)
    {
        if (_paragraphs.Count == 0) return 0;
        foreach (var paragraph in _paragraphs)
        {
            if (position.CompareTo(paragraph.Paragraph.ContentEnd) > 0) continue;
            if (position.CompareTo(paragraph.Paragraph.ContentStart) <= 0) return paragraph.Start;
            foreach (var entry in paragraph.Entries)
            {
                switch (entry)
                {
                    case FormulaEntry formula:
                        if (position.CompareTo(formula.Container.ElementStart) <= 0) return formula.Start;
                        if (position.CompareTo(formula.Container.ElementEnd) < 0) return formula.End;
                        break;
                    case TextEntry text:
                        if (position.CompareTo(text.Element.ElementStart) <= 0) return text.Offsets[0];
                        if (position.CompareTo(text.Element.ContentEnd) <= 0)
                        {
                            var characters = text.Element is Run run
                                ? Math.Clamp(run.ContentStart.GetOffsetToPosition(position), 0, text.Offsets.Length - 1)
                                : text.Offsets.Length - 1;
                            return text.Offsets[characters];
                        }

                        break;
                }
            }

            return paragraph.End;
        }

        return _paragraphs[^1].End;
    }

    /// <summary>The document position of a saved-text offset (see the snap rules above).</summary>
    public TextPointer PointerAt(int offset, FlowDocument document)
    {
        if (_paragraphs.Count == 0) return document.ContentStart;
        for (var index = 0; index < _paragraphs.Count; index++)
        {
            var paragraph = _paragraphs[index];
            var nextStart = index + 1 < _paragraphs.Count ? _paragraphs[index + 1].Start : int.MaxValue;
            if (offset >= nextStart) continue;
            if (offset <= paragraph.Start) return FirstPosition(paragraph);
            if (offset >= paragraph.End) return paragraph.Paragraph.ContentEnd; // also inside its line break

            foreach (var entry in paragraph.Entries)
            {
                switch (entry)
                {
                    case FormulaEntry formula:
                        if (offset <= formula.Start) return formula.Container.ElementStart;
                        if (offset < formula.End)
                            return (offset - formula.Start) * 2 <= formula.End - formula.Start
                                ? formula.Container.ElementStart
                                : formula.Container.ElementEnd;
                        break;
                    case TextEntry text:
                        if (offset > text.Offsets[^1]) break;
                        var characters = 0;
                        while (characters + 1 < text.Offsets.Length && text.Offsets[characters + 1] <= offset) characters++;
                        return text.Element is Run run
                            ? run.ContentStart.GetPositionAtOffset(characters) ?? run.ContentEnd
                            : characters == 0 ? text.Element.ElementStart : text.Element.ElementEnd;
                }
            }

            return paragraph.Paragraph.ContentEnd;
        }

        return _paragraphs[^1].Paragraph.ContentEnd;
    }

    private static TextPointer FirstPosition(ParagraphEntry paragraph) =>
        paragraph.Entries.FirstOrDefault() is FormulaEntry formula ? formula.Container.ElementStart : paragraph.Paragraph.ContentStart;

    /// <summary>The spans between two saved offsets (both at span or character boundaries).</summary>
    public List<InlineMathSpan> Slice(int start, int end)
    {
        var result = new List<InlineMathSpan>();
        for (var index = 0; index < Spans.Count; index++)
        {
            var offsets = Layout.Offsets[index];
            switch (Spans[index])
            {
                case InlineFormulaSpan formula when offsets[0] >= start && offsets[1] <= end:
                    result.Add(formula);
                    break;
                case InlineTextSpan text:
                    var first = 0;
                    while (first < text.Text.Length && offsets[first] < start) first++;
                    var last = first;
                    while (last < text.Text.Length && offsets[last + 1] <= end) last++;
                    if (last > first) result.Add(new InlineTextSpan(text.Text[first..last]));
                    break;
            }
        }

        return result;
    }

    /// <summary>The block's prose, for direction: formulas never decide it.</summary>
    public string Prose => NoteContentPresentation.ProseOf(Spans);
}

/// <summary>Builds the editor document from saved spans.</summary>
internal static class NoteRichTextDocumentBuilder
{
    /// <summary>
    /// One Paragraph per saved line; prose becomes one Run per style run of
    /// <paramref name="formatting"/> (made by <paramref name="createRun"/>), never one per character.
    /// </summary>
    public static void Load(FlowDocument document, IReadOnlyList<InlineMathSpan> spans,
        Func<InlineFormulaSpan, InlineUIContainer> createFormula,
        TextFormatting? formatting = null, Func<string, CharacterStyle, Run>? createRun = null)
    {
        document.Blocks.Clear();
        foreach (var paragraph in CreateParagraphs(spans, createFormula, formatting, createRun)) document.Blocks.Add(paragraph);
    }

    /// <summary>The paragraphs <see cref="Load"/> puts in the document: the same content for the PDF export.</summary>
    public static List<Paragraph> CreateParagraphs(IReadOnlyList<InlineMathSpan> spans,
        Func<InlineFormulaSpan, InlineUIContainer> createFormula,
        TextFormatting? formatting = null, Func<string, CharacterStyle, Run>? createRun = null)
    {
        var paragraphs = new List<Paragraph>();
        var paragraph = new Paragraph();
        var styled = formatting is { Marks.Count: > 0 } && createRun is not null;
        var unit = 0;

        void AddText(string text, int start)
        {
            if (!styled)
            {
                paragraph.Inlines.Add(new Run(text));
                return;
            }

            foreach (var run in formatting!.Runs(start, start + text.Length))
                paragraph.Inlines.Add(createRun!(text.Substring(run.Start - start, run.Length), run.Style));
        }

        foreach (var span in spans)
        {
            if (span is InlineFormulaSpan formula)
            {
                paragraph.Inlines.Add(createFormula(formula));
                unit++;
                continue;
            }

            var text = ((InlineTextSpan)span).Text;
            var start = 0;
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] is not ('\n' or '\r')) continue;
                var breakLength = text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
                if (index > start) AddText(text[start..index], unit + start);
                paragraph.Tag = text.Substring(index, breakLength);
                paragraphs.Add(paragraph);
                paragraph = new Paragraph();
                index += breakLength - 1;
                start = index + 1;
            }

            if (start < text.Length) AddText(text[start..], unit + start);
            unit += text.Length;
        }

        paragraphs.Add(paragraph);
        return paragraphs;
    }

    /// <summary>Notes text written by a TextBox uses "\r\n"; a block using only "\n" keeps it.</summary>
    public static string LineBreakFor(string text) =>
        text.Contains('\n') && !text.Contains("\r\n", StringComparison.Ordinal) ? "\n" : "\r\n";
}
