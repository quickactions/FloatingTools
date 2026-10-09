using System.IO;
using System.Text;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Persistence.Migration;

namespace FloatingTools.App.Services;

public sealed class JsonNotesStore(string storagePath) : INotesStore
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private static readonly JsonSerializerOptions Options =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // Set when an existing file could not be read. Saving would replace notes this
    // build does not understand (for example a block type from a newer version).
    private volatile bool _writesBlocked;

    /// <summary>
    /// Loads the notes. A missing or blank file is an empty collection; an existing
    /// file that cannot be read throws <see cref="NotesLoadException"/> and blocks
    /// every later save from this store, so the original is never overwritten.
    /// </summary>
    public async Task<NotesStorageState> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(storagePath))
            {
                return new NotesStorageState();
            }

            var json = await File.ReadAllTextAsync(
                storagePath, Encoding.UTF8, cancellationToken);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new NotesStorageState();
            }

            var state = JsonSerializer.Deserialize<NotesStorageState>(json, Options)
                ?? new NotesStorageState();
            return NotesMigrationPipeline.Apply(state);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            _writesBlocked = true;
            throw new NotesLoadException(
                "The notes file could not be read and was left unchanged.",
                PreserveUnreadableCopy(),
                exception);
        }
    }

    public async Task SaveAsync(
        NotesStorageState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_writesBlocked)
        {
            throw new InvalidOperationException(
                "Notes cannot be saved because the existing notes file could not be read.");
        }

        await _writeLock.WaitAsync(cancellationToken);
        var directory = Path.GetDirectoryName(storagePath);
        var temporaryPath = storagePath + ".tmp";
        try
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(state, Options);
            await File.WriteAllTextAsync(
                temporaryPath,
                json,
                new UTF8Encoding(false),
                cancellationToken);
            File.Move(temporaryPath, storagePath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporaryPath); } catch { }
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // A recovery copy beside the original; the original itself is never moved.
    private string? PreserveUnreadableCopy()
    {
        try
        {
            var directory = Path.GetDirectoryName(storagePath) ?? string.Empty;
            var copyPath = Path.Combine(
                directory,
                $"{Path.GetFileNameWithoutExtension(storagePath)}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(storagePath)}");
            if (!File.Exists(copyPath))
            {
                File.Copy(storagePath, copyPath, overwrite: false);
            }

            return copyPath;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return null;
        }
    }
}
