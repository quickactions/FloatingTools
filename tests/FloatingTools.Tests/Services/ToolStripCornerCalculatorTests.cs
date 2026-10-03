using System.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class ToolStripCornerCalculatorTests
{
    private const double R = 8;

    private static CornerRadius C(double tl, double tr, double br, double bl) => new(tl, tr, br, bl);

    private static ToolStripCorners Corners(
        DockSide dock, TopOpeningDirection opening, bool expanded,
        bool chevronPresent = false, BlockEdge? panel = null)
    {
        var layout = ToolStripLayoutCalculator.Calculate(dock, opening, expanded, 4);
        return ToolStripCornerCalculator.Calculate(dock, layout, R, chevronPresent, panel);
    }

    [Fact]
    public void LeftDock_Collapsed_RoundsOnlyTheExposedSide()
    {
        var corners = Corners(DockSide.Left, TopOpeningDirection.Right, false);

        Assert.Equal(C(0, R, R, 0), corners.Main);
        Assert.Equal(C(0, R, R, 0), corners.Chevron);
        Assert.Empty(corners.Tools);
    }

    [Fact]
    public void LeftDock_ChevronPresent_SquaresTheEdgeBetweenMainAndChevron()
    {
        var corners = Corners(DockSide.Left, TopOpeningDirection.Right, false, chevronPresent: true);

        Assert.Equal(C(0, 0, 0, 0), corners.Main);
        Assert.Equal(C(0, R, R, 0), corners.Chevron);
    }

    [Fact]
    public void LeftDock_Expanded_OnlyTheLastTileRoundsItsFreeCorner()
    {
        var corners = Corners(DockSide.Left, TopOpeningDirection.Right, true, chevronPresent: true);

        Assert.Equal(C(0, 0, 0, 0), corners.Main);
        Assert.Equal(C(0, R, R, 0), corners.Chevron);
        Assert.Equal(
            [C(0, 0, 0, 0), C(0, 0, 0, 0), C(0, 0, 0, 0), C(0, 0, R, 0)],
            corners.Tools);
    }

    [Fact]
    public void LeftDock_PanelBelow_SquaresEverythingTouchingIt()
    {
        var collapsed = Corners(DockSide.Left, TopOpeningDirection.Right, false, panel: BlockEdge.Bottom);
        var expanded = Corners(DockSide.Left, TopOpeningDirection.Right, true, true, BlockEdge.Bottom);

        Assert.Equal(C(0, R, 0, 0), collapsed.Main);
        Assert.Equal(C(0, R, 0, 0), collapsed.Chevron);
        Assert.Equal(C(0, 0, 0, 0), expanded.Tools[3]);
    }

    [Fact]
    public void RightDock_Collapsed_MirrorsTheLeftDockWithoutAnyRightDockTable()
    {
        var corners = Corners(DockSide.Right, TopOpeningDirection.Right, false);

        Assert.Equal(C(R, 0, 0, R), corners.Main);
        Assert.Equal(C(R, 0, 0, R), corners.Chevron);
    }

    [Fact]
    public void RightDock_Expanded_OnlyTheLastTileRoundsItsFreeCorner()
    {
        var corners = Corners(DockSide.Right, TopOpeningDirection.Right, true, chevronPresent: true);

        Assert.Equal(C(0, 0, 0, 0), corners.Main);
        Assert.Equal(C(R, 0, 0, R), corners.Chevron);
        Assert.Equal(C(0, 0, 0, R), corners.Tools[3]);
        Assert.All(corners.Tools.Take(3), tool => Assert.Equal(C(0, 0, 0, 0), tool));
    }

    [Fact]
    public void RightDock_PanelBelow_SquaresTheBottomEdge()
    {
        var corners = Corners(DockSide.Right, TopOpeningDirection.Right, false, panel: BlockEdge.Bottom);

        Assert.Equal(C(R, 0, 0, 0), corners.Main);
        Assert.Equal(C(R, 0, 0, 0), corners.Chevron);
    }

    [Fact]
    public void TopDock_Collapsed_ChevronRoundsItsExposedBottomCorners()
    {
        foreach (var opening in new[] { TopOpeningDirection.Right, TopOpeningDirection.Left })
        {
            var corners = Corners(DockSide.Top, opening, false);

            Assert.Equal(C(0, 0, R, R), corners.Main);
            Assert.Equal(C(0, 0, R, R), corners.Chevron);
        }
    }

    [Theory]
    [InlineData(TopOpeningDirection.Right)]
    [InlineData(TopOpeningDirection.Left)]
    public void TopDock_Expanded_OnlyTheOuterTileAndChevronRoundTheirFreeCorners(TopOpeningDirection opening)
    {
        var corners = Corners(DockSide.Top, opening, true, chevronPresent: true);
        var outer = opening == TopOpeningDirection.Right ? C(0, 0, R, 0) : C(0, 0, 0, R);

        Assert.Equal(C(0, 0, 0, 0), corners.Main);
        Assert.Equal(C(0, 0, R, R), corners.Chevron);
        Assert.Equal(outer, corners.Tools[3]);
        Assert.All(corners.Tools.Take(3), tool => Assert.Equal(C(0, 0, 0, 0), tool));
    }

    [Theory]
    [InlineData(TopOpeningDirection.Right)]
    [InlineData(TopOpeningDirection.Left)]
    public void TopDock_PanelBesideTheBlock_SquaresTheJoiningSide(TopOpeningDirection opening)
    {
        var edge = opening == TopOpeningDirection.Right ? BlockEdge.Right : BlockEdge.Left;
        var corners = Corners(DockSide.Top, opening, false, panel: edge);
        var expected = opening == TopOpeningDirection.Right ? C(0, 0, 0, R) : C(0, 0, R, 0);

        Assert.Equal(expected, corners.Main);
        Assert.Equal(expected, corners.Chevron);
    }

    [Fact]
    public void PanelEdgeAndPlacement_AreDerivedFromDockAndOpening()
    {
        Assert.Equal(BlockEdge.Bottom, DockChromeFrame.PanelContactEdge(DockSide.Left, TopOpeningDirection.Left));
        Assert.Equal(BlockEdge.Bottom, DockChromeFrame.PanelContactEdge(DockSide.Right, TopOpeningDirection.Right));
        Assert.Equal(BlockEdge.Right, DockChromeFrame.PanelContactEdge(DockSide.Top, TopOpeningDirection.Right));
        Assert.Equal(BlockEdge.Left, DockChromeFrame.PanelContactEdge(DockSide.Top, TopOpeningDirection.Left));
    }

    public static TheoryData<DockSide, TopOpeningDirection, bool, bool, bool> Matrix()
    {
        var data = new TheoryData<DockSide, TopOpeningDirection, bool, bool, bool>();
        foreach (var dock in new[] { DockSide.Left, DockSide.Right, DockSide.Top })
        foreach (var opening in new[] { TopOpeningDirection.Right, TopOpeningDirection.Left })
        foreach (var expanded in new[] { false, true })
        foreach (var chevron in new[] { false, true })
        foreach (var panel in new[] { false, true })
        {
            data.Add(dock, opening, expanded, chevron, panel);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void NoHoles_TouchingCornersAreSquareAndExposedCornersAreRound(
        DockSide dock, TopOpeningDirection opening, bool expanded, bool chevronPresent, bool panelConnected)
    {
        var edge = panelConnected ? DockChromeFrame.PanelContactEdge(dock, opening) : (BlockEdge?)null;
        var layout = ToolStripLayoutCalculator.Calculate(dock, opening, expanded, 4);
        var corners = ToolStripCornerCalculator.Calculate(dock, layout, R, chevronPresent, edge);
        var block = new Rect(0, 0, layout.Width, layout.Height);
        var workArea = DockChromeFrame.WorkArea(dock, block.Size);
        var plane = edge is { } e ? DockChromeFrame.Beyond(e, block) : (Rect?)null;

        var cells = new List<(Rect Rect, CornerRadius Corners, bool Visible)>
        {
            (ToRect(layout.MainCell), corners.Main, true),
            (ToRect(layout.ChevronCell), corners.Chevron, chevronPresent)
        };
        for (var index = 0; index < layout.ToolCells.Count; index++)
        {
            cells.Add((ToRect(layout.ToolCells[index].Cell), corners.Tools[index], true));
        }

        foreach (var (rect, radii, _) in cells)
        {
            var points = new[]
            {
                (new Point(rect.Left, rect.Top), radii.TopLeft),
                (new Point(rect.Right, rect.Top), radii.TopRight),
                (new Point(rect.Right, rect.Bottom), radii.BottomRight),
                (new Point(rect.Left, rect.Bottom), radii.BottomLeft)
            };
            foreach (var (point, radius) in points)
            {
                var touchesPresent = cells.Any(other => other.Visible && other.Rect != rect && Contains(other.Rect, point))
                    || plane is { } p && Contains(p, point);
                var touchesBoundary = Contains(workArea, point)
                    && (point.X == workArea.Left || point.X == workArea.Right
                        || point.Y == workArea.Top || point.Y == workArea.Bottom);
                Assert.Equal(touchesPresent || touchesBoundary ? 0 : R, radius);
            }
        }
    }

    private static Rect ToRect(ToolStripCell cell) => new(cell.X, cell.Y, cell.Width, cell.Height);

    private static bool Contains(Rect rect, Point point) =>
        point.X >= rect.Left && point.X <= rect.Right && point.Y >= rect.Top && point.Y <= rect.Bottom;

    [Fact]
    public void RadiusComesFromTheCaller()
    {
        var layout = ToolStripLayoutCalculator.Calculate(DockSide.Left, TopOpeningDirection.Right, false, 4);

        var corners = ToolStripCornerCalculator.Calculate(DockSide.Left, layout, 5, false, null);

        Assert.Equal(new CornerRadius(0, 5, 5, 0), corners.Main);
    }
}
