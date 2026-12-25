using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.App.Views;

// The size of the draft's text. A touchpad pinch over the composer (or Ctrl + wheel, which Windows does not
// tell apart) changes the editor's font only: the buttons, the tabs and the title keep their size.
public partial class QuickChatFloatingComposerWindow
{
    internal const double MinimumTextSize = 10;
    internal const double MaximumTextSize = 32;

    private readonly PinchSteps _pinch = new();
    private double _defaultTextSize;      // the shared text box style's

    /// <summary>The modifier keys held now; replaceable in tests, which cannot press a key.</summary>
    internal Func<ModifierKeys> ModifierKeysProvider { get; set; } = () => Keyboard.Modifiers;

    /// <summary>The editor's font size, for the next time the composer is taken out.</summary>
    internal double TextSize => DraftTextBox.FontSize;

    private double TextLineHeight => DraftTextBox.FontFamily.LineSpacing * DraftTextBox.FontSize;

    private void Window_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // A wheel without Ctrl is ordinary two-finger scrolling: the editor's own.
        if (e.Handled || !_pinch.TryRead(e.Delta, ModifierKeysProvider(), out var steps)) return;
        e.Handled = true;
        if (steps != 0) SetTextSize(TextSize + steps);
    }

    private void ResetTextSizeMenuItem_OnClick(object sender, RoutedEventArgs e) => SetTextSize(_defaultTextSize);

    /// <summary>
    /// Changes the text size. The compact default and the minimum height are one line of the new size, and the
    /// window then grows or shrinks to the draft as after an edit: never below the size the user chose, which
    /// is not changed. While the window is being resized by hand the text keeps its size.
    /// </summary>
    internal void SetTextSize(double size)
    {
        size = Math.Clamp(size, MinimumTextSize, MaximumTextSize);
        if (Math.Abs(size - TextSize) < 0.01 || !_composer.IsExpanded || _gripDragging || _userSizing) return;

        var hadDefaultHeight = Math.Abs(_expandedSize.Height - _defaultHeight) < 0.5;
        ApplyTextSize(size);
        _defaultHeight = Math.Ceiling(_heightWithoutText + TextLineHeight);
        if (hadDefaultHeight) _expandedSize = new Size(_expandedSize.Width, _defaultHeight);

        _sizing++;
        try
        {
            MinHeight = _defaultHeight + _noteRoom;       // this can resize the window by itself: it is ours
        }
        finally
        {
            _sizing--;
        }

        _autoGrowSuspended = false;
        QueueAutoGrow();
    }

    private void ApplyTextSize(double size)
    {
        if (Math.Abs(size - _defaultTextSize) < 0.01) DraftTextBox.ClearValue(Control.FontSizeProperty);
        else DraftTextBox.FontSize = size;
    }
}
