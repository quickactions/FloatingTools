using System.Windows;
using System.Windows.Controls;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>What a formatting toolbar button shows: off, on, or on for part of the selection.</summary>
public enum FormattingButtonState { Off, On, Mixed }

/// <summary>
/// A formatting toolbar button. Its <see cref="State"/> is set from the selection's formatting
/// (a click never flips it by itself: the toolbar reads the result back from the editor).
/// </summary>
public sealed class NoteFormattingToolbarButton : Button
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(FormattingButtonState), typeof(NoteFormattingToolbarButton),
        new FrameworkPropertyMetadata(FormattingButtonState.Off));

    public FormattingButtonState State
    {
        get => (FormattingButtonState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }
}
