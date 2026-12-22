using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>A page that lives in a tool and is opened from Settings (the tool keeps its own settings).</summary>
public enum SettingsToolLink
{
    TranslationSettings,
    NotesSettings,
    QuickChatSettings,
    CalendarSettings,
    FormulaGuide
}


public sealed partial class SettingsViewModel
{
    private SettingsNavigationViewModel? _navigation;

    /// <summary>Settings → Tool order (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private ToolOrderSettingsViewModel? _toolOrder;

    /// <summary>Settings → Keyboard shortcuts (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private ShortcutSettingsViewModel? _shortcuts;

    /// <summary>Settings → AI spending, and the providers' terms on Privacy &amp; security (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private AiSpendingSettingsViewModel? _aiSpending;

    /// <summary>Settings → AI Menu control (absent in tests that build Settings alone).</summary>
    [ObservableProperty]
    private ControllerSettingsViewModel? _controller;

    /// <summary>Which page is shown, the sidebar and the category list (kept for the session).</summary>
    public SettingsNavigationViewModel Navigation => _navigation ??= CreateNavigation();

    private SettingsNavigationViewModel CreateNavigation()
    {
        var navigation = new SettingsNavigationViewModel(
            _settings.SettingsSidebarHidden == true,
            hidden => PersistSetting(
                () => _settings.SettingsSidebarHidden,
                previous => _settings.SettingsSidebarHidden = previous,
                () => _settings.SettingsSidebarHidden = hidden ? true : null));
        // A search result for a tool's own setting opens that tool's settings page.
        navigation.ToolLinkRequested += (_, link) => OpenToolLink?.Invoke(link);
        return navigation;
    }

    /// <summary>Settings → Help &amp; about.</summary>
    public HelpSettingsViewModel Help { get; } = new();

    public IReadOnlyList<PanelSizeChoice> PanelSizeChoices { get; } =
    [
        new(PanelSizePreset.Standard, SettingsStrings.English.Standard),
        new(PanelSizePreset.Large, SettingsStrings.English.Large)
    ];

    private IReadOnlyList<(string Id, string Gesture)> _unavailableGlobalShortcuts = [];

    /// <summary>
    /// Shows application Settings in a language: the pages, the lists' choices, the view models'
    /// messages and search all switch together. The page, the search, the scroll position and any
    /// edit in progress stay as they are; no setting is written.
    /// </summary>
    public void ApplyLanguage(ApplicationDisplayLanguage language)
    {
        Navigation.Language = language;
        var text = Navigation.Text;
        foreach (var choice in AppearanceChoices)
            choice.DisplayName = choice.Value switch
            {
                AppAppearanceMode.Dark => text.Dark,
                AppAppearanceMode.Light => text.Light,
                _ => text.FollowSystem,
            };
        foreach (var choice in AppearanceStyleChoices)
            choice.DisplayName = choice.Value switch
            {
                AppAppearanceStyle.Paper => text.StylePaper,
                AppAppearanceStyle.Ink => text.StyleInk,
                AppAppearanceStyle.Mono => text.StyleMono,
                AppAppearanceStyle.GraphiteTint => text.StyleGraphiteTint,
                _ => text.StyleSlate,
            };
        foreach (var choice in ApplicationLanguageChoices)
            choice.DisplayName = choice.Value switch
            {
                ApplicationLanguageMode.English => "English",
                ApplicationLanguageMode.Hebrew => text.IsHebrew ? "עברית" : "Hebrew",
                _ => text.FollowSystem,
            };
        foreach (var choice in PanelSizeChoices)
            choice.DisplayName = choice.Value == PanelSizePreset.Large ? text.Large : text.Standard;
        ShowUnavailableGlobalShortcuts(_unavailableGlobalShortcuts);
        foreach (var part in TextParts()) part.UseText(text);
        OnPropertyChanged(nameof(Text));
    }

    /// <summary>Global shortcuts Windows refused (another program holds their keys); empty when all registered.</summary>
    public void ShowUnavailableGlobalShortcuts(IReadOnlyList<(string Id, string Gesture)> unavailable)
    {
        _unavailableGlobalShortcuts = unavailable ?? [];
        GlobalShortcutsStatusMessage = _unavailableGlobalShortcuts.Count == 0 ? null : Text.GlobalShortcutsUnavailable(_unavailableGlobalShortcuts);
    }

    private IEnumerable<ISettingsText> TextParts()
    {
        if (ToolOrder is not null) yield return ToolOrder;
        if (Shortcuts is not null) yield return Shortcuts;
        if (AiSpending is not null) yield return AiSpending;
        if (Controller is not null) yield return Controller;
        if (Ai is not null) yield return Ai;
        yield return Help;
    }

    partial void OnToolOrderChanged(ToolOrderSettingsViewModel? value) => value?.UseText(Text);

    partial void OnShortcutsChanged(ShortcutSettingsViewModel? value) => value?.UseText(Text);

    /// <summary>Opens a page that belongs to a tool (App connects it; absent in tests).</summary>
    public Action<SettingsToolLink>? OpenToolLink { get; set; }

    [RelayCommand]
    private void OpenTool(SettingsToolLink link) => OpenToolLink?.Invoke(link);

    partial void OnAiSpendingChanged(AiSpendingSettingsViewModel? oldValue, AiSpendingSettingsViewModel? newValue)
    {
        newValue?.UseText(Text);
        if (oldValue is not null) oldValue.PropertyChanged -= OnAttentionSourceChanged;
        if (newValue is not null) newValue.PropertyChanged += OnAttentionSourceChanged;
        UpdateAttention();
    }

    partial void OnControllerChanged(ControllerSettingsViewModel? oldValue, ControllerSettingsViewModel? newValue)
    {
        newValue?.UseText(Text);
        if (oldValue is not null) oldValue.PropertyChanged -= OnAttentionSourceChanged;
        if (newValue is not null) newValue.PropertyChanged += OnAttentionSourceChanged;
        UpdateAttention();
    }

    partial void OnGlobalShortcutsStatusMessageChanged(string? value) => UpdateAttention();

    private void OnAttentionSourceChanged(object? sender, PropertyChangedEventArgs e) => UpdateAttention();

    /// <summary>
    /// A dot on a category whose page holds something the owner must act on. It only points the
    /// way: the page itself shows the message and the owner's action, never collapsed.
    /// </summary>
    private void UpdateAttention()
    {
        (string, string)? spending = AiSpending switch
        {
            { HasDamagedLedger: true } => ("The AI spending record needs recovery", "רשומת הוצאות ה־AI צריכה שחזור"),
            { HasUnresolved: true } => ("Unresolved AI costs", "עלויות AI לא פתורות"),
            { IsStopped: true } => ("External AI is stopped", "ה־AI החיצוני עצור"),
            { PriceListWarning: not null } => ("The AI price list is outdated", "מחירון ה־AI ישן"),
            _ => null,
        };
        Navigation.SetAttention(SettingsPage.AiSpending, spending?.Item1, spending?.Item2);
        var pairing = Controller is { HasPendingAiMenu: true };
        Navigation.SetAttention(SettingsPage.AiMenuControl,
            pairing ? "A program is asking to pair" : null, pairing ? "תוכנה מבקשת הצמדה" : null);
        var shortcuts = !string.IsNullOrEmpty(GlobalShortcutsStatusMessage);
        Navigation.SetAttention(SettingsPage.Shortcuts,
            shortcuts ? "A global shortcut is unavailable" : null, shortcuts ? "קיצור גלובלי אינו זמין" : null);
    }
}
