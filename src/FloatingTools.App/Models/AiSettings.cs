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
}
