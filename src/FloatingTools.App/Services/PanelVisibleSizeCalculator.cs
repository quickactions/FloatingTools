using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

/// <summary>The active panel dimensions used by both placement and shortcut prediction.</summary>
public static class PanelVisibleSizeCalculator
{
    public static PanelVisibleSize Calculate(
        PanelSizePreset preset,
        double zoomPercentage,
        MonitorWorkArea monitor,
        DockSide dockSide,
        int toolbarWidthPixels,
        int toolbarHeightPixels)
    {
        var scale = double.IsFinite(monitor.DpiScale) && monitor.DpiScale > 0
            ? monitor.DpiScale : 1;
        var maximumWidthPixels = Math.Max(1,
            monitor.WorkArea.Width - (dockSide == DockSide.Top ? toolbarWidthPixels : 0));
        var maximumHeightPixels = Math.Max(1,
            monitor.WorkArea.Height - (dockSide == DockSide.Top ? 0 : toolbarHeightPixels));
        var availableWidthDip = maximumWidthPixels / scale;
        var availableHeightDip = maximumHeightPixels / scale;
        var fixedHostLayout = PanelZoomCalculator.CalculateFixedHostLayout(
            preset, zoomPercentage, availableWidthDip, availableHeightDip, dockSide);

        return new PanelVisibleSize(
            fixedHostLayout,
            availableWidthDip,
            availableHeightDip,
            maximumWidthPixels,
            maximumHeightPixels,
            Math.Min(maximumWidthPixels, PanelZoomCalculator.ToPhysicalPixels(
                fixedHostLayout.VisibleLayout.WindowSize.Width, scale)),
            Math.Min(maximumHeightPixels, PanelZoomCalculator.ToPhysicalPixels(
                fixedHostLayout.VisibleLayout.WindowSize.Height, scale)),
            Math.Min(maximumWidthPixels, PanelZoomCalculator.ToPhysicalPixels(
                fixedHostLayout.HostLayout.WindowSize.Width, scale)),
            Math.Min(maximumHeightPixels, PanelZoomCalculator.ToPhysicalPixels(
                fixedHostLayout.HostLayout.WindowSize.Height, scale)));
    }
}

public sealed record PanelVisibleSize(
    PanelFixedHostZoomLayout FixedHostLayout,
    double AvailableWidthDip,
    double AvailableHeightDip,
    int MaximumWidthPixels,
    int MaximumHeightPixels,
    int VisibleWidthPixels,
    int VisibleHeightPixels,
    int HostWidthPixels,
    int HostHeightPixels);
