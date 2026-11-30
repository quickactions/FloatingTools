namespace FloatingTools.App.Services.Operations;

/// <summary>
/// Moving text between tools. Each target keeps its own rules: Notes receives a new note (an
/// existing note is never changed), Quick Chat receives a draft the user sends or edits (it
/// never sends by itself), Translation receives composer text the user translates.
/// </summary>
public interface IToolHandoff
{
    /// <summary>A new note holding <paramref name="text"/> as plain paragraphs, opened in Notes.</summary>
    Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Puts <paramref name="text"/> in the Quick Chat composer and shows Quick Chat. Nothing is sent.</summary>
    Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Puts <paramref name="text"/> in the Translation composer and shows Translation. Nothing is sent.</summary>
    Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>No other tools (tests, a view on its own): every handoff says it is unavailable.</summary>
public sealed class UnavailableToolHandoff : IToolHandoff
{
    public static UnavailableToolHandoff Instance { get; } = new();

    private const string Message = "That tool is not available here.";

    public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, Message));

    public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult<bool>.Failure(OperationStatus.Unavailable, Message));

    public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult<bool>.Failure(OperationStatus.Unavailable, Message));
}

/// <summary>
/// The application's handoff, built from the tools' own operations (the composition root
/// supplies them). Text is validated once here, so every caller gets the same rules.
/// </summary>
public sealed class ApplicationToolHandoff(
    Func<string, CancellationToken, Task<OperationResult<Guid>>> addToNotes,
    Func<string, OperationResult<bool>> prepareQuickChatDraft,
    Func<string, OperationResult<bool>> openInTranslation) : IToolHandoff
{
    public const int MaximumHandoffLength = 20_000;
    private const string EmptyMessage = "There is no text to send.";
    private const string TooLongMessage = "The text is too long to send to another tool.";

    public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default)
    {
        if (Refuse<Guid>(text) is { } refused) return Task.FromResult(refused);
        return addToNotes(text, cancellationToken);
    }

    public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(Refuse<bool>(text) ?? prepareQuickChatDraft(text));

    public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(Refuse<bool>(text) ?? openInTranslation(text));

    private static OperationResult<T>? Refuse<T>(string? text) =>
        string.IsNullOrWhiteSpace(text) ? OperationResult<T>.Failure(OperationStatus.InvalidInput, EmptyMessage)
        : text.Length > MaximumHandoffLength ? OperationResult<T>.Failure(OperationStatus.InvalidInput, TooLongMessage)
        : null;
}
