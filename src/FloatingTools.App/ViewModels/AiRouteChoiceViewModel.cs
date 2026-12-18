using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.ViewModels;

/// <summary>One choice in a per-tool model selector: inherit the default, or a provider's model.</summary>
public sealed record AiRouteOption(AiProviderId? Provider, string? Model, string DisplayName, bool IsSelectable = true)
{
    public bool IsInherit => Provider is null;
}

/// <summary>
/// A tool's model: the application default, or one provider's model chosen for this tool only.
/// One selector, used in AI settings and in a tool's own settings page; both write the same
/// setting.
/// </summary>
public sealed partial class AiRouteChoiceViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _settingsStore;
    private readonly AiRouting _routing;
    private readonly IAiClient _client;
    private AiRouteOption? _selected;
    private bool _rebuilding;
    private bool _saving;

    [ObservableProperty]
    private string? _errorMessage;

    public AiRouteChoiceViewModel(
        AiPurpose purpose,
        AppSettings settings,
        IAppSettingsStore settingsStore,
        AiRouting routing,
        IAiClient client)
    {
        Purpose = purpose;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _routing = routing ?? throw new ArgumentNullException(nameof(routing));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        Refresh();
        // Another selector for the same tool, or the default, changed: show the same state.
        _routing.Changed += (_, _) =>
        {
            if (!_saving) Refresh();
        };
    }

    public AiPurpose Purpose { get; }

    public ObservableCollection<AiRouteOption> Options { get; } = [];

    public AiRouteOption? Selected
    {
        get => _selected;
        set
        {
            if (_rebuilding || value is null || Equals(value, _selected)) return;
            var tool = AiRouting.Override(_settings.Ai, Purpose)!;
            var previous = (tool.Provider, tool.Model);
            if (value.IsInherit)
            {
                tool.Clear();
            }
            else
            {
                tool.Provider = AiProviderCatalog.Get(value.Provider!.Value).SettingsId;
                tool.Model = value.Model;
            }

            if (!_settingsStore.Save(_settings))
            {
                (tool.Provider, tool.Model) = previous;
                ErrorMessage = Text.CouldNotSave;
                OnPropertyChanged();
                return;
            }

            ErrorMessage = null;
            _selected = value;
            OnPropertyChanged();
            _saving = true;
            try
            {
                _routing.NotifyChanged();
            }
            finally
            {
                _saving = false;
            }

            RaiseRouteChanged();
        }
    }

    /// <summary>Who answers this tool right now, for a compact line ("OpenAI · GPT-5.6 Luna").</summary>
    public string RouteText
    {
        get
        {
            var route = _routing.Resolve(Purpose);
            return $"{AiProviderCatalog.Get(route.Provider).DisplayName} · {_client.Models.Describe(route.Provider, route.Model).DisplayName}";
        }
    }

    /// <summary>Why this tool cannot send right now (its provider has no key), or empty.</summary>
    public string ReadinessText => _client.CheckReady(_routing.Resolve(Purpose)) is { } problem ? Text.AiProblem(problem) : string.Empty;

    /// <summary>The words of this selector, in the app's language (Settings hands them over).</summary>
    public SettingsStrings Text { get; private set; } = SettingsStrings.English;

    public void UseText(SettingsStrings text)
    {
        Text = text ?? SettingsStrings.English;
        Refresh();
    }

    public bool HasReadinessProblem => ReadinessText.Length > 0;

    /// <summary>Rebuilds the options (models, default, keys may have changed) and keeps the selection.</summary>
    public void Refresh()
    {
        _rebuilding = true;
        try
        {
            Options.Clear();
            var (defaultProvider, defaultModel) = AiRouting.DefaultRoute(_settings.Ai);
            Options.Add(new AiRouteOption(null, null,
                Text.AppDefaultRoute($"{AiProviderCatalog.Get(defaultProvider).DisplayName} · {_client.Models.Describe(defaultProvider, defaultModel).DisplayName}")));
            foreach (var provider in AiProviderCatalog.All)
            {
                foreach (var model in _client.Models.ModelsFor(provider.Id))
                {
                    Options.Add(new AiRouteOption(provider.Id, model.Id, $"{provider.DisplayName} · {model.DisplayName}"));
                }
            }

            var tool = AiRouting.Override(_settings.Ai, Purpose);
            AiRouteOption current;
            if (tool is null || tool.IsInherited)
            {
                current = Options[0];
            }
            else
            {
                var route = _routing.Resolve(Purpose);
                current = Options.FirstOrDefault(option => option.Provider == route.Provider
                    && string.Equals(option.Model, route.Model, StringComparison.Ordinal))
                    ?? AddCustom(route);
            }

            _selected = current;
        }
        finally
        {
            _rebuilding = false;
        }

        OnPropertyChanged(nameof(Selected));
        RaiseRouteChanged();
    }

    private AiRouteOption AddCustom(AiRoute route)
    {
        // A model kept from an earlier version (or typed) stays visible as the current value; a
        // legacy one can no longer be chosen again once another is selected.
        var model = _client.Models.Describe(route.Provider, route.Model);
        var option = new AiRouteOption(route.Provider, route.Model,
            $"{AiProviderCatalog.Get(route.Provider).DisplayName} · {model.DisplayName}",
            IsSelectable: !model.IsLegacy);
        Options.Add(option);
        return option;
    }

    private void RaiseRouteChanged()
    {
        OnPropertyChanged(nameof(RouteText));
        OnPropertyChanged(nameof(ReadinessText));
        OnPropertyChanged(nameof(HasReadinessProblem));
    }
}
