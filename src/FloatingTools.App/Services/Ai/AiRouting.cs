using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Ai;

/// <summary>Which provider and model a purpose uses right now.</summary>
public interface IAiRouteSource
{
    AiRoute Resolve(AiPurpose purpose);

    event EventHandler? Changed;
}

/// <summary>
/// Routing from <see cref="AiSettings"/>: a purpose's override when it has one, otherwise the
/// application default. Read on every request, so a change in Settings applies at once. A model
/// is never moved to another provider: an override names both, or only a provider (which then
/// uses its recommended model).
/// </summary>
public sealed class AiRouting(AppSettings settings) : IAiRouteSource
{
    public static readonly IReadOnlyList<AiPurpose> Purposes =
    [
        AiPurpose.QuickChat,
        AiPurpose.Translation,
        AiPurpose.Hover,
        AiPurpose.NotesEditing,
        AiPurpose.NotesFormula,
        AiPurpose.NotesOther
    ];

    public event EventHandler? Changed;

    public AiRoute Resolve(AiPurpose purpose)
    {
        var (defaultProvider, defaultModel) = DefaultRoute(settings.Ai);
        var tool = Override(settings.Ai, purpose);
        if (tool is null || tool.IsInherited) return new AiRoute(purpose, defaultProvider, defaultModel);

        var provider = AiProviderCatalog.TryParse(tool.Provider, out var parsed) ? parsed : defaultProvider;
        var model = !string.IsNullOrWhiteSpace(tool.Model) && AiModelCatalog.IsValidModelId(tool.Model)
            ? AiModelCatalog.NormalizeModelId(provider, tool.Model)
            : provider == defaultProvider ? defaultModel : AiProviderCatalog.Get(provider).RecommendedModel;
        return new AiRoute(purpose, provider, model, IsOverride: true);
    }

    /// <summary>Tells listeners (the views showing routes) that settings changed.</summary>
    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public static (AiProviderId Provider, string Model) DefaultRoute(AiSettings ai)
    {
        var provider = AiProviderCatalog.TryParse(ai.DefaultProvider, out var parsed) ? parsed : AiProviderId.OpenAI;
        var model = AiModelCatalog.IsValidModelId(ai.DefaultModel)
            ? AiModelCatalog.NormalizeModelId(provider, ai.DefaultModel)
            : AiProviderCatalog.Get(provider).RecommendedModel;
        return (provider, model);
    }

    public static AiToolSettings? Override(AiSettings ai, AiPurpose purpose) => purpose switch
    {
        AiPurpose.QuickChat => ai.QuickChat,
        AiPurpose.Translation => ai.Translation,
        AiPurpose.Hover => ai.Hover,
        AiPurpose.NotesEditing => ai.NotesEditing,
        AiPurpose.NotesFormula => ai.NotesFormula,
        AiPurpose.NotesOther => ai.NotesOther,
        _ => null
    };

    /// <summary>
    /// Brings settings written before the shared AI platform to the current layout, keeping the
    /// effective model of every tool:
    /// <list type="bullet">
    /// <item>Translation and Quick Chat keep their model when it differed from the default (now an OpenAI override).</item>
    /// <item>Word hover used the Translation model; Notes AI used the Quick Chat model: each keeps it.</item>
    /// <item>Per-tool keys are not settings: <see cref="AiCredentialVault.PromoteLegacyOpenAiKey"/> handles them.</item>
    /// </list>
    /// </summary>
    public static void Migrate(AiSettings ai)
    {
        ArgumentNullException.ThrowIfNull(ai);
        ai.Translation ??= new AiToolSettings();
        ai.QuickChat ??= new AiToolSettings();
        ai.Hover ??= new AiToolSettings();
        ai.NotesEditing ??= new AiToolSettings();
        ai.NotesFormula ??= new AiToolSettings();
        ai.NotesOther ??= new AiToolSettings();
        if (ai.ConfigurationVersion is >= CurrentVersion)
        {
            foreach (var purpose in Purposes) NormalizeOverride(Override(ai, purpose)!);
            return;
        }

        var (_, defaultModel) = DefaultRoute(ai);
        PinLegacyModel(ai.Translation, defaultModel);
        PinLegacyModel(ai.QuickChat, defaultModel);
        CopyOverride(ai.Translation, ai.Hover);
        CopyOverride(ai.QuickChat, ai.NotesEditing);
        CopyOverride(ai.QuickChat, ai.NotesFormula);
        CopyOverride(ai.QuickChat, ai.NotesOther);
        ai.ConfigurationVersion = CurrentVersion;
    }

    public const int CurrentVersion = 2;

    private static void PinLegacyModel(AiToolSettings tool, string defaultModel)
    {
        // Before the shared platform every tool used OpenAI; a tool's own model only mattered
        // when it differed from the application default.
        var model = tool.Model?.Trim();
        tool.UseAppCredentials = true;
        if (string.IsNullOrWhiteSpace(model)
            || !AiModelCatalog.IsValidModelId(model)
            || string.Equals(model, defaultModel, StringComparison.Ordinal))
        {
            tool.Clear();
            return;
        }

        tool.Provider = AiProviderCatalog.Get(AiProviderId.OpenAI).SettingsId;
        tool.Model = model;
    }

    private static void CopyOverride(AiToolSettings from, AiToolSettings to)
    {
        to.Provider = from.Provider;
        to.Model = from.Model;
    }

    private static void NormalizeOverride(AiToolSettings tool)
    {
        if (!AiProviderCatalog.TryParse(tool.Provider, out var provider))
        {
            tool.Clear();
            return;
        }

        tool.Provider = AiProviderCatalog.Get(provider).SettingsId;
        tool.Model = AiModelCatalog.IsValidModelId(tool.Model) ? AiModelCatalog.NormalizeModelId(provider, tool.Model!) : null;
    }
}
