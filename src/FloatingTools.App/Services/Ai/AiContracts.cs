using System.Text.Json.Nodes;

namespace FloatingTools.App.Services.Ai;

/// <summary>The AI providers FloatingTools can send a request to. Nothing else is ever contacted.</summary>
public enum AiProviderId
{
    OpenAI,
    Anthropic,
    Gemini
}

/// <summary>
/// What a request is for. Each purpose can have its own provider and model (a per-tool
/// override); a purpose without one uses the application default.
/// </summary>
public enum AiPurpose
{
    QuickChat,
    Translation,
    /// <summary>A word's meaning in its sentence (word hover and Ctrl+D).</summary>
    Hover,
    /// <summary>Notes AI Rewrite, Correct and Translate.</summary>
    NotesEditing,
    NotesFormula,
    /// <summary>Notes AI "Other": the user's own instruction.</summary>
    NotesOther
}

public enum AiRole
{
    User,
    Assistant
}

/// <summary>One piece of a message: text or an image (never a file path; the bytes themselves).</summary>
public abstract record AiContentPart;

public sealed record AiTextPart(string Text) : AiContentPart;

/// <param name="MediaType">image/png or image/jpeg.</param>
/// <param name="PixelWidth">The image's width as sent; 0 when not known (such an image is not sent).</param>
/// <param name="PixelHeight">The image's height as sent; 0 when not known (such an image is not sent).</param>
public sealed record AiImagePart(string MediaType, string Base64Data, int PixelWidth = 0, int PixelHeight = 0) : AiContentPart
{
    /// <summary>Its size is known and within <see cref="Spending.AiSpendingEstimate.MaxImageSide"/>, so its cost can be bounded.</summary>
    public bool HasBoundedSize =>
        PixelWidth is > 0 and <= Spending.AiSpendingEstimate.MaxImageSide
        && PixelHeight is > 0 and <= Spending.AiSpendingEstimate.MaxImageSide;
}


public sealed record AiMessage(AiRole Role, IReadOnlyList<AiContentPart> Parts)
{
    public static AiMessage UserText(string text) => new(AiRole.User, [new AiTextPart(text)]);

    public static AiMessage AssistantText(string text) => new(AiRole.Assistant, [new AiTextPart(text)]);

    public bool HasImages => Parts.Any(part => part is AiImagePart);
}

/// <summary>
/// How much the model should think before answering. Each adapter maps it to its provider's own
/// control (OpenAI reasoning effort, Claude effort, Gemini thinking level) or leaves it out
/// where the model has no such control. Null means the provider's default.
/// </summary>
public enum AiReasoning
{
    /// <summary>A direct transformation (translation, a spelling fix).</summary>
    Minimal,
    Low,
    Medium
}

/// <summary>A JSON schema the reply must follow (strict: additionalProperties false on every object).</summary>
public sealed record AiStructuredOutput(string Name, JsonObject Schema);

/// <summary>
/// One provider-neutral request. Either <see cref="Prompt"/> (one user turn of text) or
/// <see cref="Messages"/> (a conversation). Instructions are separate from user content.
/// </summary>
public sealed record AiRequest
{
    public string? SystemInstructions { get; init; }

    public string? Prompt { get; init; }

    public IReadOnlyList<AiMessage> Messages { get; init; } = [];

    /// <summary>The reply's output limit; null lets the adapter use its own default.</summary>
    public int? MaxOutputTokens { get; init; }

    public AiReasoning? Reasoning { get; init; }

    public AiStructuredOutput? StructuredOutput { get; init; }

    public bool HasImages => Messages.Any(message => message.HasImages);

    public IReadOnlyList<AiMessage> EffectiveMessages =>
        Prompt is null ? Messages : [AiMessage.UserText(Prompt)];
}

/// <summary>Token counts as the provider reported them. Missing values are null, never guessed.</summary>
public sealed record AiUsage(
    long? InputTokens,
    long? OutputTokens,
    long? CachedInputTokens = null,
    long? ReasoningTokens = null,
    long? CacheWriteTokens = null)
{
    public static AiUsage None { get; } = new(null, null);
}

/// <summary>A complete, non-streamed reply. Its text is the provider's, untrusted until validated.</summary>
public sealed record AiResult(string Text, AiUsage Usage);

public enum AiStreamEventKind
{
    TextDelta,
    Completed
}

public sealed record AiStreamEvent(AiStreamEventKind Kind, string? Text = null, AiUsage? Usage = null)
{
    public static AiStreamEvent Delta(string text) => new(AiStreamEventKind.TextDelta, text);

    public static AiStreamEvent Done(AiUsage usage) => new(AiStreamEventKind.Completed, Usage: usage);
}

/// <summary>Where a purpose's requests go. Holds no credential.</summary>
public sealed record AiRoute(AiPurpose Purpose, AiProviderId Provider, string Model, bool IsOverride = false);

/// <summary>
/// What a model is known to support. "Known" is the point: an image is only ever sent to a
/// model known to accept images, and an unknown model is never assumed to.
/// </summary>
public sealed record AiModelCapabilities(
    bool SupportsImages,
    bool SupportsStructuredOutput,
    bool SupportsStreaming = true,
    long? ContextTokens = null,
    long? MaxOutputTokens = null,
    bool SupportsReasoningControl = false)
{
    public static AiModelCapabilities Unknown { get; } = new(false, true);
}

/// <summary>A model a provider offers: its identifier (sent to the provider) and its display name (shown).</summary>
public sealed record AiModelInfo(
    AiProviderId Provider,
    string Id,
    string DisplayName,
    AiModelCapabilities Capabilities,
    bool IsLegacy = false);
