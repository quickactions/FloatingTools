namespace FloatingTools.App.Services;

/// <summary>
/// Region selection and raw pixel capture, without OCR. Uses the same overlay,
/// window suspension, and CaptureStarting/CaptureFinished lifecycle as screen text.
/// </summary>
public interface IScreenImageCaptureService
{
    Task<ScreenImageCaptureResult> CaptureImageAsync(
        CancellationToken cancellationToken = default);
}

public enum ScreenImageCaptureStatus
{
    Captured,
    Cancelled,
    Failed
}

/// <summary>Owns the captured image; dispose it when the pixels are no longer needed.</summary>
public sealed class ScreenImageCaptureResult : IDisposable
{
    private ScreenImageCaptureResult(ScreenImageCaptureStatus status, CapturedScreenImage? image)
    {
        Status = status;
        Image = image;
    }

    public ScreenImageCaptureStatus Status { get; }

    public CapturedScreenImage? Image { get; }

    public static ScreenImageCaptureResult Captured(CapturedScreenImage image) =>
        new(ScreenImageCaptureStatus.Captured, image ?? throw new ArgumentNullException(nameof(image)));

    public static ScreenImageCaptureResult Cancelled() => new(ScreenImageCaptureStatus.Cancelled, null);

    public static ScreenImageCaptureResult Failed() => new(ScreenImageCaptureStatus.Failed, null);

    public void Dispose() => Image?.Dispose();
}

public sealed class UnavailableScreenImageCaptureService : IScreenImageCaptureService
{
    public Task<ScreenImageCaptureResult> CaptureImageAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ScreenImageCaptureResult.Failed());
}
