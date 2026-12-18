namespace FloatingTools.App.Notes.Ai;

/// <summary>What the user asked the assistant to do with the selected text.</summary>
public enum NoteAiAction
{
    /// <summary>Clearer phrasing, same meaning.</summary>
    Rewrite,

    /// <summary>Spelling, grammar and punctuation only.</summary>
    Correct,

    /// <summary>Into <see cref="NoteAiRequest.TargetLanguage"/>.</summary>
    Translate,

    /// <summary>Loosely written math into a native Notes formula.</summary>
    Formula,

    /// <summary>The user's own instruction: an edit or a question, as the instruction reads.</summary>
    Custom
}

/// <summary>
/// One request to a provider: only the selected text (never the rest of the note), the action,
/// and for <see cref="NoteAiAction.Custom"/> the user's instruction.
/// </summary>
/// <param name="SelectedText">The selection as portable text: prose, with formulas as <c>$latex$</c>.</param>
/// <param name="TargetLanguage">A language name for Translate ("Hebrew", "English").</param>
/// <param name="AnswerLanguage">The language answers and questions to the user are written in.</param>
public sealed record NoteAiRequest(
    NoteAiAction Action,
    string SelectedText,
    string? Instruction = null,
    string? TargetLanguage = null,
    string AnswerLanguage = "English");

/// <summary>What kind of content a provider returned.</summary>
public enum NoteAiResponseKind
{
    /// <summary>Text meant to take the selection's place.</summary>
    Replacement,

    /// <summary>One or more LaTeX readings of the selection.</summary>
    Formula,

    /// <summary>An answer to a question: never an edit.</summary>
    Answer,

    /// <summary>The request cannot be done without more from the user; <see cref="NoteAiResponse.Text"/> says what.</summary>
    Clarification
}

/// <summary>
/// A provider's structured reply, before anything is trusted: text is not yet checked against
/// the note, and LaTeX is not yet known to draw.
/// </summary>
/// <param name="IsLong">The provider's own view that the answer is a long explanation.</param>
public sealed record NoteAiResponse(
    NoteAiResponseKind Kind,
    string Text,
    IReadOnlyList<string> Formulas,
    bool IsLong = false);

/// <summary>Why a request gave no usable reply.</summary>
public enum NoteAiFailureKind
{
    NotConfigured,
    Unauthorized,
    RateLimited,
    Timeout,
    Offline,
    ProviderUnavailable,
    InvalidResponse,
    Incomplete,
    /// <summary>A setting stopped the request before anything was sent: a spending limit, AI stopped, a provider not used.</summary>
    Blocked,
    /// <summary>The chosen model is not available for the key, or cannot take this request.</summary>
    ModelUnavailable,
    /// <summary>The provider could not accept the request (for example longer than the model takes).</summary>
    Rejected
}

/// <summary>
/// The way from a Notes AI failure to the Settings place that fixes it (the app provides it).
/// It only opens Settings there: it never changes a setting, and is absent where Settings can't help.
/// </summary>
public interface INoteAiSettingsRoute
{
    /// <summary>The button's description ("Open AI spending limits"), or null when Settings can't fix this failure.</summary>
    string? Describe(Exception cause, bool hebrew);

    /// <summary>Opens Settings at the place; false when there is none.</summary>
    bool Open(Exception cause);
}

public sealed class NoteAiException(NoteAiFailureKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public NoteAiFailureKind Kind { get; } = kind;
}

/// <summary>
/// The provider boundary of Notes AI: one structured request, one structured reply. An
/// implementation owns its transport, credentials and model; it never sees more than the
/// request, and what it returns is validated by <see cref="NoteAiAssistant"/> before use.
/// </summary>
public interface INoteAiService
{
    /// <summary>A provider and key are configured (a request may still fail).</summary>
    bool IsConfigured { get; }

    /// <exception cref="NoteAiException">The provider gave no usable reply.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    Task<NoteAiResponse> RunAsync(NoteAiRequest request, CancellationToken cancellationToken);
}
