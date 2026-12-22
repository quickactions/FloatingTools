using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Application settings: language, appearance, history and shortcuts. AI keys, models and
/// per-tool routes live in <see cref="Ai"/> (one place for every tool).
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _settingsStore;
    private readonly Action<int> _historyLimitChanged;
    private ApplicationLanguageMode _selectedApplicationLanguage;
    private AppAppearanceMode _selectedAppearance;
    private AppAppearanceStyle _selectedAppearanceStyle;
    private TranslationLanguageMode _selectedLanguageMode;
    private int _selectedHistoryLimit;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _globalShortcutsStatusMessage;

    public SettingsViewModel(
        AppSettings settings,
        IAppSettingsStore settingsStore,
        Action<int> historyLimitChanged,
        LanguagePreferencesService? languagePreferences = null,
        AiSettingsViewModel? ai = null,
        AiRouteChoiceViewModel? translationRoute = null)
    {
        _settings = settings;
        Languages = languagePreferences ?? new LanguagePreferencesService(settings, settingsStore);
        Languages.Changed += (_, _) => RaiseLanguagePropertiesChanged();
        _settingsStore = settingsStore;
        _historyLimitChanged = historyLimitChanged;
        Ai = ai;
        TranslationRoute = translationRoute;
        _selectedApplicationLanguage = Enum.IsDefined(settings.ApplicationLanguage)
            ? settings.ApplicationLanguage
            : ApplicationLanguageMode.System;
        _selectedAppearance = Enum.IsDefined(settings.Appearance)
            ? settings.Appearance
            : AppAppearanceMode.System;
        _selectedAppearanceStyle = Enum.IsDefined(settings.AppearanceStyle)
            ? settings.AppearanceStyle
            : AppAppearanceStyle.Slate;
        _selectedLanguageMode = Enum.IsDefined(settings.LanguageMode)
            ? settings.LanguageMode
            : TranslationLanguageMode.Automatic;
        _selectedHistoryLimit = HistoryLimitOptions.Normalize(settings.HistoryLimit);
    }

    /// <summary>Central AI settings (null where a test builds settings without AI).</summary>
    public AiSettingsViewModel? Ai { get; }

    /// <summary>Translation's model (the application default unless overridden).</summary>
    public AiRouteChoiceViewModel? TranslationRoute { get; }

    public IReadOnlyList<ApplicationLanguageChoice> ApplicationLanguageChoices { get; } =
    [
        new(ApplicationLanguageMode.System, "System"),
        new(ApplicationLanguageMode.English, "English"),
        new(ApplicationLanguageMode.Hebrew, "Hebrew")
    ];

    public IReadOnlyList<AppAppearanceStyleChoice> AppearanceStyleChoices { get; } =
    [
        new(AppAppearanceStyle.Slate, "Slate"),
        new(AppAppearanceStyle.Paper, "Paper"),
        new(AppAppearanceStyle.Ink, "Ink"),
        new(AppAppearanceStyle.Mono, "Mono"),
        new(AppAppearanceStyle.GraphiteTint, "Graphite Tint")
    ];

    public IReadOnlyList<AppAppearanceChoice> AppearanceChoices { get; } =
    [
        new(AppAppearanceMode.System, "System"),
        new(AppAppearanceMode.Dark, "Dark"),
        new(AppAppearanceMode.Light, "Light")
    ];

    /// <summary>The text of application Settings, in the app's language (<see cref="ApplyLanguage"/>).</summary>
    public SettingsStrings Text => Navigation.Text;

    public IReadOnlyList<int> SupportedHistoryLimits => HistoryLimitOptions.Supported;

    public IReadOnlyList<LanguageModeChoice> LanguageModes { get; } =
    [
        new(TranslationLanguageMode.Automatic, "Automatic Hebrew ↔ English"),
        new(TranslationLanguageMode.HebrewToEnglish, "Hebrew → English"),
        new(TranslationLanguageMode.EnglishToHebrew, "English → Hebrew")
    ];

    public event Action<ApplicationLanguageMode>? ApplicationLanguageChanged;

    public ApplicationLanguageMode SelectedApplicationLanguage
    {
        get => _selectedApplicationLanguage;
        set
        {
            var normalized = Enum.IsDefined(value)
                ? value
                : ApplicationLanguageMode.System;
            if (normalized == _selectedApplicationLanguage
                || !PersistSetting(
                    () => _settings.ApplicationLanguage,
                    previous => _settings.ApplicationLanguage = previous,
                    () => _settings.ApplicationLanguage = normalized))
            {
                return;
            }

            SetProperty(ref _selectedApplicationLanguage, normalized);
            ApplicationLanguageChanged?.Invoke(normalized);
        }
    }

    public event Action<AppAppearanceMode>? AppearanceChanged;

    public event Action<AppAppearanceStyle>? AppearanceStyleChanged;

    public AppAppearanceStyle SelectedAppearanceStyle
    {
        get => _selectedAppearanceStyle;
        set
        {
            var normalized = Enum.IsDefined(value) ? value : AppAppearanceStyle.Slate;
            if (normalized == _selectedAppearanceStyle
                || !PersistSetting(
                    () => _settings.AppearanceStyle,
                    previous => _settings.AppearanceStyle = previous,
                    () => _settings.AppearanceStyle = normalized))
            {
                return;
            }

            SetProperty(ref _selectedAppearanceStyle, normalized);
            AppearanceStyleChanged?.Invoke(normalized);
        }
    }

    public AppAppearanceMode SelectedAppearance
    {
        get => _selectedAppearance;
        set
        {
            var normalized = Enum.IsDefined(value)
                ? value
                : AppAppearanceMode.System;
            if (normalized == _selectedAppearance
                || !PersistSetting(
                    () => _settings.Appearance,
                    previous => _settings.Appearance = previous,
                    () => _settings.Appearance = normalized))
            {
                return;
            }

            SetProperty(ref _selectedAppearance, normalized);
            AppearanceChanged?.Invoke(normalized);
        }
    }

    public TranslationLanguageMode SelectedLanguageMode
    {
        get => _selectedLanguageMode;
        set
        {
            var normalized = Enum.IsDefined(value)
                ? value
                : TranslationLanguageMode.Automatic;
            if (SetProperty(ref _selectedLanguageMode, normalized))
            {
                // The old he/en mode is a translation target on the shared languages.
                var target = normalized switch
                {
                    TranslationLanguageMode.HebrewToEnglish => "en",
                    TranslationLanguageMode.EnglishToHebrew => "he",
                    _ => null
                };
                if (!Languages.TryUpdate(current => current with { TranslationTarget = target }))
                    ErrorMessage = Text.CouldNotSave;
            }
        }
    }

    public int SelectedHistoryLimit
    {
        get => _selectedHistoryLimit;
        set
        {
            var normalized = HistoryLimitOptions.Normalize(value);
            if (SetProperty(ref _selectedHistoryLimit, normalized))
            {
                if (PersistSetting(
                        () => _settings.HistoryLimit,
                        previous => _settings.HistoryLimit = previous,
                        () => _settings.HistoryLimit = normalized))
                {
                    _historyLimitChanged(normalized);
                }
            }
        }
    }

    private bool PersistSetting<T>(
        Func<T> getPrevious,
        Action<T> restore,
        Action update)
    {
        var previous = getPrevious();
        update();
        if (_settingsStore.Save(_settings))
        {
            ErrorMessage = null;
            return true;
        }

        restore(previous);
        ErrorMessage = Text.CouldNotSave;
        return false;
    }
}

public sealed record LanguageModeChoice(
    TranslationLanguageMode Value,
    string DisplayName);
