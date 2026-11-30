using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.Tests.Services.Languages;

public sealed class ScriptDetectorTests
{
    [Theory]
    [InlineData("שלום עולם", WritingScript.Hebrew)]
    [InlineData("Hello world", WritingScript.Latin)]
    [InlineData("Привет мир", WritingScript.Cyrillic)]
    [InlineData("مرحبا بالعالم", WritingScript.Arabic)]
    [InlineData("Γειά σου κόσμε", WritingScript.Greek)]
    [InlineData("你好世界", WritingScript.Han)]
    [InlineData("こんにちは世界", WritingScript.Kana)]
    [InlineData("안녕하세요", WritingScript.Hangul)]
    [InlineData("नमस्ते", WritingScript.Devanagari)]
    [InlineData("สวัสดี", WritingScript.Thai)]
    [InlineData("12 + 34 = 46", WritingScript.Unknown)]
    [InlineData("", WritingScript.Unknown)]
    public void DominantScript_ComesFromTheLetters(string text, WritingScript expected)
        => Assert.Equal(expected, ScriptDetector.Dominant(text));

    [Fact]
    public void WordsCountNotLetters_ALongEnglishTermDoesNotOutweighAHebrewSentence()
    {
        var profile = ScriptDetector.Profile("אני משתמש ב-internationalization בפרויקט");

        Assert.Equal(WritingScript.Hebrew, profile.Dominant);
        Assert.Equal(4, profile[WritingScript.Hebrew]);
        Assert.Equal(1, profile[WritingScript.Latin]);
    }

    [Theory]
    [InlineData(@"פתח את C:\Users\name\file.txt")]
    [InlineData("שלח ל-user@example.com")]
    [InlineData("הרץ dotnet_test_v2 עכשיו")]
    [InlineData("ראה https://example.com/page")]
    public void TechnicalTokens_AreNotLatinWords(string text)
    {
        var profile = ScriptDetector.Profile(text);

        Assert.Equal(WritingScript.Hebrew, profile.Dominant);
        Assert.Equal(0, profile[WritingScript.Latin]);
        Assert.False(profile.IsMixed);
    }

    [Fact]
    public void TieGoesToTheNonLatinScript()
        => Assert.Equal(WritingScript.Hebrew, ScriptDetector.Dominant("שלום hello"));

    [Fact]
    public void NiqqudGereshAndApostrophesContinueAWord()
    {
        Assert.Equal(1, ScriptDetector.Profile("שָׁלוֹם")[WritingScript.Hebrew]);
        Assert.Equal(1, ScriptDetector.Profile("צ׳יפס")[WritingScript.Hebrew]);
        Assert.Equal(1, ScriptDetector.Profile("צה״ל")[WritingScript.Hebrew]);
        Assert.Equal(1, ScriptDetector.Profile("don't")[WritingScript.Latin]);
    }

    [Fact]
    public void Mixed_WhenTheDominantScriptHasLessThanThreeQuarters()
    {
        Assert.True(ScriptDetector.Profile("שלום עולם hello world").IsMixed);
        Assert.False(ScriptDetector.Profile("שלום עולם יפה מאוד hello").IsMixed);
        Assert.False(ScriptDetector.Profile("こんにちは世界").IsMixed); // kana with kanji is one language
    }

    [Fact]
    public void FormulasAreSkippedOnlyWhenAsked_AndOnlyInBalancedDollars()
    {
        const string text = "ההסתברות היא $P(A \\mid B) = \\frac{a}{b}$ כאן";

        Assert.Equal(0, ScriptDetector.Profile(text, skipFormulas: true)[WritingScript.Latin]);
        Assert.Equal(WritingScript.Hebrew, ScriptDetector.Profile(text, skipFormulas: true).Dominant);
        Assert.Equal(2, ScriptDetector.Profile("עולה $5 בלבד", skipFormulas: true)[WritingScript.Hebrew]); // one "$" is currency
    }
}

public sealed class SupportedLanguagesTests
{
    [Theory]
    [InlineData("he", "he")]
    [InlineData("HE", "he")]
    [InlineData(" en-US ", "en")]
    [InlineData("pt_BR", "pt")]
    [InlineData("iw", "he")]
    [InlineData("xx", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalize_AcceptsCaseRegionAndTheOldHebrewCode(string? code, string? expected)
        => Assert.Equal(expected, SupportedLanguages.Normalize(code));

    [Fact]
    public void EveryLanguageHasNamesAndADistinctCode()
    {
        Assert.Equal(SupportedLanguages.All.Count, SupportedLanguages.Codes.Distinct().Count());
        Assert.All(SupportedLanguages.All, language =>
        {
            Assert.False(string.IsNullOrWhiteSpace(language.EnglishName));
            Assert.False(string.IsNullOrWhiteSpace(language.NativeName));
            Assert.NotEqual(WritingScript.Unknown, language.Script);
        });
        Assert.True(SupportedLanguages.Find("he")!.IsRightToLeft);
        Assert.True(SupportedLanguages.Find("ar")!.IsRightToLeft);
        Assert.False(SupportedLanguages.Find("en")!.IsRightToLeft);
    }
}

public sealed class LanguagePreferencesTests
{
    private static readonly LanguagePreferences HebrewEnglish = LanguagePreferences.Default;

    [Theory]
    [InlineData("שלום עולם", "he", "en")]
    [InlineData("Hello world", "en", "he")]
    [InlineData("Привет мир", null, "he")] // any other language goes into my language (ru or uk: the provider tells)
    [InlineData("Γειά σου κόσμε", "el", "he")]
    [InlineData("مرحبا بالعالم", "ar", "he")]
    public void Automatic_RoutesBetweenMyTwoLanguages(string text, string? source, string target)
    {
        var route = HebrewEnglish.ResolveTranslation(text);

        Assert.Equal(source, route.SourceLanguage);
        Assert.Equal(target, route.TargetLanguage);
        Assert.Null(route.FallbackTargetLanguage);
    }

    [Fact]
    public void Automatic_MixedHebrewTechnicalText_IsHebrew()
    {
        var route = HebrewEnglish.ResolveTranslation(@"שמור את הקובץ ב-C:\Temp\report.pdf ואז הרץ build");

        Assert.Equal("he", route.SourceLanguage);
        Assert.Equal("en", route.TargetLanguage);
    }

    [Fact]
    public void Automatic_SameScriptPair_LetsTheProviderDecideWithAFallback()
    {
        var englishFrench = new LanguagePreferences("en", "fr");

        var route = englishFrench.ResolveTranslation("Bonjour tout le monde");

        Assert.Null(route.SourceLanguage);
        Assert.Equal("en", route.TargetLanguage);
        Assert.Equal("fr", route.FallbackTargetLanguage);
    }

    [Theory]
    [InlineData("en", "שלום", "he", "en", null)]
    [InlineData("en", "Hello", "en", "he", null)] // already in the target: never into its own language
    [InlineData("he", "Hello", "en", "he", null)]
    [InlineData("he", "שלום", "he", "en", null)]
    [InlineData("en", "Привет", null, "en", null)]
    [InlineData("en", "Γειά σου", "el", "en", null)]
    public void ExplicitTarget_NeverTranslatesIntoTheSameLanguage(
        string target, string text, string? source, string expectedTarget, string? fallback)
    {
        var preferences = HebrewEnglish with { TranslationTarget = target };

        var route = preferences.ResolveTranslation(text);

        Assert.Equal(source, route.SourceLanguage);
        Assert.Equal(expectedTarget, route.TargetLanguage);
        Assert.Equal(fallback, route.FallbackTargetLanguage);
    }

    [Fact]
    public void ExplicitTarget_UnknownLanguageInTheTargetScript_GetsAFallback()
    {
        // French text with an English target: Latin, but not known to be English.
        var preferences = new LanguagePreferences("he", "ru", TranslationTarget: "en");

        var route = preferences.ResolveTranslation("Bonjour tout le monde");

        Assert.Null(route.SourceLanguage);
        Assert.Equal("en", route.TargetLanguage);
        Assert.Equal("he", route.FallbackTargetLanguage);
    }

    [Fact]
    public void ExplicitTarget_CanBeIgnored()
    {
        var preferences = HebrewEnglish with { TranslationTarget = "en" };

        Assert.Equal("he", preferences.ResolveTranslation("Hello", useExplicitTarget: false).TargetLanguage);
    }

    [Fact]
    public void UserLanguagesWinForASharedScript()
    {
        // Cyrillic for someone whose second language is Ukrainian is Ukrainian, not Russian.
        var preferences = new LanguagePreferences("he", "uk");

        var route = preferences.ResolveTranslation("Привіт світ");

        Assert.Equal("uk", route.SourceLanguage);
        Assert.Equal("he", route.TargetLanguage);
    }

    [Theory]
    [InlineData("שלום לכולם", "en")]
    [InlineData("Hello everyone", "he")]
    [InlineData("Привет", "he")]
    [InlineData("שלום עולם hello world", null)] // too mixed: the user chooses
    [InlineData("12345", null)]
    [InlineData("הנוסחה $\\frac{a}{b} + \\sin x$ פשוטה", "en")] // formulas say nothing about the prose
    public void PairTarget_ForNotesAi(string text, string? expected)
        => Assert.Equal(expected, HebrewEnglish.ResolvePairTarget(text));

    [Fact]
    public void PairTarget_FollowsTheUsersLanguages()
    {
        var russianEnglish = new LanguagePreferences("ru", "en");

        Assert.Equal("en", russianEnglish.ResolvePairTarget("Привет всем"));
        Assert.Equal("ru", russianEnglish.ResolvePairTarget("Hello everyone"));
        Assert.Equal("ru", russianEnglish.ResolvePairTarget("שלום לכולם"));
    }

    [Fact]
    public void Words_GoIntoMyLanguage_OrMySecondWhenAlreadyMine()
    {
        Assert.Equal(new TranslationRoute("en", "he", null), HebrewEnglish.ResolveWord("apply"));
        Assert.Equal(new TranslationRoute("he", "en", null), HebrewEnglish.ResolveWord("שלום"));
        Assert.Equal(WritingScript.Latin, HebrewEnglish.LookupScript);
        Assert.Equal(WritingScript.Hebrew, new LanguagePreferences("en", "he").LookupScript);
    }

    [Fact]
    public void From_RepairsInvalidOrDuplicateLanguages()
    {
        Assert.Equal(LanguagePreferences.Default, LanguagePreferences.From(null));

        var invalid = LanguagePreferences.From(new LanguageSettings { Primary = "xx", Secondary = "yy" });
        Assert.Equal(("he", "en"), (invalid.Primary, invalid.Secondary));

        var duplicate = LanguagePreferences.From(new LanguageSettings { Primary = "en", Secondary = "en" });
        Assert.Equal("en", duplicate.Primary);
        Assert.Equal("he", duplicate.Secondary);

        var regional = LanguagePreferences.From(new LanguageSettings { Primary = "ru-RU", Secondary = "EN", TranslationTarget = "zz" });
        Assert.Equal(("ru", "en", (string?)null), (regional.Primary, regional.Secondary, regional.TranslationTarget));
    }

    [Theory]
    [InlineData(TranslationLanguageMode.Automatic, null)]
    [InlineData(TranslationLanguageMode.HebrewToEnglish, "en")]
    [InlineData(TranslationLanguageMode.EnglishToHebrew, "he")]
    public void LegacyMode_MigratesAndRoundTrips(TranslationLanguageMode mode, string? target)
    {
        var languages = LanguageSettings.FromLegacy(mode);

        Assert.Equal(("he", "en", target), (languages.Primary, languages.Secondary, languages.TranslationTarget));
        Assert.False(languages.TranslateCapturedText);
        Assert.True(languages.TranslateWordsOnHover);
        Assert.Equal(mode, languages.ToLegacyMode());
    }

    [Fact]
    public void LegacyMode_IsAutomaticForOtherLanguages()
        => Assert.Equal(TranslationLanguageMode.Automatic,
            new LanguageSettings { Primary = "ru", Secondary = "en", TranslationTarget = "en" }.ToLegacyMode());
}

public sealed class LanguagePreferencesServiceTests
{
    [Fact]
    public void OldSettings_MigrateFromTheLegacyMode()
    {
        var settings = new AppSettings { LanguageMode = TranslationLanguageMode.EnglishToHebrew };

        var service = new LanguagePreferencesService(settings);

        Assert.Equal("he", service.Current.TranslationTarget);
        Assert.NotNull(settings.Languages);
        Assert.Equal("he", settings.Languages!.TranslationTarget);
    }

    [Fact]
    public void Update_SavesThenNotifies_AndKeepsTheLegacyModeInStep()
    {
        var settings = new AppSettings();
        var store = new RecordingStore();
        var service = new LanguagePreferencesService(settings, store);
        LanguagePreferences? notified = null;
        service.Changed += (_, value) => notified = value;

        Assert.True(service.TryUpdate(current => current with { TranslationTarget = "en", TranslateCapturedText = true }));

        Assert.Equal(1, store.Saves);
        Assert.Equal("en", notified!.TranslationTarget);
        Assert.True(settings.Languages!.TranslateCapturedText);
        Assert.Equal(TranslationLanguageMode.HebrewToEnglish, settings.LanguageMode);
    }

    [Fact]
    public void Update_RefusesInvalidLanguagesWithoutSaving()
    {
        var store = new RecordingStore();
        var service = new LanguagePreferencesService(new AppSettings(), store);

        Assert.False(service.TryUpdate(current => current with { Secondary = current.Primary }));
        Assert.False(service.TryUpdate(current => current with { Primary = "xx" }));
        Assert.False(service.TryUpdate(current => current with { TranslationTarget = "zz" }));

        Assert.Equal(0, store.Saves);
        Assert.Equal(LanguagePreferences.Default, service.Current);
    }

    [Fact]
    public void Update_FailedSaveChangesNothing()
    {
        var settings = new AppSettings();
        var service = new LanguagePreferencesService(settings, new RecordingStore { Fails = true });
        var notified = false;
        service.Changed += (_, _) => notified = true;

        Assert.False(service.TryUpdate(current => current with { Primary = "ru" }));

        Assert.False(notified);
        Assert.Equal("he", service.Current.Primary);
        Assert.Equal("he", settings.Languages!.Primary);
        Assert.Equal(TranslationLanguageMode.Automatic, settings.LanguageMode);
    }

    [Fact]
    public void UnchangedUpdate_DoesNotSave()
    {
        var store = new RecordingStore();
        var service = new LanguagePreferencesService(new AppSettings(), store);

        Assert.True(service.TryUpdate(current => current));
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void SettingsFileWithoutLanguages_LoadsWithMigratedLanguages()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            // A file saved by a build before shared languages: the old mode, no "languages".
            var service = new SettingsService(path);
            Assert.True(service.Save(new AppSettings { LanguageMode = TranslationLanguageMode.HebrewToEnglish }));
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            json.Remove("languages");
            File.WriteAllText(path, json.ToJsonString());

            var settings = service.Load();

            Assert.NotNull(settings.Languages);
            Assert.Equal(("he", "en", "en"),
                (settings.Languages!.Primary, settings.Languages.Secondary, settings.Languages.TranslationTarget));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class RecordingStore : IAppSettingsStore
    {
        public int Saves { get; private set; }

        public bool Fails { get; init; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (Fails) return false;
            Saves++;
            return true;
        }
    }
}
