using System.Windows;
using FloatingTools.App.Controls.NoteRichText;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>N6: where the formatting toolbar and its flyouts go, as a pure function of the selection and the page.</summary>
public sealed class FormattingToolbarPlacementTests
{
    private static readonly Rect View = new(0, 0, 300, 400);
    private static readonly Size Strip = new(220, 34);
    private static readonly Rect Column = new(16, -500, 268, 2000);

    private static Rect Line(double left, double top, double right = -1) => new(left, top, right < 0 ? 1 : right - left, 20);

    [Fact]
    public void Above_ALineWithRoom_CentredOnIt()
    {
        var layout = FormattingToolbarPlacement.Calculate(Line(100, 200), Line(160, 200), Column, Strip, View);
        Assert.True(layout.Visible);
        Assert.Equal(ToolbarSide.Above, layout.Side);
        Assert.Equal(200 - FormattingToolbarPlacement.Gap - Strip.Height, layout.Strip.Top);
        Assert.Equal(Math.Round(130 - Strip.Width / 2), layout.Strip.Left);
    }

    [Fact]
    public void Below_WhenThereIsNoRoomAbove()
    {
        var layout = FormattingToolbarPlacement.Calculate(Line(100, 20), Line(160, 20), Column, Strip, View);
        Assert.Equal(ToolbarSide.Below, layout.Side);
        Assert.Equal(40 + FormattingToolbarPlacement.Gap, layout.Strip.Top);
    }

    [Fact]
    public void ASelectionPastBothEdges_PinsItInsideTheTopEdge()
    {
        var layout = FormattingToolbarPlacement.Calculate(Line(40, -300), Line(80, 900), Column, Strip, View);
        Assert.True(layout.Visible);
        Assert.Equal(FormattingToolbarPlacement.EdgeMargin, layout.Strip.Top);
    }

    [Theory]
    [InlineData(-60, -40)] // scrolled above the page
    [InlineData(420, 420)] // below it
    public void NoneOfTheSelectionVisible_NoToolbar(double firstTop, double lastTop)
    {
        var layout = FormattingToolbarPlacement.Calculate(Line(40, firstTop), Line(80, lastTop), Column, Strip, View);
        Assert.False(layout.Visible);
    }

    [Theory]
    [InlineData(2)]    // a selection at the left edge
    [InlineData(296)]  // at the right edge
    public void AlwaysWhollyInsideThePage(double x)
    {
        var layout = FormattingToolbarPlacement.Calculate(Line(x, 200), Line(x, 200), Column, Strip, View);
        Assert.InRange(layout.Strip.Left, View.Left + FormattingToolbarPlacement.EdgeMargin, View.Right - FormattingToolbarPlacement.EdgeMargin - Strip.Width);
    }

    [Fact]
    public void SeveralLines_CentreOnTheTextColumn_AndAStableSelectionGivesTheSamePlace()
    {
        var first = FormattingToolbarPlacement.Calculate(Line(200, 200), Line(30, 260), Column, Strip, View);
        var again = FormattingToolbarPlacement.Calculate(Line(200, 200), Line(30, 260), Column, Strip, View);
        Assert.Equal(Math.Round(150 - Strip.Width / 2), first.Strip.Left);
        Assert.Equal(first, again);
    }

    [Fact]
    public void AFlyout_OpensAwayFromTheSelection_ElseOnTheOtherSide_ElseShrinks()
    {
        var aboveStrip = new Rect(40, 200, 220, 34);
        // Room above the toolbar (away from the selection under it): it opens there.
        var up = FormattingToolbarPlacement.PlaceFlyout(aboveStrip, ToolbarSide.Above, new Size(200, 150), 60, View);
        Assert.Equal(aboveStrip.Top - FormattingToolbarPlacement.Gap - 150, up.Top);
        // No room above (a toolbar near the top): below the toolbar instead.
        var nearTop = new Rect(40, 60, 220, 34);
        var down = FormattingToolbarPlacement.PlaceFlyout(nearTop, ToolbarSide.Above, new Size(200, 150), 60, View);
        Assert.Equal(nearTop.Bottom + FormattingToolbarPlacement.Gap, down.Top);
        Assert.Equal(150, down.Height);
        // A toolbar below its selection opens its flyout further below.
        var below = FormattingToolbarPlacement.PlaceFlyout(nearTop, ToolbarSide.Below, new Size(200, 150), 60, View);
        Assert.Equal(nearTop.Bottom + FormattingToolbarPlacement.Gap, below.Top);
        // Neither side holds it: the roomier side, limited to the room there.
        var squeezed = FormattingToolbarPlacement.PlaceFlyout(aboveStrip, ToolbarSide.Above, new Size(200, 300), 60, View);
        Assert.True(squeezed.Height < 300);
        Assert.InRange(squeezed.Top, View.Top + FormattingToolbarPlacement.EdgeMargin, View.Bottom - squeezed.Height);
        // Lined up with its button, kept inside the page.
        var right = FormattingToolbarPlacement.PlaceFlyout(aboveStrip, ToolbarSide.Above, new Size(200, 150), 250, View);
        Assert.Equal(View.Right - FormattingToolbarPlacement.EdgeMargin - 200, right.Left);
    }
}
