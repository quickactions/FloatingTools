using System.Windows;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class ConnectedCornerResolverTests
{
    private const double R = 8;
    private static readonly Rect WorkArea = new(0, 0, 400, 400);

    private static CornerRadius Resolve(Rect cell, double radius = R, params Rect[] neighbours) =>
        ConnectedCornerResolver.Resolve(cell, neighbours, WorkArea, radius);

    [Fact]
    public void IsolatedRectangle_RoundsEveryCorner()
    {
        Assert.Equal(new CornerRadius(R), Resolve(new Rect(100, 100, 48, 48)));
    }

    [Fact]
    public void ComponentTouchingTheWorkAreaTop_SquaresOnlyItsTopCorners()
    {
        Assert.Equal(new CornerRadius(0, 0, R, R), Resolve(new Rect(100, 0, 48, 48)));
    }

    [Fact]
    public void ComponentTouchingLeftOrRight_SquaresOnlyThatSide()
    {
        Assert.Equal(new CornerRadius(0, R, R, 0), Resolve(new Rect(0, 100, 48, 48)));
        Assert.Equal(new CornerRadius(R, 0, 0, R), Resolve(new Rect(352, 100, 48, 48)));
    }

    [Fact]
    public void ComponentTouchingTheBottom_SquaresOnlyItsBottomCorners()
    {
        Assert.Equal(new CornerRadius(R, R, 0, 0), Resolve(new Rect(100, 352, 48, 48)));
    }

    [Fact]
    public void ComponentInTheWorkAreaCorner_SquaresBothTouchingCorners()
    {
        Assert.Equal(new CornerRadius(0, 0, R, 0), Resolve(new Rect(0, 0, 48, 48)));
    }

    [Fact]
    public void HorizontalNeighbours_SquareTheTouchingCornersOnBothBlocks()
    {
        var left = new Rect(100, 100, 48, 48);
        var right = new Rect(148, 100, 48, 48);

        Assert.Equal(new CornerRadius(R, 0, 0, R), Resolve(left, R, right));
        Assert.Equal(new CornerRadius(0, R, R, 0), Resolve(right, R, left));
    }

    [Fact]
    public void VerticalNeighbours_SquareTheTouchingCornersOnBothBlocks()
    {
        var top = new Rect(100, 100, 48, 48);
        var bottom = new Rect(100, 148, 48, 48);

        Assert.Equal(new CornerRadius(R, R, 0, 0), Resolve(top, R, bottom));
        Assert.Equal(new CornerRadius(0, 0, R, R), Resolve(bottom, R, top));
    }

    [Fact]
    public void ChainOfBlocks_RoundsOnlyTheOutsideOfTheSilhouette()
    {
        var a = new Rect(100, 100, 48, 48);
        var b = new Rect(148, 100, 48, 48);
        var c = new Rect(196, 100, 48, 48);

        Assert.Equal(new CornerRadius(R, 0, 0, R), Resolve(a, R, b, c));
        Assert.Equal(new CornerRadius(0), Resolve(b, R, a, c));
        Assert.Equal(new CornerRadius(0, R, R, 0), Resolve(c, R, a, b));
    }

    [Fact]
    public void LShapedGroup_SquaresTheInnerElbowAndRoundsTheOuterOnes()
    {
        var main = new Rect(100, 100, 48, 48);
        var side = new Rect(148, 100, 32, 48);
        var below = new Rect(100, 148, 48, 48);

        Assert.Equal(new CornerRadius(R, 0, 0, 0), Resolve(main, R, side, below));
        Assert.Equal(new CornerRadius(0, R, R, 0), Resolve(side, R, main, below));
        Assert.Equal(new CornerRadius(0, 0, R, R), Resolve(below, R, main, side));
    }

    [Fact]
    public void AbsentNeighbour_DoesNotSquareAnything()
    {
        var cell = new Rect(100, 100, 48, 48);
        var neighbour = new Rect(148, 100, 32, 48);

        Assert.Equal(new CornerRadius(R, 0, 0, R), Resolve(cell, R, neighbour));
        Assert.Equal(new CornerRadius(R), Resolve(cell, R));
    }

    [Fact]
    public void NeighbourWithAGap_IsNotTouching()
    {
        var cell = new Rect(100, 100, 48, 48);

        Assert.Equal(new CornerRadius(R), Resolve(cell, R, new Rect(149, 100, 48, 48)));
    }

    [Fact]
    public void NeighbourOverlappingOnlyPartOfAnEdge_SquaresOnlyTheCornersItReaches()
    {
        var wide = new Rect(100, 100, 100, 48);
        var narrow = new Rect(100, 148, 40, 48);

        Assert.Equal(new CornerRadius(R, R, R, 0), Resolve(wide, R, narrow));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(12)]
    public void ResultUsesTheRadiusSuppliedByTheCaller(double radius)
    {
        var result = Resolve(new Rect(0, 100, 48, 48), radius);

        Assert.Equal(new CornerRadius(0, radius, radius, 0), result);
    }

    [Fact]
    public void NegativeRadius_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Resolve(new Rect(0, 0, 10, 10), -1));
    }

    [Fact]
    public void WorkAreaBoundary_OnlyCountsInsideItsOwnExtent()
    {
        var area = new Rect(100, 100, 200, 200);

        Assert.Equal(new CornerRadius(R),
            ConnectedCornerResolver.Resolve(new Rect(0, 100, 48, 48), [], area, R));
    }

    [Fact]
    public void ResultDoesNotDependOnEnumerationOrderOfNeighbours()
    {
        var cell = new Rect(100, 100, 48, 48);
        var neighbours = new[] { new Rect(148, 100, 48, 48), new Rect(100, 148, 48, 48) };

        Assert.Equal(
            ConnectedCornerResolver.Resolve(cell, neighbours, WorkArea, R),
            ConnectedCornerResolver.Resolve(cell, neighbours.Reverse(), WorkArea, R));
    }
}
