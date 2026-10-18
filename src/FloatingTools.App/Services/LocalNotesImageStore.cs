using System.IO;
using System.Windows.Media.Imaging;

namespace FloatingTools.App.Services;

/// <summary>
/// Images and screen captures of notes, kept in the shared Notes asset store
/// (<see cref="NotesAssetStore"/>): the same folder and "{guid}{extension}" names as always,
/// so existing notes and their images are untouched.
/// </summary>
public sealed class LocalNotesImageStore : INotesImageStore
{
    private static readonly HashSet<string> SupportedExtensions = new(
        [".png", ".jpg", ".jpeg", ".bmp"],
        StringComparer.OrdinalIgnoreCase);

    private readonly NotesAssetStore _assets;

    public LocalNotesImageStore(string assetsDirectory)
        : this(new NotesAssetStore(assetsDirectory))
    {
    }

    public LocalNotesImageStore(NotesAssetStore assets) => _assets = assets ?? throw new ArgumentNullException(nameof(assets));

    public async Task<ManagedNoteImage> ImportPngAsync(
        byte[] pngBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length == 0)
        {
            throw new InvalidDataException("The clipboard image is empty.");
        }

        await using var source = new MemoryStream(pngBytes, writable: false);
        var dimensions = ReadDimensions(source);
        source.Position = 0;
        return await WriteManagedCopyAsync(source, ".png", dimensions, cancellationToken);
    }

    public async Task<ManagedNoteImage> ImportFileAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var extension = Path.GetExtension(sourcePath);
        if (!SupportedExtensions.Contains(extension))
        {
            throw new NotSupportedException("Only PNG, JPG/JPEG, and BMP images are supported.");
        }

        await using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var dimensions = ReadDimensions(source);
        source.Position = 0;
        return await WriteManagedCopyAsync(source, extension.ToLowerInvariant(), dimensions, cancellationToken);
    }

    /// <summary>The image's path inside the asset store; empty when its name is not a valid asset name.</summary>
    public string GetAbsolutePath(string assetFileName) => _assets.Resolve(assetFileName) ?? string.Empty;

    public Task DeleteAsync(
        string assetFileName,
        CancellationToken cancellationToken = default) =>
        _assets.DeleteAsync(assetFileName, cancellationToken);

    private async Task<ManagedNoteImage> WriteManagedCopyAsync(
        Stream source,
        string extension,
        (double Width, double Height) dimensions,
        CancellationToken cancellationToken)
    {
        var stored = await _assets.WriteNewAsync(source, extension, cancellationToken);
        return new ManagedNoteImage(
            stored.AssetFileName,
            stored.AbsolutePath,
            dimensions.Width,
            dimensions.Height);
    }

    private static (double Width, double Height) ReadDimensions(Stream stream)
    {
        var decoder = BitmapDecoder.Create(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
        {
            throw new InvalidDataException("The image has invalid dimensions.");
        }

        var dpiX = NormalizeDpi(frame.DpiX);
        var dpiY = NormalizeDpi(frame.DpiY);
        return (
            frame.PixelWidth * 96d / dpiX,
            frame.PixelHeight * 96d / dpiY);
    }

    // PNG stores resolution in whole pixels per metre, so 96 DPI reads back as
    // 96.012. Snap that rounding back to the whole DPI it was written from, so a
    // screenshot keeps exact pixel dimensions instead of a slightly scaled size.
    private static double NormalizeDpi(double dpi)
    {
        if (!double.IsFinite(dpi) || dpi <= 0) return 96;
        var whole = Math.Round(dpi);
        return Math.Abs(dpi - whole) < 0.02 ? whole : dpi;
    }
}
