using System.Windows;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// N7: the Notes defaults in the editor. The editor's FontFamily and FontSize are the default
/// font and size of text without explicit formatting (the Notes view binds them to
/// <see cref="NotesTextDefaults.Shared"/>), so a changed default re-renders only that text:
/// explicit marks keep their own values. <see cref="DefaultParagraphAlignment"/> aligns the
/// paragraphs that have no alignment of their own (Auto keeps the direction policy).
///
/// Formulas are drawn at <see cref="FormulaBaseFontSize"/>: the Notes view binds it to the
/// Notes default size, so formulas follow the default text size (redrawn in place when it
/// changes) but never an explicit size mark on the prose around them (N5), nor a font. An
/// editor without it set draws formulas at its own font size (F2).
/// </summary>
public sealed partial class NoteRichTextEditor
{
    public static readonly DependencyProperty DefaultParagraphAlignmentProperty = DependencyProperty.Register(
        nameof(DefaultParagraphAlignment), typeof(NoteParagraphAlignment), typeof(NoteRichTextEditor),
        new FrameworkPropertyMetadata(NoteParagraphAlignment.Auto, (editor, _) => ((NoteRichTextEditor)editor).UpdateDirection()));

    public static readonly DependencyProperty FormulaBaseFontSizeProperty = DependencyProperty.Register(
        nameof(FormulaBaseFontSize), typeof(double), typeof(NoteRichTextEditor),
        new FrameworkPropertyMetadata(double.NaN, (editor, _) => ((NoteRichTextEditor)editor).RescaleFormulas()));

    /// <summary>The alignment of paragraphs without one of their own; Auto follows their direction.</summary>
    public NoteParagraphAlignment DefaultParagraphAlignment
    {
        get => (NoteParagraphAlignment)GetValue(DefaultParagraphAlignmentProperty);
        set => SetValue(DefaultParagraphAlignmentProperty, value);
    }

    /// <summary>The font size formulas are drawn at; unset (NaN), the editor's own font size.</summary>
    public double FormulaBaseFontSize
    {
        get => (double)GetValue(FormulaBaseFontSizeProperty);
        set => SetValue(FormulaBaseFontSizeProperty, value);
    }

    /// <summary>The size formulas are drawn at now.</summary>
    internal double FormulaFontSize => double.IsNaN(FormulaBaseFontSize) || FormulaBaseFontSize <= 0 ? FontSize : FormulaBaseFontSize;

    // Formulas are drawn at a scale of their base size: redrawn in place.
    private void RescaleFormulas()
    {
        var size = FormulaFontSize;
        foreach (var formula in FormulaElements) formula.Rescale(size);
    }
}
