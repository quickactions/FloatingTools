namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// N8: how an imported heading (Markdown "#" … "######"; later HTML h1–h6) looks in Notes.
/// Notes has no heading paragraph type, so a heading is ordinary, editable text made
/// distinct with formatting Notes already has: bold, and for the top three levels a larger
/// size — never discarded, never a new formatting kind. Sizes are relative to the Notes
/// default size when the heading arrives (the marks then keep their own size, like any
/// explicit size).
/// </summary>
public static class NoteHeadingStyle
{
    public const int MinimumLevel = 1;
    public const int MaximumLevel = 6;

    /// <summary>Every heading is bold.</summary>
    public const bool IsBold = true;

    /// <summary>
    /// The heading's size in points for <paramref name="level"/>, or null for levels drawn
    /// at the default size (4–6, which are bold only).
    /// </summary>
    public static double? PointsFor(int level, double defaultPoints)
    {
        var factor = Math.Clamp(level, MinimumLevel, MaximumLevel) switch
        {
            1 => 1.6,
            2 => 1.35,
            3 => 1.15,
            _ => 0d
        };
        // In half points, within the safe range: the sizes a Notes size mark holds.
        return factor == 0d ? null : NoteFontSizes.Normalize(defaultPoints * factor);
    }
}
