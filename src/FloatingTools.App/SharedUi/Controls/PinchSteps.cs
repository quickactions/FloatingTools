using System.Windows.Input;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>
/// Reads a touchpad pinch from mouse-wheel messages. Windows delivers a pinch as Ctrl + wheel (±120 a
/// step, with nothing to tell it from the real keys); a precision wheel's smaller steps add up to one.
/// A wheel with no modifier, or with more than Ctrl, is not a pinch and is left to scroll.
/// </summary>
internal sealed class PinchSteps
{
    private int _remainder;

    /// <summary>
    /// False when this wheel is not a pinch. Otherwise the event belongs to the gesture and
    /// <paramref name="steps"/> is how many whole steps to zoom: positive in, negative out, 0 for not yet.
    /// </summary>
    public bool TryRead(int delta, ModifierKeys modifiers, out int steps)
    {
        steps = 0;
        if (modifiers != ModifierKeys.Control)
        {
            Reset();
            return false;
        }

        if (Math.Sign(delta) != Math.Sign(_remainder)) _remainder = 0;
        _remainder += delta;
        steps = _remainder / Mouse.MouseWheelDeltaForOneLine;
        _remainder %= Mouse.MouseWheelDeltaForOneLine;
        return true;
    }

    public void Reset() => _remainder = 0;
}
