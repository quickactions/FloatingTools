namespace FloatingTools.App.Models;

/// <summary>
/// The shared AI configuration: one default provider and model for the whole application, and
/// an optional override per purpose. Keys are never here; they are encrypted per provider
/// (see <c>AiCredentialVault</c>).
/// </summary>
public sealed class AiSettings
{
    /// <summary>The layout version (null: written before the shared AI platform; migrated on load).</summary>
    public int? ConfigurationVersion { get; set; }

    public string DefaultProvider { get; set; } = "OpenAI";

    public string DefaultModel { get; set; } = OpenAiModelOptions.DefaultModel;

    public AiToolSettings Translation { get; set; } = new();

    public AiToolSettings QuickChat { get; set; } = new();

    /// <summary>Word meanings (hover and Ctrl+D).</summary>
    public AiToolSettings Hover { get; set; } = new();

    /// <summary>Notes AI Rewrite, Correct and Translate.</summary>
    public AiToolSettings NotesEditing { get; set; } = new();

    public AiToolSettings NotesFormula { get; set; } = new();

    /// <summary>Notes AI "Other" (the user's own instruction).</summary>
    public AiToolSettings NotesOther { get; set; } = new();

    /// <summary>What the owner confirmed about provider privacy terms (Settings → Privacy &amp; security).</summary>
    public AiPrivacySettings Privacy { get; set; } = new();
}

/// <summary>
/// Provider terms FloatingTools cannot check by itself, confirmed by the owner. A provider whose
/// terms allow training on API content unless the account is set up otherwise is not used until
/// the owner confirms the account qualifies (fail closed).
/// </summary>
public sealed class AiPrivacySettings
{
    /// <summary>
    /// Kept only so settings saved by an earlier version load unchanged. It no longer turns Gemini on:
    /// an owner's statement is not verification of Google's paid-project terms, so Gemini is not used.
    /// </summary>
    public bool GeminiPaidTierConfirmed { get; set; }

    public DateTimeOffset? GeminiConfirmedAt { get; set; }
}
