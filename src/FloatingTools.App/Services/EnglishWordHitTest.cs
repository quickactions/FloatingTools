using System.Windows;
using System.Windows.Controls;

namespace FloatingTools.App.Services;

/// <summary>Resolves the word under a TextBox pointer using the same hit test as double-click lookup.</summary>
public static class EnglishWordHitTest
{
    public static bool TryResolve(TextBox textBox, Point point, out EnglishWordSelection selection)
    {
        ArgumentNullException.ThrowIfNull(textBox);
        var index = textBox.GetCharacterIndexFromPoint(point, snapToText: false);
        return EnglishWordSelectionHelper.TryExtract(textBox.Text, index, out selection);
    }
}
