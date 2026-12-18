using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// Settings in Hebrew on the real view, with synthetic state: each page reads right to left and
/// holds no English sentence; technical names keep their own direction; and switching the language
/// while a page is open keeps the page, its scroll position, a value being typed, keyboard focus
/// and the search, re-wording all of them.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class SettingsLocalizationRuntimeTests
{
    private static readonly Regex Hebrew = new("[\u0590-\u05FF]");

    /// <summary>Three English words in a row, the sign of an untranslated sentence or label.</summary>
    private static readonly Regex EnglishPhrase = new("[A-Za-z]{2,} [a-z]{2,} [a-z]{2,}");

    [Theory]
    [InlineData(300)]
    [InlineData(560)]
    public void EveryPage_InHebrew_ReadsRightToLeft_WithoutEnglishSentences(double width)
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            model.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);
            var (view, window) = Show(model, width);
            try
            {
                var navigation = view.Navigation!;
                foreach (var page in Enum.GetValues<SettingsPage>())
                {
                    navigation.Open(page);
                    Drain(window);
                    var root = view.Page(page);
                    var body = Descendants(root).OfType<ScrollViewer>().First(viewer => viewer.Name == "BodyScrollViewer");
                    Assert.Equal(FlowDirection.RightToLeft, body.FlowDirection);
                    // The content itself (the shell's logical child) reads right to left, not only its viewer.
                    Assert.Equal(FlowDirection.RightToLeft, ContentOf(root).FlowDirection);
                    ExpandAll(root, window);

                    foreach (var text in VisibleTexts(root))
                    {
                        if (!EnglishPhrase.IsMatch(text)) continue;
                        Assert.True(Hebrew.IsMatch(text), $"{page}: \"{text}\" is not in Hebrew");
                    }

                    // The header follows the language too.
                    Assert.Equal(SettingsStrings.Hebrew.Title(page), navigation.PageTitle);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void English_StaysLeftToRight_AndOtherShellUsersKeepTheirDirection()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 300);
            try
            {
                view.Navigation!.Open(SettingsPage.AiSpending);
                Drain(window);
                var body = Descendants(view.Page(SettingsPage.AiSpending)).OfType<ScrollViewer>().First(viewer => viewer.Name == "BodyScrollViewer");
                Assert.Equal(FlowDirection.LeftToRight, body.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, ContentOf(view.Page(SettingsPage.AiSpending)).FlowDirection);
                // The shared shell's own default is unchanged for tool pages (Notes, Calendar, Quick Chat settings).
                Assert.Equal(FlowDirection.LeftToRight, new FloatingTools.App.SharedUi.Controls.SettingsPageShell().ContentFlowDirection);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SwitchingLanguage_OnAnOpenPage_KeepsThePage_ScrollEditFocus_AndChangesNothing()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 300);
            try
            {
                window.Activate();
                var navigation = view.Navigation!;
                navigation.Open(SettingsPage.AiSpending);
                Drain(window);
                var page = view.Page(SettingsPage.AiSpending);
                var body = Descendants(page).OfType<ScrollViewer>().First(viewer => viewer.Name == "BodyScrollViewer");
                var box = (TextBox)view.FindPageElement("AiSpendingDailyLimitBox")!;
                box.Focus();
                box.Text = "3.25"; // typed, not saved
                Drain(window);
                body.ScrollToVerticalOffset(Math.Min(60, body.ScrollableHeight));
                Drain(window);
                var offset = body.VerticalOffset;
                var saveButton = (Button)view.FindPageElement("AiSpendingSaveButton")!;
                Assert.Equal("Save limits", saveButton.Content);
                var policyBefore = model.AiSpending!.IsRunning;

                model.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);
                Drain(window);

                Assert.Equal(SettingsPage.AiSpending, navigation.ShownPage);
                Assert.Same(page, view.Page(SettingsPage.AiSpending)); // the same page, not rebuilt
                Assert.Equal("3.25", box.Text);
                Assert.True(model.AiSpending.HasUnsavedLimits);
                Assert.True(box.IsKeyboardFocusWithin);
                Assert.Equal(offset, body.VerticalOffset, 1);
                Assert.Equal(SettingsStrings.Hebrew.SaveLimits, saveButton.Content);
                Assert.Equal(FlowDirection.RightToLeft, body.FlowDirection);
                Assert.Equal(FlowDirection.RightToLeft, ContentOf(page).FlowDirection);
                // The label of a limit sits at the right edge, its box to its left (start to end).
                var label = Descendants(page).OfType<TextBlock>().First(block => block.Text == SettingsStrings.Hebrew.DailyLimit);
                Assert.True(label.TransformToAncestor(window).Transform(new Point()).X > box.TransformToAncestor(window).Transform(new Point()).X);
                Assert.Equal(policyBefore, model.AiSpending.IsRunning);

                model.ApplyLanguage(ApplicationDisplayLanguage.English);
                Drain(window);
                Assert.Equal("3.25", box.Text);
                Assert.Equal("Save limits", saveButton.Content);
                Assert.Equal(FlowDirection.LeftToRight, body.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, ContentOf(page).FlowDirection);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void SwitchingLanguage_WhileSearching_KeepsTheQuery_AndRewordsTheResults()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 300);
            try
            {
                var navigation = view.Navigation!;
                navigation.OpenSearch();
                navigation.SearchText = "limit";
                Drain(window);
                var first = navigation.SearchResults[0];
                Assert.DoesNotMatch(Hebrew, first.Title);

                model.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);
                Drain(window);

                Assert.True(navigation.IsSearchOpen);
                Assert.Equal("limit", navigation.SearchText);
                Assert.Equal(first.Entry, navigation.SearchResults[0].Entry);
                Assert.Matches(Hebrew, navigation.SearchResults[0].Title);
                Assert.Matches(Hebrew, navigation.SearchResults[0].Category);

                // Hebrew words find the same settings.
                navigation.SearchText = "מגבלה";
                Drain(window);
                Assert.Contains(navigation.SearchResults, result => result.Entry.Location.Page == SettingsPage.AiSpending);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ChoiceLists_KeepTheirSelection_WhenReworded()
        => WpfTestApplication.Run(() =>
        {
            var (model, ai) = Model();
            using var _ = ai;
            var (view, window) = Show(model, 300);
            try
            {
                view.Navigation!.Open(SettingsPage.AiMenuControl);
                Drain(window);
                var access = (ComboBox)view.FindPageElement("ControllerAccessComboBox")!;
                Assert.Equal("Off", ((ControllerAccessChoice)access.SelectedItem).DisplayName);
                var rows = model.Controller!.PermissionRows.Select(row => row.Policy).ToArray();

                model.ApplyLanguage(ApplicationDisplayLanguage.Hebrew);
                Drain(window);

                Assert.Equal("כבוי", ((ControllerAccessChoice)access.SelectedItem).DisplayName);
                Assert.False(model.Controller.IsEnabled);
                Assert.Equal(rows, model.Controller.PermissionRows.Select(row => row.Policy));
                // The closed list shows the new name.
                Assert.Contains(Descendants(access).OfType<TextBlock>(), block => block.Text == "כבוי" && block.IsVisible);
            }
            finally { window.Close(); }
        });

    // ------------------------------------------------------------------ helpers

    private static FrameworkElement ContentOf(DependencyObject page) =>
        (FrameworkElement)Descendants(page).OfType<FloatingTools.App.SharedUi.Controls.SettingsPageShell>().First().Content;

    private static void ExpandAll(DependencyObject root, Window window)
    {
        foreach (var expander in Descendants(root).OfType<Expander>().ToArray()) expander.IsExpanded = true;
        Drain(window);
    }

    private static IEnumerable<string> VisibleTexts(DependencyObject root)
    {
        foreach (var element in Descendants(root))
        {
            switch (element)
            {
                case TextBlock { IsVisible: true } block when !string.IsNullOrWhiteSpace(block.Text):
                    yield return block.Text;
                    break;
                case FrameworkElement { IsVisible: true } framework when framework.ToolTip is string tip:
                    yield return tip;
                    break;
            }

            if (element is UIElement ui && System.Windows.Automation.AutomationProperties.GetName(ui) is { Length: > 0 } name && ui.IsVisible)
                yield return name;
        }
    }

    private static (SettingsViewModel Model, TestAi Ai) Model()
    {
        var ai = TestAi.NoNetwork();
        var app = ai.Settings;
        var store = new NoOpStore();
        var ledger = AiSpendingLedger.InMemory();
        var spending = new AiSpendingSettingsViewModel(ledger, ai.Client, app, store);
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
