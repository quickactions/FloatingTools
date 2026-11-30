using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Operations;

/// <summary>Text recognized from a screen region. <see cref="SelectionCompleted"/>: the user finished selecting (also when nothing was found).</summary>
public sealed record CapturedScreenText(string Text, OcrRecognition? Recognition, bool SelectionCompleted);

/// <summary>
/// Screen text capture as an application operation: the user selects a region, the local OCR
/// engine reads it. Nothing leaves the machine here; translating the text is a separate,
/// explicit operation (<see cref="TranslationOperations"/>).
/// </summary>
public sealed class ScreenTextOperations
{
    public const string NoTextMessage = "No text detected.";
    public const string FailedMessage = "Could not read text from the selected area.";

    private readonly IScreenTextCaptureService _capture;

    public ScreenTextOperations(IScreenTextCaptureService capture)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
    }

    public async Task<OperationResult<CapturedScreenText>> CaptureTextAsync(CancellationToken cancellationToken = default)
    {
        ScreenTextCaptureResult result;
        try
        {
            result = await _capture.CaptureTextAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return OperationResult<CapturedScreenText>.Cancelled();
        }
        catch (Exception)
        {
            return OperationResult<CapturedScreenText>.Failure(OperationStatus.Failed, FailedMessage);
        }

        var value = new CapturedScreenText(result.Text ?? string.Empty, result.Recognition, result.SelectionCompleted);
        return result.Status switch
        {
            ScreenTextCaptureStatus.Success when !string.IsNullOrWhiteSpace(result.Text) =>
                OperationResult<CapturedScreenText>.Success(value),
            ScreenTextCaptureStatus.Success or ScreenTextCaptureStatus.NoText =>
                new(OperationStatus.NothingFound, value, NoTextMessage),
            ScreenTextCaptureStatus.Cancelled => new(OperationStatus.Cancelled, value, "Cancelled."),
            _ => new(OperationStatus.Failed, value, FailedMessage)
        };
    }
}
