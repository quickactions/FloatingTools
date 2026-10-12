using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls;

public sealed class NoteDirectionalTextBox : TextBox, INoteTextEditor
{
    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);

        var resolution = TextDirectionResolver.Resolve(Text);
        // Notes historically presents neutral input (numbers, punctuation, and
        // empty text) as LTR/left. Keep that visual fallback at the consumer.
        SetCurrentValue(
            FlowDirectionProperty,
            resolution.Direction == TextDirection.RightToLeft
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight);
        SetCurrentValue(
            TextAlignmentProperty,
            resolution.Alignment == TextDirectionAlignment.Right
                ? TextAlignment.Right
                : TextAlignment.Left);
    }

    int INoteTextEditor.GetLineStartIndex(int charIndex)
    {
        var line = GetLineIndexFromCharacterIndex(charIndex);
        return line >= 0 ? GetCharacterIndexFromLineIndex(line) : charIndex;
    }

    void INoteTextEditor.CloseHistoryGroup() => GroupedTextHistory.CloseGroup(this);

    void INoteTextEditor.ResetHistory() => GroupedTextHistory.Reset(this);
}
