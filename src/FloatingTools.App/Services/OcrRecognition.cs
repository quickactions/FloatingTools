namespace FloatingTools.App.Services;

/// <summary>
/// The result of recognizing one captured image: the composed text in reading order, the
/// recognized lines it was built from, and where the time went.
/// </summary>
public sealed record OcrRecognition(
    string Text,
    IReadOnlyList<OcrTextLine> Lines,
    OcrRecognitionTimings Timings)
{
    public static OcrRecognition Empty { get; } = new(string.Empty, [], OcrRecognitionTimings.None);

    public bool HasText => Text.Length > 0;

    /// <summary>Wraps text that did not come from a layout-aware engine (test doubles, older engines).</summary>
    public static OcrRecognition FromText(string? text)
    {
        var normalized = OcrTextNormalizer.Normalize(text);
        return normalized.Length == 0
            ? Empty
            : new OcrRecognition(normalized, [new OcrTextLine(normalized, 1, OcrBounds.Empty)], OcrRecognitionTimings.None);
    }
}

/// <summary>One recognized line: its cleaned text, mean character confidence (0–1) and box in image pixels.</summary>
public sealed record OcrTextLine(string Text, double Confidence, OcrBounds Bounds);

/// <summary>An axis-aligned box in captured-image pixels.</summary>
public readonly record struct OcrBounds(double Left, double Top, double Width, double Height)
{
    public static OcrBounds Empty { get; } = new(0, 0, 0, 0);

    public double Right => Left + Width;

    public double Bottom => Top + Height;

    public double CenterY => Top + Height / 2;
}

/// <summary>Milliseconds spent in each recognition stage (zero when a stage did not run or was not measured).</summary>
public sealed record OcrRecognitionTimings(
    double DecodeMilliseconds,
    double InitializationMilliseconds,
    double DetectionMilliseconds,
    double ClassificationMilliseconds,
    double RecognitionMilliseconds,
    double CompositionMilliseconds,
    double TotalMilliseconds)
{
    public static OcrRecognitionTimings None { get; } = new(0, 0, 0, 0, 0, 0, 0);
}
