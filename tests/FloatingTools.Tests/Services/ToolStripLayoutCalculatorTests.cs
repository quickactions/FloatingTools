using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class ToolStripLayoutCalculatorTests
{
    private static readonly ToolId[] Tools =
        [ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar];

    [Theory]
    [InlineData(DockSide.Left, TopOpeningDirection.Right, false, 80, 48, 0, 0, 48, 0)]
    [InlineData(DockSide.Left, TopOpeningDirection.Right, true, 80, 288, 0, 0, 48, 0)]
    [InlineData(DockSide.Right, TopOpeningDirection.Right, false, 80, 48, 32, 0, 0, 0)]
    [InlineData(DockSide.Right, TopOpeningDirection.Right, true, 80, 288, 32, 0, 0, 0)]
    [InlineData(DockSide.Top, TopOpeningDirection.Right, false, 48, 80, 0, 0, 0, 48)]
    [InlineData(DockSide.Top, TopOpeningDirection.Right, true, 288, 80, 0, 0, 0, 48)]
    [InlineData(DockSide.Top, TopOpeningDirection.Left, false, 48, 80, 0, 0, 0, 48)]
    [InlineData(DockSide.Top, TopOpeningDirection.Left, true, 288, 80, 240, 0, 240, 48)]
    public void AnchorAndToolsHaveIndependentGeometry(
        DockSide dock, TopOpeningDirection opening, bool expanded,
        double width, double height, double mainX, double mainY,
        double chevronX, double chevronY)
    {
        var layout = ToolStripLayoutCalculator.Calculate(dock, opening, expanded, 5);
        Assert.Equal((width, height), (layout.Width, layout.Height));
        Assert.Equal(new ToolStripCell(mainX, mainY, 48, 48), layout.MainCell);
        Assert.Equal(new ToolStripCell(chevronX, chevronY,
            dock == DockSide.Top ? 48 : 32, dock == DockSide.Top ? 32 : 48),
            layout.ChevronCell);
        Assert.Equal(expanded ? 5 : 0, layout.ToolCells.Count);
        if (!expanded) return;

        Assert.Equal(Tools, layout.ToolCells.Select(cell => cell.Tool));
        for (var index = 0; index < layout.ToolCells.Count; index++)
        {
            var cell = layout.ToolCells[index].Cell;
            Assert.Equal((48d, 48d), (cell.Width, cell.Height));
            Assert.False(Overlaps(cell, layout.ChevronCell));
            if (dock == DockSide.Top)
            {
                Assert.Equal(layout.MainCell.Y, cell.Y);
                Assert.Equal(opening == TopOpeningDirection.Left
                    ? 192 - index * 48 : 48 + index * 48, cell.X);
            }
            else
            {
                Assert.Equal(layout.MainCell.X, cell.X);
                Assert.Equal(48 + index * 48, cell.Y);
            }
        }
    }

    [Theory]
    [InlineData(DockSide.Left, TopOpeningDirection.Right)]
    [InlineData(DockSide.Right, TopOpeningDirection.Right)]
    [InlineData(DockSide.Top, TopOpeningDirection.Right)]
    [InlineData(DockSide.Top, TopOpeningDirection.Left)]
    public void ChevronNeverMovesRelativeToMain(DockSide dock, TopOpeningDirection opening)
    {
        var closed = ToolStripLayoutCalculator.Calculate(dock, opening, false, 5);
        var expanded = ToolStripLayoutCalculator.Calculate(dock, opening, true, 5);
        Assert.Equal(closed.ChevronCell.X - closed.MainCell.X,
            expanded.ChevronCell.X - expanded.MainCell.X);
        Assert.Equal(closed.ChevronCell.Y - closed.MainCell.Y,
            expanded.ChevronCell.Y - expanded.MainCell.Y);
    }

    [Fact]
    public void LayoutCarriesPositionsOnly_NoCornerShapes()
    {
        var properties = typeof(ToolStripLayout).GetProperties().Select(property => property.PropertyType);
        Assert.DoesNotContain(typeof(System.Windows.CornerRadius), properties);
        Assert.DoesNotContain(typeof(System.Windows.CornerRadius),
            typeof(ToolStripToolCell).GetProperties().Select(property => property.PropertyType));
    }

    private static bool Overlaps(ToolStripCell a, ToolStripCell b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X &&
        a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
}
