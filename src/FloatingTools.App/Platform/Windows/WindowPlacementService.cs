using System.ComponentModel;
using System.Runtime.InteropServices;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.App.Platform.Windows;

public sealed class WindowPlacementService
{
    private readonly AppSettings _settings;
    private readonly IApplicationLanguageResolver _applicationLanguageResolver;

    public WindowPlacementService(
        AppSettings? settings = null,
        IApplicationLanguageResolver? applicationLanguageResolver = null)
    {
        _settings = settings ?? new AppSettings();
        _applicationLanguageResolver = applicationLanguageResolver ?? new ApplicationLanguageResolver();
    }

    public TopOpeningDirection ResolveTopOpeningDirection() =>
        _applicationLanguageResolver.Resolve(_settings.ApplicationLanguage)
            == ApplicationDisplayLanguage.Hebrew
            ? TopOpeningDirection.Left : TopOpeningDirection.Right;

    internal WindowPlacement CalculateLanguageDefaultPlacement(
        PixelRect currentBounds,
        IReadOnlyList<MonitorWorkArea> monitors)
    {
        var monitor = WindowPlacementCalculator.SelectMonitor(currentBounds, monitors);
        var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1;
        var toolbarHeightPixels = (int)Math.Ceiling(48 * scale);
        var centeredOffset = Math.Max(0,
            (monitor.WorkArea.Height - toolbarHeightPixels) / 2.0 / scale);
        var opening = ResolveTopOpeningDirection();
        var side = opening == TopOpeningDirection.Left
            ? DockSide.Right : DockSide.Left;
        return new WindowPlacement(monitor.MonitorId, side, centeredOffset)
        {
            TopOpeningDirection = opening
        };
    }

    internal WindowPlacement GetLanguageDefaultPlacement(IntPtr windowHandle) =>
        CalculateLanguageDefaultPlacement(GetWindowBounds(windowHandle), GetMonitors());

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    public PixelPoint GetCursorPosition()
    {
        if (!GetCursorPos(out var point))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return new PixelPoint(point.X, point.Y);
    }

    public PixelRect GetWindowBounds(IntPtr windowHandle)
    {
        if (!GetWindowRect(windowHandle, out var rectangle))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return rectangle.ToPixelRect();
    }

    public void MoveWindow(IntPtr windowHandle, int left, int top)
    {
        if (!SetWindowPos(
                windowHandle,
                IntPtr.Zero,
                left,
                top,
                0,
                0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public static bool RequiresConnectedPlacement(
        PixelRect toolbarBounds,
        PixelPoint toolbarPosition,
        PixelRect panelHostBounds,
        PixelPoint panelHostPosition,
        int panelHostWidth,
        int panelHostHeight) =>
        toolbarBounds.Left != toolbarPosition.X
        || toolbarBounds.Top != toolbarPosition.Y
        || panelHostBounds.Left != panelHostPosition.X
        || panelHostBounds.Top != panelHostPosition.Y
        || panelHostBounds.Width != panelHostWidth
        || panelHostBounds.Height != panelHostHeight;

    /// <summary>Moves and resizes a window in one native operation.</summary>
    public void PlaceWindow(IntPtr windowHandle, PixelRect bounds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bounds.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bounds.Height);
        if (!SetWindowPos(
                windowHandle,
                IntPtr.Zero,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                SwpNoZOrder | SwpNoActivate))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public void PlaceConnectedWindows(
        IntPtr toolbarHandle,
        PixelPoint toolbarPosition,
        IntPtr panelHandle,
        PixelPoint panelPosition,
        int panelWidth,
        int panelHeight) =>
        PlaceConnectedWindows(toolbarHandle, toolbarPosition, null, panelHandle,
            panelPosition, panelWidth, panelHeight);

    /// <summary>
    /// Applies the final toolbar bounds, including its size, and the panel bounds in one
    /// deferred native transaction.
    /// </summary>
    public void PlaceConnectedWindows(
        IntPtr toolbarHandle,
        PixelRect toolbarBounds,
        IntPtr panelHandle,
        PixelPoint panelPosition,
        int panelWidth,
        int panelHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(toolbarBounds.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(toolbarBounds.Height);
        PlaceConnectedWindows(toolbarHandle, new PixelPoint(toolbarBounds.Left, toolbarBounds.Top),
            (toolbarBounds.Width, toolbarBounds.Height), panelHandle, panelPosition,
            panelWidth, panelHeight);
    }

    private void PlaceConnectedWindows(
        IntPtr toolbarHandle,
        PixelPoint toolbarPosition,
        (int Width, int Height)? toolbarSize,
        IntPtr panelHandle,
        PixelPoint panelPosition,
        int panelWidth,
        int panelHeight)
    {
        if (toolbarHandle == IntPtr.Zero)
        {
            throw new ArgumentException("A toolbar window handle is required.", nameof(toolbarHandle));
        }

        if (panelHandle == IntPtr.Zero)
        {
            throw new ArgumentException("A panel window handle is required.", nameof(panelHandle));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(panelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(panelHeight);

        var deferred = BeginDeferWindowPos(2);
        if (deferred == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        deferred = DeferWindowPos(
            deferred,
            toolbarHandle,
            IntPtr.Zero,
            toolbarPosition.X,
            toolbarPosition.Y,
            toolbarSize?.Width ?? 0,
            toolbarSize?.Height ?? 0,
            (toolbarSize is null ? SwpNoSize : 0) | SwpNoZOrder | SwpNoActivate);
        if (deferred == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        deferred = DeferWindowPos(
            deferred,
            panelHandle,
            IntPtr.Zero,
            panelPosition.X,
            panelPosition.Y,
            panelWidth,
            panelHeight,
            SwpNoZOrder | SwpNoActivate);
        if (deferred == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (!EndDeferWindowPos(deferred))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public WindowPlacement Restore(IntPtr windowHandle, WindowPlacement? requestedPlacement)
    {
        var bounds = GetWindowBounds(windowHandle);
        var resolved = ResolvePlacement(
            requestedPlacement,
            GetMonitors(),
            bounds.Width,
            bounds.Height);

        MoveWindow(windowHandle, resolved.Left, resolved.Top);
        return resolved.Placement;
    }

    /// <summary>
    /// Resolves where <see cref="Restore"/> would put a window of the given size,
    /// without moving it.
    /// </summary>
    internal ResolvedWindowPlacement ResolvePlacement(
        WindowPlacement? requestedPlacement,
        IReadOnlyList<MonitorWorkArea> monitors,
        int windowWidthPixels,
        int windowHeightPixels)
    {
        var opening = ResolveTopOpeningDirection();
        var normalizedRequest = requestedPlacement is null ? null
            : requestedPlacement with { TopOpeningDirection = opening };
        var resolved = WindowPlacementCalculator.Resolve(
            normalizedRequest,
            monitors,
            windowWidthPixels,
            windowHeightPixels);
        return resolved with
        {
            Placement = resolved.Placement with { TopOpeningDirection = opening }
        };
    }

    public WindowPlacement GetNearestDockPlacement(IntPtr windowHandle)
    {
        var bounds = GetWindowBounds(windowHandle);
        return CalculateNearestDockPlacement(bounds, GetMonitors());
    }

    public WindowPlacement DockToNearestSide(IntPtr windowHandle)
    {
        var bounds = GetWindowBounds(windowHandle);
        var monitors = GetMonitors();
        var requestedPlacement = CalculateNearestDockPlacement(bounds, monitors);
        var resolved = WindowPlacementCalculator.Resolve(
            requestedPlacement,
            monitors,
            bounds.Width,
            bounds.Height);

        MoveWindow(windowHandle, resolved.Left, resolved.Top);
        return resolved.Placement with
        {
            TopOpeningDirection = ResolveTopOpeningDirection()
        };
    }

    internal WindowPlacement CalculateNearestDockPlacement(
        PixelRect bounds,
        IReadOnlyList<MonitorWorkArea> monitors)
    {
        var monitor = WindowPlacementCalculator.SelectMonitor(bounds, monitors);
        var side = WindowPlacementCalculator.ChooseNearestDockSide(
            bounds,
            monitor.WorkArea);
        var scale = monitor.DpiScale > 0 ? monitor.DpiScale : 1;
        var requestedOffset = (bounds.Top - monitor.WorkArea.Top) / scale;
        return new WindowPlacement(monitor.MonitorId, side, requestedOffset)
        {
            HorizontalOffset = (bounds.Left - monitor.WorkArea.Left) / scale,
            TopOpeningDirection = ResolveTopOpeningDirection()
        };
    }

    public IReadOnlyList<MonitorWorkArea> GetMonitors()
    {
        var monitors = new List<MonitorWorkArea>();

        MonitorEnumProcedure callback = (
            monitorHandle,
            _,
            _,
            _) =>
        {
            var monitorInfo = MonitorInfoEx.Create();

            if (GetMonitorInfo(monitorHandle, ref monitorInfo))
            {
                var dpiScale = GetMonitorDpiScale(monitorHandle);
                monitors.Add(new MonitorWorkArea(
                    monitorInfo.DeviceName,
                    monitorInfo.Monitor.ToPixelRect(),
                    monitorInfo.WorkArea.ToPixelRect(),
                    dpiScale,
                    (monitorInfo.Flags & 1) != 0));
            }

            return true;
        };

        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if (monitors.Count == 0)
        {
            throw new InvalidOperationException("Windows did not report an available monitor.");
        }

        return monitors;
    }

    private static double GetMonitorDpiScale(IntPtr monitorHandle)
    {
        try
        {
            var result = GetDpiForMonitor(
                monitorHandle,
                MonitorDpiType.Effective,
                out var dpiX,
                out _);

            return result == 0 && dpiX > 0
                ? dpiX / 96.0
                : 1;
        }
        catch (EntryPointNotFoundException)
        {
            return 1;
        }
        catch (DllNotFoundException)
        {
            return 1;
        }
    }

    private delegate bool MonitorEnumProcedure(
        IntPtr monitorHandle,
        IntPtr deviceContext,
        IntPtr monitorRectangle,
        IntPtr data);

    private enum MonitorDpiType
    {
        Effective = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly PixelRect ToPixelRect() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRectangle Monitor;
        public NativeRectangle WorkArea;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        public static MonitorInfoEx Create() => new()
        {
            Size = Marshal.SizeOf<MonitorInfoEx>(),
            DeviceName = string.Empty
        };
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr windowHandle, out NativeRectangle rectangle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr BeginDeferWindowPos(int windowCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DeferWindowPos(
        IntPtr deferredPositionInfo,
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndDeferWindowPos(IntPtr deferredPositionInfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        IntPtr deviceContext,
        IntPtr clipRectangle,
        MonitorEnumProcedure callback,
        IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(
        IntPtr monitorHandle,
        ref MonitorInfoEx monitorInfo);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(
        IntPtr monitorHandle,
        MonitorDpiType dpiType,
        out uint dpiX,
        out uint dpiY);
}
