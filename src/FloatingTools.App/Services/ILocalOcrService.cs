namespace FloatingTools.App.Services;

/// <summary>
/// Local text recognition of a captured image. Nothing leaves the computer. The bundled
/// RapidOCR models read Latin-script text (English and other Latin-alphabet languages,
/// digits, Greek letters and common mathematical and technical symbols); they do not read
/// Hebrew.
/// </summary>
public interface ILocalOcrService : IDisposable
{
    /// <summary>
    /// Recognizes the image. Requests run one at a time; one that is cancelled while it waits
    /// never runs, and one cancelled while it runs stops at the engine's next checkpoint.
    /// </summary>
    Task<OcrRecognition> RecognizeAsync(
        CapturedScreenImage image,
        CancellationToken cancellationToken = default);
}

/// <summary>An OCR engine whose native models can be released while it is idle (diagnostics and tests).</summary>
public interface IOcrEngineLifetime
{
    /// <summary>True while the native models are loaded.</summary>
    bool IsEngineLoaded { get; }

    /// <summary>How many times the models have been loaded (first use and every reload after a release).</summary>
    int LoadCount { get; }

    /// <summary>
    /// Releases the models now if no request is running or waiting. Returns false (and keeps
    /// them) otherwise. The next request loads them again.
    /// </summary>
    bool TryReleaseIdleEngine();
}

public sealed class CapturedScreenImage : IDisposable
{
    private byte[]? _encodedBytes;

    public CapturedScreenImage(byte[] encodedBytes)
    {
        ArgumentNullException.ThrowIfNull(encodedBytes);
        if (encodedBytes.Length == 0)
        {
            throw new ArgumentException("Captured image data cannot be empty.", nameof(encodedBytes));
        }

        _encodedBytes = encodedBytes;
    }

    public ReadOnlyMemory<byte> Data => _encodedBytes
        ?? throw new ObjectDisposedException(nameof(CapturedScreenImage));

    public void Dispose()
    {
        var bytes = Interlocked.Exchange(ref _encodedBytes, null);
        if (bytes is not null)
        {
            Array.Clear(bytes);
        }
    }
}
