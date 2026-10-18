namespace FloatingTools.App.Services.NotePdf;

/// <summary>
/// The page of an exported Notes PDF: A4 portrait with a 20 mm print margin on every side.
/// WPF lays the note out in device-independent pixels (1/96 inch); the PDF is written in
/// points (1/72 inch).
/// </summary>
internal static class NotePdfLayout
{
    public const double DipsPerPoint = 96d / 72d;
    public const double PointsPerDip = 72d / 96d;

    public const double PageWidthPoints = 210d / 25.4 * 72d;
    public const double PageHeightPoints = 297d / 25.4 * 72d;
    public const double MarginPoints = 20d / 25.4 * 72d;

    public const double PageWidthDips = PageWidthPoints * DipsPerPoint;
    public const double PageHeightDips = PageHeightPoints * DipsPerPoint;
    public const double MarginDips = MarginPoints * DipsPerPoint;

    public const double ContentWidthDips = PageWidthDips - 2 * MarginDips;
    public const double ContentHeightDips = PageHeightDips - 2 * MarginDips;
}
