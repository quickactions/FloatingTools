using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Makes synthetic typing mean the same whatever the person at this computer is doing: the keys
/// of a test are pressed without their Ctrl or Alt, and typed one after another however long
/// the machine takes between them.
/// </summary>
internal static class SyntheticTyping
{
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

    /// <summary>Releases Shift, Ctrl, Alt and Windows for this thread only; no other program sees it.</summary>
    public static void ReleaseModifiers()
    {
        var state = new byte[256];
        if (!GetKeyboardState(state)) return;
        foreach (var key in (int[])[0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5]) state[key] &= 0x01;
        SetKeyboardState(state);
    }

    /// <summary>
    /// Before each typed character or key: modifiers released, and the editor's undo history
    /// sees no pause (a second between two keys starts a new undo step).
    /// </summary>
    public static void Prepare(IInputElement? editor)
    {
        ReleaseModifiers();
        if (editor is NoteRichTextEditor rich) rich.History.Clock = static () => 0;
    }
}
