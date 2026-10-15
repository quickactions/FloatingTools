using System.Windows;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>Which side of the selection the formatting toolbar is on.</summary>
internal enum ToolbarSide { Above, Below }

/// <summary>Where the formatting toolbar (and its open flyout) goes, in the page viewport's coordinates.</summary>
internal readonly record struct ToolbarLayout(bool Visible, Rect Strip, ToolbarSide Side);

/// <summary>
/// The formatting toolbar's placement: above the selection when it fits in the visible page,
/// else below it, always wholly inside the page (never over the panel chrome), horizontally
/// centred on a one-line selection (on the text column for several lines). A selection with
/// nothing of it visible has no toolbar. Pure: the same selection and page give the same
/// place, so a stable selection never makes the toolbar move.
/// </summary>
internal static class FormattingToolbarPlacement
{
    public const double Gap = 6;
    public const double EdgeMargin = 6;
    private const double MinimumFlyoutHeight = 72;

    /// <param name="first">The selection's first line (its start), in viewport coordinates.</param>
    /// <param name="last">Its last line (its end).</param>
    /// <param name="column">The text column (the editor's bounds), for a selection of several lines.</param>
    /// <param name="strip">The toolbar's size.</param>
    /// <param name="view">The visible page.</param>
    public static ToolbarLayout Calculate(Rect first, Rect last, Rect column, Size strip, Rect view)
    {
        var top = Math.Min(first.Top, last.Top);
        var bottom = Math.Max(first.Bottom, last.Bottom);
        if (bottom <= view.Top || top >= view.Bottom || view.Width <= 0 || view.Height <= 0)
            return new ToolbarLayout(false, Rect.Empty, ToolbarSide.Above);

        var oneLine = Math.Abs(first.Top - last.Top) < Math.Max(1, Math.Min(first.Height, last.Height) / 2);
        var centre = oneLine ? (first.Left + last.Left) / 2 : (column.Left + column.Right) / 2;
        var left = Clamp(centre - strip.Width / 2, view.Left + EdgeMargin, view.Right - EdgeMargin - strip.Width);

        var above = top - Gap - strip.Height;
        var below = bottom + Gap;
        double y;
        ToolbarSide side;
        if (above >= view.Top + EdgeMargin)
        {
            (y, side) = (above, ToolbarSide.Above);
        }
        else if (below + strip.Height <= view.Bottom - EdgeMargin)
        {
            (y, side) = (below, ToolbarSide.Below);
        }
        else
        {
            // The selection reaches past both edges (or the page is tiny): pinned to the top
            // edge, over the selection, still inside the page.
            (y, side) = (Clamp(above, view.Top + EdgeMargin, view.Bottom - EdgeMargin - strip.Height), ToolbarSide.Above);
        }

        return new ToolbarLayout(true, new Rect(Math.Round(left), Math.Round(y), strip.Width, strip.Height), side);
    }

    /// <summary>
    /// A flyout (link field, size, font or alignment list) beside the toolbar, on the side away
    /// from the selection when it fits there, else the other side; when neither side holds it
    /// whole, the roomier side with its height limited (lists scroll). Inside the page, lined
    /// up with the button that opened it.
    /// </summary>
    /// <returns>Its rectangle; the height is the most it may use.</returns>
    public static Rect PlaceFlyout(Rect strip, ToolbarSide side, Size flyout, double anchorLeft, Rect view)
    {
        var roomAbove = strip.Top - Gap - (view.Top + EdgeMargin);
        var roomBelow = view.Bottom - EdgeMargin - (strip.Bottom + Gap);
        var preferAbove = side == ToolbarSide.Above;
        bool above;
        if ((preferAbove ? roomAbove : roomBelow) >= flyout.Height) above = preferAbove;
        else if ((preferAbove ? roomBelow : roomAbove) >= flyout.Height) above = !preferAbove;
        else above = roomAbove > roomBelow;

        var height = Math.Max(Math.Min(flyout.Height, above ? roomAbove : roomBelow), Math.Min(flyout.Height, MinimumFlyoutHeight));
        var top = above ? strip.Top - Gap - height : strip.Bottom + Gap;
        top = Clamp(top, view.Top + EdgeMargin, view.Bottom - EdgeMargin - height);
        var left = Clamp(anchorLeft, view.Left + EdgeMargin, view.Right - EdgeMargin - flyout.Width);
        return new Rect(Math.Round(left), Math.Round(top), flyout.Width, height);
    }

    private static double Clamp(double value, double min, double max) => max < min ? min : Math.Clamp(value, min, max);
}
