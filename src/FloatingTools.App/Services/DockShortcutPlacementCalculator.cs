using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

public enum DockShortcutClick { Double, Triple }

public static class DockShortcutPlacementCalculator
{
    public static DockSide Destination(
        DockSide current,
        DockShortcutClick click,
        TopOpeningDirection preferredOpening)
    {
        var preferredSide = preferredOpening == TopOpeningDirection.Left
            ? DockSide.Right : DockSide.Left;
        if (click == DockShortcutClick.Double)
            return current == DockSide.Top ? preferredSide : DockSide.Top;
        return current switch
        {
            DockSide.Left => DockSide.Right,
            DockSide.Right => DockSide.Left,
            _ => preferredSide == DockSide.Left ? DockSide.Right : DockSide.Left
        };
    }

    public static DockShortcutPlacement Calculate(
        DockSide dockSide,
        TopOpeningDirection opening,
        MonitorWorkArea monitor,
        PanelSizePreset preset,
        double zoomPercentage)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var scale = double.IsFinite(monitor.DpiScale) && monitor.DpiScale > 0
            ? monitor.DpiScale : 1;
        var toolbarWidth = Math.Max(1, (int)Math.Round(
            (dockSide == DockSide.Top ? 48 : 80) * scale,
            MidpointRounding.AwayFromZero));
        var toolbarHeight = Math.Max(1, (int)Math.Round(
            (dockSide == DockSide.Top ? 80 : 48) * scale,
            MidpointRounding.AwayFromZero));
        var size = PanelVisibleSizeCalculator.Calculate(
            preset, zoomPercentage, monitor, dockSide, toolbarWidth, toolbarHeight);
        var work = monitor.WorkArea;
        var panelLeft = work.Left + (int)Math.Round(
            (work.Width - size.VisibleWidthPixels) / 2.0,
            MidpointRounding.AwayFromZero);
        var panelTop = work.Top + (int)Math.Round(
            (work.Height - size.VisibleHeightPixels) / 2.0,
            MidpointRounding.AwayFromZero);
        var requestedLeft = dockSide == DockSide.Top
            ? opening == TopOpeningDirection.Right
                ? panelLeft - toolbarWidth : panelLeft + size.VisibleWidthPixels
            : dockSide == DockSide.Left ? work.Left : work.Right - toolbarWidth;
        var requestedTop = dockSide == DockSide.Top
            ? work.Top : panelTop - toolbarHeight;
        var proposedBounds = new PixelRect(requestedLeft, requestedTop,
            requestedLeft + toolbarWidth, requestedTop + toolbarHeight);
        var fitted = PanelWindowPlacementCalculator.Calculate(
            proposedBounds, size.VisibleWidthPixels, monitor, dockSide,
            size.VisibleHeightPixels, opening);
        var bounds = new PixelRect(fitted.ToolbarPosition.X, fitted.ToolbarPosition.Y,
            fitted.ToolbarPosition.X + toolbarWidth,
            fitted.ToolbarPosition.Y + toolbarHeight);
        var placement = new WindowPlacement(monitor.MonitorId, dockSide,
            (bounds.Top - work.Top) / scale)
        {
            HorizontalOffset = dockSide == DockSide.Top
                ? (bounds.Left - work.Left) / scale : 0,
            TopOpeningDirection = opening
        };
        return new DockShortcutPlacement(placement, bounds, size,
            fitted.PanelPosition);
    }

    public static bool Matches(
        PixelRect currentBounds,
        DockSide dockSide,
        TopOpeningDirection opening,
        MonitorWorkArea monitor,
        PanelSizePreset preset,
        double zoomPercentage)
        => currentBounds == Calculate(dockSide, opening, monitor,
            preset, zoomPercentage).ToolbarBounds;
}

public sealed record DockShortcutPlacement(
    WindowPlacement Placement,
    PixelRect ToolbarBounds,
    PanelVisibleSize VisibleSize,
    PixelPoint PanelPosition);
