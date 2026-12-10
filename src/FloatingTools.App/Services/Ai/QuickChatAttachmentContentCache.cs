namespace FloatingTools.App.Services.Ai;

/// <summary>
/// In-memory, session-scoped cache of Quick Chat image attachments' encoded content (Base64),
/// keyed by the attachment's immutable managed asset file name, so an image is not re-read
/// and re-encoded for every request of a conversation. Bounded (least recently used entries
/// leave first) so switching between many conversations never grows it without limit;
/// nothing here is persisted. Callers <see cref="Remove"/> an entry when its image is deleted.
/// </summary>
public sealed class QuickChatAttachmentContentCache
{
    /// <summary>Recent images kept encoded (three images in each of the last few turns).</summary>
    public const int Capacity = 12;

    private readonly BoundedLruCache<string, CachedImage> _base64ByAssetFileName =
        new(Capacity, StringComparer.OrdinalIgnoreCase);

    public int Count => _base64ByAssetFileName.Count;

    public bool TryGetBase64(string assetFileName, out string base64) => TryGetImage(assetFileName, out base64, out _, out _);

    public void SetBase64(string assetFileName, string base64) => SetImage(assetFileName, base64, 0, 0);

    /// <summary>The image as it is sent (already scaled down when needed) and its size in pixels (0 when not known).</summary>
    public bool TryGetImage(string assetFileName, out string base64, out int pixelWidth, out int pixelHeight)
    {
        if (_base64ByAssetFileName.TryGetValue(assetFileName, out var value))
        {
            (base64, pixelWidth, pixelHeight) = (value.Base64, value.PixelWidth, value.PixelHeight);
            return true;
        }

        (base64, pixelWidth, pixelHeight) = (string.Empty, 0, 0);
        return false;
    }

    public void SetImage(string assetFileName, string base64, int pixelWidth, int pixelHeight) =>
        _base64ByAssetFileName.Set(assetFileName, new CachedImage(base64, pixelWidth, pixelHeight));

    private sealed record CachedImage(string Base64, int PixelWidth, int PixelHeight);


    public void Remove(string assetFileName) => _base64ByAssetFileName.Remove(assetFileName);

    public void Clear() => _base64ByAssetFileName.Clear();
}
