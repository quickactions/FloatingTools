using FloatingTools.App.Models;

namespace FloatingTools.App.Notes;

/// <summary>
/// How wide a note image is shown on a page of a given width (the Notes page, a Word or PDF
/// page): one policy for the editor, the decoder and the exports, so none of them depends on
/// the panel size the user happens to have.
///
/// - A size the user chose (a resize) is relative: <see cref="ImageNoteBlock.WidthFraction"/> of
///   the page, so an image at half the small panel's page is at half the large one's too.
/// - An image saved before relative sizes (or by an older build after it changed the width)
///   with a chosen width — narrower than the picture itself — is read relative to the page of
///   the standard side panel, where it was almost always chosen (<see cref="LegacyReferenceWidth"/>):
///   it looks as before in the standard panel and scales in the others. Nothing is written for it.
/// - An image never resized (its width is its picture's) is shown at its natural size, never
///   enlarged, never wider than the page.
///
/// Always at least <see cref="MinimumWidth"/> and never wider than the page; the aspect ratio is
/// the picture's. Panel changes only change the page width passed in: no note data changes.
/// </summary>
public static class NoteImageLayout
{
    /// <summary>The smallest width an image is shown or resized to.</summary>
    public const double MinimumWidth = 60;

    /// <summary>The page room on each side of an image (the page's 16-DIP margins).</summary>
    public const double HorizontalPagePadding = 32;

    /// <summary>
    /// The image room of the standard side panel's page (300 DIP panel, its 8-DIP surface margins
    /// and the page padding): what a saved absolute width without a fraction is relative to.
    /// </summary>
    public const double LegacyReferenceWidth = 300 - 16 - HorizontalPagePadding;

    /// <summary>The room for images on a page whose content is <paramref name="pageWidth"/> wide.</summary>
    public static double AvailableWidth(double pageWidth) =>
        double.IsFinite(pageWidth) && pageWidth > HorizontalPagePadding ? pageWidth - HorizontalPagePadding : double.NaN;

    /// <summary>The fraction of the page the image takes, or null for an image shown at its natural size.</summary>
    public static double? Fraction(ImageNoteBlock image)
    {
        if (image.HasValidWidthFraction) return image.WidthFraction;
        if (image.DisplayWidth > 0 && image.NaturalWidth > 0 && image.DisplayWidth < image.NaturalWidth - 0.5)
            return Math.Min(1, image.DisplayWidth / LegacyReferenceWidth);
        return null;
    }

    /// <summary>
    /// The width the image is shown at when <paramref name="available"/> DIPs are free for it
    /// (NaN: unknown, the image's own width is used).
    /// </summary>
    public static double Width(ImageNoteBlock image, double available)
    {
        var natural = image.NaturalWidth > 0 ? image.NaturalWidth : image.DisplayWidth > 0 ? image.DisplayWidth : MinimumWidth;
        if (!double.IsFinite(available) || available <= 0)
            return Math.Max(1, image.DisplayWidth > 0 ? image.DisplayWidth : natural);
        var wanted = Fraction(image) is { } fraction ? fraction * available : natural;
        return Math.Clamp(wanted, Math.Min(MinimumWidth, available), available);
    }

    /// <summary>
    /// The width on an exported page (Word, PDF) with <paramref name="contentWidth"/> room: a chosen
    /// relative size is that fraction of the page (whatever panel it was chosen in); an image saved
    /// without one is exported exactly as before — its saved width, never wider than its picture.
    /// Callers still fit the result into the page.
    /// </summary>
    public static double ExportWidth(ImageNoteBlock image, double contentWidth, double naturalWidth)
    {
        if (image.HasValidWidthFraction) return Math.Max(1, image.WidthFraction!.Value * contentWidth);
        var requested = image.DisplayWidth > 0 ? image.DisplayWidth : naturalWidth;
        return Math.Min(requested, naturalWidth);
    }

    /// <summary>The relative size a resize to <paramref name="width"/> on a page with <paramref name="available"/> room stores.</summary>
    public static double FractionFor(double width, double available) =>
        double.IsFinite(available) && available > 0 ? Math.Clamp(width / available, 0.01, 1) : 1;
}
