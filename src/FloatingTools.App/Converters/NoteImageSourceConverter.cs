using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Converters;

/// <summary>
/// N15: a note image's picture, decoded for the size it is shown at. A screenshot shown 360 DIP
/// wide is decoded about that wide (times the display's scale, rounded up to a step of
/// <see cref="Step"/> pixels so small changes reuse the same bitmap), never at its full
/// resolution — a 1920×1080 PNG takes ~1.3 MB on screen instead of ~8 MB. When the image is
/// enlarged, the page widens or the display scale grows, the next step is decoded; when it is
/// shown at (or beyond) its natural size, the whole picture is. The file itself — what export,
/// the image viewer and every later resize read — is never changed. A file that is missing or
/// cannot be decoded gives no picture (the page shows its placeholder).
///
/// The shown size is <see cref="NoteImageLayout"/>'s, for the committed size: while a corner is
/// dragged the bitmap already decoded is stretched, and the new step (if any) is decoded once the
/// drag ends — never on every pointer movement.
///
/// Values: asset path, the image, the page's width, the Image itself (for its display scale);
/// any further values only make the binding re-evaluate (its width, its relative size).
/// </summary>
public sealed class NoteImageSourceConverter : IMultiValueConverter
{
    public const int Step = 256;

    public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[0] is not string { Length: > 0 } path || values[1] is not ImageNoteBlock image) return null;
        var available = NoteImageLayout.AvailableWidth(values[2] is double page ? page : double.NaN);
        var scale = values.Length > 3 && values[3] is Visual visual ? VisualTreeHelper.GetDpi(visual).PixelsPerDip : 1;
        return NoteImageDecoder.Load(path, DecodeWidth(NoteImageLayout.Width(image, available), scale, image.NaturalWidth));
    }

    /// <summary>The width to decode at, in pixels; 0 is the whole picture (it is shown at least at its natural size).</summary>
    public static int DecodeWidth(double shownDips, double pixelsPerDip, double naturalWidth)
    {
        var pixels = Math.Max(1, shownDips) * Math.Max(1, double.IsFinite(pixelsPerDip) ? pixelsPerDip : 1);
        var stepped = (int)Math.Min(int.MaxValue / 2, Math.Ceiling(pixels / Step) * Step);
        return naturalWidth > 0 && stepped >= naturalWidth ? 0 : stepped;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Decoded note pictures, shared while they are on screen: one bitmap per file and decode
/// width, held weakly — a picture no note shows any more is collected like any other bitmap.
/// Files are read through a stream (never WPF's URI image cache, which would keep its own
/// copy) and closed at once.
/// </summary>
public static class NoteImageDecoder
{
    private static readonly Dictionary<(string Path, int Width), WeakReference<BitmapSource>> Cache = [];
    private static readonly object Gate = new();

    /// <summary>Decodes counted (tests and the memory probe).</summary>
    public static int DecodeCount { get; private set; }

    public static BitmapSource? Load(string path, int decodeWidth)
    {
        var key = (path, decodeWidth);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached) && cached.TryGetTarget(out var alive)) return alive;
        }

        if (!File.Exists(path)) return null;
        BitmapImage image;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (decodeWidth > 0) image.DecodePixelWidth = decodeWidth;
            image.EndInit();
            image.Freeze();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidOperationException or FileFormatException or OverflowException)
        {
            return null; // damaged or not a picture: the placeholder shows
        }

        lock (Gate)
        {
            DecodeCount++;
            Cache[key] = new WeakReference<BitmapSource>(image);
            if (Cache.Count > 128)
                foreach (var dead in Cache.Where(entry => !entry.Value.TryGetTarget(out _)).Select(entry => entry.Key).ToList()) Cache.Remove(dead);
        }

        return image;
    }
}
