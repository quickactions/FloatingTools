using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Quick Chat's own settings page: which model answers (the application default unless chosen
/// here). API keys are not here: every provider's key is set once, in Settings → AI.
/// </summary>
public sealed class QuickChatSettingsViewModel(AiRouteChoiceViewModel route)
{
    public AiRouteChoiceViewModel Route { get; } = route ?? throw new ArgumentNullException(nameof(route));

    public string KeysNote => "API keys for every provider are in Settings → AI.";

    public AiPurpose Purpose => Route.Purpose;
}
