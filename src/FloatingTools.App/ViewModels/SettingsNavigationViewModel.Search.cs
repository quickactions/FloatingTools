using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;

namespace FloatingTools.App.ViewModels;

/// <summary>Asks the view to show a place in Settings (a search result, a message's link, the attention line).</summary>
/// <param name="FocusSetting">Search results focus a plain input; links and security settings focus the page title.</param>
public sealed record SettingsRevealRequest(SettingsLocation Location, bool FocusSetting);

/// <summary>
/// Search, links and the attention line: all of them only navigate. Search lives at the top of the
/// category list, so its results replace the list where it already is (the home page when narrow,
/// the sidebar when wide; a hidden sidebar shows while a search is open, and its saved choice is
/// not changed).
/// </summary>
public sealed partial class SettingsNavigationViewModel
{
    private string _searchText = string.Empty;
    private bool _isSearchOpen;
    private SettingsRevealRequest? _pendingReveal;
    private SettingsPage? _attentionPage;

    public ObservableCollection<SettingsSearchResult> SearchResults { get; } = [];

    /// <summary>The owner's search words. Empty: the category list is shown.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            value ??= string.Empty;
            if (!SetProperty(ref _searchText, value)) return;
            if (value.Length > 0 && !_isSearchOpen) OpenSearchCore();
            UpdateResults();
            OnPropertyChanged(nameof(IsSearching));
            OnPropertyChanged(nameof(HasNoResults));
        }
    }

    /// <summary>Results are shown instead of the category list.</summary>
    public bool IsSearching => _searchText.Trim().Length > 0;

    public bool HasNoResults => IsSearching && SearchResults.Count == 0;

    /// <summary>The search box has the owner's attention (Ctrl+F, or text in it).</summary>
    public bool IsSearchOpen => _isSearchOpen;

    /// <summary>A place waiting to be shown (consumed by the view once it is laid out).</summary>
    public SettingsRevealRequest? PendingReveal => _pendingReveal;

    /// <summary>Raised when a place should be shown now.</summary>
    public event EventHandler<SettingsRevealRequest>? RevealRequested;

    /// <summary>A tool's own settings page was chosen in the results (the tool keeps its settings).</summary>
    public event EventHandler<SettingsToolLink>? ToolLinkRequested;

    /// <summary>
    /// Ctrl+F: the search box is wanted. Narrow on a page, the home list (where search lives) is
    /// shown; wide with the sidebar hidden, the sidebar shows until the search ends.
    /// </summary>
    public void OpenSearch() => OpenSearchCore();

    /// <summary>Esc with nothing typed, or the search box left empty: the list is as it was.</summary>
    public void CloseSearch()
    {
        var changed = _isSearchOpen || _searchText.Length > 0;
        _isSearchOpen = false;
        SetProperty(ref _searchText, string.Empty, nameof(SearchText));
        UpdateResults();
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(HasNoResults));
        OnPropertyChanged(nameof(IsSearchOpen));
        if (changed) RaiseLayoutChanged();
    }

    /// <summary>Opens a result's page at its setting (or the tool's own settings page) and ends the search.</summary>
    [RelayCommand]
    public void Choose(SettingsSearchResult? result)
    {
        if (result is null) return;
        CloseSearch();
        if (result.Entry.ToolLink is { } link)
        {
            ToolLinkRequested?.Invoke(this, link);
            return;
        }

        Reveal(result.Entry.Location, focusSetting: !result.Entry.Sensitive);
    }

    /// <summary>
    /// Shows a place: its page, the section holding it opened, the setting scrolled into view.
    /// Nothing on the page is pressed or changed.
    /// </summary>
    public void Reveal(SettingsLocation location, bool focusSetting = false)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (_isSearchOpen || _searchText.Length > 0) CloseSearch();
        var request = new SettingsRevealRequest(location, focusSetting);
        _pendingReveal = request;
        if (_currentPage != location.Page || !_isWide && _currentPage is null)
        {
            _currentPage = location.Page;
            RaiseLayoutChanged();
        }

        RevealRequested?.Invoke(this, request);
    }

    /// <summary>The view showed (or gave up on) the pending place.</summary>
    public void CompleteReveal(SettingsRevealRequest request)
    {
        if (ReferenceEquals(_pendingReveal, request)) _pendingReveal = null;
    }

    // ------------------------------------------------------------------ attention line

    private readonly Dictionary<SettingsPage, (string English, string Hebrew)> _attentionReasons = [];

    /// <summary>
    /// One line at the bottom of every other page while something waits for the owner (AI
    /// stopped, unresolved costs, a pairing request, a refused global shortcut). It says what
    /// and opens the page; it has no approve button.
    /// </summary>
    public string? AttentionText => _attentionPage is { } page && _attentionReasons.TryGetValue(page, out var reason)
        ? $"{(Text.IsHebrew ? reason.Hebrew : reason.English)} · {Text.Title(page)}"
        : null;

    public bool HasAttention => IsPageVisible && _attentionPage is not null;

    /// <summary>Sets or clears what waits for the owner on a page (the dot and the attention line).</summary>
    public void SetAttention(SettingsPage page, string? english, string? hebrew)
    {
        if (english is null || hebrew is null) _attentionReasons.Remove(page);
        else _attentionReasons[page] = (english, hebrew);
        SetAttention(page, english is not null && hebrew is not null);
        UpdateAttentionLine();
    }

    [RelayCommand]
    private void OpenAttention()
    {
        if (_attentionPage is not { } page) return;
        Reveal(AttentionLocation(page));
    }

    /// <summary>Where each page's waiting item is.</summary>
    internal static SettingsLocation AttentionLocation(SettingsPage page) => page switch
    {
        SettingsPage.AiSpending => SettingsLinks.SpendingStatus,
        SettingsPage.AiMenuControl => SettingsLinks.Pairing,
        SettingsPage.Shortcuts => SettingsLinks.GlobalShortcuts,
        _ => new SettingsLocation(page),
    };

    private void UpdateAttentionLine()
    {
        var shown = ShownPage;
        // Spending first (AI stopped or unresolved costs block every AI tool), then the rest in page order.
        SettingsPage[] order = [SettingsPage.AiSpending, SettingsPage.AiMenuControl, SettingsPage.Shortcuts];
        _attentionPage = order.Concat(Enum.GetValues<SettingsPage>())
            .Where(page => page != shown && _attentionReasons.ContainsKey(page))
            .Select(page => (SettingsPage?)page)
            .FirstOrDefault();
        OnPropertyChanged(nameof(AttentionText));
        OnPropertyChanged(nameof(HasAttention));
    }

    // ------------------------------------------------------------------ search

    private void OpenSearchCore()
    {
        if (_isSearchOpen) return;
        _isSearchOpen = true;
        // Narrow: search is on the home list; the page stays built (and its state kept) behind it.
        if (!_isWide) _currentPage = null;
        OnPropertyChanged(nameof(IsSearchOpen));
        RaiseLayoutChanged();
    }

    private void UpdateResults()
    {
        SearchResults.Clear();
        if (!IsSearching) return;
        var hebrew = Text.IsHebrew;
        foreach (var entry in SettingsSearch.Find(_searchText))
            SearchResults.Add(new SettingsSearchResult(entry, entry.Title(hebrew), Text.Title(entry.Location.Page)));
    }
}
