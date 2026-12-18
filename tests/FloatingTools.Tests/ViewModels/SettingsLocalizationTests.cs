using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Settings in Hebrew (redesign Phase 3): every text exists in both languages, the pages hold
/// no English of their own, and switching the language re-words everything in place without
/// writing a setting, changing a choice or losing an edit in progress.
/// </summary>
public sealed class SettingsLocalizationTests
{
    private static readonly Regex HebrewLetters = new("[\u0590-\u05FF]");

    // ------------------------------------------------------------------ coverage

    [Fact]
    public void EveryWordedText_HasHebrew_ForEveryValueItTakes()
    {
        var he = SettingsStrings.Hebrew;
        var en = SettingsStrings.English;
        string[] samples =
        [
            he.ToolMoved(ToolId.Notes, 2), he.ToolPosition(ToolId.Calendar, 4), he.ScopeGlobal, he.ScopeApplication,
            he.SpendingUnresolved(1), he.SpendingUnresolved(3), he.SpendingStatus("$0.10", "$1.00", "$2.00", "$10.00", 1),
            he.RunningNow(2), he.UnknownThisMonth(1), he.UnpricedThisMonth(2), he.PriceListStale("2026-12-06", 60),
            he.SpendingWarning(today: true, 80, "$0.80", "$1.00"), he.SpendingWarning(today: false, 50, "$5.00", "$10.00"),
            he.LimitsNotUsable("daily limit out of range", 100, 1000, 20), he.NewRecordKept("ledger.json.bak"),
            he.BoundClient(null), he.BoundClient(@"C:\Apps\AiMenu.exe"), he.PairedAiMenu(null), he.PairedAiMenu(@"C:\Apps\AiMenu.exe"),
            he.PendingAiMenu(@"C:\Apps\AiMenu.exe"), he.ControllerConnected("x", "10:30", "y"),
            he.ModelsAvailable(5, "OpenAI"), he.KeyFromEnvironment("OPENAI_API_KEY", "sk-…abcd"), he.NewKeyName("Anthropic"),
            he.Connected("OpenAI", "gpt-5.6-luna"), he.AppDefaultRoute("OpenAI · GPT"), he.ToolModelName("תרגום"),
            he.UsageLine("OpenAI", "gpt-5.6-luna", 3, 1_000, 200, 500, 1), he.LastRequest("תרגום", "OpenAI", "gpt", 1.2, "הושלמה"),
            he.TokensInOut(10, 20), he.RequestFailed("Timeout"), he.CheckedOn("2026-12-06"), he.ProviderTermsName("OpenAI"),
            he.GlobalShortcutsUnavailable([(ShortcutIds.SettingsBack, "Alt+Left")]),
        ];
        Assert.All(samples, text => Assert.Matches(HebrewLetters, text));

        foreach (var tool in Enum.GetValues<ToolId>().Where(tool => tool != ToolId.Controller))
            Assert.NotEqual(en.ToolName(tool), he.ToolName(tool));
        foreach (var purpose in Enum.GetValues<AiPurpose>())
            Assert.Matches(HebrewLetters, he.PurposeName(purpose));
        foreach (var policy in Enum.GetValues<ControllerPermissionPolicy>())
            Assert.Matches(HebrewLetters, he.PolicyName(policy));
        foreach (var category in ControllerPermissions.Categories)
        {
            Assert.Matches(HebrewLetters, he.PermissionTitle(category));
            Assert.Equal(he.PermissionDescription(category, true).Length == 0, en.PermissionDescription(category, true).Length == 0);
        }

        foreach (var state in new[] { AiSpendingStates.Settled, AiSpendingStates.Released, AiSpendingStates.Unknown, AiSpendingStates.Reserved })
            Assert.Matches(HebrewLetters, he.Outcome(state));
        foreach (var operation in typeof(ControllerOperations).GetFields(BindingFlags.Public | BindingFlags.Static)
                     .Where(field => field.IsLiteral).Select(field => (string)field.GetValue(null)!))
            Assert.Matches(HebrewLetters, he.ControllerOperation(operation));
        foreach (var status in Enum.GetValues<ControllerStatus>())
            Assert.Matches(HebrewLetters, he.ControllerStatusWord(status));
        foreach (var definition in ShortcutCatalog.All)
            Assert.Matches(HebrewLetters, he.ShortcutName(definition));
    }

    [Fact]
    public void EverySpendingRefusal_AndEveryProviderProblem_IsWordedInBothLanguages_WithoutProviderText()
    {
        var codes = typeof(AiSpendingCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral).Select(field => (string)field.GetValue(null)!).ToArray();
        Assert.True(codes.Length >= 14);
        foreach (var code in codes)
        {
            Assert.Matches(HebrewLetters, AiSpendingRefusalText.For(code, hebrew: true));
            Assert.DoesNotMatch(HebrewLetters, AiSpendingRefusalText.For(code, hebrew: false));
            Assert.NotEqual(AiSpendingRefusalText.For("unknown", hebrew: false), AiSpendingRefusalText.For(code, hebrew: false));
        }

        foreach (var kind in Enum.GetValues<AiErrorKind>())
        {
            var problem = new AiProviderException(kind, AiProviderId.OpenAI, "synthetic provider words");
            var hebrew = SettingsStrings.Hebrew.AiProblem(problem);
            Assert.Matches(HebrewLetters, hebrew);
            Assert.DoesNotContain("synthetic", hebrew, StringComparison.Ordinal);
            // English shows the provider layer's own safe message, as every tool does.
            Assert.Equal(problem.Message, SettingsStrings.English.AiProblem(problem));
        }
    }

    [Fact]
    public void ProviderPrivacy_HasEverySubject_InHebrew_AndKeepsTheVerdict()
    {
        foreach (var info in AiProviderPrivacy.Info)
        {
            var english = SettingsStrings.English.ProviderPrivacyDetails(info);
            var hebrew = SettingsStrings.Hebrew.ProviderPrivacyDetails(info);
            Assert.Equal(english.Count, hebrew.Count);
            Assert.All(hebrew, line => Assert.Matches(HebrewLetters, line));
            Assert.Equal(info.Status, SettingsStrings.English.ProviderPrivacyStatus(info));
            var status = SettingsStrings.Hebrew.ProviderPrivacyStatus(info);
            Assert.Equal(info.Used, status.StartsWith("בשימוש", StringComparison.Ordinal));
        }

        // Technical terms stay as they are, so they can be looked up.
        Assert.Contains(SettingsStrings.Hebrew.ProviderPrivacyDetails(AiProviderPrivacy.InfoFor(AiProviderId.OpenAI)), line => line.Contains("store=false", StringComparison.Ordinal));
    }

    /// <summary>The pages hold no text of their own: every word comes from SettingsStrings or a view model.</summary>
    [Fact]
    public void ThePages_HaveNoHardCodedWords_AndEveryTextTheyNameExists()
    {
        string[] pages =
        [
            "GeneralSettingsPage.xaml", "ToolsSettingsPage.xaml", "ShortcutsSettingsPage.xaml", "AiSpendingSettingsPage.xaml",
            "AiMenuControlSettingsPage.xaml", "PrivacySettingsPage.xaml", "HelpSettingsPage.xaml",
        ];
        var sources = pages.Select(page => Path.Combine(ViewsFolder(), "Settings", page))
            .Append(Path.Combine(ViewsFolder(), "AiSettingsView.xaml"))
            .Append(Path.Combine(ViewsFolder(), "ApplicationSettingsView.xaml"));
        var worded = new Regex("(?:Text|Content|ToolTip|Header|AutomationProperties\\.Name|AutomationProperties\\.HelpText)=\"([^\"{]*[A-Za-z][^\"{]*)\"");
        var named = new Regex("\\{vm:SettingsText ([A-Za-z]+)\\}");
        foreach (var source in sources)
        {
            var xaml = File.ReadAllText(source);
            Assert.Empty(worded.Matches(xaml)
                .Where(match => Regex.IsMatch(Regex.Replace(match.Groups[1].Value, "&#x[0-9A-Fa-f]+;", ""), "[A-Za-z]"))
                .Select(match => $"{Path.GetFileName(source)}: {match.Value}"));
            Assert.DoesNotContain("SettingsStrings.Page", xaml, StringComparison.Ordinal);
            foreach (Match match in named.Matches(xaml))
                Assert.NotNull(typeof(SettingsStrings).GetProperty(match.Groups[1].Value));
        }
    }

    // ------------------------------------------------------------------ switching

    [Fact]
    public void ApplyLanguage_RewordsTheChoicesInPlace_AndWritesNothing()
    {
        var store = new CountingStore();
        var settings = new SettingsViewModel(new AppSettings { ApplicationLanguage = ApplicationLanguageMode.Hebrew, Appearance = AppAppearanceMode.Dark }, store, _ => { });
        var appearance = settings.AppearanceChoices.ToArray();
        var languages = settings.ApplicationLanguageChoices.ToArray();
        var sizes = settings.PanelSizeChoices.ToArray();

        settings.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);

        Assert.Equal(appearance, settings.AppearanceChoices);
        Assert.Equal(languages, settings.ApplicationLanguageChoices);
        Assert.Equal(sizes, settings.PanelSizeChoices);
        Assert.Equal(["לפי המערכת", "כהה", "בהיר"], settings.AppearanceChoices.Select(choice => choice.DisplayName));
        Assert.Equal(["לפי המערכת", "English", "עברית"], settings.ApplicationLanguageChoices.Select(choice => choice.DisplayName));
        Assert.All(settings.PanelSizeChoices, choice => Assert.Matches(HebrewLetters, choice.DisplayName));
        Assert.Equal(AppAppearanceMode.Dark, settings.SelectedAppearance);
        Assert.Equal(ApplicationLanguageMode.Hebrew, settings.SelectedApplicationLanguage);
        Assert.Same(SettingsStrings.Hebrew, settings.Text);
        Assert.Equal(0, store.Saves);

        settings.ApplyLanguage(ApplicationDisplayLanguage.English);
        Assert.Equal(["System", "Dark", "Light"], settings.AppearanceChoices.Select(choice => choice.DisplayName));
        Assert.Equal(["System", "English", "Hebrew"], settings.ApplicationLanguageChoices.Select(choice => choice.DisplayName));
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void Spending_SwitchesLanguage_KeepingTypedLimits_AndRewordingItsLastMessage()
    {
        var ai = TestAi.NoNetwork();
        var store = new CountingStore();
        var spending = new AiSpendingSettingsViewModel(AiSpendingLedger.InMemory(AiSpendingPolicy.Default), ai.Client, ai.Settings, store);
        var settings = new SettingsViewModel(new AppSettings(), store, _ => { }) { AiSpending = spending };
        spending.StopAllCommand.Execute(null);
        Assert.Equal(SettingsStrings.English.AiStopped, spending.ConfirmationMessage);
        spending.DailyLimitText = "2.5"; // typed, not saved

        settings.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);

        Assert.Equal("2.5", spending.DailyLimitText);
        Assert.True(spending.HasUnsavedLimits);
        Assert.Equal(SettingsStrings.Hebrew.AiStopped, spending.ConfirmationMessage);
        Assert.Equal(SettingsStrings.Hebrew.AiStoppedStatus, spending.StatusText);
        Assert.True(spending.IsStopped); // re-wording never resumes, acknowledges or saves anything
        Assert.All(spending.ProviderRows, row => Assert.Matches(HebrewLetters, row.Status + string.Concat(row.Details)));

        settings.ApplyLanguage(ApplicationDisplayLanguage.English);
        Assert.Equal(SettingsStrings.English.AiStopped, spending.ConfirmationMessage);
        Assert.StartsWith("Not used", spending.ProviderRows[2].Status, StringComparison.Ordinal);
    }

    [Fact]
    public void Controller_SwitchesLanguage_WithoutTouchingPairingOrPermissions()
    {
        var saves = 0;
        var controllerSettings = new ControllerSettings();
        var permissions = new ControllerPermissions(controllerSettings, () => saves++);
        var changes = 0;
        permissions.Changed += (_, _) => changes++;
        var host = new ControllerHost(() => throw new InvalidOperationException("no endpoint in this test"));
        var store = new CountingStore();
        var controller = new ControllerSettingsViewModel(new AppSettings(), store, host) { Permissions = permissions };
        var settings = new SettingsViewModel(new AppSettings(), store, _ => { }) { Controller = controller };
        var policies = controller.PermissionRows.Select(row => row.Policy).ToArray();
        var choices = controller.PermissionRows.Select(row => row.Choices.ToArray()).ToArray();

        settings.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);

        Assert.Equal(policies, controller.PermissionRows.Select(row => row.Policy));
        Assert.Equal(choices, controller.PermissionRows.Select(row => row.Choices.ToArray()));
        Assert.All(controller.PermissionRows, row => Assert.Matches(HebrewLetters, row.Title + row.AutomationName));
        Assert.Equal(["כבוי", "פועל"], controller.AccessChoices.Select(choice => choice.DisplayName));
        Assert.False(controller.IsEnabled);
        Assert.Equal(SettingsStrings.Hebrew.ControllerOff, controller.StatusText);
        Assert.Equal((0, 0, 0), (saves, changes, store.Saves));
    }

    [Fact]
    public void Shortcuts_AndToolOrder_SwitchLanguage_WithTheirLastMessage()
    {
        var registry = new ShortcutRegistry();
        var shortcuts = new ShortcutSettingsViewModel(registry);
        var settings = new SettingsViewModel(new AppSettings(), new CountingStore(), _ => { }) { Shortcuts = shortcuts };
        var item = shortcuts.Items[0];
        shortcuts.BeginRecording(item);
        Assert.Contains(item.Definition.NameEn, shortcuts.StatusMessage, StringComparison.Ordinal);

        settings.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);

        Assert.True(item.IsRecording); // the recording in progress goes on
        Assert.Contains(item.Definition.NameHe, shortcuts.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(item.Definition.NameHe, item.Name);
        Assert.Matches(HebrewLetters, item.ScopeText);
        shortcuts.CancelRecording();
    }

    [Fact]
    public void HebrewKeyNames_CannotBreakInsideTheirLine_EnglishIsUnchanged()
    {
        // WPF may break right-to-left text inside "Ctrl+Z" and show "Ctrl … Z+".
        Assert.Contains("Ctrl\u2060+\u2060Z", SettingsStrings.Hebrew.DefaultOrderRestored, StringComparison.Ordinal);
        Assert.Contains("Alt\u2060+\u2060Up", SettingsStrings.Hebrew.ToolOrderRowHelp, StringComparison.Ordinal);
        Assert.Contains("Ctrl\u2060+\u2060F", SettingsStrings.Hebrew.SearchToolTip, StringComparison.Ordinal);
        Assert.Equal("Default order restored. Ctrl+Z undoes it.", SettingsStrings.English.DefaultOrderRestored);
        // Only key names: other plus signs stay as written.
        Assert.Equal("1+2", SettingsStrings.KeepKeysTogether("1+2"));
        Assert.Equal("Ctrl\u2060+\u2060Shift\u2060+\u2060T", SettingsStrings.KeepKeysTogether("Ctrl+Shift+T"));
    }

    [Fact]
    public void ToolLinks_FollowTheLanguage_InTheirOwnDirection()
    {
        var link = SettingsLinks.ToSpendingLimits;
        Assert.Equal("Open AI spending limits", link.LabelIn(SettingsStrings.English));
        Assert.Equal("פתיחת מגבלות הוצאות AI", link.LabelIn(SettingsStrings.Hebrew));
        Assert.Equal(System.Windows.FlowDirection.RightToLeft, SettingsStrings.Hebrew.FlowDirection);
        Assert.Equal(System.Windows.FlowDirection.LeftToRight, SettingsStrings.English.FlowDirection);
    }

    private static string ViewsFolder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src", "FloatingTools.App", "Views");
    }

    private sealed class CountingStore : IAppSettingsStore
    {
        public int Saves { get; private set; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            Saves++;
            return true;
        }
    }
}
