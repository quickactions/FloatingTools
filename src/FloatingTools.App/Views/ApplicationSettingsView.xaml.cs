using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views.Settings;

namespace FloatingTools.App.Views;

/// <summary>
/// Application Settings: the category list and the pages. The layout follows
/// <see cref="SettingsNavigationViewModel"/>; this view only sets column widths and visibility
/// from it, and builds each page the first time it is shown (then keeps it).
/// </summary>
public partial class ApplicationSettingsView : UserControl
{
    private readonly Dictionary<SettingsPage, FrameworkElement> _pages = [];
    private SettingsNavigationViewModel? _navigation;
    private SettingsPage? _returnFocusTo;

    public ApplicationSettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach((DataContext as SettingsViewModel)?.Navigation);
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) UpdateWidth();
        };
        Loaded += (_, _) =>
        {
            if (_navigation?.PendingReveal is { } pending) RevealLater(pending);
        };
    }

    internal SettingsNavigationViewModel? Navigation => _navigation;

    /// <summary>The pages built so far (a page is built the first time it is shown).</summary>
    internal IReadOnlyDictionary<SettingsPage, FrameworkElement> Pages => _pages;

    /// <summary>Shows a page (the Controller's page.open settings_*); plain "settings" shows the home list.</summary>
    internal void ShowSection(ControllerPage page)
    {
        if (_navigation is null) return;
        SettingsPage? target = page switch
        {
            ControllerPage.SettingsGeneral => SettingsPage.General,
            ControllerPage.SettingsAi => SettingsPage.AiProviders,
            ControllerPage.SettingsToolOrder => SettingsPage.Tools,
            ControllerPage.SettingsShortcuts => SettingsPage.Shortcuts,
            ControllerPage.SettingsController => SettingsPage.AiMenuControl,
            _ => null,
        };
        if (target is { } shown) _navigation.Open(shown);
        else _navigation.ShowHome();
    }

    /// <summary>The page, built now if it was not yet.</summary>
    internal FrameworkElement Page(SettingsPage page)
    {
        if (_pages.TryGetValue(page, out var existing)) return existing;
        FrameworkElement created = page switch
        {
            SettingsPage.General => new GeneralSettingsPage(),
            SettingsPage.Tools => new ToolsSettingsPage(),
            SettingsPage.Shortcuts => new ShortcutsSettingsPage(),
            SettingsPage.AiProviders => CreateAiProvidersPage(),
            SettingsPage.AiSpending => new AiSpendingSettingsPage(),
            SettingsPage.AiMenuControl => new AiMenuControlSettingsPage(),
            SettingsPage.Privacy => new PrivacySettingsPage(),
            _ => new HelpSettingsPage(),
        };
        created.Visibility = Visibility.Collapsed;
        _pages[page] = created;
        PageHost.Children.Add(created);
        return created;
    }

    /// <summary>
    /// Finds a named element on whichever page holds it and shows that page (used by tests and
    /// diagnostics: each page has its own name scope).
    /// </summary>
    internal object? FindPageElement(string name)
    {
        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            if (Page(page).FindName(name) is not { } found) continue;
            _navigation?.Open(page);
            UpdateLayout();
            return found;
        }

        return null;
    }

    private static AiSettingsView CreateAiProvidersPage()
    {
        var view = new AiSettingsView();
        // Settings → AI providers (absent in tests that build Settings without AI).
        view.SetBinding(DataContextProperty, new System.Windows.Data.Binding(nameof(SettingsViewModel.Ai)));
        return view;
    }

    private void Attach(SettingsNavigationViewModel? navigation)
    {
        if (ReferenceEquals(navigation, _navigation)) return;
        if (_navigation is not null)
        {
            _navigation.PropertyChanged -= OnNavigationChanged;
            _navigation.RevealRequested -= OnRevealRequested;
        }

        _navigation = navigation;
        if (_navigation is not null)
        {
            _navigation.PropertyChanged += OnNavigationChanged;
            _navigation.RevealRequested += OnRevealRequested;
        }

        UpdateWidth();
        ApplyLayout();
        if (_navigation?.PendingReveal is { } pending) RevealLater(pending);
    }

    private void UpdateWidth()
    {
        if (_navigation is null || ActualWidth <= 0) return;
        _navigation.IsWide = ActualWidth >= SettingsNavigationViewModel.WideLayoutMinimumWidth;
    }

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsNavigationViewModel.ShownPage)
            or nameof(SettingsNavigationViewModel.IsCategoryListVisible)
            or nameof(SettingsNavigationViewModel.IsSidebarLayout)
            or nameof(SettingsNavigationViewModel.IsSearching))
            ApplyLayout();
    }

    private void ApplyLayout()
    {
        if (_navigation is not { } navigation)
        {
            CategoryPane.Visibility = Visibility.Visible;
            PagePane.Visibility = Visibility.Collapsed;
            return;
        }

        var listVisible = navigation.IsCategoryListVisible;
        var pageVisible = navigation.IsPageVisible;
        var focusInList = CategoryPane.IsKeyboardFocusWithin;
        var focusInPage = PagePane.IsKeyboardFocusWithin;

        CategoryColumn.Width = !listVisible
            ? new GridLength(0)
            : navigation.IsSidebarLayout
                ? new GridLength(SettingsNavigationViewModel.SidebarWidth)
                : new GridLength(1, GridUnitType.Star);
        PageColumn.Width = pageVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        CategoryPane.Visibility = listVisible ? Visibility.Visible : Visibility.Collapsed;
        CategoryList.Visibility = navigation.IsSearching ? Visibility.Collapsed : Visibility.Visible;
        SearchResultsList.Visibility = navigation.IsSearching ? Visibility.Visible : Visibility.Collapsed;
        CategoryPane.BorderThickness = navigation.IsSidebarLayout ? new Thickness(0, 0, 1, 0) : new Thickness(0);
        PagePane.Visibility = pageVisible ? Visibility.Visible : Visibility.Collapsed;

        var shown = navigation.ShownPage;
        if (shown is { } page) Page(page);
        foreach (var (key, element) in _pages)
            element.Visibility = key == shown ? Visibility.Visible : Visibility.Collapsed;

        // Focus never falls out of Settings when its place disappears: a page opened from the home
        // list gets the page header; Back returns to the category it came from.
        if (focusInList && !listVisible && pageVisible && navigation.PendingReveal is null)
        {
            _returnFocusTo = shown;
            FocusLater(() => ((UIElement)(navigation.IsBackVisible ? BackButton : PageTitleText)).Focus());
        }
        else if (focusInPage && !pageVisible && listVisible)
        {
            var target = _returnFocusTo ?? SettingsPage.General;
            FocusLater(() => FocusCategory(target));
        }
    }

    private void FocusLater(Action action) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, action);

    internal bool FocusCategory(SettingsPage page)
    {
        if (_navigation is null) return false;
        var item = _navigation.Categories[(int)page];
        if (CategoryList.ItemContainerGenerator.ContainerFromItem(item) is not DependencyObject container) return false;
        return FindButton(container)?.Focus() == true;
    }

    private static Button? FindButton(DependencyObject root)
    {
        if (root is Button button) return button;
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindButton(System.Windows.Media.VisualTreeHelper.GetChild(root, index)) is { } found) return found;
        }

        return null;
    }
}
