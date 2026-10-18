using System.IO;
using System.Text;

namespace FloatingTools.App.Services;

/// <summary>A document copied into the Notes asset store.</summary>
public sealed record ManagedNoteDocument(string AssetFileName, string AbsolutePath, string FileName, long Size);

/// <summary>A document that could not be added or opened, with what to tell the user (one sentence).</summary>
public sealed class NoteDocumentException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// N9: documents a note owns. A document is added by copying a file into the Notes asset
/// store (the original is only read, never moved or changed); afterwards the note refers to
/// its copy by asset name alone.
/// </summary>
public interface INotesDocumentStore
{
    /// <summary>Copies a PDF into the store; throws <see cref="NoteDocumentException"/> with a short reason.</summary>
    Task<ManagedNoteDocument> ImportPdfAsync(string sourcePath, CancellationToken cancellationToken = default);

    /// <summary>The stored copy's path, or null when the name is not an asset of this store.</summary>
    string? Resolve(string assetFileName);
}

public sealed class LocalNotesDocumentStore(NotesAssetStore assets) : INotesDocumentStore
{
    public const string PdfExtension = ".pdf";

    // A PDF begins with "%PDF-" within its first KB (ISO 32000 allows leading bytes).
    private const int SignatureWindow = 1024;
    private static readonly byte[] PdfSignature = Encoding.ASCII.GetBytes("%PDF-");

    public async Task<ManagedNoteDocument> ImportPdfAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!string.Equals(Path.GetExtension(sourcePath), PdfExtension, StringComparison.OrdinalIgnoreCase))
            throw new NoteDocumentException("Only PDF files can be added.");

        try
        {
            if (!File.Exists(sourcePath)) throw new NoteDocumentException("The file could not be found.");
            await using var source = new FileStream(
                sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (!await HasPdfSignatureAsync(source, cancellationToken).ConfigureAwait(false))
                throw new NoteDocumentException("The file is not a PDF document.");
            source.Position = 0;
            var stored = await assets.WriteNewAsync(source, PdfExtension, cancellationToken).ConfigureAwait(false);
            return new ManagedNoteDocument(stored.AssetFileName, stored.AbsolutePath, Path.GetFileName(sourcePath), stored.Length);
        }
        catch (NoteDocumentException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException exception) when (IsDiskFull(exception))
        {
            throw new NoteDocumentException("There is not enough disk space to add the document.", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            throw new NoteDocumentException("The file could not be read.", exception);
        }
    }

    public string? Resolve(string assetFileName) => assets.Resolve(assetFileName);

    private static async Task<bool> HasPdfSignatureAsync(Stream source, CancellationToken cancellationToken)
    {
        var buffer = new byte[SignatureWindow];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await source.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            read += count;
        }

        return buffer.AsSpan(0, read).IndexOf(PdfSignature) >= 0;
    }

    // ERROR_DISK_FULL (112) and ERROR_HANDLE_DISK_FULL (39), as HRESULTs.
    private static bool IsDiskFull(IOException exception) =>
        (exception.HResult & 0xFFFF) is 112 or 39;
}

/// <summary>No document storage (tests and views without the app): nothing can be added.</summary>
public sealed class NullNotesDocumentStore : INotesDocumentStore
{
    public Task<ManagedNoteDocument> ImportPdfAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        throw new NoteDocumentException("Documents cannot be added here.");

    public string? Resolve(string assetFileName) => null;
}
