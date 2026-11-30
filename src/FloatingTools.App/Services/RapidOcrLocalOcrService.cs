using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;

namespace FloatingTools.App.Services;

/// <summary>How the RapidOCR engine runs. <see cref="Default"/> is what FloatingTools ships.</summary>
/// <param name="IntraOpThreads">ONNX Runtime threads per inference.</param>
/// <param name="RecognitionParallelism">Line crops recognized at the same time.</param>
/// <param name="IdleRelease">How long the models stay loaded after the last request.</param>
public sealed record RapidOcrEngineOptions(int IntraOpThreads, int RecognitionParallelism, TimeSpan IdleRelease)
{
    /// <summary>
    /// Measured on a 12-thread hybrid laptop CPU (2 performance + 8 efficiency cores): ONNX
    /// Runtime's default (one intra-op thread per logical processor) combined with two parallel
    /// recognitions oversubscribed the CPU and was 3–8× slower on short captures than a few
    /// fixed threads. A quarter of the logical processors (1–3) with two parallel
    /// recognitions was consistently among the fastest settings and leaves the rest of the
    /// machine responsive. The models are released after two minutes without a request:
    /// reloading costs about half a second on the next capture, keeping them costs tens to
    /// hundreds of MB (the measurements are in the README).
    /// </summary>
    public static RapidOcrEngineOptions Default { get; } = new(
        IntraOpThreads: Math.Clamp(Environment.ProcessorCount / 4, 1, 3),
        RecognitionParallelism: 2,
        IdleRelease: TimeSpan.FromMinutes(2));
}

/// <summary>
/// Local OCR with the bundled PP-OCRv5 models through RapidOcrNet and ONNX Runtime. The models
/// load on the first request and are released after <see cref="RapidOcrEngineOptions.IdleRelease"/>
/// without one. Requests are serialized (one engine, one request at a time); a release never
/// happens while a request is running or waiting, because it takes the same gate.
/// </summary>
public sealed class RapidOcrLocalOcrService : ILocalOcrService, IOcrEngineLifetime
{
    private const string DetectorModel = "ch_PP-OCRv5_mobile_det.onnx";
    private const string ClassifierModel = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx";
    private const string RecognizerModel = "latin_PP-OCRv5_rec_mobile_infer.onnx";
    private const string DictionaryFile = "ppocrv5_latin_dict.txt";

    private readonly string _modelsDirectory;
    private readonly RapidOcrEngineOptions _options;
    private readonly RapidOcrOptions _recognitionOptions;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IdleReleaseTimer _idleRelease;
    private RapidOcr? _ocr;
    private SessionOptions? _sessionOptions;
    private int _pending;
    private int _loadCount;
    private volatile bool _disposed;

    public RapidOcrLocalOcrService(string modelsDirectory)
        : this(modelsDirectory, RapidOcrEngineOptions.Default)
    {
    }

    public RapidOcrLocalOcrService(
        string modelsDirectory,
        RapidOcrEngineOptions options,
        TimeProvider? time = null)
    {
        _modelsDirectory = modelsDirectory
            ?? throw new ArgumentNullException(nameof(modelsDirectory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.IntraOpThreads < 1 || options.RecognitionParallelism < 1)
            throw new ArgumentOutOfRangeException(nameof(options));
        _recognitionOptions = RapidOcrOptions.Default with
        {
            RecMaxDegreeOfParallelism = options.RecognitionParallelism
        };
        _idleRelease = new IdleReleaseTimer(options.IdleRelease, () => TryReleaseIdleEngine(), time);
    }

    public bool IsEngineLoaded => Volatile.Read(ref _ocr) is not null;

    public int LoadCount => Volatile.Read(ref _loadCount);

    /// <summary>Requests running or waiting for the engine.</summary>
    internal int PendingRequests => Volatile.Read(ref _pending);

    internal bool IsIdleReleaseScheduled => _idleRelease.IsScheduled;

    public async Task<OcrRecognition> RecognizeAsync(
        CapturedScreenImage image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var bytes = image.Data.ToArray();
        Interlocked.Increment(ref _pending);
        _idleRelease.Cancel();
        var entered = false;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await Task.Run(() => Recognize(bytes, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            Array.Clear(bytes);
            if (entered) _gate.Release();
            if (Interlocked.Decrement(ref _pending) == 0 && !_disposed && IsEngineLoaded)
            {
                _idleRelease.Restart();
            }
        }
    }

    private OcrRecognition Recognize(byte[] encodedImage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var total = Stopwatch.StartNew();
        var initialization = EnsureInitialized();

        var decodeStart = Stopwatch.GetTimestamp();
        using var decoded = SKBitmap.Decode(encodedImage)
            ?? throw new InvalidDataException("The captured image could not be decoded as a bitmap.");
        using var opaque = CreateOpaqueBitmapIfNeeded(decoded);
        var decode = Stopwatch.GetElapsedTime(decodeStart).TotalMilliseconds;
        cancellationToken.ThrowIfCancellationRequested();

        var result = _ocr!.Detect(opaque ?? decoded, _recognitionOptions, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var compositionStart = Stopwatch.GetTimestamp();
        var (text, lines) = OcrTextLayout.Compose(result.TextBlocks.Select(ToRawLine));
        var composition = Stopwatch.GetElapsedTime(compositionStart).TotalMilliseconds;
        total.Stop();
        return new OcrRecognition(
            text,
            lines,
            new OcrRecognitionTimings(
                decode,
                initialization,
                result.DbNetTime,
                result.TextBlocks.Sum(block => block.AngleTime),
                result.TextBlocks.Sum(block => block.CrnnTime),
                composition,
                total.Elapsed.TotalMilliseconds));
    }

    private static OcrRawLine ToRawLine(TextBlock block)
    {
        var points = block.BoxPoints ?? [];
        var bounds = points.Length == 0
            ? OcrBounds.Empty
            : new OcrBounds(
                points.Min(point => point.X),
                points.Min(point => point.Y),
                points.Max(point => point.X) - points.Min(point => point.X),
                points.Max(point => point.Y) - points.Min(point => point.Y));
        var scores = block.CharScores;
        var confidence = scores is { Length: > 0 } ? scores.Average() : 0;
        return new OcrRawLine(block.Text ?? string.Empty, confidence, bounds);
    }

    /// <returns>Milliseconds spent loading the models (0 when they were loaded).</returns>
    private double EnsureInitialized()
    {
        if (_ocr is not null)
        {
            return 0;
        }

        var started = Stopwatch.GetTimestamp();
        var detectorPath = RequireModel(DetectorModel);
        var classifierPath = RequireModel(ClassifierModel);
        var recognizerPath = RequireModel(RecognizerModel);
        var dictionaryPath = RequireModel(DictionaryFile);

        var sessionOptions = RapidOcr.GetDefaultSessionOptions(_options.IntraOpThreads);
        // Screen captures differ in size every time. ONNX Runtime's CPU arena keeps the
        // largest buffers it ever needed and the memory-pattern planner caches per shape, so
        // with them on, private memory grew from ~110 MB to ~590 MB over 20 mixed captures in
        // the measurements; with them off it stayed around 260 MB at the same speed.
        sessionOptions.EnableCpuMemArena = false;
        sessionOptions.EnableMemoryPattern = false;
        var ocr = new RapidOcr();
        try
        {
            ocr.InitModels(
                detectorPath,
                classifierPath,
                recognizerPath,
                dictionaryPath,
                sessionOptions);
            _sessionOptions = sessionOptions;
            Volatile.Write(ref _ocr, ocr);
            Interlocked.Increment(ref _loadCount);
            return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        catch
        {
            ocr.Dispose();
            sessionOptions.Dispose();
            throw;
        }
    }

    public bool TryReleaseIdleEngine()
    {
        if (!_gate.Wait(0))
        {
            return false;
        }

        try
        {
            if (Volatile.Read(ref _pending) != 0 || _ocr is null)
            {
                return false;
            }

            ReleaseEngine();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Called only while holding the gate (or after disposal, when nothing can run).
    private void ReleaseEngine()
    {
        var ocr = Interlocked.Exchange(ref _ocr, null);
        ocr?.Dispose();
        _sessionOptions?.Dispose();
        _sessionOptions = null;
    }

    private string RequireModel(string fileName)
    {
        var path = Path.Combine(_modelsDirectory, fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The RapidOCR model file is missing: {path}",
                path);
        }

        return path;
    }

    /// <summary>
    /// Screen-capture BMPs carry an unused (zero) alpha channel, which Skia decodes as
    /// transparent pixels. RapidOCR needs visible pixels, so the colour channels are kept and
    /// alpha is forced opaque, without any other preprocessing. A span copy replaces the
    /// former per-pixel GetPixel/SetPixel loop.
    /// </summary>
    internal static SKBitmap? CreateOpaqueBitmapIfNeeded(SKBitmap source)
    {
        if (source.AlphaType == SKAlphaType.Opaque)
        {
            return null;
        }

        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var opaque = new SKBitmap(info);
        if (source.ColorType == SKColorType.Bgra8888 && source.AlphaType == SKAlphaType.Unpremul)
        {
            var from = source.GetPixelSpan();
            var to = opaque.GetPixelSpan();
            var sourceRow = source.RowBytes;
            var targetRow = opaque.RowBytes;
            var rowLength = source.Width * 4;
            for (var y = 0; y < source.Height; y++)
            {
                var sourceLine = from.Slice(y * sourceRow, rowLength);
                var targetLine = to.Slice(y * targetRow, rowLength);
                sourceLine.CopyTo(targetLine);
                var pixels = MemoryMarshal.Cast<byte, uint>(targetLine);
                for (var x = 0; x < pixels.Length; x++) pixels[x] |= 0xFF000000u; // BGRA little-endian: A is the high byte
            }

            return opaque;
        }

        // Any other layout (rare): convert through Skia, unpremultiplying each pixel.
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var color = source.GetPixel(x, y);
                opaque.SetPixel(x, y, new SKColor(color.Red, color.Green, color.Blue));
            }
        }

        return opaque;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _idleRelease.Dispose();
        // Wait for a running request to finish its native call before freeing the models. If it
        // does not finish (the process is exiting anyway), the models are left to the OS rather
        // than freed under a running inference.
        if (_gate.Wait(TimeSpan.FromSeconds(10)))
        {
            ReleaseEngine();
            // Waiting requests now enter, see the disposal and fail instead of waiting forever.
            _gate.Release();
        }
    }
}
