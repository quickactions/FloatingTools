namespace FloatingTools.App.Services.Operations;

/// <summary>How an application operation ended. Every status but <see cref="Succeeded"/> carries a message for the user.</summary>
public enum OperationStatus
{
    Succeeded,
    /// <summary>The input was refused before anything ran (empty, too long, unsupported language).</summary>
    InvalidInput,
    /// <summary>The operation ran and found nothing (no text in a capture).</summary>
    NothingFound,
    /// <summary>A provider key or model is missing.</summary>
    NotConfigured,
    /// <summary>The feature or tool cannot do it now (read-only Notes, capture already running, no window).</summary>
    Unavailable,
    /// <summary>The caller or the user cancelled.</summary>
    Cancelled,
    /// <summary>The provider, network or a local step failed.</summary>
    Failed
}

/// <summary>
/// The structured outcome of an application operation. The GUI turns it into messages and
/// controls; a future controller can return it as it is. Operations never throw for an
/// expected failure; only programming errors (null arguments) throw.
/// </summary>
public sealed record OperationResult<T>(OperationStatus Status, T? Value, string? Message = null, string? FailureCode = null)
{
    public bool Succeeded => Status == OperationStatus.Succeeded;

    /// <summary>The failure behind a message, for the GUI only (a link to the setting that fixes it); never sent anywhere.</summary>
    public Exception? Cause { get; init; }

    public static OperationResult<T> Success(T value) => new(OperationStatus.Succeeded, value);

    public static OperationResult<T> Failure(OperationStatus status, string message, string? failureCode = null)
    {
        if (status == OperationStatus.Succeeded) throw new ArgumentOutOfRangeException(nameof(status));
        return new OperationResult<T>(status, default, message, failureCode);
    }

    public static OperationResult<T> Cancelled() => new(OperationStatus.Cancelled, default, "Cancelled.");
}
