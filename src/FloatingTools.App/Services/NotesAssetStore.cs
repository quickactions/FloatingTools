using System.IO;

namespace FloatingTools.App.Services;

/// <summary>A file just written into the Notes asset store.</summary>
public sealed record StoredNoteAsset(string AssetFileName, string AbsolutePath, long Length);

/// <summary>
/// N9: the one store for every file a note owns — images, screen captures, documents — in a
/// single folder (notes-assets), each named "{guid}{extension}". Notes refer to an asset by
/// that name only, never by a path, and every name read from notes.json is treated as
/// untrusted: it resolves only when it is a plain file name inside the store.
///
/// Writes are atomic: a new asset is streamed to a temporary ".partial" file in the store and
/// renamed to its final name only once it is complete, so a final name always holds a whole
/// file and a failed write leaves nothing behind. Which assets may be deleted is decided by
/// the Notes view model (references, undo history, data of newer builds); this store only
/// deletes what it is told to, and only inside itself.
/// </summary>
public sealed class NotesAssetStore
{
    private const string PartialExtension = ".partial";
    private const int CopyBufferSize = 81920;
    private static readonly TimeSpan StalePartialAge = TimeSpan.FromDays(1);
    private readonly string _root;

    public NotesAssetStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    /// <summary>The store's folder.</summary>
    public string Root => _root;

    /// <summary>
    /// Whether <paramref name="assetFileName"/> can name an asset: a single plain file name —
    /// no folder, drive, "." or "..", no characters Windows does not allow in a name.
    /// </summary>
    public static bool IsValidAssetFileName(string? assetFileName)
    {
        if (string.IsNullOrWhiteSpace(assetFileName) || assetFileName.Length > 255) return false;
        if (assetFileName is "." or ".." || assetFileName.Trim() != assetFileName) return false;
        if (assetFileName.EndsWith('.') || assetFileName.EndsWith(PartialExtension, StringComparison.OrdinalIgnoreCase)) return false;
        if (assetFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return assetFileName.IndexOfAny(['/', '\\', ':']) < 0 && !Path.IsPathRooted(assetFileName);
    }

    /// <summary>
    /// The absolute path of <paramref name="assetFileName"/> inside the store, or null when the
    /// name is not a valid asset name (a traversal, a rooted path, a malformed value).
    /// </summary>
    public string? Resolve(string? assetFileName)
    {
        if (!IsValidAssetFileName(assetFileName)) return null;
        var path = Path.GetFullPath(Path.Combine(_root, assetFileName!));
        return string.Equals(Path.GetDirectoryName(path), _root, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    /// <summary>Whether the asset exists in the store.</summary>
    public bool Exists(string? assetFileName) => Resolve(assetFileName) is { } path && File.Exists(path);

    /// <summary>
    /// Streams <paramref name="source"/> into a new asset with <paramref name="extension"/>
    /// (".png", ".pdf"), atomically. On any failure nothing is left in the store.
    /// </summary>
    public async Task<StoredNoteAsset> WriteNewAsync(Stream source, string extension, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalized = NormalizeExtension(extension);
        Directory.CreateDirectory(_root);
        RemoveStalePartials();
        var assetFileName = $"{Guid.NewGuid():N}{normalized}";
        var finalPath = Path.Combine(_root, assetFileName);
        var partialPath = finalPath + PartialExtension;
        try
        {
            long length;
            await using (var destination = new FileStream(
                             partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(destination, CopyBufferSize, cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                destination.Flush(flushToDisk: true);
                length = destination.Length;
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partialPath, finalPath, overwrite: false);
            return new StoredNoteAsset(assetFileName, finalPath, length);
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }
    }

    /// <summary>Copies the file at <paramref name="sourcePath"/> into a new asset; the source is only read.</summary>
    public async Task<StoredNoteAsset> CopyFileAsync(string sourcePath, string extension, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await WriteNewAsync(source, extension, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the asset when it exists; an invalid name deletes nothing.</summary>
    public Task DeleteAsync(string? assetFileName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Resolve(assetFileName) is { } path && File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private static string NormalizeExtension(string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        var normalized = (extension.StartsWith('.') ? extension : "." + extension).ToLowerInvariant();
        if (normalized.Length < 2 || !IsValidAssetFileName("x" + normalized))
            throw new ArgumentException("Not a usable file extension.", nameof(extension));
        return normalized;
    }

    // A ".partial" file is only ever an interrupted write (a crash mid-copy): old ones are removed.
    private void RemoveStalePartials()
    {
        try
        {
            foreach (var partial in Directory.EnumerateFiles(_root, "*" + PartialExtension))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(partial) > StalePartialAge) TryDelete(partial);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
