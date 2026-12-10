using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.Services.Operations;

/// <summary>
/// Moving text between tools. Each target keeps its own rules: Notes receives a new note or,
/// when the user chooses it, the end of the note opened last (nothing in it is replaced), Quick
/// Chat receives a draft the user sends or edits (it never sends by itself), Translation
/// receives composer text the user translates.
/// </summary>
public interface IToolHandoff
{
    /// <summary>The saved note opened last, which content can be added to (null: none now).</summary>
    NoteHandoffTarget? LastOpenedNote => null;

    /// <summary>
    /// <paramref name="text"/> into Notes: a new note when <paramref name="appendTo"/> is null,
    /// else at the end of that note. Plain text stays literal; Markdown is read by the importer.
    /// </summary>
    Task<OperationResult<Guid>> AddToNotesAsync(string text, NotesContentKind kind, Guid? appendTo, CancellationToken cancellationToken = default) =>
        appendTo is not null
            ? Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, "That tool is not available here."))
            : kind == NotesContentKind.Markdown
                ? AddMarkdownToNotesAsync(text, cancellationToken)
                : AddToNotesAsync(text, cancellationToken);

    /// <summary>
    /// <see cref="AddToNotesAsync(string, NotesContentKind, Guid?, CancellationToken)"/> for a Controller
    /// step: Notes asks <paramref name="authority"/> again right before it creates, opens or changes a note.
    /// Unavailable unless the handoff carries the authority that far.
    /// </summary>
    Task<OperationResult<Guid>> AddToNotesForStepAsync(string text, NotesContentKind kind, Guid? appendTo, ControllerStepAuthority authority) =>
        Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, "That tool is not available here."));

    /// <summary>A new note holding <paramref name="text"/> as plain paragraphs, opened in Notes.</summary>
    Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Puts <paramref name="text"/> in the Quick Chat composer and shows Quick Chat. Nothing is sent.</summary>
    Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Puts <paramref name="text"/> in the Translation composer and shows Translation. Nothing is sent.</summary>
    Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// A new note from Markdown (a Quick Chat answer): headings, lists, emphasis and $formulas$ become
    /// Notes content through the Markdown importer. Nothing existing is overwritten.
    /// </summary>
    Task<OperationResult<Guid>> AddMarkdownToNotesAsync(string markdown, CancellationToken cancellationToken = default) =>
        Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, "That tool is not available here."));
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
    Func<string, OperationResult<bool>> openInTranslation,
    Func<string, CancellationToken, Task<OperationResult<Guid>>>? addMarkdownToNotes = null,
    Func<string, NotesContentKind, Guid, CancellationToken, Task<OperationResult<Guid>>>? appendToNote = null,
    Func<NoteHandoffTarget?>? lastOpenedNote = null,
    Func<string, NotesContentKind, Guid?, ControllerStepAuthority, Task<OperationResult<Guid>>>? addToNotesForStep = null) : IToolHandoff
{
    public Task<OperationResult<Guid>> AddToNotesForStepAsync(string text, NotesContentKind kind, Guid? appendTo, ControllerStepAuthority authority)
    {
        if (Refuse<Guid>(text) is { } refused) return Task.FromResult(refused);
        return addToNotesForStep is null
            ? Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, "That tool is not available here."))
            : addToNotesForStep(text, kind, appendTo, authority);
    }

    public NoteHandoffTarget? LastOpenedNote => appendToNote is null ? null : lastOpenedNote?.Invoke();

    public Task<OperationResult<Guid>> AddToNotesAsync(string text, NotesContentKind kind, Guid? appendTo, CancellationToken cancellationToken = default)
    {
        if (Refuse<Guid>(text) is { } refused) return Task.FromResult(refused);
        if (appendTo is not Guid id)
            return kind == NotesContentKind.Markdown ? AddMarkdownToNotesAsync(text, cancellationToken) : AddToNotesAsync(text, cancellationToken);
        return appendToNote is null
            ? Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, "That tool is not available here."))
            : appendToNote(text, kind, id, cancellationToken);
    }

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

    public Task<OperationResult<Guid>> AddMarkdownToNotesAsync(string markdown, CancellationToken cancellationToken = default)
    {
        if (Refuse<Guid>(markdown) is { } refused) return Task.FromResult(refused);
        return addMarkdownToNotes is null
            ? addToNotes(markdown, cancellationToken)
            : addMarkdownToNotes(markdown, cancellationToken);
    }

    private static OperationResult<T>? Refuse<T>(string? text) =>
        string.IsNullOrWhiteSpace(text) ? OperationResult<T>.Failure(OperationStatus.InvalidInput, EmptyMessage)
        : text.Length > MaximumHandoffLength ? OperationResult<T>.Failure(OperationStatus.InvalidInput, TooLongMessage)
        : null;
}
