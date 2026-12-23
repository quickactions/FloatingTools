using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FloatingTools.App.Models;

namespace FloatingTools.App.Views;

/// <summary>Where the launcher cube is and how it is docked, in device-independent units, for a first open.</summary>
public sealed record FloatingComposerLauncher(Rect Cube, Rect WorkArea, DockSide Side);

/// <summary>Where the floating composer may be: a window inside the usable area of one screen.</summary>
internal static class FloatingComposerPlacement
{
    /// <summary>
    /// <paramref name="bounds"/> moved and, when it is larger than the area, shrunk so that it lies
    /// inside <paramref name="area"/>; never smaller than <paramref name="minimum"/> unless the area is.
    /// </summary>
    public static Rect Clamp(Rect bounds, Rect area, Size minimum)
    {
        var width = Math.Clamp(bounds.Width, Math.Min(minimum.Width, area.Width), area.Width);
        var height = Math.Clamp(bounds.Height, Math.Min(minimum.Height, area.Height), area.Height);
        var left = Math.Clamp(bounds.Left, area.Left, area.Right - width);
        var top = Math.Clamp(bounds.Top, area.Top, area.Bottom - height);
        return new Rect(left, top, width, height);
    }

    private const double Gap = 8;
    private const double Margin = 8;

    /// <summary>Room the composer needs below the cube at the top dock, so it can grow without covering the cube.</summary>
    private const double TopRoom = 300;

    /// <summary>
    /// The first open of a session: below the cube for the top dock, beside it toward the middle of the screen
    /// for the side docks. If it cannot sit there comfortably, it is centered in the monitor's usable area.
    /// </summary>
    public static Rect FirstOpen(Size size, Rect cube, Rect area, DockSide side)
    {
        var usable = new Rect(area.Left + Margin, area.Top + Margin, Math.Max(0, area.Width - 2 * Margin), Math.Max(0, area.Height - 2 * Margin));
        if (size.Width > usable.Width || size.Height > usable.Height) return Centered(size, area);

        double left, top;
        switch (side)
        {
            case DockSide.Top:
                left = Math.Clamp(cube.Left + cube.Width / 2 - size.Width / 2, usable.Left, usable.Right - size.Width);
                top = cube.Bottom + Gap;
                if (top + Math.Max(size.Height, TopRoom) > usable.Bottom) return Centered(size, area);
                break;
            case DockSide.Left:
                left = cube.Right + Gap;
                top = Math.Clamp(cube.Top, usable.Top, usable.Bottom - size.Height);
                if (left + size.Width > usable.Right) return Centered(size, area);
                break;
            default:
                left = cube.Left - Gap - size.Width;
                top = Math.Clamp(cube.Top, usable.Top, usable.Bottom - size.Height);
                if (left < usable.Left) return Centered(size, area);
                break;
        }

        return new Rect(left, top, size.Width, size.Height);
    }

    public static Rect Centered(Size size, Rect area) => new(
        area.Left + Math.Max(0, (area.Width - size.Width) / 2),
        area.Top + Math.Max(0, (area.Height - size.Height) / 2),
        size.Width, size.Height);

    /// <summary>The work area (screen minus taskbar) of the screen the window is on, in device-independent units.</summary>
    public static Rect UsableArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero
            && PresentationSource.FromVisual(window) is { CompositionTarget: { } target })
        {
            var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var topLeft = target.TransformFromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
                var bottomRight = target.TransformFromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
                return new Rect(topLeft, bottomRight);
            }
        }

        return SystemParameters.WorkArea;
    }

    private const int MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }
}
