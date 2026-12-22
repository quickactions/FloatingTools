using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Settings redesign, Phase 2: the search index (settings, not only categories; English, Hebrew
/// and everyday words; labels only, never values), the search state of the navigation model, and
/// which message links to which setting. The view side is in SettingsSearchRuntimeTests.
/// </summary>
public sealed class SettingsSearchTests
{
    [Theory]
    // English: names, everyday words and plural forms.
    [InlineData("theme", "theme")]
    [InlineData("dark", "theme")]
    [InlineData("dark mode", "theme")]
    [InlineData("zoom", "zoom")]
    [InlineData("panel size", "panel-size")]
    [InlineData("app language", "app-language")]
    [InlineData("api keys", "api-keys")]
    [InlineData("default model", "default-model")]
    [InlineData("pair", "pairing")]
    [InlineData("permissions", "permissions")]
    [InlineData("budget", "spending-limits")]
    [InlineData("monthly limit", "monthly-limit")]
    [InlineData("emergency stop", "stop-ai")]
    [InlineData("resume", "stop-ai")]
    [InlineData("unresolved", "unresolved")]
    [InlineData("privacy", "provider-privacy")]
    [InlineData("tool order", "tool-order")]
    [InlineData("reset all shortcuts", "reset-shortcuts")]
    [InlineData("license", "license")]
    // Hebrew: names, everyday words, final letters, and the one-letter prefixes (ה, ב, ל, ש...).
    [InlineData("ערכת נושא", "theme")]
    [InlineData("כהה", "theme")]
    [InlineData("מצב כהה", "theme")]
    [InlineData("זום", "zoom")]
    [InlineData("גודל החלונית", "panel-size")]
    [InlineData("שפת האפליקציה", "app-language")]
    [InlineData("מפתחות", "api-keys")]
    [InlineData("המפתחות", "api-keys")]
    [InlineData("מודל ברירת המחדל", "default-model")]
    [InlineData("הצמדה", "pairing")]
    [InlineData("בהרשאות", "permissions")]
    [InlineData("תקציב", "spending-limits")]
    [InlineData("מגבלה חודשית", "monthly-limit")]
    [InlineData("עצירה", "stop-ai")]
    [InlineData("עלויות לא פתורות", "unresolved")]
    [InlineData("פרטיות", "provider-privacy")]
    [InlineData("סדר הכלים", "tool-order")]
    [InlineData("רישיון", "license")]
    public void AWord_FindsItsSetting_First(string query, string expected)
    {
        var results = SettingsSearch.Find(query);

        Assert.NotEmpty(results);
        Assert.Equal(expected, results[0].Id);
    }

    [Theory]
    [InlineData("key", SettingsPage.AiProviders)]
    [InlineData("מפתח", SettingsPage.AiProviders)]
    [InlineData("limit", SettingsPage.AiSpending)]
    [InlineData("מגבלה", SettingsPage.AiSpending)]
    [InlineData("shortcut", SettingsPage.Shortcuts)]
    [InlineData("קיצור", SettingsPage.Shortcuts)]
    public void AShortWord_FindsItsCategorysSettings(string query, SettingsPage page) =>
        Assert.Equal(page, SettingsSearch.Find(query)[0].Location.Page);

    [Fact]
    public void Shortcuts_AreFoundByTheirOwnNames_InBothLanguages()
    {
        foreach (var shortcut in ShortcutCatalog.All.Where(definition => definition.IsCustomizable))
        {
            Assert.Contains(SettingsSearch.Find(shortcut.NameEn), entry => entry.Location.ItemKey == shortcut.Id);
            Assert.Contains(SettingsSearch.Find(shortcut.NameHe), entry => entry.Location.ItemKey == shortcut.Id);
        }
    }

    [Fact]
    public void EveryEntry_HasBothLanguages_AndAPlace()
    {
        Assert.Equal(SettingsSearch.Entries.Count, SettingsSearch.Entries.Select(entry => entry.Id).Distinct().Count());
        Assert.All(SettingsSearch.Entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.English), entry.Id);
            Assert.Contains(entry.Hebrew, letter => letter is >= 'א' and <= 'ת');
            // Every result finds itself by its own name in either language.
            Assert.Contains(SettingsSearch.Find(entry.English), found => found.Id == entry.Id);
            Assert.Contains(SettingsSearch.Find(entry.Hebrew), found => found.Id == entry.Id);
        });
        // Every category, too.
        foreach (var page in Enum.GetValues<SettingsPage>())
            Assert.Contains(SettingsSearch.Entries, entry => entry.Location.Page == page && entry.Location.Anchor is null);
    }

    [Fact]
    public void Security_Settings_AreMarkedSensitive()
    {
        foreach (var id in new[] { "stop-ai", "unresolved", "ai-menu-control", "pairing", "permissions" })
            Assert.True(SettingsSearch.Entries.Single(entry => entry.Id == id).Sensitive, id);
        Assert.All(SettingsSearch.Entries.Where(entry => entry.Location.Page == SettingsPage.AiMenuControl && entry.Location.Anchor is not null),
            entry => Assert.True(entry.Sensitive, entry.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("xyzzy")]
    [InlineData("sk-ft-canary-0000")]
    public void NothingMatches_GivesNoResults(string query) => Assert.Empty(SettingsSearch.Find(query));

    [Fact]
    public void TheIndex_HoldsLabelsOnly_NeverValues()
    {
        // A synthetic key in the vault and synthetic personal text in the settings: none of it is searchable.
        const string Canary = "sk-ft-canary-7f3e9a";
        using var ai = TestAi.NoNetwork(key: Canary);
        ai.Settings.Controller.Enabled = true;
        Assert.Empty(SettingsSearch.Find(Canary));
        Assert.Empty(SettingsSearch.Find("canary"));
        var text = string.Join(" ", SettingsSearch.Entries.SelectMany(entry => new[] { entry.English, entry.Hebrew, entry.Words, entry.Location.ToString() }));
        Assert.DoesNotContain("canary", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@":\", text, StringComparison.Ordinal);   // no paths
        Assert.DoesNotContain("sk-", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("paper")]
    [InlineData("mono")]
    [InlineData("סגנון")]
    public void TheAppearanceStyle_IsFoundByItsLooksInBothLanguages(string query)
    {
        var result = SettingsSearch.Find(query).First();

        Assert.Equal("appearance-style", result.Id);
        Assert.Equal(new SettingsLocation(SettingsPage.General, "AppearanceStyleComboBox"), result.Location);
    }

    // ------------------------------------------------------------------ the navigation model

    [Fact]
    public void Narrow_Search_ReplacesTheList_AndChoosingOpensThePlace()
    {
        var navigation = new SettingsNavigationViewModel(false, _ => true) { IsWide = false };
        navigation.Open(SettingsPage.Shortcuts);
        SettingsRevealRequest? revealed = null;
        navigation.RevealRequested += (_, request) => revealed = request;

        navigation.OpenSearch();                    // Ctrl+F on a page: back to the list, where search is
        Assert.True(navigation.IsCategoryListVisible);
        Assert.False(navigation.IsPageVisible);

        navigation.SearchText = "dark";
        Assert.True(navigation.IsSearching);
        Assert.Equal("theme", navigation.SearchResults[0].Entry.Id);
        Assert.Equal("General", navigation.SearchResults[0].Category);

        navigation.Choose(navigation.SearchResults[0]);
        Assert.False(navigation.IsSearching);
        Assert.False(navigation.IsSearchOpen);
        Assert.Equal(SettingsPage.General, navigation.ShownPage);
        Assert.Equal(new SettingsLocation(SettingsPage.General, "AppearanceComboBox"), revealed!.Location);
        Assert.True(revealed.FocusSetting);         // a plain setting: the view may focus it
    }

    [Fact]
    public void ASensitiveResult_IsShown_NeverFocused()
    {
        var navigation = new SettingsNavigationViewModel(false, _ => true) { IsWide = true };
        SettingsRevealRequest? revealed = null;
        navigation.RevealRequested += (_, request) => revealed = request;
        navigation.SearchText = "pair";

        navigation.Choose(navigation.SearchResults.First(result => result.Entry.Id == "pairing"));

        Assert.Equal(SettingsPage.AiMenuControl, navigation.ShownPage);
        Assert.False(revealed!.FocusSetting);
    }

    [Fact]
    public void Wide_WithTheSidebarHidden_SearchShowsIt_WithoutChangingTheSavedChoice()
    {
        var saved = new List<bool>();
        var navigation = new SettingsNavigationViewModel(true, hidden => { saved.Add(hidden); return true; }) { IsWide = true };
        navigation.Open(SettingsPage.Privacy);
        Assert.False(navigation.IsCategoryListVisible);

        navigation.OpenSearch();
        Assert.True(navigation.IsCategoryListVisible);
        Assert.True(navigation.IsPageVisible);      // the page stays beside it
        navigation.SearchText = "zoom";
        navigation.Choose(navigation.SearchResults[0]);

        Assert.False(navigation.IsCategoryListVisible);
        Assert.True(navigation.IsSidebarHidden);
        Assert.Empty(saved);
        Assert.Equal(SettingsPage.General, navigation.ShownPage);
    }

    [Fact]
    public void ClearingTheSearch_ReturnsToTheListAsItWas()
    {
        var navigation = new SettingsNavigationViewModel(false, _ => true) { IsWide = true };
        navigation.Open(SettingsPage.AiSpending);
        navigation.SearchText = "theme";
        Assert.True(navigation.IsSearching);

        navigation.SearchText = string.Empty;       // the words are gone: the categories show again
        Assert.False(navigation.IsSearching);
        Assert.Empty(navigation.SearchResults);
        navigation.CloseSearch();
        Assert.Equal(SettingsPage.AiSpending, navigation.ShownPage);
        Assert.True(navigation.IsCategoryListVisible);
    }

    [Fact]
    public void Results_FollowTheAppLanguage()
    {
        var navigation = new SettingsNavigationViewModel(false, _ => true) { IsWide = true, Language = ApplicationDisplayLanguage.Hebrew };
        navigation.SearchText = "theme";
        Assert.Equal("ערכת נושא", navigation.SearchResults[0].Title);
        Assert.Equal("כללי", navigation.SearchResults[0].Category);

        navigation.Language = ApplicationDisplayLanguage.English;
        Assert.Equal("Theme", navigation.SearchResults[0].Title);
    }

    [Fact]
    public void AToolsOwnSetting_OpensThatToolsSettings()
    {
        var navigation = new SettingsNavigationViewModel(false, _ => true) { IsWide = true };
        SettingsToolLink? opened = null;
        navigation.ToolLinkRequested += (_, link) => opened = link;
        navigation.SearchText = "calendar settings";

        navigation.Choose(navigation.SearchResults.First(result => result.Entry.Id == "calendar-settings"));

        Assert.Equal(SettingsToolLink.CalendarSettings, opened);
    }

    [Fact]
    public void TheAttentionLine_NamesWhatWaits_OnEveryOtherPage()
    {
        var navigation = new SettingsNavigationViewModel(false, _ => true) { IsWide = true };
        navigation.Open(SettingsPage.General);
        navigation.SetAttention(SettingsPage.Shortcuts, "A global shortcut is unavailable", "קיצור גלובלי אינו זמין");
        navigation.SetAttention(SettingsPage.AiSpending, "External AI is stopped", "ה־AI החיצוני עצור");

        Assert.True(navigation.HasAttention);
        Assert.StartsWith("External AI is stopped", navigation.AttentionText);   // spending first
        navigation.OpenAttentionCommand.Execute(null);
        Assert.Equal(SettingsPage.AiSpending, navigation.ShownPage);
        Assert.StartsWith("A global shortcut", navigation.AttentionText);       // its own page doesn't repeat it

        navigation.SetAttention(SettingsPage.Shortcuts, null, null);
        Assert.False(navigation.HasAttention);
    }

    // ------------------------------------------------------------------ links from messages

    [Theory]
    [InlineData(AiErrorKind.NotConfigured, null, SettingsPage.AiProviders, "ApiKeysHeading")]
    [InlineData(AiErrorKind.InvalidCredentials, null, SettingsPage.AiProviders, "ApiKeysHeading")]
    [InlineData(AiErrorKind.PermissionDenied, null, SettingsPage.AiProviders, "ApiKeysHeading")]
    [InlineData(AiErrorKind.ModelUnavailable, null, SettingsPage.AiProviders, "DefaultModelComboBox")]
    [InlineData(AiErrorKind.PrivacyBlocked, null, SettingsPage.Privacy, "AiProviderPrivacyList")]
    [InlineData(AiErrorKind.AiDisabled, AiSpendingCodes.AiDisabled, SettingsPage.AiSpending, "AiSpendingStatusText")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.DailyLimit, SettingsPage.AiSpending, "AiSpendingLimitsHeading")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.MonthlyLimit, SettingsPage.AiSpending, "AiSpendingLimitsHeading")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.RequestLimit, SettingsPage.AiSpending, "AiSpendingLimitsHeading")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.SpendingUnresolved, SettingsPage.AiSpending, "AiSpendingUnresolvedText")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.LedgerUnreadable, SettingsPage.AiSpending, "AiSpendingStatusText")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.RecordsInconsistent, SettingsPage.AiSpending, "AiSpendingStatusText")]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.PolicyInvalid, SettingsPage.AiSpending, "AiSpendingStatusText")]
    public void AnAiFailure_LinksToTheSettingThatFixesIt(AiErrorKind kind, string? code, SettingsPage page, string anchor)
    {
        var failure = new AiProviderException(kind, AiProviderId.OpenAI, "synthetic") { SpendingCode = code };
        // However deep the tool wrapped it.
        var wrapped = new QuickChatServiceException(QuickChatFailureKind.Provider, "synthetic", failure);

        var link = SettingsLinks.For(wrapped);

        Assert.NotNull(link);
        Assert.Equal(page, link.Location.Page);
        Assert.Equal(anchor, link.Location.Anchor);
        Assert.False(string.IsNullOrWhiteSpace(link.English));
        Assert.Contains(link.Hebrew, letter => letter is >= 'א' and <= 'ת');
    }

    [Theory]
    [InlineData(AiErrorKind.RateLimited, null)]
    [InlineData(AiErrorKind.Network, null)]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.Concurrency)]
    [InlineData(AiErrorKind.SpendingLimit, AiSpendingCodes.LedgerBusy)]
    public void AFailureNoSettingFixes_HasNoLink(AiErrorKind kind, string? code) =>
        Assert.Null(SettingsLinks.For(new AiProviderException(kind, AiProviderId.OpenAI, "synthetic") { SpendingCode = code }));

    [Fact]
    public void ATranslationFailure_KeepsItsCause_ForTheLink()
    {
        var failure = new AiProviderException(AiErrorKind.SpendingLimit, AiProviderId.OpenAI, "Daily limit reached.") { SpendingCode = AiSpendingCodes.DailyLimit };
        var translated = AiTranslationService.ToTranslationException(failure);
        // The spending rule's own message, not the generic one.
        Assert.Equal("Daily limit reached.", translated.Message);
        var operation = OperationResult<int>.Failure(OperationStatus.Failed, translated.Message) with { Cause = translated };

        Assert.Equal(SettingsLinks.ToSpendingLimits, TranslationToolViewModel.LinkFor(operation));
        Assert.Equal(SettingsLinks.ToApiKeys, TranslationToolViewModel.LinkFor(OperationResult<int>.Failure(OperationStatus.NotConfigured, "No key.")));
        Assert.Null(TranslationToolViewModel.LinkFor(OperationResult<int>.Failure(OperationStatus.Failed, "Network.")));
    }

    [Fact]
    public void TheSpendingMessages_NameTheRightPage()
    {
        Assert.Contains("Settings → AI spending", AiHttp.Error(AiErrorKind.AiDisabled, AiProviderId.OpenAI).Message);
        Assert.DoesNotContain("Privacy", AiHttp.Error(AiErrorKind.AiDisabled, AiProviderId.OpenAI).Message);
    }
}
