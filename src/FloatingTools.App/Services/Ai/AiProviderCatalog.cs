namespace FloatingTools.App.Services.Ai;

/// <summary>A provider's fixed facts: how it is named, stored and shown.</summary>
/// <param name="SettingsId">The value written to settings.json ("OpenAI" is what earlier versions wrote).</param>
/// <param name="RecommendedModel">The model selected when this provider is chosen without one.</param>
public sealed record AiProviderInfo(
    AiProviderId Id,
    string SettingsId,
    string DisplayName,
    string CredentialFileName,
    string RecommendedModel,
    string KeyPageHint);

public static class AiProviderCatalog
{
    public static IReadOnlyList<AiProviderInfo> All { get; } =
    [
        new(AiProviderId.OpenAI, "OpenAI", "OpenAI", "openai-key.dat", "gpt-5.6-luna", "platform.openai.com"),
        new(AiProviderId.Anthropic, "Anthropic", "Anthropic", "anthropic-key.dat", "claude-opus-5-5", "platform.claude.com"),
        new(AiProviderId.Gemini, "Gemini", "Google Gemini", "gemini-key.dat", "gemini-3.8-flash", "aistudio.google.com")
    ];

    public static AiProviderInfo Get(AiProviderId id) => All.First(provider => provider.Id == id);

    /// <summary>Settings text to a provider; unknown or empty text is not a provider.</summary>
    public static bool TryParse(string? settingsId, out AiProviderId id)
    {
        foreach (var provider in All)
        {
            if (string.Equals(provider.SettingsId, settingsId?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                id = provider.Id;
                return true;
            }
        }

        id = default;
        return false;
    }
}
