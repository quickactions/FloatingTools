namespace FloatingTools.App.Controls;

public sealed class NotesImageResizeState
{
    private bool _isUpdating;
    private bool _isCompleted;

    public NotesImageResizeState(
        double originalWidth,
        double minimumWidth,
        double maximumWidth)
    {
        MinimumWidth = NormalizePositive(minimumWidth, 1);
        MaximumWidth = Math.Max(
            MinimumWidth,
            NormalizePositive(maximumWidth, MinimumWidth));
        OriginalWidth = Math.Clamp(
            NormalizePositive(originalWidth, MinimumWidth),
            MinimumWidth,
            MaximumWidth);
        ProposedWidth = OriginalWidth;
    }

    public double OriginalWidth { get; }

    public double MinimumWidth { get; }

    public double MaximumWidth { get; }

    public double ProposedWidth { get; private set; }

    public bool TryUpdate(
        double horizontalChange,
        double verticalChange,
        double aspectRatio,
        Action<double> applyPreview)
    {
        ArgumentNullException.ThrowIfNull(applyPreview);
        if (_isUpdating || _isCompleted)
        {
            return false;
        }

        _isUpdating = true;
        try
        {
            var horizontalWidthChange = NormalizeFinite(horizontalChange) * 2;
            var verticalWidthChange = NormalizeFinite(verticalChange)
                * NormalizePositive(aspectRatio, 1);
            var widthDelta = Blend(horizontalWidthChange, verticalWidthChange);
            var proposed = Math.Clamp(
                OriginalWidth + widthDelta,
                MinimumWidth,
                MaximumWidth);
            if (!double.IsFinite(proposed)
                || Math.Abs(proposed - ProposedWidth) < 0.01)
            {
                return false;
            }

            ProposedWidth = proposed;
            applyPreview(proposed);
            return true;
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public bool TryComplete(out double finalWidth)
    {
        finalWidth = ProposedWidth;
        if (_isCompleted)
        {
            return false;
        }

        _isCompleted = true;
        return true;
    }

    /// <summary>
    /// One width change from the two axes' estimates (2 × horizontal for a centred image, the
    /// vertical times the aspect ratio): each weighted by its own size. It is the dominant axis's
    /// estimate when one axis moved much more, exactly the estimate when both agree (the pointer
    /// on the corner's own path), and it passes smoothly through zero when they disagree — never
    /// the jump from growing to shrinking that choosing the larger axis makes (that choice flips
    /// sign wherever the two are equal and opposite: dragging a bottom corner out sideways while
    /// drifting up near the bottom of the page).
    /// </summary>
    internal static double Blend(double horizontal, double vertical)
    {
        var weight = Math.Abs(horizontal) + Math.Abs(vertical);
        return weight < 1e-9 ? 0 : (horizontal * Math.Abs(horizontal) + vertical * Math.Abs(vertical)) / weight;
    }

    private static double NormalizeFinite(double value) =>
        double.IsFinite(value) ? value : 0;

    private static double NormalizePositive(double value, double fallback) =>
        double.IsFinite(value) && value > 0 ? value : fallback;
}
