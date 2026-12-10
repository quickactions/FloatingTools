using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

internal enum ToolStripChevronDirection { Down, Up, Left, Right }

internal readonly record struct ToolStripCell(double X, double Y, double Width, double Height);

internal readonly record struct ToolStripToolCell(ToolId Tool, ToolStripCell Cell);

internal sealed record ToolStripLayout(
    double Width,
    double Height,
    ToolStripCell MainCell,
    ToolStripCell ChevronCell,
    IReadOnlyList<ToolStripToolCell> ToolCells,
    ToolStripChevronDirection ChevronDirection);

/// <summary>Cell positions only; corner shapes come from <see cref="ToolStripCornerCalculator"/>.</summary>
internal static class ToolStripLayoutCalculator
{
    internal const double TileSize = 48;
    internal const double ChevronSize = 32;

    /// <summary>
    /// True when the strip lists the tools from right to left on screen: docked at the top and opening
    /// leftward (the Hebrew default). Left and right docks list them top to bottom, in the same
    /// left-to-right reading as an English top strip. The panel's header arrows follow this.
    /// </summary>
    internal static bool ToolsRunRightToLeft(DockSide dockSide, TopOpeningDirection opening) =>
        dockSide == DockSide.Top && opening == TopOpeningDirection.Left;

    internal static ToolStripLayout Calculate(
        DockSide dockSide,
        TopOpeningDirection opening,
        bool expanded,
        int toolCount,
        IReadOnlyList<ToolId>? order = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(toolCount);
        // The strip shows the tools in the user's order (Settings), first next to the main tile.
        var tools = (order ?? Navigation.ToolOrder.Default).Take(toolCount).ToArray();
        var extension = expanded ? toolCount * TileSize : 0;

        if (dockSide == DockSide.Top)
        {
            var leftward = opening == TopOpeningDirection.Left;
            var mainX = leftward ? extension : 0;
            var cells = expanded
                ? tools.Select((tool, index) => new ToolStripToolCell(tool,
                    new ToolStripCell(leftward
                            ? extension - TileSize - index * TileSize
                            : TileSize + index * TileSize,
                        0, TileSize, TileSize))).ToArray()
                : [];
            return new ToolStripLayout(TileSize + extension, TileSize + ChevronSize,
                new ToolStripCell(mainX, 0, TileSize, TileSize),
                new ToolStripCell(mainX, TileSize, TileSize, ChevronSize),
                cells,
                expanded ? leftward ? ToolStripChevronDirection.Right : ToolStripChevronDirection.Left
                    : leftward ? ToolStripChevronDirection.Left : ToolStripChevronDirection.Right);
        }

        var rightDock = dockSide == DockSide.Right;
        var x = rightDock ? ChevronSize : 0;
        var toolCells = expanded
            ? tools.Select((tool, index) => new ToolStripToolCell(tool,
                new ToolStripCell(x, TileSize + index * TileSize,
                    TileSize, TileSize))).ToArray()
            : [];
        return new ToolStripLayout(TileSize + ChevronSize, TileSize + extension,
            new ToolStripCell(x, 0, TileSize, TileSize),
            new ToolStripCell(rightDock ? 0 : TileSize, 0, ChevronSize, TileSize),
            toolCells,
            expanded ? ToolStripChevronDirection.Up : ToolStripChevronDirection.Down);
    }
}
