using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.Services;

/// <summary>
/// Resolves the word under a TextBox pointer using the same hit test as double-click lookup.
/// Which words count is the inherited <see cref="LookupScriptProperty"/>: English words (the
/// default, for someone whose language is Hebrew) or the words of the user's second language.
/// </summary>
public static class EnglishWordHitTest
{
    public static readonly DependencyProperty LookupScriptProperty =
        DependencyProperty.RegisterAttached(
            "LookupScript",
            typeof(WritingScript),
            typeof(EnglishWordHitTest),
            new FrameworkPropertyMetadata(WritingScript.Latin, FrameworkPropertyMetadataOptions.Inherits));

    public static WritingScript GetLookupScript(DependencyObject element) =>
        (WritingScript)element.GetValue(LookupScriptProperty);

    public static void SetLookupScript(DependencyObject element, WritingScript value) =>
        element.SetValue(LookupScriptProperty, value);

    public static bool TryResolve(TextBox textBox, Point point, out EnglishWordSelection selection)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        var index = textBox.GetCharacterIndexFromPoint(point, snapToText: false);
        return TryResolveIndex(textBox, index, out selection);
    }

    /// <summary>The lookup word containing character <paramref name="index"/> (the keyboard path).</summary>
    public static bool TryResolveIndex(TextBox textBox, int index, out EnglishWordSelection selection)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        var script = GetLookupScript(textBox);
        return script == WritingScript.Latin
            ? EnglishWordSelectionHelper.TryExtract(textBox.Text, index, out selection)
            : WordSelectionHelper.TryExtract(textBox.Text, index, script, out selection);
    }
}
