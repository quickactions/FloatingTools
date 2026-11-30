using FloatingTools.App.Services;

namespace FloatingTools.App.Models;

public enum ScreenTextCaptureStatus
{
    Success,
    Cancelled,
    NoText,
    Failed
}

/// <summary>
/// The outcome of one screen-text capture. <see cref="Text"/> is the recognized text in
/// reading order; <see cref="Recognition"/> keeps the recognized lines and stage timings.
/// </summary>
public sealed record ScreenTextCaptureResult(
    ScreenTextCaptureStatus Status,
    string? Text = null,
    bool SelectionCompleted = false,
    OcrRecognition? Recognition = null)
{
    public static ScreenTextCaptureResult Success(string text) =>
        new(ScreenTextCaptureStatus.Success, text, SelectionCompleted: true);

    public static ScreenTextCaptureResult Success(OcrRecognition recognition) =>
        new(ScreenTextCaptureStatus.Success, recognition.Text, SelectionCompleted: true, recognition);

    public static ScreenTextCaptureResult Cancelled() =>
        new(ScreenTextCaptureStatus.Cancelled);

    public static ScreenTextCaptureResult NoText() =>
        new(ScreenTextCaptureStatus.NoText, SelectionCompleted: true);

    public static ScreenTextCaptureResult Failed() =>
        new(ScreenTextCaptureStatus.Failed);
}
