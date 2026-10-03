using System.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.App.Views;

public readonly record struct PanelChromeCornerRadii(
    CornerRadius Panel,
    CornerRadius Header,
    CornerRadius ActiveContent);

public static class PanelChromeCornerRadiusCalculator
{
    /// <param name="radius">The design-system outer radius (FloatingToolsRadiusOuter).</param>
    /// <param name="panelSize">The visible panel size, in the same units as the toolbar cells.</param>
    public static PanelChromeCornerRadii Calculate(
        DockSide dockSide,
        TopOpeningDirection opening,
        double radius,
        ToolSize panelSize)
    {
        ArgumentNullException.ThrowIfNull(panelSize);
        var collapsed = ToolStripLayoutCalculator.Calculate(dockSide, opening, false, 4);
        var toolbar = new Rect(0, 0, collapsed.Width, collapsed.Height);
        var workArea = DockChromeFrame.WorkArea(dockSide, toolbar.Size);
        var panel = DockChromeFrame.PanelRect(
            dockSide, opening, toolbar, new Size(panelSize.Width, panelSize.Height));
        var headerHeight = Math.Min(PanelZoomCalculator.ActiveToolHeaderHeight, panel.Height);
        var header = new Rect(panel.X, panel.Y, panel.Width, headerHeight);
        var content = new Rect(panel.X, panel.Y + headerHeight, panel.Width, panel.Height - headerHeight);

        CornerRadius Resolve(Rect cell, params Rect[] siblings) =>
            ConnectedCornerResolver.Resolve(cell, [toolbar, .. siblings], workArea, radius);

        return new PanelChromeCornerRadii(
            Resolve(panel),
            Resolve(header, content),
            Resolve(content, header));
    }
}
