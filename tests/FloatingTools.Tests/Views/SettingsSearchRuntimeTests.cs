using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Settings redesign, Phase 2, on the real view with synthetic state: every search result lands on
/// a real, visible control; the keys (Ctrl+F, Enter, Down, Esc, Alt+Left); narrow and wide; and
/// links and results only navigate: they change no setting, pairing, permission or spending state,
/// and focus never lands on a button.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class SettingsSearchRuntimeTests
{
    /// <summary>Shown only in some states (none in this synthetic state): these fall back to their page top.</summary>
    private static readonly HashSet<string> StateDependent = ["unresolved"];

    [Theory]
    [InlineData(300)]
    [InlineData(560)]
    public void EveryResult_LandsOnAVisibleSetting_InView(double width)
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, width);
            try
            {
                var navigation = view.Navigation!;
                foreach (var entry in SettingsSearch.Entries.Where(entry => entry.ToolLink is null && entry.Location.Anchor is not null))
                {
                    navigation.Reveal(entry.Location, !entry.Sensitive);
                    var target = view.Reveal(navigation.PendingReveal!);
                    Drain(window);
                    Assert.Equal(entry.Location.Page, navigation.ShownPage);
                    if (StateDependent.Contains(entry.Id))
                    {
                        Assert.Null(target);
                        continue;
                    }

                    Assert.True(target is { IsVisible: true }, $"{entry.Id}: {entry.Location} is not shown at {width}");
                    // Scrolled into the page's view.
                    var page = view.Page(entry.Location.Page);
                    var body = Descendants(page).OfType<ScrollViewer>().First(viewer => viewer.Name == "BodyScrollViewer");
                    var top = target!.TransformToAncestor(body).Transform(new Point()).Y;
                    Assert.InRange(top, -1, body.ViewportHeight - 8);
                    if (entry.Location.ItemKey is { } key)
                        Assert.Equal(key, ApplicationSettingsView.ItemKey(target.DataContext));
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void GeneralPage_OffersTheAppearanceStyleBesideTheTheme_AndChoosingOneIsSavedAndApplied()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 420);
            try
            {
                model.Navigation.Open(SettingsPage.General);
                Drain(window);
                var style = (ComboBox)view.FindPageElement("AppearanceStyleComboBox")!;
                var theme = (ComboBox)view.FindPageElement("AppearanceComboBox")!;
                Assert.True(style.IsVisible);
                Assert.Equal(5, style.Items.Count);
                Assert.Equal(AppAppearanceStyle.Slate, ((AppAppearanceStyleChoice)style.SelectedItem).Value);   // the default
                Assert.True(style.TransformToAncestor(view).Transform(new Point()).Y > theme.TransformToAncestor(view).Transform(new Point()).Y);

                AppAppearanceStyle? applied = null;
                model.AppearanceStyleChanged += value => applied = value;
                style.SelectedIndex = model.AppearanceStyleChoices.ToList().FindIndex(choice => choice.Value == AppAppearanceStyle.Paper);
                Drain(window);

                Assert.Equal(AppAppearanceStyle.Paper, applied);
                Assert.Equal(AppAppearanceStyle.Paper, ai.Settings.AppearanceStyle);
                Assert.Equal(AppAppearanceMode.System, model.SelectedAppearance);   // the theme is its own choice
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Keyboard_CtrlF_Type_Enter_OpensTheSetting_AndFocusesIt()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 300);
            try
            {
                window.Activate();
                var navigation = view.Navigation!;
                navigation.Open(SettingsPage.Shortcuts);
                Drain(window);

                Assert.True(view.HandleSettingsKey(Key.F, ModifierKeys.Control, view));
                Drain(window);
                var box = (TextBox)view.FindName("SettingsSearchBox");
                Assert.True(box.IsKeyboardFocused);
                Assert.True(navigation.IsCategoryListVisible);

                box.Text = "dark";
                Drain(window);
                Assert.True(((FrameworkElement)view.FindName("SearchResultsList")).IsVisible);
                Assert.False(((FrameworkElement)view.FindName("CategoryList")).IsVisible);

                Assert.True(view.HandleSearchBoxKey(Key.Enter, ModifierKeys.None));
                Drain(window);
                Assert.Equal(SettingsPage.General, navigation.ShownPage);
                Assert.Equal(string.Empty, box.Text);
                var appearance = (ComboBox)view.FindPageElement("AppearanceComboBox")!;
                Assert.True(appearance.IsKeyboardFocusWithin);
                Assert.False(appearance.IsDropDownOpen);
                Assert.Equal(AppAppearanceMode.System, model.SelectedAppearance);   // shown, not changed

                // Alt+Left: back to the list, focus on the category it came from.
                Assert.True(view.HandleSettingsKey(Key.Left, ModifierKeys.Alt, appearance));
                Drain(window);
                Assert.Null(navigation.ShownPage);
                Assert.Equal(SettingsPage.General, ((Keyboard.FocusedElement as FrameworkElement)?.DataContext as SettingsCategoryItem)?.Page);
                // On the list there is nothing to go back to: the key is left alone.
                Assert.False(view.HandleSettingsKey(Key.Left, ModifierKeys.Alt, view));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Keyboard_DownMovesIntoResults_EscClearsThenEnds_ThenPassesOn()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 560);
            try
            {
                window.Activate();
                var navigation = view.Navigation!;
                navigation.Open(SettingsPage.Privacy);
                view.HandleSettingsKey(Key.F, ModifierKeys.Control, view);
                Drain(window);
                var box = (TextBox)view.FindName("SettingsSearchBox");
                box.Text = "limit";
                Drain(window);

                Assert.True(view.HandleSearchBoxKey(Key.Down, ModifierKeys.None));
                Drain(window);
                var focused = Keyboard.FocusedElement as Button;
                Assert.Equal(navigation.SearchResults[0], focused?.DataContext);

                box.Focus();
                Assert.True(view.HandleSearchBoxKey(Key.Escape, ModifierKeys.None));   // the words
                Assert.False(navigation.IsSearching);
                Assert.True(view.HandleSearchBoxKey(Key.Escape, ModifierKeys.None));   // the search
                Drain(window);
                Assert.False(navigation.IsSearchOpen);
                Assert.Equal(SettingsPage.Privacy, navigation.ShownPage);              // where it was
                Assert.False(view.HandleSearchBoxKey(Key.Escape, ModifierKeys.None));  // the panel closes as before
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Wide_HiddenSidebar_SearchShowsIt_AndChoosingHidesItAgain()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model(sidebarHidden: true);
            using var _ = ai;
            var (view, window) = Show(model, 560);
            try
            {
                var navigation = view.Navigation!;
                var pane = (FrameworkElement)view.FindName("CategoryPane");
                Assert.False(pane.IsVisible);
                view.HandleSettingsKey(Key.F, ModifierKeys.Control, view);
                Drain(window);
                Assert.True(pane.IsVisible);
                navigation.SearchText = "zoom";
                Drain(window);
                navigation.Choose(navigation.SearchResults[0]);
                Drain(window);
                Assert.False(pane.IsVisible);
                Assert.True(model.Navigation.IsSidebarHidden);
                Assert.True(((FrameworkElement)view.FindPageElement("ZoomText")!).IsVisible);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Search_KeepsPendingEdits_AndScroll_OfOtherPages()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 300);
            try
            {
                var navigation = view.Navigation!;
                navigation.Open(SettingsPage.AiSpending);
                Drain(window);
                var daily = (TextBox)view.FindPageElement("AiSpendingDailyLimitBox")!;
                daily.Text = "3.25";                                   // not saved

                navigation.OpenSearch();
                navigation.SearchText = "theme";
                navigation.Choose(navigation.SearchResults[0]);
                view.Reveal(navigation.PendingReveal!);
                Drain(window);
                navigation.Reveal(SettingsLinks.SpendingLimits);
                view.Reveal(navigation.PendingReveal!);
                Drain(window);

                Assert.Same(daily, view.FindPageElement("AiSpendingDailyLimitBox"));
                Assert.Equal("3.25", daily.Text);
                Assert.True(model.AiSpending!.HasUnsavedLimits);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("pairing")]
    [InlineData("permissions")]
    [InlineData("stop-ai")]
    [InlineData("unresolved")]
    [InlineData("ai-menu-control")]
    public void SecurityResultsAndLinks_OnlyNavigate_AndNeverFocusAnAction(string id)
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model(stopped: true);
            using var _ = ai;
            var (view, window) = Show(model, 560);
            try
            {
                window.Activate();
                var controller = model.Controller!;
                var spending = model.AiSpending!;
                var permissions = ControllerPermissions.Categories.Select(controller.Permissions!.PolicyFor).ToArray();
                Assert.True(controller.HasPendingAiMenu);
                Assert.True(spending.IsStopped);
                var navigation = view.Navigation!;

                navigation.SearchText = SettingsSearch.Entries.Single(entry => entry.Id == id).English;
                navigation.Choose(navigation.SearchResults.First(result => result.Entry.Id == id));
                view.Reveal(navigation.PendingReveal!);
                Drain(window);
                AssertNothingChanged();
                // Every message link of these pages, too.
                foreach (var link in new[] { SettingsLinks.ToPairing, SettingsLinks.ToPermissions, SettingsLinks.ToAiMenuControl,
                             SettingsLinks.ToSpendingStatus, SettingsLinks.ToSpendingUnresolved, SettingsLinks.ToSpendingRecovery })
                {
                    navigation.Reveal(link.Location);
                    view.Reveal(navigation.PendingReveal!);
                    Drain(window);
                    AssertNothingChanged();
                }

                // The attention line, too.
                navigation.Open(SettingsPage.General);
                Drain(window);
                Assert.True(((FrameworkElement)view.FindName("AttentionLine")).IsVisible);
                navigation.OpenAttentionCommand.Execute(null);
                view.Reveal(navigation.PendingReveal!);
                Drain(window);
                Assert.Equal(SettingsPage.AiSpending, navigation.ShownPage);
                AssertNothingChanged();

                void AssertNothingChanged()
                {
                    Assert.True(controller.HasPendingAiMenu);
                    Assert.Equal(permissions, ControllerPermissions.Categories.Select(controller.Permissions!.PolicyFor));
                    Assert.True(spending.IsStopped);
                    Assert.False(Keyboard.FocusedElement is ButtonBase or ComboBox, $"{id}: focus on {Keyboard.FocusedElement}");
                    Assert.Same(view.FindName("PageTitleText"), Keyboard.FocusedElement);
                }
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("Light", "English")]
    [InlineData("Dark", "Hebrew")]
    public void TheSearchBox_AndResults_UseTheSharedLook(string theme, string language)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            model.Navigation.Language = language == "Hebrew" ? ApplicationDisplayLanguage.Hebrew : ApplicationDisplayLanguage.English;
            var (view, window) = Show(model, 300);
            try
            {
                var box = (TextBox)view.FindName("SettingsSearchBox");
                Assert.Same(Application.Current.FindResource("FloatingToolsSearchTextBoxStyle"), box.Style);
                Assert.Equal(language == "Hebrew" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, box.FlowDirection);
                model.Navigation.SearchText = language == "Hebrew" ? "כהה" : "dark";
                Drain(window);
                var button = Descendants((DependencyObject)view.FindName("SearchResultsList")).OfType<Button>().First();
                Assert.Same(Application.Current.FindResource("FloatingToolsSettingsCategoryButtonStyle"), button.Style);
                Assert.Equal(language == "Hebrew" ? "ערכת נושא, כללי" : "Theme, General", AutomationName(button));
                Assert.InRange(button.ActualWidth, 200, 300);
            }
            finally { window.Close(); }
        });

    // ------------------------------------------------------------------ harness

    private static string AutomationName(DependencyObject element) => System.Windows.Automation.AutomationProperties.GetName(element);

    private static (SettingsViewModel Model, TestAi Ai) Model(bool sidebarHidden = false, bool stopped = false)
    {
        var ai = TestAi.NoNetwork();
        var app = ai.Settings;
        app.SettingsSidebarHidden = sidebarHidden ? true : null;
        var store = new NoOpStore();
        var ledger = AiSpendingLedger.InMemory();
        var spending = new AiSpendingSettingsViewModel(ledger, ai.Client, app, store);
        if (stopped) ledger.Stop();
        spending.Refresh();
        var pairing = new PairedAiMenuServer(app, store) { SameSession = _ => true };
        pairing.Check(new ControllerPeer(4242, @"C:\Program Files\Synthetic\AiMenu.exe")); // a synthetic pairing request
        var host = new ControllerHost(() => throw new InvalidOperationException("no endpoint in tests"));
        var model = new SettingsViewModel(app, store, _ => { }, null, new AiSettingsViewModel(app, store, ai.Routing, ai.Client))
        {
            AiSpending = spending,
            ToolOrder = new ToolOrderSettingsViewModel(new ToolOrderService(new FloatingToolbarViewModel(), app, () => { })),
            Shortcuts = new ShortcutSettingsViewModel(new ShortcutRegistry()),
            Controller = new ControllerSettingsViewModel(app, store, host)
            {
                Permissions = new ControllerPermissions(app.Controller, () => { }),
                Pairing = pairing,
            },
        };
        return (model, ai);
    }

    private static (ApplicationSettingsView View, Window Window) Show(SettingsViewModel model, double width)
    {
        var view = new ApplicationSettingsView { DataContext = model };
        var window = new Window
        {
            DataContext = new FloatingToolbarViewModel(),
            Content = view,
            Width = width,
            Height = 460,
            Left = -10000,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.Show();
        Drain(window);
        return (view, window);
    }

    private static void Drain(Window window)
    {
        window.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class NoOpStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }
}
