using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>The pages of application Settings, in the order the category list shows them.</summary>
public enum SettingsPage
{
    General,
    Tools,
    Shortcuts,
    AiProviders,
    AiSpending,
    AiMenuControl,
    Privacy,
    Help
}

/// <summary>One row of the category list: the home page when narrow, the sidebar when wide.</summary>
public sealed partial class SettingsCategoryItem : ObservableObject
{
    public SettingsCategoryItem(SettingsPage page) => Page = page;

    public SettingsPage Page { get; }

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Something on the page waits for the owner (a pairing request, AI stopped, unresolved costs…).</summary>
    [ObservableProperty]
    private bool _needsAttention;

    [ObservableProperty]
    private string _automationHelpText = string.Empty;
}

/// <summary>
/// Which Settings page is shown and how. One category list and one set of pages serve both
/// layouts: narrow (the list is the home page, a page has Back), and wide (the list is a sidebar
/// the owner may hide). The layout depends only on the width, the saved sidebar choice and the
/// page; changing it never recreates a page, so scroll positions and edits stay.
/// </summary>
public sealed partial class SettingsNavigationViewModel : ObservableObject
{
    /// <summary>
    /// The narrowest Settings view that gets the sidebar: the sidebar plus the 300-unit page every
    /// page already supports, less a margin. Panel widths are 300 (side, Standard), 460, 560 and
    /// 720, and zoom scales the content without changing its logical width, so the width never
    /// hovers near this value and no hysteresis is needed.
    /// </summary>
    public const double WideLayoutMinimumWidth = 440;

    /// <summary>The sidebar's width when shown.</summary>
    public const double SidebarWidth = 150;

    private readonly Func<bool, bool>? _saveSidebarHidden;
    private SettingsPage? _currentPage;
    private bool _isWide;
    private bool _isSidebarHidden;
    private ApplicationDisplayLanguage _language;

    public SettingsNavigationViewModel(bool sidebarHidden = false, Func<bool, bool>? saveSidebarHidden = null)
    {
        _isSidebarHidden = sidebarHidden;
        _saveSidebarHidden = saveSidebarHidden;
        Categories = [.. Enum.GetValues<SettingsPage>().Select(page => new SettingsCategoryItem(page))];
        ApplyText();
        UpdateSelection();
    }

    public IReadOnlyList<SettingsCategoryItem> Categories { get; }

    /// <summary>Text of the category list and page header, in the app's language.</summary>
    public SettingsStrings Text => SettingsStrings.For(_language);

    public ApplicationDisplayLanguage Language
    {
        get => _language;
        set
        {
            if (!SetProperty(ref _language, value)) return;
            ApplyText();
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(FlowDirection));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(SidebarToggleText));
            UpdateResults();
            OnPropertyChanged(nameof(HasNoResults));
            OnPropertyChanged(nameof(AttentionText));
        }
    }

    /// <summary>The navigation's direction; page content keeps its own until stage 3 translates it.</summary>
    public FlowDirection FlowDirection => _language == ApplicationDisplayLanguage.Hebrew
        ? FlowDirection.RightToLeft
        : FlowDirection.LeftToRight;

    /// <summary>The page the owner chose; null on the home list.</summary>
    public SettingsPage? CurrentPage => _currentPage;

    /// <summary>Wide enough for the sidebar beside a page (set by the view from its own width).</summary>
    public bool IsWide
    {
        get => _isWide;
        set
        {
            // The page shown wide stays shown when the panel becomes narrow (never back to the list).
            if (_isWide && !value && _currentPage is null && !IsSearching) _currentPage = SettingsPage.General;
            // Narrowed while a search is open: the search (on the home list) stays if it has words.
            if (_isWide && !value && _isSearchOpen)
            {
                if (IsSearching) _currentPage = null;
                else CloseSearch();
            }

            if (SetProperty(ref _isWide, value)) RaiseLayoutChanged();
        }
    }

    /// <summary>The owner hid the sidebar (remembered; resizing never changes it).</summary>
    public bool IsSidebarHidden => _isSidebarHidden;

    /// <summary>The page on screen: the chosen one, or General when wide with nothing chosen yet.</summary>
    public SettingsPage? ShownPage => _isWide ? _currentPage ?? SettingsPage.General : _currentPage;

    public bool IsCategoryListVisible => _isWide ? !_isSidebarHidden || _isSearchOpen : _currentPage is null;

    public bool IsPageVisible => ShownPage is not null;

    /// <summary>The list is a sidebar (one line per category) rather than the home page.</summary>
    public bool IsSidebarLayout => _isWide;

    public bool IsBackVisible => !_isWide && _currentPage is not null;

    public bool IsSidebarToggleVisible => _isWide;

    public string PageTitle => ShownPage is { } page ? Text.Title(page) : string.Empty;

    public string SidebarToggleText => _isSidebarHidden ? Text.ShowCategories : Text.HideCategories;

    [RelayCommand]
    public void Open(SettingsPage page)
    {
        if (_currentPage == page && (_isWide || _currentPage is not null)) return;
        _currentPage = page;
        RaiseLayoutChanged();
    }

    /// <summary>Back to the category list (narrow only; wide has no separate home).</summary>
    [RelayCommand]
    public void Back()
    {
        if (_isWide || _currentPage is null) return;
        _currentPage = null;
        RaiseLayoutChanged();
    }

    /// <summary>The home list when narrow; General when wide (Settings opened with no page).</summary>
    public void ShowHome()
    {
        if (_currentPage is null) return;
        _currentPage = null;
        RaiseLayoutChanged();
    }

    [RelayCommand]
    public void ToggleSidebar()
    {
        var hidden = !_isSidebarHidden;
        _isSidebarHidden = hidden;
        // A preference that cannot be saved still applies for this session.
        _saveSidebarHidden?.Invoke(hidden);
        OnPropertyChanged(nameof(IsSidebarHidden));
        OnPropertyChanged(nameof(SidebarToggleText));
        RaiseLayoutChanged();
    }

    public void SetAttention(SettingsPage page, bool needsAttention)
    {
        var item = Categories[(int)page];
        item.NeedsAttention = needsAttention;
        item.AutomationHelpText = needsAttention ? Text.NeedsAttention : string.Empty;
    }

    private void RaiseLayoutChanged()
    {
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(ShownPage));
        OnPropertyChanged(nameof(IsCategoryListVisible));
        OnPropertyChanged(nameof(IsPageVisible));
        OnPropertyChanged(nameof(IsSidebarLayout));
        OnPropertyChanged(nameof(IsBackVisible));
        OnPropertyChanged(nameof(IsSidebarToggleVisible));
        OnPropertyChanged(nameof(PageTitle));
        UpdateSelection();
        UpdateAttentionLine();
    }

    private void UpdateSelection()
    {
        var shown = ShownPage;
        foreach (var item in Categories) item.IsSelected = _isWide && item.Page == shown;
    }

    private void ApplyText()
    {
        foreach (var item in Categories)
        {
            item.Title = Text.Title(item.Page);
            item.Description = Text.Description(item.Page);
            item.AutomationHelpText = item.NeedsAttention ? Text.NeedsAttention : string.Empty;
        }
    }
}
