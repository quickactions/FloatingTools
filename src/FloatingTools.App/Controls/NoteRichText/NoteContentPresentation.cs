using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// N8B: how Notes text content is presented, as the one set of rules the rich text editor and
/// the PDF export both follow: a block's direction and alignment from its prose, a paragraph's
/// physical alignment as the FlowDocument's flow-relative one, the look of a character style
/// (bold, italic, size, family, link) and how an inline formula sits in a line.
///
/// Nothing here is editor chrome (caret, selection, insertion zones, padding, toolbar): only
/// what the content itself looks like.
/// </summary>
internal static class NoteContentPresentation
{
    /// <summary>The ink of Notes paper (NotesPaperInk in NotesPaper.xaml).</summary>
    public static readonly Color InkColor = Color.FromRgb(0x20, 0x21, 0x24);

    /// <summary>The inline link blue of Notes paper (NotesPaperLink in NotesPaper.xaml).</summary>
    public static readonly Color LinkColor = Color.FromRgb(0x05, 0x63, 0xC1);

    public static Brush InkBrush { get; } = CreateFrozenBrush(InkColor);

    public static Brush LinkBrush { get; } = CreateFrozenBrush(LinkColor);

    public static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>The block's prose, which decides its direction: formulas never do.</summary>
    public static string ProseOf(IReadOnlyList<InlineMathSpan> spans) =>
        string.Concat(spans.OfType<InlineTextSpan>().Select(span => span.Text));

    public static FlowDirection FlowDirectionOf(TextDirectionResolution resolution) =>
        resolution.Direction == TextDirection.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>
    /// The alignment of a block's paragraphs that have none of their own. Notes' alignment is
    /// physical (TextBox: Right is the right edge); a FlowDocument's is relative to its flow
    /// direction (Left is the side lines start on), so it is converted.
    /// </summary>
    public static TextAlignment BlockAlignment(TextDirectionResolution resolution)
    {
        var rightToLeft = resolution.Direction == TextDirection.RightToLeft;
        var physicalRight = resolution.Alignment == TextDirectionAlignment.Right;
        return physicalRight == rightToLeft ? TextAlignment.Left : TextAlignment.Right;
    }

    /// <summary>
    /// A paragraph's alignment (physical Left/Center/Right) as the FlowDocument's flow-relative
    /// value: its own, else the Notes default; null for Auto, which follows the block's policy.
    /// </summary>
    public static TextAlignment? ParagraphAlignment(NoteParagraphAlignment own, NoteParagraphAlignment fallback, bool rightToLeft) =>
        (own == NoteParagraphAlignment.Auto ? fallback : own) switch
        {
            NoteParagraphAlignment.Left => rightToLeft ? TextAlignment.Right : TextAlignment.Left,
            NoteParagraphAlignment.Right => rightToLeft ? TextAlignment.Left : TextAlignment.Right,
            NoteParagraphAlignment.Center => TextAlignment.Center,
            _ => null
        };

    /// <summary>A named family with <paramref name="fallback"/> behind it: a font that is not installed falls back.</summary>
    public static FontFamily FamilyWithFallback(string name, FontFamily fallback) => new($"{name}, {fallback.Source}");

    /// <summary>
    /// Makes the run look like <paramref name="style"/>, and only like it: every property the
    /// style does not set is cleared, so a run reused for other text carries nothing over.
    /// Links are link-colored and underlined.
    /// </summary>
    public static void ApplyCharacterStyle(Run run, CharacterStyle style, Func<string, FontFamily> familyFor, Brush linkBrush)
    {
        if (style.Bold) run.FontWeight = FontWeights.Bold;
        else run.ClearValue(TextElement.FontWeightProperty);
        if (style.Italic) run.FontStyle = FontStyles.Italic;
        else run.ClearValue(TextElement.FontStyleProperty);
        if (style.Points is { } points) run.FontSize = NoteFontSizes.ToDips(points);
        else run.ClearValue(TextElement.FontSizeProperty);
        if (style.Family is { } family) run.FontFamily = familyFor(family);
        else run.ClearValue(TextElement.FontFamilyProperty);
        if (style.Link is not null)
        {
            run.Foreground = linkBrush;
            run.TextDecorations = TextDecorations.Underline;
        }
        else
        {
            run.ClearValue(TextElement.ForegroundProperty);
            run.ClearValue(Inline.TextDecorationsProperty);
        }

        run.ClearValue(FrameworkElement.FlowDirectionProperty);
    }

    /// <summary>An inline formula in a line: its math baseline on the text baseline.</summary>
    public static InlineUIContainer WrapFormula(InlineFormulaElement element) =>
        new(element) { BaselineAlignment = BaselineAlignment.Baseline };
}
