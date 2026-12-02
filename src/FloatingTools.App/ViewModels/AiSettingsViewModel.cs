using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.ViewModels;

/// <summary>A model as offered in a selector: its identifier (sent) and its name (shown).</summary>
public sealed record AiModelChoice(string? Model, string DisplayName, bool IsSelectable = true);

/// <summary>
/// The one place AI is configured: a key per provider, the application default provider and
/// model, optional per-tool overrides, and this session's usage. Nothing here sends a request
/// unless the user presses Test or Refresh (both free metadata requests).
/// </summary>
public sealed partial class AiSettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _settingsStore;
    private readonly AiRouting _routing;
    private readonly IAiClient _client;
    private readonly IUiDispatcher _dispatcher;
    private string _defaultModelText;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _modelListStatus;

    [ObservableProperty]
    private bool _isRefreshingModels;

    [ObservableProperty]
    private bool _isToolRoutesExpanded;

    [ObservableProperty]
    private bool _isUsageExpanded;

    /// <summary>The box for typing a model identifier that is not listed.</summary>
    [ObservableProperty]
    private bool _isCustomModelOpen;

    public AiSettingsViewModel(
        AppSettings settings,
        IAppSettingsStore settingsStore,
        AiRouting routing,
        IAiClient client,
        IUiDispatcher? dispatcher = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _routing = routing ?? throw new ArgumentNullException(nameof(routing));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _dispatcher = dispatcher ?? new SynchronizationContextUiDispatcher();
        Providers = [.. AiProviderCatalog.All.Select(provider => new AiProviderCredentialViewModel(provider, client, this))];
        ToolRoutes =
        [
            new("Quick Chat", new AiRouteChoiceViewModel(AiPurpose.QuickChat, settings, settingsStore, routing, client)),
            new("Translation", new AiRouteChoiceViewModel(AiPurpose.Translation, settings, settingsStore, routing, client)),
            new("Word hover", new AiRouteChoiceViewModel(AiPurpose.Hover, settings, settingsStore, routing, client)),
            new("Notes editing", new AiRouteChoiceViewModel(AiPurpose.NotesEditing, settings, settingsStore, routing, client)),
            new("Notes formula", new AiRouteChoiceViewModel(AiPurpose.NotesFormula, settings, settingsStore, routing, client)),
            new("Notes Other", new AiRouteChoiceViewModel(AiPurpose.NotesOther, settings, settingsStore, routing, client))
        ];
        _defaultModelText = AiRouting.DefaultRoute(settings.Ai).Model;
        RebuildDefaultModelOptions();
        _client.Models.Changed += (_, _) => _dispatcher.Invoke(() =>
        {
            RebuildDefaultModelOptions();
            _routing.NotifyChanged();
        });
        _client.Credentials.Changed += (_, _) => _dispatcher.Invoke(() =>
        {
            foreach (var provider in Providers) provider.Refresh();
        });
    }

    public IReadOnlyList<AiProviderCredentialViewModel> Providers { get; }

    public IReadOnlyList<AiProviderInfo> ProviderChoices => AiProviderCatalog.All;

    public IReadOnlyList<AiToolRouteRow> ToolRoutes { get; }

    public ObservableCollection<AiModelChoice> DefaultModelOptions { get; } = [];

    public ObservableCollection<string> UsageLines { get; } = [];

    public AiProviderId SelectedDefaultProvider
    {
        get => AiRouting.DefaultRoute(_settings.Ai).Provider;
        set
        {
            if (value == SelectedDefaultProvider) return;
            var provider = AiProviderCatalog.Get(value);
            // A model belongs to its provider: changing the provider takes its recommended model.
            if (!Persist(ai =>
                {
                    ai.DefaultProvider = provider.SettingsId;
                    ai.DefaultModel = provider.RecommendedModel;
                }))
            {
                OnPropertyChanged();
                return;
            }

            _defaultModelText = provider.RecommendedModel;
            ModelListStatus = null;
            RebuildDefaultModelOptions();
            OnPropertyChanged();
            OnPropertyChanged(nameof(DefaultModelText));
            RefreshReadiness();
        }
    }

    /// <summary>The default model identifier; any identifier the provider accepts can be typed.</summary>
    public string DefaultModelText
    {
        get => _defaultModelText;
        set
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (string.Equals(trimmed, _defaultModelText, StringComparison.Ordinal)) return;
            if (trimmed.Length == 0)
            {
                // A list being rebuilt (or an emptied box) is not a choice: keep the model.
                OnPropertyChanged();
                return;
            }

            if (!AiModelCatalog.IsValidModelId(trimmed))
            {
                ErrorMessage = "Enter a model identifier (letters, digits and . _ - : / only).";
                OnPropertyChanged();
                return;
            }

            var model = AiModelCatalog.NormalizeModelId(SelectedDefaultProvider, trimmed);
            if (!Persist(ai => ai.DefaultModel = model))
            {
                OnPropertyChanged();
                return;
            }

            _defaultModelText = model;
            OnPropertyChanged();
            RefreshReadiness();
        }
    }

    public string DefaultCapabilitiesText => CapabilitiesText(SelectedDefaultProvider, _defaultModelText);

    public string DefaultReadinessText
    {
        get
        {
            var route = _client.Resolve(AiPurpose.QuickChat) with { Provider = SelectedDefaultProvider, Model = _defaultModelText };
            return _client.CheckReady(route)?.Message ?? string.Empty;
        }
    }

    public bool HasDefaultReadinessProblem => DefaultReadinessText.Length > 0;

    public string PrivacyNote =>
        "Each tool sends requests only to the provider shown for it. What the provider keeps follows its API terms.";

    public static string CapabilitiesText(IAiClient client, AiProviderId provider, string model)
    {
        var capabilities = client.Models.CapabilitiesOf(provider, model);
        if (ReferenceEquals(capabilities, AiModelCapabilities.Unknown))
        {
            return "Capabilities unknown: images are not sent to this model.";
        }

        var parts = new List<string> { capabilities.SupportsImages ? "Accepts images" : "Text only (images are not sent)" };
        if (capabilities.ContextTokens is { } context) parts.Add($"{FormatTokens(context)} context");
        if (capabilities.MaxOutputTokens is { } output) parts.Add($"{FormatTokens(output)} output");
        return string.Join(" · ", parts);
    }

    [RelayCommand]
    private void ToggleToolRoutes() => IsToolRoutesExpanded = !IsToolRoutesExpanded;

    [RelayCommand]
    private void ToggleCustomModel() => IsCustomModelOpen = !IsCustomModelOpen;

    [RelayCommand]
    private void ToggleUsage()
    {
        IsUsageExpanded = !IsUsageExpanded;
        if (IsUsageExpanded) RefreshUsage();
    }

    [RelayCommand]
    private void RefreshUsage()
    {
        UsageLines.Clear();
        var totals = _client.Usage.Totals();
        if (totals.Count == 0)
        {
            UsageLines.Add("No AI requests yet in this session.");
            return;
        }

        foreach (var total in totals)
        {
            var name = AiProviderCatalog.Get(total.Provider).DisplayName;
            var cached = total.CachedInputTokens > 0 ? $" ({FormatCount(total.CachedInputTokens)} cached)" : string.Empty;
            var missing = total.RequestsWithoutUsage > 0 ? $" · {total.RequestsWithoutUsage} without counts" : string.Empty;
            UsageLines.Add(
                $"{name} {total.Model}: {total.Requests} {(total.Requests == 1 ? "request" : "requests")} · "
                + $"{FormatCount(total.InputTokens)} in{cached} · {FormatCount(total.OutputTokens)} out{missing}");
        }

        if (_client.Usage.Recent(1) is [var last])
        {
            UsageLines.Add(
                $"Last: {PurposeName(last.Purpose)} · {AiProviderCatalog.Get(last.Provider).DisplayName} {last.Model} · "
                + $"{last.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s · {OutcomeText(last)}");
        }
    }

    [RelayCommand]
    private void ClearUsage()
    {
        _client.Usage.Clear();
        RefreshUsage();
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task RefreshModelsAsync(CancellationToken cancellationToken)
    {
        var provider = SelectedDefaultProvider;
        IsRefreshingModels = true;
        ModelListStatus = null;
        try
        {
            var models = await _client.RefreshModelsAsync(provider, cancellationToken);
            ModelListStatus = $"{models.Count} {AiProviderCatalog.Get(provider).DisplayName} models available.";
        }
        catch (AiProviderException exception)
        {
            ModelListStatus = exception.Message;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ModelListStatus = null;
        }
        finally
        {
            IsRefreshingModels = false;
        }
    }

    /// <summary>
    /// A tool's selector, the same instance AI settings shows, so a tool's own settings page and
    /// Settings → AI always agree (and both follow key and model-list changes).
    /// </summary>
    public AiRouteChoiceViewModel RouteFor(AiPurpose purpose) =>
        ToolRoutes.First(row => row.Choice.Purpose == purpose).Choice;

    /// <summary>Leaving the settings page: any key being typed is discarded (never kept).</summary>
    public void CancelEdits()
    {
        foreach (var provider in Providers) provider.CancelEditCommand.Execute(null);
    }

    /// <summary>The model a provider's connection test checks: the one it is used with.</summary>
    internal string ModelToTest(AiProviderId provider)
    {
        var (defaultProvider, defaultModel) = AiRouting.DefaultRoute(_settings.Ai);
        if (provider == defaultProvider) return defaultModel;
        foreach (var purpose in AiRouting.Purposes)
        {
            var route = _routing.Resolve(purpose);
            if (route.Provider == provider) return route.Model;
        }

        return AiProviderCatalog.Get(provider).RecommendedModel;
    }

    internal void RefreshReadiness()
    {
        OnPropertyChanged(nameof(DefaultCapabilitiesText));
        OnPropertyChanged(nameof(DefaultReadinessText));
        OnPropertyChanged(nameof(HasDefaultReadinessProblem));
        foreach (var row in ToolRoutes) row.Choice.Refresh();
    }

    private string CapabilitiesText(AiProviderId provider, string model) => CapabilitiesText(_client, provider, model);

    private bool Persist(Action<AiSettings> update)
    {
        var snapshot = (_settings.Ai.DefaultProvider, _settings.Ai.DefaultModel);
        update(_settings.Ai);
        if (!_settingsStore.Save(_settings))
        {
            (_settings.Ai.DefaultProvider, _settings.Ai.DefaultModel) = snapshot;
            ErrorMessage = "Could not save settings.";
            return false;
        }

        ErrorMessage = null;
        _routing.NotifyChanged();
        return true;
    }

    private void RebuildDefaultModelOptions()
    {
        var provider = SelectedDefaultProvider;
        DefaultModelOptions.Clear();
        foreach (var model in _client.Models.ModelsFor(provider))
        {
            DefaultModelOptions.Add(new AiModelChoice(model.Id, model.DisplayName));
        }

        if (DefaultModelOptions.All(choice => !string.Equals(choice.Model, _defaultModelText, StringComparison.Ordinal)))
        {
            // The current model stays visible even when it is retired; a retired one cannot be chosen again.
            var current = _client.Models.Describe(provider, _defaultModelText);
            DefaultModelOptions.Add(new AiModelChoice(_defaultModelText, current.DisplayName, IsSelectable: !current.IsLegacy));
        }

        OnPropertyChanged(nameof(DefaultCapabilitiesText));
        foreach (var row in ToolRoutes) row.Choice.Refresh();
    }

    internal static string PurposeName(AiPurpose purpose) => purpose switch
    {
        AiPurpose.QuickChat => "Quick Chat",
        AiPurpose.Translation => "Translation",
        AiPurpose.Hover => "Word hover",
        AiPurpose.NotesEditing => "Notes editing",
        AiPurpose.NotesFormula => "Notes formula",
        _ => "Notes Other"
    };

    private static string OutcomeText(AiUsageRecord record) => record.Outcome switch
    {
        AiRequestOutcome.Completed => record.Usage.InputTokens is null && record.Usage.OutputTokens is null
            ? "no token counts reported"
            : $"{FormatCount(record.Usage.InputTokens ?? 0)} in / {FormatCount(record.Usage.OutputTokens ?? 0)} out",
        AiRequestOutcome.Cancelled => "cancelled",
        _ => $"failed ({record.Error})"
    };

    private static string FormatCount(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string FormatTokens(long tokens) => tokens >= 1_000_000
        ? (tokens / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M"
        : tokens >= 1_000 ? (tokens / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K" : tokens.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One per-tool override row in AI settings.</summary>
public sealed record AiToolRouteRow(string Label, AiRouteChoiceViewModel Choice);

/// <summary>One provider's key: masked status, add/replace, remove, and an explicit connection test.</summary>
public sealed partial class AiProviderCredentialViewModel : ObservableObject
{
    private readonly IAiClient _client;
    private readonly AiSettingsViewModel _owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisplayMode))]
    private bool _isEditing;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool? _statusSucceeded;

    [ObservableProperty]
    private bool _isTesting;

    public AiProviderCredentialViewModel(AiProviderInfo provider, IAiClient client, AiSettingsViewModel owner)
    {
        Provider = provider;
        _client = client;
        _owner = owner;
    }

    public AiProviderInfo Provider { get; }

    public string DisplayName => Provider.DisplayName;

    public bool IsDisplayMode => !IsEditing;

    public string KeyStatus
    {
        get
        {
            var status = _client.Credentials.GetStatus(Provider.Id);
            return status.Source switch
            {
                AiCredentialSource.Stored => status.MaskedKey ?? "Saved",
                AiCredentialSource.Environment => $"From {AiCredentialVault.OpenAiEnvironmentVariable} {status.MaskedKey}",
                _ => "No key"
            };
        }
    }

    public bool HasStoredKey => _client.Credentials.GetStatus(Provider.Id).Source == AiCredentialSource.Stored;

    public bool HasAnyKey => _client.Credentials.GetStatus(Provider.Id).IsAvailable;

    public string SaveActionLabel => HasStoredKey ? "Replace" : "Add key";

    public string KeyBoxAutomationName => $"New {Provider.DisplayName} API key";

    /// <summary>Saves the key (DPAPI, this Windows user). The key is never kept anywhere else.</summary>
    public bool SaveKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            StatusMessage = "Enter an API key.";
            StatusSucceeded = false;
            return false;
        }

        try
        {
            _client.Credentials.Save(Provider.Id, apiKey);
            IsEditing = false;
            StatusMessage = null;
            Refresh();
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StatusMessage = "Could not save the API key securely.";
            StatusSucceeded = false;
            return false;
        }
    }

    [RelayCommand]
    private void BeginEdit()
    {
        foreach (var other in _owner.Providers) other.IsEditing = false;
        StatusMessage = null;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        StatusMessage = null;
        IsEditing = false;
    }

    [RelayCommand(CanExecute = nameof(HasStoredKey))]
    private void RemoveKey()
    {
        try
        {
            _client.Credentials.Remove(Provider.Id);
            StatusMessage = null;
            IsEditing = false;
            Refresh();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StatusMessage = "Could not remove the API key.";
            StatusSucceeded = false;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = false, CanExecute = nameof(HasAnyKey))]
    private async Task TestAsync(CancellationToken cancellationToken)
    {
        IsTesting = true;
        StatusMessage = "Testing…";
        StatusSucceeded = null;
        try
        {
            var result = await _client.TestConnectionAsync(Provider.Id, _owner.ModelToTest(Provider.Id), cancellationToken);
            StatusMessage = result.Message;
            StatusSucceeded = result.Succeeded;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusMessage = null;
        }
        finally
        {
            IsTesting = false;
        }
    }

    partial void OnStatusMessageChanged(string? value)
    {
        if (string.IsNullOrEmpty(value)) StatusSucceeded = null;
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(KeyStatus));
        OnPropertyChanged(nameof(HasStoredKey));
        OnPropertyChanged(nameof(HasAnyKey));
        OnPropertyChanged(nameof(SaveActionLabel));
        RemoveKeyCommand.NotifyCanExecuteChanged();
        TestCommand.NotifyCanExecuteChanged();
        _owner.RefreshReadiness();
    }
}
