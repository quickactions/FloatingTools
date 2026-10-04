using System.Runtime.InteropServices;

namespace FloatingTools.App.Platform.Windows;

/// <summary>
/// Windows keeps showing a layered window's last presented surface through Hide,
/// SetWindowPos and Show until the application presents a new one. For a WPF window
/// with AllowsTransparency that surface is whatever WPF rendered before it was hidden.
/// </summary>
internal static class LayeredWindowSurface
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;

    /// <summary>
    /// Makes the window's last presented surface fully transparent without replacing it.
    /// WPF's next present supplies its own surface and constant alpha, which ends the effect.
    /// Returns false when the window is not a layered window.
    /// </summary>
    internal static bool HideLastPresentedFrame(IntPtr window)
    {
        if (window == IntPtr.Zero || (GetWindowLong(window, GwlExStyle) & WsExLayered) == 0)
        {
            return false;
        }

        var blend = new BlendFunction
        {
            BlendOp = AcSrcOver,
            SourceConstantAlpha = 0,
            AlphaFormat = AcSrcAlpha
        };
        return UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, 0, ref blend, UlwAlpha);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr window,
        IntPtr destinationDeviceContext,
        IntPtr destinationPoint,
        IntPtr size,
        IntPtr sourceDeviceContext,
        IntPtr sourcePoint,
        int colorKey,
        ref BlendFunction blend,
        int flags);
}
