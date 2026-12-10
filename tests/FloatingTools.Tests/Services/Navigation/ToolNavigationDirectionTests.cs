using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services.Navigation;

/// <summary>
/// The panel header's left and right arrows go to the neighbour on their own side of the tool strip.
/// A top strip that opens leftward (the Hebrew default) lists the tools from right to left, so
/// its left arrow is the next tool; every other strip reads left to right (or top to bottom).
/// </summary>
public sealed class ToolNavigationDirectionTests
{
    private static readonly ToolId[] Custom = [ToolId.Calendar, ToolId.QuickChat, ToolId.Translation, ToolId.Notes, ToolId.Controller];

    [Theory]
    [InlineData(DockSide.Top, TopOpeningDirection.Left, true)]
    [InlineData(DockSide.Top, TopOpeningDirection.Right, false)]
    [InlineData(DockSide.Left, TopOpeningDirection.Left, false)]
    [InlineData(DockSide.Left, TopOpeningDirection.Right, false)]
    [InlineData(DockSide.Right, TopOpeningDirection.Left, false)]
    [InlineData(DockSide.Right, TopOpeningDirection.Right, false)]
    public void TheDirection_MatchesWhereTheStripActuallyPutsTheTools(DockSide dock, TopOpeningDirection opening, bool expected)
    {
        Assert.Equal(expected, ToolStripLayoutCalculator.ToolsRunRightToLeft(dock, opening));

        // The same answer from the real cell positions, in the default and in a custom order.
        foreach (var order in new IReadOnlyList<ToolId>[] { App.Services.Navigation.ToolOrder.Default, Custom })
        {
            var cells = ToolStripLayoutCalculator.Calculate(dock, opening, true, 5, order).ToolCells;
            if (dock == DockSide.Top) Assert.Equal(expected, cells[0].Cell.X > cells[1].Cell.X);
            else Assert.Equal(cells[0].Cell.X, cells[1].Cell.X); // a vertical strip: not a left/right question
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachArrow_GoesToTheNeighbourOnItsOwnSide_AlsoWhenTheOrderIsCustomAndAtTheEnds(bool rightToLeftStrip)
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation, toolOrder: Custom) { IsToolStripRightToLeft = rightToLeftStrip };
        // The tools in the order they appear from the left of the screen to the right.
        var onScreen = rightToLeftStrip ? Custom.Reverse().ToArray() : Custom;

        foreach (var start in onScreen)
        {
            var index = Array.IndexOf(onScreen, start);
            toolbar.SelectToolCommand.Execute(start);
            toolbar.LeftToolCommand.Execute(null);
            Assert.Equal(onScreen[(index + onScreen.Length - 1) % onScreen.Length], toolbar.ActiveTool); // circular

            toolbar.SelectToolCommand.Execute(start);
            toolbar.RightToolCommand.Execute(null);
            Assert.Equal(onScreen[(index + 1) % onScreen.Length], toolbar.ActiveTool);
        }
    }

    [Fact]
    public void TheReportedCase_ToolTwoOfThreeOnAStripRunningRightToLeft_LeftIsThree_RightIsOne()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Notes, toolOrder: [ToolId.Controller, ToolId.Notes, ToolId.Calendar, ToolId.Translation, ToolId.QuickChat])
        {
            IsToolStripRightToLeft = true
        };
        // Controller (1) is at the right edge, then Notes (2), then Calendar (3) further left.
        toolbar.LeftToolCommand.Execute(null);
        Assert.Equal(ToolId.Calendar, toolbar.ActiveTool);
        toolbar.SelectToolCommand.Execute(ToolId.Notes);
        toolbar.RightToolCommand.Execute(null);
        Assert.Equal(ToolId.Controller, toolbar.ActiveTool);
    }

    [Fact]
    public void TheShortcuts_AndTheNextAndPreviousCommands_DoNotDependOnTheStripDirection()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation, toolOrder: Custom) { IsToolStripRightToLeft = true };
        toolbar.SelectToolCommand.Execute(ToolId.Translation);

        toolbar.NextToolCommand.Execute(null); // Alt+PageDown
        Assert.Equal(ToolId.Notes, toolbar.ActiveTool);
        toolbar.PreviousToolCommand.Execute(null); // Alt+PageUp
        Assert.Equal(ToolId.Translation, toolbar.ActiveTool);
        toolbar.SelectToolAtCommand.Execute(1); // Ctrl+1 is the first in the order
        Assert.Equal(ToolId.Calendar, toolbar.ActiveTool);
    }

    [Fact]
    public void TheToolTips_FollowTheArrow_NotTheCommandName()
    {
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation, toolOrder: Custom);
        var changed = new List<string?>();
        toolbar.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.Equal(toolbar.PreviousToolToolTip, toolbar.LeftToolToolTip);
        Assert.Equal(toolbar.NextToolToolTip, toolbar.RightToolToolTip);

        toolbar.IsToolStripRightToLeft = true;

        Assert.Equal(toolbar.NextToolToolTip, toolbar.LeftToolToolTip);
        Assert.Equal(toolbar.PreviousToolToolTip, toolbar.RightToolToolTip);
        Assert.Contains(nameof(FloatingToolbarViewModel.LeftToolCommand), changed);
        Assert.Contains(nameof(FloatingToolbarViewModel.RightToolToolTip), changed);

        changed.Clear();
        toolbar.SetToolOrder([ToolId.Notes, ToolId.Calendar, ToolId.Controller, ToolId.Translation, ToolId.QuickChat]);
        Assert.Contains(nameof(FloatingToolbarViewModel.LeftToolToolTip), changed);
        toolbar.NextToolGesture = "Alt+PageDown";
        Assert.Equal(toolbar.NextToolToolTip, toolbar.LeftToolToolTip);
        Assert.Contains("Alt+PageDown", toolbar.LeftToolToolTip, StringComparison.Ordinal);
    }
}
