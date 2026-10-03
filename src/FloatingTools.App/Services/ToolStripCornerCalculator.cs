using System.Windows;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

internal sealed record ToolStripCorners(
    CornerRadius Main,
    CornerRadius Chevron,
    IReadOnlyList<CornerRadius> Tools);

internal static class ToolStripCornerCalculator
{
    /// <param name="chevronPresent">Whether the chevron surface is visible, so it counts as a neighbour.</param>
    /// <param name="panelEdge">The toolbar edge a visible panel is attached to, if any.</param>
    internal static ToolStripCorners Calculate(
        DockSide dock,
        ToolStripLayout layout,
        double radius,
        bool chevronPresent,
        BlockEdge? panelEdge)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var block = new Rect(0, 0, layout.Width, layout.Height);
        var workArea = DockChromeFrame.WorkArea(dock, block.Size);
        var main = ToRect(layout.MainCell);
        var chevron = ToRect(layout.ChevronCell);
        var tools = layout.ToolCells.Select(tool => ToRect(tool.Cell)).ToArray();
        Rect? panel = panelEdge is { } edge ? DockChromeFrame.Beyond(edge, block) : null;

        CornerRadius For(Rect cell)
        {
            var neighbours = new List<Rect>();
            if (cell != main) neighbours.Add(main);
            if (chevronPresent && cell != chevron) neighbours.Add(chevron);
            neighbours.AddRange(tools.Where(tool => tool != cell));
            if (panel is { } plane) neighbours.Add(plane);
            return ConnectedCornerResolver.Resolve(cell, neighbours, workArea, radius);
        }

        return new ToolStripCorners(
            For(main),
            For(chevron),
            tools.Select(For).ToArray());
    }

    private static Rect ToRect(ToolStripCell cell) => new(cell.X, cell.Y, cell.Width, cell.Height);
}
