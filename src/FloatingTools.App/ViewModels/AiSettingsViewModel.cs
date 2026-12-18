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
public sealed partial class AiSettingsViewModel : ObservableObject, ISettingsText
{
    private SettingsStrings _text = SettingsStrings.English;

    /// <summary>The text of this page, in the app's language.</summary>
    internal SettingsStrings Text => _text;

    /// <summary>Shows this page in a language; a key being typed and the chosen models stay as they are.</summary>
    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        foreach (var row in ToolRoutes) row.Label = _text.PurposeName(row.Choice.Purpose);
        foreach (var provider in Providers) provider.UseText();
        foreach (var row in ToolRoutes) row.Choice.UseText(_text);
        OnPropertyChanged(nameof(PrivacyNote));
        RefreshReadiness();
        if (IsUsageExpanded) RefreshUsage();
    }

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
            new(_text.PurposeName(AiPurpose.QuickChat), new AiRouteChoiceViewModel(AiPurpose.QuickChat, settings, settingsStore, routing, client)),
            new(_text.PurposeName(AiPurpose.Translation), new AiRouteChoiceViewModel(AiPurpose.Translation, settings, settingsStore, routing, client)),
            new(_text.PurposeName(AiPurpose.Hover), new AiRouteChoiceViewModel(AiPurpose.Hover, settings, settingsStore, routing, client)),
            new(_text.PurposeName(AiPurpose.NotesEditing), new AiRouteChoiceViewModel(AiPurpose.NotesEditing, settings, settingsStore, routing, client)),
            new(_text.PurposeName(AiPurpose.NotesFormula), new AiRouteChoiceViewModel(AiPurpose.NotesFormula, settings, settingsStore, routing, client)),
            new(_text.PurposeName(AiPurpose.NotesOther), new AiRouteChoiceViewModel(AiPurpose.NotesOther, settings, settingsStore, routing, client))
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
                ErrorMessage = _text.InvalidModelId;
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
            return _client.CheckReady(route) is { } problem ? _text.AiProblem(problem) : string.Empty;
        }
    }

    public bool HasDefaultReadinessProblem => DefaultReadinessText.Length > 0;

    public string PrivacyNote => _text.ProvidersPrivacyNote;

    public static string CapabilitiesText(IAiClient client, AiProviderId provider, string model, SettingsStrings? text = null)
    {
        text ??= SettingsStrings.English;
        var capabilities = client.Models.CapabilitiesOf(provider, model);
        if (ReferenceEquals(capabilities, AiModelCapabilities.Unknown))
        {
            return text.CapabilitiesUnknown;
        }

        var parts = new List<string> { capabilities.SupportsImages ? text.AcceptsImages : text.TextOnly };
        if (capabilities.ContextTokens is { } context) parts.Add(text.ContextTokens(FormatTokens(context)));
        if (capabilities.MaxOutputTokens is { } output) parts.Add(text.OutputTokens(FormatTokens(output)));
        return string.Join(" · ", parts);
    }

    [RelayCommand]
    private void ToggleToolRoutes() => IsToolRoutesExpanded = !IsToolRoutesExpanded;

    [RelayCommand]
    private void ToggleCustomModel() => IsCustomModelOpen = !IsCustomModelOpen;

    [RelayCommand]
    private void ToggleUsage() => IsUsageExpanded = !IsUsageExpanded;

    // Opening the section (its button or the expander) shows the counts as they are now.
    partial void OnIsUsageExpandedChanged(bool value)
    {
        if (value) RefreshUsage();
    }

    [RelayCommand]
    private void RefreshUsage()
    {
        UsageLines.Clear();
        var totals = _client.Usage.Totals();
        if (totals.Count == 0)
        {
            UsageLines.Add(_text.NoUsage);
            return;
        }

        foreach (var total in totals)
        {
            UsageLines.Add(_text.UsageLine(AiProviderCatalog.Get(total.Provider).DisplayName, total.Model, total.Requests,
                total.InputTokens, total.CachedInputTokens, total.OutputTokens, total.RequestsWithoutUsage));
        }

        if (_client.Usage.Recent(1) is [var last])
        {
            UsageLines.Add(_text.LastRequest(_text.PurposeName(last.Purpose), AiProviderCatalog.Get(last.Provider).DisplayName, last.Model,
                last.Duration.TotalSeconds, OutcomeText(last)));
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
            ModelListStatus = _text.ModelsAvailable(models.Count, AiProviderCatalog.Get(provider).DisplayName);
        }
        catch (AiProviderException exception)
        {
            ModelListStatus = _text.AiProblem(exception);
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

    private string CapabilitiesText(AiProviderId provider, string model) => CapabilitiesText(_client, provider, model, _text);

    private bool Persist(Action<AiSettings> update)
    {
        var snapshot = (_settings.Ai.DefaultProvider, _settings.Ai.DefaultModel);
        update(_settings.Ai);
        if (!_settingsStore.Save(_settings))
        {
            (_settings.Ai.DefaultProvider, _settings.Ai.DefaultModel) = snapshot;
            ErrorMessage = _text.CouldNotSave;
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

    private string OutcomeText(AiUsageRecord record) => record.Outcome switch
    {
        AiRequestOutcome.Completed => record.Usage.InputTokens is null && record.Usage.OutputTokens is null
            ? _text.NoTokenCounts
            : _text.TokensInOut(record.Usage.InputTokens ?? 0, record.Usage.OutputTokens ?? 0),
        AiRequestOutcome.Cancelled => _text.RequestCancelled,
        _ => _text.RequestFailed(record.Error?.ToString())
    };

    private static string FormatTokens(long tokens) => tokens >= 1_000_000
        ? (tokens / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M"
        : tokens >= 1_000 ? (tokens / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K" : tokens.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One per-tool override row in AI settings (its name follows the app language).</summary>
public sealed partial class AiToolRouteRow(string label, AiRouteChoiceViewModel choice) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelName))]
    private string _label = label;

    public AiRouteChoiceViewModel Choice { get; } = choice;

    /// <summary>The list's name for a screen reader.</summary>
    public string ModelName => Choice.Text.ToolModelName(Label);
}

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
                AiCredentialSource.Stored => status.MaskedKey ?? Text.KeySaved,
                AiCredentialSource.Environment => Text.KeyFromEnvironment(AiCredentialVault.OpenAiEnvironmentVariable, status.MaskedKey),
                _ => Text.NoKey
            };
        }
    }

    public bool HasStoredKey => _client.Credentials.GetStatus(Provider.Id).Source == AiCredentialSource.Stored;

    public bool HasAnyKey => _client.Credentials.GetStatus(Provider.Id).IsAvailable;

    private SettingsStrings Text => _owner.Text;

    public string SaveActionLabel => HasStoredKey ? Text.ReplaceKey : Text.AddKey;

    public string KeyBoxAutomationName => Text.NewKeyName(Provider.DisplayName);

    private Func<SettingsStrings, string?>? _status;

    // A status is kept as words to say, so a language change says it again in the new language.
    private void Say(Func<SettingsStrings, string?>? status, bool? succeeded)
    {
        _status = status;
        StatusMessage = status?.Invoke(Text);
        StatusSucceeded = StatusMessage is null ? null : succeeded;
    }

    internal void UseText()
    {
        var succeeded = StatusSucceeded;
        Say(_status, succeeded);
        OnPropertyChanged(nameof(KeyStatus));
        OnPropertyChanged(nameof(SaveActionLabel));
        OnPropertyChanged(nameof(KeyBoxAutomationName));
    }

    /// <summary>Saves the key (DPAPI, this Windows user). The key is never kept anywhere else.</summary>
    public bool SaveKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Say(text => text.EnterKey, false);
            return false;
        }

        try
        {
            _client.Credentials.Save(Provider.Id, apiKey);
            IsEditing = false;
            Say(null, null);
            Refresh();
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Say(text => text.KeyNotSaved, false);
            return false;
        }
    }

    [RelayCommand]
    private void BeginEdit()
    {
        foreach (var other in _owner.Providers) other.IsEditing = false;
        Say(null, null);
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        Say(null, null);
        IsEditing = false;
    }

    [RelayCommand(CanExecute = nameof(HasStoredKey))]
    private void RemoveKey()
    {
        try
        {
            _client.Credentials.Remove(Provider.Id);
            Say(null, null);
            IsEditing = false;
            Refresh();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Say(text => text.KeyNotRemoved, false);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = false, CanExecute = nameof(HasAnyKey))]
    private async Task TestAsync(CancellationToken cancellationToken)
    {
        IsTesting = true;
        Say(text => text.Testing, null);
        try
        {
            var model = _owner.ModelToTest(Provider.Id);
            var result = await _client.TestConnectionAsync(Provider.Id, model, cancellationToken);
            var provider = Provider.Id;
            Say(text => text.TestResult(result, provider, model), result.Succeeded);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Say(null, null);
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
