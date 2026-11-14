using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloatingTools.App.Services;

/// <summary>
/// Where the reader was in one Notes document (N13): the page at the top of the reader and how
/// far down it (0–1), and the zoom when the user chose one (null = fit width).
/// </summary>
public sealed record PdfReadingPosition(int PageIndex, double PageOffset, double? Zoom)
{
    public static PdfReadingPosition Start { get; } = new(0, 0, null);
}

/// <summary>Lightweight per-document reader state, keyed by the Document block's id.</summary>
public interface INotesReaderStateStore
{
    Task<PdfReadingPosition?> GetAsync(Guid documentId, string assetFileName, CancellationToken cancellationToken = default);
    Task SetAsync(Guid documentId, string assetFileName, PdfReadingPosition position, CancellationToken cancellationToken = default);
    /// <summary>Forgets every position for a Notes copy that no longer exists.</summary>
    Task ForgetAssetAsync(string assetFileName, CancellationToken cancellationToken = default);
}

public sealed class NullNotesReaderStateStore : INotesReaderStateStore
{
    public Task<PdfReadingPosition?> GetAsync(Guid documentId, string assetFileName, CancellationToken cancellationToken = default) =>
        Task.FromResult<PdfReadingPosition?>(null);

    public Task SetAsync(Guid documentId, string assetFileName, PdfReadingPosition position, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ForgetAssetAsync(string assetFileName, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// The reader state file, <c>notes-reader-state.json</c> beside notes.json — deliberately not
/// notes.json itself: reading never marks a note as edited, never enters undo history, and
/// older builds never see it. It holds only positions (no text, no bitmaps, no paths), keeps
/// unknown properties written by newer builds, is written atomically and at most every few
/// seconds while reading, and is capped to the most recently read documents. A damaged file
/// is ignored (positions start over), never fatal.
/// </summary>
public sealed class JsonNotesReaderStateStore : INotesReaderStateStore, IDisposable
{
    public const int MaxDocuments = 500;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<DateTimeOffset> _now;
    private StateFile? _state;

    public JsonNotesReaderStateStore(string path, Func<DateTimeOffset>? now = null)
    {
        _path = Path.GetFullPath(path);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<PdfReadingPosition?> GetAsync(Guid documentId, string assetFileName, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!state.Documents.TryGetValue(documentId.ToString("N"), out var entry)
                || !string.Equals(entry.Asset, assetFileName, StringComparison.OrdinalIgnoreCase))
                return null;
            return Sanitize(entry);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAsync(Guid documentId, string assetFileName, PdfReadingPosition position, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var key = documentId.ToString("N");
            state.Documents.TryGetValue(key, out var existing);
            state.Documents[key] = new DocumentEntry
            {
                Asset = assetFileName,
                Page = Math.Max(0, position.PageIndex),
                Offset = Math.Round(Math.Clamp(double.IsFinite(position.PageOffset) ? position.PageOffset : 0, 0, 1), 4),
                Zoom = position.Zoom is { } zoom && double.IsFinite(zoom) ? Math.Round(zoom, 4) : null,
                Updated = _now(),
                ExtensionData = existing?.ExtensionData
            };
            foreach (var stale in state.Documents.OrderByDescending(pair => pair.Value.Updated).Skip(MaxDocuments).Select(pair => pair.Key).ToList())
                state.Documents.Remove(stale);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ForgetAssetAsync(string assetFileName, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var gone = state.Documents.Where(pair => string.Equals(pair.Value.Asset, assetFileName, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key).ToList();
            if (gone.Count == 0) return;
            foreach (var key in gone) state.Documents.Remove(key);
            await SaveAsync(state, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PdfReadingPosition Sanitize(DocumentEntry entry) =>
        new(Math.Max(0, entry.Page), Math.Clamp(double.IsFinite(entry.Offset) ? entry.Offset : 0, 0, 1),
            entry.Zoom is { } zoom && double.IsFinite(zoom) && zoom > 0 ? zoom : null);

    private async Task<StateFile> LoadAsync(CancellationToken cancellationToken)
    {
        if (_state is not null) return _state;
        try
        {
            if (File.Exists(_path))
            {
                await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                _state = await JsonSerializer.DeserializeAsync<StateFile>(stream, Options, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _state = null; // damaged or unreadable: positions start over
        }

        _state ??= new StateFile();
        _state.Documents ??= [];
        return _state;
    }

    private async Task SaveAsync(StateFile state, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, Options);
            await AtomicFile.WriteAllBytesAsync(_path, bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A reading position is a convenience: failing to save it never disturbs reading.
        }
    }

    public void Dispose() => _gate.Dispose();

    private sealed class StateFile
    {
        public string FormatVersion { get; set; } = "1.0";
        public Dictionary<string, DocumentEntry> Documents { get; set; } = [];

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    private sealed class DocumentEntry
    {
        public string Asset { get; set; } = string.Empty;
        public int Page { get; set; }
        public double Offset { get; set; }
        public double? Zoom { get; set; }
        public DateTimeOffset Updated { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }
}
