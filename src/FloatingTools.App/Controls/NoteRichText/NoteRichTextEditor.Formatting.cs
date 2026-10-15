using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// N5: showing the block's formatting, and the formatting operations the Notes formatting
/// toolbar (N6, <see cref="NoteFormattingToolbar"/>) and the shortcuts call. The operations
/// change the formatting model of the current selection (<see cref="TextFormattingEdits"/>),
/// each as one undo step; the Runs are then made to show it. Formulas are covered by
/// character formatting with the text around them but are drawn unchanged; links are shown as
/// link-colored, underlined text (Ctrl+Click opens them, see NoteRichTextEditor.Toolbar).
/// </summary>
public sealed partial class NoteRichTextEditor
{
    private static readonly Brush DefaultLinkBrush = CreateFrozenBrush(Color.FromRgb(0x05, 0x63, 0xC1));
    private readonly Dictionary<string, FontFamily> _families = new(StringComparer.Ordinal);

    // Formatting toggled at the caret with nothing selected: what the next text typed there gets.
    private (int Position, CharacterStyle Style)? _pendingStyle;

    /// <summary>Paragraphs rebuilt to show formatting (tests: typing inside a run never rebuilds).</summary>
    internal int FormattingRebuilds { get; private set; }

    /// <summary>The block's formatting as this editor holds it (current content, canonical).</summary>
    internal TextFormatting Formatting => _formatting;

    /// <summary>
    /// False when nothing may change formatting here: a read-only note, or a block whose
    /// formatting was written by a newer build (kept exactly as it is).
    /// </summary>
    public bool CanFormat => !IsReadOnly && !(_block is { } block && TextBlockFormatting.HasOpaqueFormatting(block));

    // ------------------------------------------------------------------ operations (N6)

    /// <summary>
    /// Bold over the selection: off when every visible character is bold, on otherwise. With
    /// nothing selected, the next text typed at the caret is (or is not) bold.
    /// </summary>
    public bool ToggleBold() =>
        ChangeCharacters(TextFormattingEdits.ToggleBold, style => style with { Bold = !style.Bold });

    public bool ToggleItalic() =>
        ChangeCharacters(TextFormattingEdits.ToggleItalic, style => style with { Italic = !style.Italic });

    /// <summary>A font size in points (clamped to the safe range); null returns to the Notes size.</summary>
    public bool SetFontSize(double? points)
    {
        if (points is { } value && !NoteFontSizes.IsUsable(value)) return false;
        var size = points is { } chosen ? NoteFontSizes.Normalize(chosen) : (double?)null;
        return ChangeCharacters((formatting, units, start, end) => TextFormattingEdits.SetFontSize(formatting, units, start, end, size),
            style => style with { Points = size });
    }

    /// <summary>A font family by name; null returns to the Notes font. A missing font falls back to it.</summary>
    public bool SetFontFamily(string? family)
    {
        var name = family is null ? null : NoteFontFamilies.Normalize(family);
        if (family is not null && name is null) return false;
        return ChangeCharacters((formatting, units, start, end) => TextFormattingEdits.SetFontFamily(formatting, units, start, end, name),
            style => style with { Family = name });
    }

    /// <summary>Links the selected text to an http(s) URL, replacing links inside the selection.</summary>
    public bool SetLink(string url)
    {
        var normalized = NoteLinkPolicy.Normalize(url);
        if (normalized is null) return false;
        return ChangeCharacters((formatting, units, start, end) => TextFormattingEdits.SetLink(formatting, units, start, end, normalized), pending: null);
    }

    /// <summary>Removes links from the selection, or the whole link the caret is in.</summary>
    public bool RemoveLink() => ChangeFormatting(TextFormattingEdits.RemoveLink);

    /// <summary>Aligns every paragraph the selection touches (the caret's paragraph when nothing is selected).</summary>
    public bool SetParagraphAlignment(NoteParagraphAlignment alignment) =>
        ChangeFormatting((formatting, units, start, end) => TextFormattingEdits.SetAlignment(formatting, units, start, end, alignment));

    /// <summary>What the formatting toolbar shows for the selection (or for typing at the caret).</summary>
    public TextFormattingState GetFormattingState()
    {
        var (start, end) = SelectionUnits();
        var state = TextFormattingEdits.StateOf(_formatting, Units, start, end);
        if (start == end && _pendingStyle is { } pending && pending.Position == start)
            state = state with { Bold = pending.Style.Bold, Italic = pending.Style.Italic, Points = pending.Style.Points, Family = pending.Style.Family };
        return state with { CanFormat = CanFormat };
    }

    private bool ChangeCharacters(Func<TextFormatting, TextUnits, int, int, TextFormatting> change, Func<CharacterStyle, CharacterStyle>? pending)
    {
        if (!CanFormat) return false;
        var (start, end) = SelectionUnits();
        if (start != end) return ChangeFormatting(change);
        if (pending is null) return false;
        // Nothing selected: formatting for the text typed next at the caret (no document change, no undo step).
        var current = _pendingStyle is { } existing && existing.Position == start
            ? existing.Style
            : TextFormattingEdits.StyleForTypingAt(_formatting, Units, start).WithoutLink;
        _pendingStyle = (start, pending(current).WithoutLink);
        return true;
    }

    private bool ChangeFormatting(Func<TextFormatting, TextUnits, int, int, TextFormatting> change)
    {
        if (!CanFormat) return false;
        var (start, end) = SelectionUnits();
        var updated = change(_formatting, Units, start, end);
        if (SameFormatting(updated, _formatting)) return false;

        var before = new GroupedTextSelection(SelectionStart, SelectionLength);
        // One self-contained undo step, whether or not the document reports the restyling as a change.
        _history.CloseGroup();
        _history.PrepareEdit(GroupedTextEditKind.Paste);
        _formatting = updated;
        _pendingStyle = null;
        UpdateDirection(); // paragraph alignment
        RenderFormatting(start, end, holdPage: true);
        WriteBackContent();
        _history.RecordStep(before);
        return true;
    }

    private static bool SameFormatting(TextFormatting first, TextFormatting second) =>
        ReferenceEquals(first, second)
        || first.Marks.SequenceEqual(second.Marks) && first.Paragraphs.SequenceEqual(second.Paragraphs)
                                                  && ReferenceEquals(first.RootExtra, second.RootExtra);

    private void ForgetPendingStyleIfMoved()
    {
        if (_pendingStyle is not { } pending) return;
        if (!Selection.IsEmpty || Map.UnitOf(Selection.Start) != pending.Position) _pendingStyle = null;
    }

    // ------------------------------------------------------------------ showing formatting

    private Brush LinkBrush => TryFindResource("NotesPaperLink") as Brush ?? DefaultLinkBrush;

    private Run CreateStyledRun(string text, CharacterStyle style)
    {
        var run = new Run(text);
        ApplyStyle(run, style);
        return run;
    }

    private void ApplyStyle(Run run, CharacterStyle style)
    {
        if (style.Bold) run.FontWeight = FontWeights.Bold;
        else run.ClearValue(TextElement.FontWeightProperty);
        if (style.Italic) run.FontStyle = FontStyles.Italic;
        else run.ClearValue(TextElement.FontStyleProperty);
        if (style.Points is { } points) run.FontSize = NoteFontSizes.ToDips(points);
        else run.ClearValue(TextElement.FontSizeProperty);
        if (style.Family is { } family) run.FontFamily = FamilyFor(family);
        else run.ClearValue(TextElement.FontFamilyProperty);
        if (style.Link is not null)
        {
            run.Foreground = LinkBrush;
            run.TextDecorations = TextDecorations.Underline;
        }
        else
        {
            run.ClearValue(TextElement.ForegroundProperty);
            run.ClearValue(Inline.TextDecorationsProperty);
        }

        run.ClearValue(FrameworkElement.FlowDirectionProperty);
    }

    // What the run looks like (typed text takes whatever Run RichTextBox put it in), compared
    // with what the formatting says it should.
    private bool ShowsStyle(Run run, CharacterStyle style)
    {
        if (run.FontWeight != (style.Bold ? FontWeights.Bold : FontWeight)) return false;
        if (run.FontStyle != (style.Italic ? FontStyles.Italic : FontStyle)) return false;
        if (Math.Abs(run.FontSize - (style.Points is { } points ? NoteFontSizes.ToDips(points) : FontSize)) > 0.01) return false;
        var family = style.Family is { } name ? FamilyFor(name) : FontFamily;
        if (!string.Equals(run.FontFamily.Source, family.Source, StringComparison.Ordinal)) return false;
        var linked = style.Link is not null;
        return ReferenceEquals(run.Foreground, LinkBrush) == linked && run.TextDecorations is { Count: > 0 } == linked;
    }

    // A named family with the editor's own font behind it: a font that is not installed falls back.
    private FontFamily FamilyFor(string name)
    {
        var key = name + "\u001F" + FontFamily.Source;
        if (!_families.TryGetValue(key, out var family))
            _families[key] = family = new FontFamily($"{name}, {FontFamily.Source}");
        return family;
    }

    private static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Makes every paragraph show the formatting (after a font change or a composition).</summary>
    private void RenderAllFormatting(bool holdPage) => RenderFormatting(0, Units.Length, holdPage);

    /// <summary>
    /// Makes the paragraphs touching units [start, end] show exactly the formatting: a paragraph
    /// whose Runs already do is left alone (typing inside a run never rebuilds anything); one
    /// that does not gets its Runs rebuilt, keeping its formula elements and the selection.
    /// </summary>
    private void RenderFormatting(int start, int end, bool holdPage)
    {
        var units = Units;
        var paragraphs = Document.Blocks.OfType<Paragraph>().ToList();
        if (paragraphs.Count != units.ParagraphCount)
        {
            // Not one Paragraph per line (an element from outside): rebuild it all from the model.
            ReloadFromModel();
            return;
        }

        var first = units.ParagraphOf(Math.Clamp(start, 0, units.Length));
        var last = units.ParagraphOf(Math.Clamp(Math.Max(start, end), 0, units.Length));
        List<int>? stale = null;
        for (var index = first; index <= last; index++)
            if (!ShowsFormatting(paragraphs[index], units, index)) (stale ??= []).Add(index);
        if (stale is null) return;

        var (selectionStart, selectionLength) = (SelectionStart, SelectionLength);
        if (holdPage) HoldPageUntilLayout();
        var rebuilt = true;
        _applying++;
        try
        {
            BeginChange();
            try
            {
                foreach (var index in stale) rebuilt &= RebuildParagraph(paragraphs[index], units, index);
            }
            finally
            {
                EndChange();
            }
        }
        finally
        {
            _applying--;
        }

        _map = null;
        if (!rebuilt)
        {
            ReloadFromModel();
            return;
        }

        Select(selectionStart, selectionLength);
    }

    // The whole document again from the current content and formatting, keeping the selection.
    private void ReloadFromModel()
    {
        var (start, length) = (SelectionStart, SelectionLength);
        var content = _content;
        Load(InlineMathText.Parse(content.Text, content.Inputs, content.Escapes), _formatting);
        _content = content;
        Select(start, length);
    }

    private bool ShowsFormatting(Paragraph paragraph, TextUnits units, int index)
    {
        var (start, end) = units.ParagraphRange(index);
        var unit = start;
        foreach (var inline in paragraph.Inlines)
        {
            switch (inline)
            {
                case Run run:
                    var length = run.Text.Length;
                    if (length == 0) continue;
                    if (unit + length > end) return false;
                    var runs = _formatting.Runs(unit, unit + length);
                    if (runs.Count != 1 || !ShowsStyle(run, runs[0].Style)) return false;
                    unit += length;
                    break;
                case InlineUIContainer:
                    if (!units.IsFormula(unit)) return false;
                    unit++;
                    break;
                default:
                    return false;
            }
        }

        return unit == end;
    }

    // The paragraph's Runs again from the model; its formula containers are reused as they are.
    private bool RebuildParagraph(Paragraph paragraph, TextUnits units, int index)
    {
        var (start, end) = units.ParagraphRange(index);
        var containers = new Queue<InlineUIContainer>(Containers(paragraph.Inlines));
        var inlines = new List<Inline>();
        foreach (var run in _formatting.Runs(start, end))
        {
            var segment = run.Start;
            for (var unit = run.Start; unit < run.End; unit++)
            {
                if (!units.IsFormula(unit)) continue;
                if (unit > segment) inlines.Add(CreateStyledRun(units.Text[segment..unit], run.Style));
                if (containers.Count == 0) return false;
                inlines.Add(containers.Dequeue());
                segment = unit + 1;
            }

            if (run.End > segment) inlines.Add(CreateStyledRun(units.Text[segment..run.End], run.Style));
        }

        if (containers.Count != 0) return false;
        foreach (var container in inlines.OfType<InlineUIContainer>())
        {
            switch (container.Parent)
            {
                case Paragraph owner: owner.Inlines.Remove(container); break;
                case Span span: span.Inlines.Remove(container); break;
            }
        }

        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(inlines);
        FormattingRebuilds++;
        return true;

        static IEnumerable<InlineUIContainer> Containers(InlineCollection collection)
        {
            foreach (var inline in collection)
            {
                if (inline is InlineUIContainer container) yield return container;
                else if (inline is Span span)
                    foreach (var nested in Containers(span.Inlines)) yield return nested;
            }
        }
    }
}
