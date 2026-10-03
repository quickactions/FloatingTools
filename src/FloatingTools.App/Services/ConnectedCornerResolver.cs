using System.Windows;

namespace FloatingTools.App.Services;

/// <summary>
/// The one rule for chrome corners: a corner of a component is square when it
/// touches the work-area boundary or another present component, and rounded
/// otherwise. It knows only rectangles; dock orientation, interaction state and
/// component identity are the caller's concern.
/// </summary>
internal static class ConnectedCornerResolver
{
    private const double Tolerance = 1e-6;

    internal static CornerRadius Resolve(
        Rect cell,
        IEnumerable<Rect> presentNeighbours,
        Rect workArea,
        double radius)
    {
        ArgumentNullException.ThrowIfNull(presentNeighbours);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);

        var neighbours = presentNeighbours as IReadOnlyCollection<Rect> ?? presentNeighbours.ToArray();
        double RadiusAt(double x, double y) =>
            IsSquare(new Point(x, y), neighbours, workArea) ? 0 : radius;

        return new CornerRadius(
            RadiusAt(cell.Left, cell.Top),
            RadiusAt(cell.Right, cell.Top),
            RadiusAt(cell.Right, cell.Bottom),
            RadiusAt(cell.Left, cell.Bottom));
    }

    private static bool IsSquare(Point corner, IEnumerable<Rect> neighbours, Rect workArea) =>
        TouchesBoundary(corner, workArea) || neighbours.Any(neighbour => Touches(corner, neighbour));

    private static bool TouchesBoundary(Point point, Rect workArea) =>
        Touches(point, workArea)
        && (Near(point.X, workArea.Left) || Near(point.X, workArea.Right)
            || Near(point.Y, workArea.Top) || Near(point.Y, workArea.Bottom));

    private static bool Touches(Point point, Rect rect) =>
        point.X >= rect.Left - Tolerance && point.X <= rect.Right + Tolerance
        && point.Y >= rect.Top - Tolerance && point.Y <= rect.Bottom + Tolerance;

    private static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance;
}
