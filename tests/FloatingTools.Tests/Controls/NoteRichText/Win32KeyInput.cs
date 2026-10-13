using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// Key presses through the same path as the application's message loop: WM_KEYDOWN goes to
/// WPF first (KeyDown events), and only when WPF leaves it unhandled is it translated into
/// WM_CHAR (TextInput). Routed TextCompositions skip that step, so they cannot see a
/// handled KeyDown swallowing typed characters; this does. No real keyboard or foreground
/// window is needed.
/// </summary>
internal static class Win32KeyInput
{
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;

    public const int Backspace = 0x08;
    public const int Delete = 0x2E;
    public const int Left = 0x25;
    public const int Right = 0x27;
    public const int Home = 0x24;
    public const int End = 0x23;

    /// <summary>Presses and releases a virtual key (digits '0'-'9' type the same in every layout).</summary>
    public static void Press(Window window, int virtualKey)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var scan = MapVirtualKey((uint)virtualKey, 0);
        Send(handle, WmKeyDown, virtualKey, 1 | (scan << 16));
        Send(handle, WmKeyUp, virtualKey, 1 | (scan << 16) | (1u << 30) | (1u << 31));
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
    }

    public static void Type(Window window, string digits)
    {
        foreach (var digit in digits) Press(window, digit);
    }

    private static void Send(IntPtr handle, int message, int virtualKey, uint lParam)
    {
        var msg = new MSG { hwnd = handle, message = message, wParam = (IntPtr)virtualKey, lParam = (IntPtr)(int)lParam };
        // The dispatcher's own loop: WPF sees the message first; unhandled, it is translated.
        if (ComponentDispatcher.RaiseThreadMessage(ref msg)) return;
        TranslateMessage(ref msg);
        DispatchMessage(ref msg);
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Input, () => { });
    }

    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
}
