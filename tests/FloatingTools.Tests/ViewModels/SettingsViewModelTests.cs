using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Application settings other than AI (language, appearance, history). AI keys, models and
/// per-tool routes are covered by <see cref="AiSettingsViewModelTests"/>.
/// </summary>
public sealed class SettingsViewModelTests
{
    [Fact]
    public void LanguageModeOptions_ExposeHumanReadableDisplayNamesWithoutChangingValues()
    {
        var viewModel = Create();

        Assert.Collection(
            viewModel.LanguageModes,
            option =>
            {
                Assert.Equal(TranslationLanguageMode.Automatic, option.Value);
                Assert.Equal("Automatic Hebrew ↔ English", option.DisplayName);
            },
            option =>
            {
                Assert.Equal(TranslationLanguageMode.HebrewToEnglish, option.Value);
                Assert.Equal("Hebrew → English", option.DisplayName);
            },
            option =>
            {
                Assert.Equal(TranslationLanguageMode.EnglishToHebrew, option.Value);
                Assert.Equal("English → Hebrew", option.DisplayName);
            });
    }

    [Fact]
    public void SelectingLanguageMode_PersistsTheEnumValueUnchanged()
    {
        var settings = new AppSettings();
        var viewModel = Create(settings);

        viewModel.SelectedLanguageMode = TranslationLanguageMode.EnglishToHebrew;

        Assert.Equal(TranslationLanguageMode.EnglishToHebrew, settings.LanguageMode);
        Assert.Equal(TranslationLanguageMode.EnglishToHebrew, viewModel.SelectedLanguageMode);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(500)]
    public void HistoryLimit_PersistsAndAppliesImmediately(int limit)
    {
        var applied = 0;
        var initial = limit == HistoryLimitOptions.Default ? 50 : HistoryLimitOptions.Default;
        var viewModel = Create(
            new AppSettings { HistoryLimit = initial },
            historyLimitChanged: value => applied = value);

        viewModel.SelectedHistoryLimit = limit;

        Assert.Equal(limit, viewModel.SelectedHistoryLimit);
        Assert.Equal(limit, applied);
    }

    [Fact]
    public void ApplicationLanguage_DefaultsToSystemAndExposesAllSupportedChoices()
    {
        var viewModel = Create();

        Assert.Equal(ApplicationLanguageMode.System,
            viewModel.SelectedApplicationLanguage);
        Assert.Collection(
            viewModel.ApplicationLanguageChoices,
            choice => Assert.Equal(
                (ApplicationLanguageMode.System, "System"),
                (choice.Value, choice.DisplayName)),
            choice => Assert.Equal(
                (ApplicationLanguageMode.English, "English"),
                (choice.Value, choice.DisplayName)),
            choice => Assert.Equal(
                (ApplicationLanguageMode.Hebrew, "Hebrew"),
                (choice.Value, choice.DisplayName)));
    }

    [Fact]
    public void ApplicationLanguage_PersistsAndNotifiesCurrentConsumersImmediately()
    {
        var settings = new AppSettings();
        var store = new RecordingSettingsStore(settings);
        var viewModel = Create(settings, settingsStore: store);
        ApplicationLanguageMode? changed = null;
        viewModel.ApplicationLanguageChanged += value => changed = value;

        viewModel.SelectedApplicationLanguage = ApplicationLanguageMode.Hebrew;

        Assert.Equal(ApplicationLanguageMode.Hebrew, settings.ApplicationLanguage);
        Assert.Equal(ApplicationLanguageMode.Hebrew,
            viewModel.SelectedApplicationLanguage);
        Assert.Equal(ApplicationLanguageMode.Hebrew, changed);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public void ApplicationLanguage_InvalidSelectionNormalizesToSystem()
    {
        var settings = new AppSettings
        {
            ApplicationLanguage = ApplicationLanguageMode.Hebrew
        };
        var viewModel = Create(settings);

        viewModel.SelectedApplicationLanguage = (ApplicationLanguageMode)999;

        Assert.Equal(ApplicationLanguageMode.System, settings.ApplicationLanguage);
        Assert.Equal(ApplicationLanguageMode.System,
            viewModel.SelectedApplicationLanguage);
    }

    [Fact]
    public void Appearance_DefaultsToSystemAndExposesAllSupportedChoices()
    {
        var viewModel = Create();

        Assert.Equal(AppAppearanceMode.System, viewModel.SelectedAppearance);
        Assert.Collection(
            viewModel.AppearanceChoices,
            choice => Assert.Equal(
                (AppAppearanceMode.System, "System"),
                (choice.Value, choice.DisplayName)),
            choice => Assert.Equal(
                (AppAppearanceMode.Dark, "Dark"),
                (choice.Value, choice.DisplayName)),
            choice => Assert.Equal(
                (AppAppearanceMode.Light, "Light"),
                (choice.Value, choice.DisplayName)));
    }

    [Fact]
    public void Appearance_PersistsAndNotifiesCurrentConsumersImmediately()
    {
        var settings = new AppSettings();
        var store = new RecordingSettingsStore(settings);
        var viewModel = Create(settings, settingsStore: store);
        AppAppearanceMode? changed = null;
        viewModel.AppearanceChanged += value => changed = value;

        viewModel.SelectedAppearance = AppAppearanceMode.Light;

        Assert.Equal(AppAppearanceMode.Light, settings.Appearance);
        Assert.Equal(AppAppearanceMode.Light, viewModel.SelectedAppearance);
        Assert.Equal(AppAppearanceMode.Light, changed);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public void Appearance_InvalidSelectionNormalizesToSystem()
    {
        var settings = new AppSettings { Appearance = AppAppearanceMode.Dark };
        var viewModel = Create(settings);

        viewModel.SelectedAppearance = (AppAppearanceMode)999;

        Assert.Equal(AppAppearanceMode.System, settings.Appearance);
        Assert.Equal(AppAppearanceMode.System, viewModel.SelectedAppearance);
    }

    [Fact]
    public void AppearanceStyle_DefaultsToSlateAndListsAllFiveLooks()
    {
        var viewModel = Create();

        Assert.Equal(AppAppearanceStyle.Slate, viewModel.SelectedAppearanceStyle);
        Assert.Equal(
            ["Slate", "Paper", "Ink", "Mono", "Graphite Tint"],
            viewModel.AppearanceStyleChoices.Select(choice => choice.DisplayName).ToArray());
    }

    [Fact]
    public void AppearanceStyle_PersistsAndNotifiesWithoutTouchingTheThemeMode()
    {
        var settings = new AppSettings { Appearance = AppAppearanceMode.Dark };
        var store = new RecordingSettingsStore(settings);
        var viewModel = Create(settings, settingsStore: store);
        AppAppearanceStyle? changed = null;
        viewModel.AppearanceStyleChanged += value => changed = value;

        viewModel.SelectedAppearanceStyle = AppAppearanceStyle.Mono;

        Assert.Equal(AppAppearanceStyle.Mono, settings.AppearanceStyle);
        Assert.Equal(AppAppearanceStyle.Mono, changed);
        Assert.Equal(AppAppearanceMode.Dark, settings.Appearance);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public void AppearanceStyle_InvalidSelectionNormalizesToSlate()
    {
        var settings = new AppSettings { AppearanceStyle = AppAppearanceStyle.Ink };
        var viewModel = Create(settings);

        viewModel.SelectedAppearanceStyle = (AppAppearanceStyle)999;

        Assert.Equal(AppAppearanceStyle.Slate, settings.AppearanceStyle);
        Assert.Equal(AppAppearanceStyle.Slate, viewModel.SelectedAppearanceStyle);
    }

    private static SettingsViewModel Create(
        AppSettings? settings = null,
        IAppSettingsStore? settingsStore = null,
        Action<int>? historyLimitChanged = null)
    {
        settings ??= new AppSettings();
        return new SettingsViewModel(
            settings,
            settingsStore ?? new InMemoryAppSettingsStore(settings),
            historyLimitChanged ?? (_ => { }));
    }

    private sealed class RecordingSettingsStore(AppSettings settings)
        : IAppSettingsStore
    {
        public int SaveCount { get; private set; }

        public AppSettings Load() => settings;

        public bool Save(AppSettings value)
        {
            SaveCount++;
            return true;
        }
    }
}
