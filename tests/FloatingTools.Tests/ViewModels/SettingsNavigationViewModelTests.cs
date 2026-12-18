using System.Reflection;
using System.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Settings redesign, Phase 1: one category list, a home page when narrow, a sidebar when wide,
/// and the shown page kept across panel sizes.
/// </summary>
public sealed class SettingsNavigationViewModelTests
{
    [Fact]
    public void EightCategories_InTheApprovedOrder()
    {
        var navigation = new SettingsNavigationViewModel();
        Assert.Equal(
            [SettingsPage.General, SettingsPage.Tools, SettingsPage.Shortcuts, SettingsPage.AiProviders,
             SettingsPage.AiSpending, SettingsPage.AiMenuControl, SettingsPage.Privacy, SettingsPage.Help],
            navigation.Categories.Select(item => item.Page));
        Assert.All(navigation.Categories, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.False(string.IsNullOrWhiteSpace(item.Description));
        });
    }

    [Fact]
    public void Narrow_IsAHomeListThenAPageWithBack()
    {
        var navigation = new SettingsNavigationViewModel { IsWide = false };
        Assert.Null(navigation.ShownPage);
        Assert.True(navigation.IsCategoryListVisible);
        Assert.False(navigation.IsPageVisible);
        Assert.False(navigation.IsBackVisible);
        Assert.False(navigation.IsSidebarToggleVisible);

        navigation.Open(SettingsPage.AiSpending);
        Assert.Equal(SettingsPage.AiSpending, navigation.ShownPage);
        Assert.False(navigation.IsCategoryListVisible);
        Assert.True(navigation.IsPageVisible);
        Assert.True(navigation.IsBackVisible);
        Assert.Equal("AI spending", navigation.PageTitle);
        // Narrow has no selected row: the list is a menu there.
        Assert.All(navigation.Categories, item => Assert.False(item.IsSelected));

        navigation.Back();
        Assert.Null(navigation.ShownPage);
        Assert.True(navigation.IsCategoryListVisible);
    }

    [Fact]
    public void Wide_IsASidebarBesideAPage_WithGeneralFirst_AndNoBack()
    {
        var navigation = new SettingsNavigationViewModel { IsWide = true };
        Assert.Equal(SettingsPage.General, navigation.ShownPage);
        Assert.True(navigation.IsCategoryListVisible);
        Assert.True(navigation.IsPageVisible);
        Assert.True(navigation.IsSidebarLayout);
        Assert.False(navigation.IsBackVisible);
        Assert.True(navigation.IsSidebarToggleVisible);
        Assert.True(navigation.Categories[0].IsSelected);

        navigation.Open(SettingsPage.Privacy);
        Assert.Equal([SettingsPage.Privacy], navigation.Categories.Where(item => item.IsSelected).Select(item => item.Page));
        navigation.Back(); // nothing to go back to when wide
        Assert.Equal(SettingsPage.Privacy, navigation.ShownPage);
    }

    [Theory]
    [InlineData(SettingsPage.Tools)]
    [InlineData(SettingsPage.AiMenuControl)]
    public void ThePageShown_StaysShown_AcrossPanelSizes(SettingsPage page)
    {
        var navigation = new SettingsNavigationViewModel { IsWide = false };
        navigation.Open(page);
        navigation.IsWide = true;
        Assert.Equal(page, navigation.ShownPage);
        navigation.IsWide = false;
        Assert.Equal(page, navigation.ShownPage);
        Assert.True(navigation.IsBackVisible);
    }

    [Fact]
    public void TheDefaultWidePage_StaysShown_WhenThePanelBecomesNarrow()
    {
        var navigation = new SettingsNavigationViewModel { IsWide = true };
        Assert.Equal(SettingsPage.General, navigation.ShownPage);
        navigation.IsWide = false;
        Assert.Equal(SettingsPage.General, navigation.ShownPage);
        Assert.False(navigation.IsCategoryListVisible);
    }

    [Fact]
    public void HidingTheSidebar_IsRememberedAndNeverChangedByResizing()
    {
        var saved = new List<bool>();
        var navigation = new SettingsNavigationViewModel(sidebarHidden: false, saveSidebarHidden: hidden => { saved.Add(hidden); return true; })
        {
            IsWide = true
        };
        Assert.Equal("Hide categories", navigation.SidebarToggleText);

        navigation.ToggleSidebar();
        Assert.Equal([true], saved);
        Assert.False(navigation.IsCategoryListVisible);
        Assert.True(navigation.IsPageVisible);
        Assert.Equal("Show categories", navigation.SidebarToggleText);

        // Narrow ignores the preference (the list is the home page) and keeps it for later.
        navigation.IsWide = false;
        navigation.Back();
        Assert.True(navigation.IsCategoryListVisible);
        navigation.IsWide = true;
        Assert.False(navigation.IsCategoryListVisible);
        Assert.Equal([true], saved);

        // Restored from settings at start.
        Assert.False(new SettingsNavigationViewModel(sidebarHidden: true) { IsWide = true }.IsCategoryListVisible);
    }

    [Fact]
    public void ASidebarPreferenceThatCannotBeSaved_StillAppliesForTheSession()
    {
        var navigation = new SettingsNavigationViewModel(saveSidebarHidden: _ => false) { IsWide = true };
        navigation.ToggleSidebar();
        Assert.True(navigation.IsSidebarHidden);
        Assert.False(navigation.IsCategoryListVisible);
    }

    [Fact]
    public void SettingsSidebarHidden_IsSavedOnlyWhenHidden()
    {
        var settings = new AppSettings();
        var model = new SettingsViewModel(settings, new RecordingStore(), _ => { });
        model.Navigation.IsWide = true;
        model.Navigation.ToggleSidebar();
        Assert.True(settings.SettingsSidebarHidden);
        model.Navigation.ToggleSidebar();
        Assert.Null(settings.SettingsSidebarHidden); // the default is not written
        Assert.DoesNotContain("SettingsSidebarHidden", System.Text.Json.JsonSerializer.Serialize(settings));
    }

    [Fact]
    public void Hebrew_MirrorsTheListAndTranslatesItsText()
    {
        var navigation = new SettingsNavigationViewModel { IsWide = false, Language = ApplicationDisplayLanguage.Hebrew };
        Assert.Equal(FlowDirection.RightToLeft, navigation.FlowDirection);
        Assert.Equal("כללי", navigation.Categories[0].Title);
        navigation.Open(SettingsPage.Privacy);
        Assert.Equal("פרטיות ואבטחה", navigation.PageTitle);

        navigation.Language = ApplicationDisplayLanguage.English;
        Assert.Equal(FlowDirection.LeftToRight, navigation.FlowDirection);
        Assert.Equal("Privacy & security", navigation.PageTitle);
    }

    [Fact]
    public void EveryString_HasBothLanguages()
    {
        // Localization-ready from Phase 1: no text exists in one language only.
        var properties = typeof(SettingsStrings).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(string))
            .ToArray();
        Assert.True(properties.Length > 40);
        foreach (var property in properties)
        {
            var english = (string?)property.GetValue(SettingsStrings.English);
            var hebrew = (string?)property.GetValue(SettingsStrings.Hebrew);
            Assert.False(string.IsNullOrWhiteSpace(english), property.Name);
            Assert.False(string.IsNullOrWhiteSpace(hebrew), property.Name);
            Assert.Matches("[֐-׿]", hebrew!);
        }

        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            Assert.NotEqual(SettingsStrings.English.Title(page), SettingsStrings.Hebrew.Title(page));
            Assert.NotEqual(SettingsStrings.English.Description(page), SettingsStrings.Hebrew.Description(page));
        }
    }

    [Fact]
    public void AttentionDots_FollowWhatWaitsForTheOwner()
    {
        var model = new SettingsViewModel(new AppSettings(), new RecordingStore(), _ => { });
        var shortcuts = model.Navigation.Categories[(int)SettingsPage.Shortcuts];
        Assert.False(shortcuts.NeedsAttention);

        model.GlobalShortcutsStatusMessage = "Windows did not register Ctrl+Alt+T.";
        Assert.True(shortcuts.NeedsAttention);
        Assert.Equal("Needs your attention", shortcuts.AutomationHelpText);

        model.GlobalShortcutsStatusMessage = null;
        Assert.False(shortcuts.NeedsAttention);
    }

    private sealed class RecordingStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }
}
