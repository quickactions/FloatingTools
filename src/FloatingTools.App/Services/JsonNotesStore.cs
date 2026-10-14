using System.IO;
using System.Text;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Notes.Persistence.Migration;

namespace FloatingTools.App.Services;

/// <summary>
/// notes.json. Three kinds of file are kept apart:
///
/// - Malformed or unreadable: <see cref="NotesLoadException"/>, a recovery copy, and no
///   save for the rest of the session, so the original is never replaced.
/// - A newer MAJOR format (see <see cref="NotesFormat"/>): readable when possible, marked
///   <see cref="NotesStorageState.IsReadOnlyFutureFormat"/>, and never written.
/// - A supported format holding blocks or properties from a newer build: read and written
///   normally; what this build does not understand is kept and written back unchanged.
///
/// The first save that raises an existing file's format version first copies the file,
/// byte for byte, to "{name}.before-format-{version}{extension}" (once; never replaced).
/// </summary>
public sealed class JsonNotesStore(string storagePath) : INotesStore
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private static readonly JsonSerializerOptions Options = NotesCompatibility.CreateSerializerOptions();

    // Set when an existing file could not be read. Saving would replace notes this
    // build does not understand.
    private volatile bool _writesBlocked;

    // Set when the file declares a newer major format: reading only.
    private volatile bool _futureFormat;

    // The format of the file as last read; null until a file with content was read.
    private NotesFormat? _loadedFormat;

    /// <summary>
    /// Loads the notes. A missing or blank file is an empty collection; a file that cannot
    /// be read throws <see cref="NotesLoadException"/> and blocks every later save from
    /// this store; a newer major format loads read-only and blocks every later save.
    /// </summary>
    public async Task<NotesStorageState> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        string json;
        try
        {
            if (!File.Exists(storagePath))
            {
                return new NotesStorageState();
            }

            json = await File.ReadAllTextAsync(storagePath, Encoding.UTF8, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Unreadable(exception);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return new NotesStorageState();
        }

        NotesFormat format;
        try
        {
            format = NotesFormat.Peek(Encoding.UTF8.GetBytes(json));
        }
        catch (JsonException exception)
        {
            throw Unreadable(exception);
        }

        if (!format.IsSupported)
        {
            // Not corrupt: written by a newer build. Show what can be shown; never write.
            _futureFormat = true;
            NotesStorageState state;
            try
            {
                state = NotesMigrationPipeline.Apply(
                    JsonSerializer.Deserialize<NotesStorageState>(json, Options) ?? new NotesStorageState());
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                state = new NotesStorageState();
            }

            state.IsReadOnlyFutureFormat = true;
            return state;
        }

        try
        {
            var state = JsonSerializer.Deserialize<NotesStorageState>(json, Options)
                ?? new NotesStorageState();
            _loadedFormat = format;
            return NotesMigrationPipeline.Apply(state);
        }
        catch (Exception exception) when (
            exception is JsonException
            or NotSupportedException)
        {
            throw Unreadable(exception);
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

        if (_futureFormat || state.IsReadOnlyFutureFormat)
        {
            throw new InvalidOperationException(
                "Notes cannot be saved because they were created by a newer version of FloatingTools.");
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

            var target = NotesFormat.ToWrite(_loadedFormat ?? NotesFormat.Current);
            if (_loadedFormat is { } loaded && loaded < target)
            {
                // Throws (and nothing is written) when the copy cannot be made.
                BackUpBeforeUpgrade(target);
            }

            var json = JsonSerializer.Serialize(WithFormat(state, target), Options);
            await File.WriteAllTextAsync(
                temporaryPath,
                json,
                new UTF8Encoding(false),
                cancellationToken);
            File.Move(temporaryPath, storagePath, overwrite: true);
            _loadedFormat = target;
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

    /// <summary>The once-per-upgrade copy of the file being upgraded to <paramref name="target"/>.</summary>
    public string BackupPathFor(NotesFormat target) =>
        Path.Combine(
            Path.GetDirectoryName(storagePath) ?? string.Empty,
            $"{Path.GetFileNameWithoutExtension(storagePath)}.before-format-{target}{Path.GetExtension(storagePath)}");

    private void BackUpBeforeUpgrade(NotesFormat target)
    {
        var backupPath = BackupPathFor(target);
        if (File.Exists(backupPath) || !File.Exists(storagePath))
        {
            return;
        }

        try
        {
            File.Copy(storagePath, backupPath, overwrite: false);
        }
        catch (IOException) when (File.Exists(backupPath))
        {
            // Another writer made it first: the existing copy is the one to keep.
        }
    }

    // The written root: everything kept from the file, with this build's format version.
    private static NotesStorageState WithFormat(NotesStorageState state, NotesFormat format)
    {
        var extension = NotesCompatibility.Copy(state.ExtensionData)
            ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var key in extension.Keys.Where(key => key.Equals(NotesFormat.PropertyName, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            extension.Remove(key);
        }

        extension[NotesFormat.PropertyName] = format.ToJson();
        return new NotesStorageState
        {
            Notes = state.Notes,
            LastOpenedNoteId = state.LastOpenedNoteId,
            ExtensionData = extension,
        };
    }

    private NotesLoadException Unreadable(Exception exception)
    {
        _writesBlocked = true;
        return new NotesLoadException(
            "The notes file could not be read and was left unchanged.",
            PreserveUnreadableCopy(),
            exception);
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
