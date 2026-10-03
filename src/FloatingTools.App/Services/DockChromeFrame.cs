using System.Windows;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

internal enum BlockEdge { Left, Top, Right, Bottom }

/// <summary>
/// Places chrome rectangles for a dock. Orientation only decides where things sit;
/// <see cref="ConnectedCornerResolver"/> decides what that means for corners.
/// </summary>
internal static class DockChromeFrame
{
    private const double Far = 100_000;

    /// <summary>A work area whose only boundary near the block is the dock edge.</summary>
    internal static Rect WorkArea(DockSide dock, Size block) => dock switch
    {
        DockSide.Left => new Rect(0, -Far, Far, 2 * Far),
        DockSide.Right => new Rect(block.Width - Far, -Far, Far, 2 * Far),
        _ => new Rect(-Far, 0, 2 * Far, Far)
    };

    /// <summary>The toolbar edge the panel attaches to.</summary>
    internal static BlockEdge PanelContactEdge(DockSide dock, TopOpeningDirection opening) => dock switch
    {
        DockSide.Top => opening == TopOpeningDirection.Left ? BlockEdge.Left : BlockEdge.Right,
        _ => BlockEdge.Bottom
    };

    /// <summary>Everything beyond one edge of the block, for a neighbour whose extent is unknown.</summary>
    internal static Rect Beyond(BlockEdge edge, Rect block) => edge switch
    {
        BlockEdge.Left => new Rect(block.Left - Far, -Far, Far, 2 * Far),
        BlockEdge.Right => new Rect(block.Right, -Far, Far, 2 * Far),
        BlockEdge.Top => new Rect(-Far, block.Top - Far, 2 * Far, Far),
        _ => new Rect(-Far, block.Bottom, 2 * Far, Far)
    };

    /// <summary>The visible panel rectangle attached to the toolbar block.</summary>
    internal static Rect PanelRect(DockSide dock, TopOpeningDirection opening, Rect block, Size panel) =>
        dock switch
        {
            DockSide.Left => new Rect(block.Left, block.Bottom, panel.Width, panel.Height),
            DockSide.Right => new Rect(block.Right - panel.Width, block.Bottom, panel.Width, panel.Height),
            _ => opening == TopOpeningDirection.Left
                ? new Rect(block.Left - panel.Width, block.Top, panel.Width, panel.Height)
                : new Rect(block.Right, block.Top, panel.Width, panel.Height)
        };
}
