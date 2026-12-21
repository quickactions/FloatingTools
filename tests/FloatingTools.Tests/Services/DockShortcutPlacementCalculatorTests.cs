using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class DockShortcutPlacementCalculatorTests
{
    [Theory]
    [InlineData(DockSide.Left, DockShortcutClick.Double, TopOpeningDirection.Left, DockSide.Top)]
    [InlineData(DockSide.Right, DockShortcutClick.Double, TopOpeningDirection.Right, DockSide.Top)]
    [InlineData(DockSide.Top, DockShortcutClick.Double, TopOpeningDirection.Left, DockSide.Right)]
    [InlineData(DockSide.Top, DockShortcutClick.Double, TopOpeningDirection.Right, DockSide.Left)]
    [InlineData(DockSide.Left, DockShortcutClick.Triple, TopOpeningDirection.Right, DockSide.Right)]
    [InlineData(DockSide.Right, DockShortcutClick.Triple, TopOpeningDirection.Left, DockSide.Left)]
    [InlineData(DockSide.Top, DockShortcutClick.Triple, TopOpeningDirection.Left, DockSide.Left)]
    [InlineData(DockSide.Top, DockShortcutClick.Triple, TopOpeningDirection.Right, DockSide.Right)]
    public void ShortcutDestination_FollowsClickAndPreferredSide(
        DockSide current, DockShortcutClick click,
        TopOpeningDirection opening, DockSide expected)
        => Assert.Equal(expected,
            DockShortcutPlacementCalculator.Destination(current, click, opening));

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.0, PanelSizePreset.Standard, 100)]
    [InlineData(0, 0, 1920, 1080, 1.25, PanelSizePreset.Large, 100)]
    [InlineData(0, 0, 1366, 768, 1.0, PanelSizePreset.Standard, 140)]
    [InlineData(-1920, -100, 1920, 1080, 1.5, PanelSizePreset.Standard, 80)]
    public void TopShortcut_CentersVisiblePanelAndKeepsCurrentAttachment(
        int left, int top, int width, int height, double scale,
        PanelSizePreset preset, double zoom)
    {
        var monitor = Monitor(left, top, width, height, scale);
        foreach (var opening in new[] { TopOpeningDirection.Left, TopOpeningDirection.Right })
        {
            var result = DockShortcutPlacementCalculator.Calculate(
                DockSide.Top, opening, monitor, preset, zoom);
            var panelCenter = result.PanelPosition.X + result.VisibleSize.VisibleWidthPixels / 2.0;
            var workCenter = left + width / 2.0;
            Assert.InRange(Math.Abs(panelCenter - workCenter), 0, 1);
            Assert.Equal(top, result.ToolbarBounds.Top);
            Assert.Equal(opening == TopOpeningDirection.Right
                    ? result.ToolbarBounds.Right : result.ToolbarBounds.Left,
                opening == TopOpeningDirection.Right
                    ? result.PanelPosition.X
                    : result.PanelPosition.X + result.VisibleSize.VisibleWidthPixels);
            Assert.True(DockShortcutPlacementCalculator.Matches(
                result.ToolbarBounds, DockSide.Top, opening, monitor, preset, zoom));
            var aligned = PanelWindowPlacementCalculator.Calculate(result.ToolbarBounds,
                result.VisibleSize.VisibleWidthPixels, monitor, DockSide.Top,
                result.VisibleSize.VisibleHeightPixels, opening);
            Assert.Equal(new PixelPoint(result.ToolbarBounds.Left, result.ToolbarBounds.Top),
                aligned.ToolbarPosition);
        }
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.0, PanelSizePreset.Standard, 100)]
    [InlineData(0, 0, 1920, 1080, 1.25, PanelSizePreset.Standard, 140)]
    [InlineData(0, 0, 1366, 768, 1.0, PanelSizePreset.Standard, 80)]
    [InlineData(-1920, -100, 1920, 1080, 1.5, PanelSizePreset.Standard, 80)]
    [InlineData(0, 0, 1920, 1080, 1.0, PanelSizePreset.Large, 100)]
    [InlineData(0, 0, 2560, 1440, 1.5, PanelSizePreset.Large, 100)]
    public void SideShortcut_CentersVisiblePanelAndKeepsCurrentAttachment(
        int left, int top, int width, int height, double scale,
        PanelSizePreset preset, double zoom)
    {
        var monitor = Monitor(left, top, width, height, scale);
        foreach (var side in new[] { DockSide.Left, DockSide.Right })
        {
            var result = DockShortcutPlacementCalculator.Calculate(
                side, TopOpeningDirection.Right, monitor, preset, zoom);
            var panelCenter = result.PanelPosition.Y + result.VisibleSize.VisibleHeightPixels / 2.0;
            var workCenter = top + height / 2.0;
            Assert.InRange(Math.Abs(panelCenter - workCenter), 0, 1);
            Assert.Equal(result.ToolbarBounds.Bottom, result.PanelPosition.Y);
            Assert.Equal(side == DockSide.Left ? left : left + width,
                side == DockSide.Left ? result.ToolbarBounds.Left : result.ToolbarBounds.Right);
            var aligned = PanelWindowPlacementCalculator.Calculate(result.ToolbarBounds,
                result.VisibleSize.VisibleWidthPixels, monitor, side,
                result.VisibleSize.VisibleHeightPixels);
            Assert.Equal(new PixelPoint(result.ToolbarBounds.Left, result.ToolbarBounds.Top),
                aligned.ToolbarPosition);
        }
    }

    [Theory]
    [InlineData(1920, 1080, 1.0)]
    [InlineData(1920, 1080, 1.5)]
    [InlineData(1366, 768, 1.25)]
    [InlineData(1280, 720, 1.5)]
    public void ShortcutDocks_KeepPanelAndToolbarInsideTheWorkArea(int width, int height, double scale)
    {
        var monitor = Monitor(0, 0, width, height, scale);
        foreach (var dock in new[] { DockSide.Top, DockSide.Left, DockSide.Right })
        foreach (var opening in new[] { TopOpeningDirection.Left, TopOpeningDirection.Right })
        foreach (var preset in new[] { PanelSizePreset.Standard, PanelSizePreset.Large })
        {
            var result = DockShortcutPlacementCalculator.Calculate(dock, opening, monitor, preset, 100);
            var work = monitor.WorkArea;
            Assert.InRange(result.PanelPosition.X, work.Left, work.Right - result.VisibleSize.VisibleWidthPixels);
            Assert.InRange(result.PanelPosition.Y, work.Top, work.Bottom - result.VisibleSize.VisibleHeightPixels);
            Assert.InRange(result.ToolbarBounds.Left, work.Left, work.Right - result.ToolbarBounds.Width);
            Assert.InRange(result.ToolbarBounds.Top, work.Top, work.Bottom - result.ToolbarBounds.Height);
        }
    }

    [Fact]
    public void PresetsUseDifferentToolbarCoordinatesForSameMonitor()
    {
        var monitor = Monitor(0, 0, 1920, 1080, 1);
        foreach (var dock in new[] { DockSide.Top, DockSide.Left, DockSide.Right })
        {
            var standard = DockShortcutPlacementCalculator.Calculate(
                dock, TopOpeningDirection.Right, monitor, PanelSizePreset.Standard, 100);
            var large = DockShortcutPlacementCalculator.Calculate(
                dock, TopOpeningDirection.Right, monitor, PanelSizePreset.Large, 100);
            Assert.NotEqual(standard.ToolbarBounds, large.ToolbarBounds);
        }
    }

    [Fact]
    public void SmallWorkAreaUsesExistingLegalClamp()
    {
        var monitor = Monitor(0, 0, 900, 500, 1.5);
        var side = DockShortcutPlacementCalculator.Calculate(
            DockSide.Left, TopOpeningDirection.Right, monitor, PanelSizePreset.Large, 100);
        Assert.Equal(monitor.WorkArea.Top, side.ToolbarBounds.Top);
        var top = DockShortcutPlacementCalculator.Calculate(
            DockSide.Top, TopOpeningDirection.Left, monitor, PanelSizePreset.Large, 100);
        Assert.InRange(top.ToolbarBounds.Left, monitor.WorkArea.Left,
            monitor.WorkArea.Right - top.ToolbarBounds.Width);
    }

    [Fact]
    public void VisibleSizeMatchesExistingZoomAndFitCalculation()
    {
        var monitor = Monitor(0, 0, 1366, 768, 1.25);
        const int toolbarWidth = 60;
        const int toolbarHeight = 100;
        var actual = PanelVisibleSizeCalculator.Calculate(
            PanelSizePreset.Standard, 140, monitor, DockSide.Top,
            toolbarWidth, toolbarHeight);
        var maxWidth = monitor.WorkArea.Width - toolbarWidth;
        var oldLayout = PanelZoomCalculator.CalculateFixedHostLayout(
            PanelSizePreset.Standard, 140,
            maxWidth / monitor.DpiScale,
            monitor.WorkArea.Height / monitor.DpiScale,
            DockSide.Top);

        Assert.Equal(oldLayout, actual.FixedHostLayout);
        Assert.Equal(Math.Min(maxWidth, PanelZoomCalculator.ToPhysicalPixels(
            oldLayout.VisibleLayout.WindowSize.Width, monitor.DpiScale)),
            actual.VisibleWidthPixels);
        Assert.Equal(Math.Min(monitor.WorkArea.Height, PanelZoomCalculator.ToPhysicalPixels(
            oldLayout.VisibleLayout.WindowSize.Height, monitor.DpiScale)),
            actual.VisibleHeightPixels);
    }

    private static MonitorWorkArea Monitor(int left, int top, int width, int height,
        double scale) => new("test",
        new PixelRect(left, top, left + width, top + height),
        new PixelRect(left, top, left + width, top + height), scale, true);
}
