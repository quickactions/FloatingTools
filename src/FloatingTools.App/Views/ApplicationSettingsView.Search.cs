using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// Search, showing a place (a result, a message's link, the attention line) and the Settings keys:
/// Ctrl+F (search), Alt+Left and the mouse's back button (Back, narrow only), Esc in the search box.
/// Showing a place opens its page, expands the section holding the setting and scrolls to it.
/// Focus goes to the setting only for a plain input chosen in search; otherwise to the page title,
/// so Enter can never press Pair, Resume, Acknowledge or any other button by accident.
/// </summary>
public partial class ApplicationSettingsView
{
    /// <summary>Space kept above a shown setting, so its label is in view too.</summary>
    private const double RevealMargin = 30;

    // ------------------------------------------------------------------ keys

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Bubble only: a shortcut being recorded, an open drop-down or a text box handles its keys first.
        if (e.Handled) return;
        e.Handled = HandleSettingsKey(ShortcutGesture.RealKey(e), Keyboard.Modifiers, e.OriginalSource);
    }

    /// <summary>Ctrl+F and Alt+Left after every editor and drop-down had them (internal for tests). True when handled.</summary>
    internal bool HandleSettingsKey(Key key, ModifierKeys modifiers, object? source)
    {
        if (_navigation is not { } navigation || ApplicationShortcutRouter.IsRecording) return false;
        if (key == Key.F && modifiers == ModifierKeys.Control)
        {
            FocusSearch();
            return true;
        }

        if (key == Key.Left && modifiers == ModifierKeys.Alt && navigation.IsBackVisible && !IsInOpenPopup(source))
        {
            navigation.Back();
            return true;
        }

        return false;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Handled || e.ChangedButton != MouseButton.XButton1 || _navigation is not { IsBackVisible: true } navigation) return;
        navigation.Back();
        e.Handled = true;
    }

    /// <summary>Ctrl+F: the search box, shown where it lives (the home list, or the sidebar).</summary>
    internal void FocusSearch()
    {
        if (_navigation is null) return;
        _navigation.OpenSearch();
        UpdateLayout();
        // After the layout change's own focus handling.
        FocusLater(() =>
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
        });
    }

    private void SettingsSearchBox_OnPreviewKeyDown(object sender, KeyEventArgs e) =>
        e.Handled = HandleSearchBoxKey(ShortcutGesture.RealKey(e), Keyboard.Modifiers);

    /// <summary>Esc, Down and Enter in the search box (internal for tests). True when handled.</summary>
    internal bool HandleSearchBoxKey(Key key, ModifierKeys modifiers)
    {
        if (_navigation is not { } navigation || modifiers != ModifierKeys.None) return false;
        switch (key)
        {
            case Key.Escape:
                // First the words, then the search itself; a further Esc closes the panel as before.
                if (navigation.SearchText.Length > 0) navigation.SearchText = string.Empty;
                else if (navigation.IsSearchOpen) EndSearch();
                else return false;
                return true;
            case Key.Down when navigation.SearchResults.Count > 0:
                FocusResult(0);
                return true;
            case Key.Enter when navigation.SearchResults.Count > 0:
                navigation.Choose(navigation.SearchResults[0]);
                return true;
        }

        return false;
    }

    private void SettingsSearchBox_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Left with nothing typed (not to the list beside it): the list returns as it was.
        if (_navigation is not { IsSearchOpen: true, SearchText.Length: 0 } navigation) return;
        if (e.NewFocus is DependencyObject target && CategoryPane.IsAncestorOf(target)) return;
        navigation.CloseSearch();
    }

    private void SearchResultsList_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_navigation is not { } navigation) return;
        var index = ResultIndex(e.OriginalSource as DependencyObject);
        switch (ShortcutGesture.RealKey(e))
        {
            case Key.Up when index == 0:
            case Key.Escape when Keyboard.Modifiers == ModifierKeys.None:
                SettingsSearchBox.Focus();
                e.Handled = true;
                break;
            case Key.Home when index > 0:
                FocusResult(0);
                e.Handled = true;
                break;
            case Key.End when index >= 0 && index < navigation.SearchResults.Count - 1:
                FocusResult(navigation.SearchResults.Count - 1);
                e.Handled = true;
                break;
        }
    }

    private void EndSearch()
    {
        if (_navigation is not { } navigation) return;
        var pageShown = navigation.IsPageVisible;
        navigation.CloseSearch();
        UpdateLayout();
        // Back to where the owner was: the page (wide), or the category list (narrow home).
        FocusLater(() =>
        {
            if (pageShown && PagePane.IsVisible) PageTitleText.Focus();
            else if (navigation.ShownPage is { } page) FocusCategory(page);
            else FocusCategory(SettingsPage.General);
        });
    }

    private void FocusResult(int index)
    {
        if (_navigation is not { } navigation || index < 0 || index >= navigation.SearchResults.Count) return;
        SearchResultsList.UpdateLayout();
        if (SearchResultsList.ItemContainerGenerator.ContainerFromIndex(index) is DependencyObject container)
            FindDescendant<Button>(container)?.Focus();
    }

    private int ResultIndex(DependencyObject? source)
    {
        for (var current = source; current is not null && current != SearchResultsList; current = VisualTreeHelper.GetParent(current))
        {
            var index = SearchResultsList.ItemContainerGenerator.IndexFromContainer(current);
            if (index >= 0) return index;
        }

        return -1;
    }

    private static bool IsInOpenPopup(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = ParentOf(current))
        {
            if (current is ComboBox { IsDropDownOpen: true }) return true;
            if (current is Popup { IsOpen: true }) return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ showing a place

    private void OnRevealRequested(object? sender, SettingsRevealRequest request) => RevealLater(request);

    /// <summary>After the page is shown and laid out (Settings may only now be appearing).</summary>
    private void RevealLater(SettingsRevealRequest request)
    {
        if (!IsLoaded) return; // Loaded picks it up.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Reveal(request));
    }

    /// <summary>Shows the place now (internal for tests). Returns the element shown, or null for the page top.</summary>
    internal FrameworkElement? Reveal(SettingsRevealRequest request)
    {
        if (_navigation is not { } navigation || !ReferenceEquals(navigation.PendingReveal, request)) return null;
        var location = request.Location;
        _returnFocusTo = location.Page;
        if (navigation.ShownPage != location.Page) navigation.Open(location.Page);
        var page = Page(location.Page);
        ApplyLayout();
        UpdateLayout();

        var target = FindTarget(page, location);
        if (target is not null)
        {
            // The section holding it opens (a disclosure is UI state, not a setting).
            for (DependencyObject? current = target; current is not null && current != page; current = ParentOf(current))
                if (current is Expander expander) expander.IsExpanded = true;
            UpdateLayout();
            if (!target.IsVisible) target = null;
        }

        var scroller = FindDescendant<ScrollViewer>(page, viewer => viewer.Name == "BodyScrollViewer");
        if (scroller is not null)
        {
            if (target is not null && scroller.Content is Visual content && content.IsAncestorOf(target))
            {
                var top = target.TransformToAncestor(content).Transform(new Point()).Y;
                scroller.ScrollToVerticalOffset(Math.Max(0, top - RevealMargin));
            }
            else scroller.ScrollToTop();
            scroller.UpdateLayout();
        }

        navigation.CompleteReveal(request);
        var focusSetting = request.FocusSetting && target is Control { Focusable: true, IsEnabled: true } control && control is not ButtonBase;
        var shown = target;
        // Queued after the layout change's own focus handling (the same priority, so it runs later).
        FocusLater(() =>
        {
            if (focusSetting && shown is Control control && control.IsVisible) control.Focus();
            else if (PagePane.IsVisible) PageTitleText.Focus();
        });
        return target;
    }

    /// <summary>The element a place names: a named element of the page, or one row of a named list.</summary>
    private static FrameworkElement? FindTarget(FrameworkElement page, SettingsLocation location)
    {
        if (location.Anchor is not { } anchor) return null;
        var element = page.FindName(anchor) as FrameworkElement;
        if (element is null || location.ItemKey is not { } key || element is not ItemsControl list) return element;
        list.UpdateLayout();
        foreach (var item in list.Items)
        {
            if (!string.Equals(ItemKey(item), key, StringComparison.Ordinal)) continue;
            return list.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement ?? list;
        }

        return list;
    }

    /// <summary>How a list row is named in a <see cref="SettingsLocation.ItemKey"/>.</summary>
    internal static string? ItemKey(object? item) => item switch
    {
        ShortcutSettingItem shortcut => shortcut.Id,
        ControllerPermissionRowViewModel permission => permission.Category.ToString(),
        AiProviderCredentialViewModel credential => credential.Provider.Id.ToString(),
        AiProviderPrivacyRow privacy => privacy.Id?.ToString(),
        _ => null,
    };

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T found && (match is null || match(found))) return found;
            if (FindDescendant(child, match) is { } deeper) return deeper;
        }

        return null;
    }
}
