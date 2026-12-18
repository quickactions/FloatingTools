using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Settings redesign, Phase 1, on the real view: the layout follows the width, pages are built
/// once and kept (scroll position, open sections and unsaved edits survive a panel-size change),
/// and a typed API key survives a resize but never leaving its page.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class SettingsNavigationRuntimeTests
{
    [Theory]
    [InlineData(300, false)]
    [InlineData(460, true)]
    [InlineData(560, true)]
    [InlineData(720, true)]
    public void EveryPanelWidth_GetsItsLayout(double width, bool wide)
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _) = Create(width);
            try
            {
                Assert.Equal(wide, view.Navigation!.IsWide);
                var list = (FrameworkElement)view.FindName("CategoryPane");
                var page = (FrameworkElement)view.FindName("PagePane");
                if (wide)
                {
                    Assert.InRange(list.ActualWidth, SettingsNavigationViewModel.SidebarWidth - 1, SettingsNavigationViewModel.SidebarWidth + 1);
                    Assert.True(page.IsVisible);
                    Assert.True(page.ActualWidth >= width - SettingsNavigationViewModel.SidebarWidth - 1);
                }
                else
                {
                    Assert.InRange(list.ActualWidth, width - 1, width + 1);
                    Assert.False(page.IsVisible);
                }

                // Never a horizontal scroll bar; category names fit.
                Assert.All(Descendants(view).OfType<ScrollViewer>(), scroller => Assert.Equal(0, scroller.ScrollableWidth, 1));
                Assert.All(Descendants(list).OfType<TextBlock>().Where(text => text.Name == "CategoryTitle"), title =>
                {
                    title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(title.DesiredSize.Width <= title.ActualWidth + 1, $"{title.Text} is cut at {width}");
                });
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Narrow_OpenAndBack_FocusFollows()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _) = Create(300);
            try
            {
                var navigation = view.Navigation!;
                window.Activate();
                Assert.True(view.FocusCategory(SettingsPage.Shortcuts));
                navigation.Open(SettingsPage.Shortcuts);
                Drain();
                Assert.True(((Button)view.FindName("BackButton")).IsKeyboardFocused);
                Assert.Equal("Keyboard shortcuts", ((TextBlock)view.FindName("PageTitleText")).Text);

                navigation.Back();
                Drain();
                var focused = Keyboard.FocusedElement as FrameworkElement;
                Assert.Equal(SettingsPage.Shortcuts, (focused?.DataContext as SettingsCategoryItem)?.Page);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ResizingTheSettingsPanel_KeepsThePageItsScrollAndItsEdits()
        => WpfTestApplication.Run(() =>
        {
            using var ai = TestAi.NoNetwork();
            var spending = new AiSpendingSettingsViewModel(ai.Spending, ai.Client, ai.Settings, new NoOpStore());
            spending.Refresh();
            var (view, window, _) = Create(300, new SettingsViewModel(ai.Settings, new NoOpStore(), _ => { }) { AiSpending = spending });
            try
            {
                var navigation = view.Navigation!;
                navigation.Open(SettingsPage.AiSpending);
                window.UpdateLayout();
                var page = view.Page(SettingsPage.AiSpending);
                var daily = (TextBox)view.FindPageElement("AiSpendingDailyLimitBox")!;
                var accuracy = (Expander)view.FindPageElement("AiSpendingAccuracyExpander")!;
                daily.Text = "2.75";                         // not saved
                accuracy.IsExpanded = true;
                window.UpdateLayout();
                var scroller = Descendants(page).OfType<ScrollViewer>().First(viewer => viewer.ScrollableHeight >= 0);
                window.Height = 260;
                window.UpdateLayout();
                scroller.ScrollToVerticalOffset(40);
                window.UpdateLayout();
                var offset = scroller.VerticalOffset;

                foreach (var width in new[] { 560d, 720d, 300d })
                {
                    window.Width = width;
                    window.UpdateLayout();
                    Drain();
                    Assert.Equal(SettingsPage.AiSpending, navigation.ShownPage);
                    Assert.Same(page, view.Page(SettingsPage.AiSpending));
                    Assert.Same(daily, view.FindPageElement("AiSpendingDailyLimitBox"));
                    Assert.Equal("2.75", daily.Text);
                    Assert.Equal("2.75", spending.DailyLimitText);
                    Assert.True(spending.HasUnsavedLimits);
                    Assert.True(accuracy.IsExpanded);
                }

                Assert.True(offset > 0);
                Assert.Equal(offset, scroller.VerticalOffset, 1);
                // Pages are never moved between parents (that would drop their state).
                Assert.Same(view.FindName("PageHost"), VisualTreeHelper.GetParent(page));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ATypedApiKey_SurvivesAResize_ButNotLeavingItsPage()
        => WpfTestApplication.Run(() =>
        {
            using var ai = TestAi.NoNetwork();
            var aiSettings = new AiSettingsViewModel(ai.Settings, new NoOpStore(), ai.Routing, ai.Client, new ImmediateDispatcher());
            var (view, window, _) = Create(300, new SettingsViewModel(ai.Settings, new NoOpStore(), _ => { }, ai: aiSettings));
            try
            {
                var navigation = view.Navigation!;
                navigation.Open(SettingsPage.AiProviders);
                window.UpdateLayout();
                var provider = aiSettings.Providers[0];
                provider.BeginEditCommand.Execute(null);
                Drain();
                var box = Descendants(view.Page(SettingsPage.AiProviders)).OfType<PasswordBox>().Single(candidate => candidate.IsVisible);
                box.Password = "synthetic-canary-not-a-key";

                window.Width = 560;
                window.UpdateLayout();
                Drain();
                Assert.True(provider.IsEditing);
                Assert.Equal("synthetic-canary-not-a-key", box.Password);

                // Another page: the unsaved key is discarded (the existing security behaviour).
                navigation.Open(SettingsPage.General);
                Drain();
                Assert.False(provider.IsEditing);
                Assert.Equal(string.Empty, box.Password);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheModelIdBox_ShowsItsWholeLine(string theme)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            using var ai = TestAi.NoNetwork();
            var aiSettings = new AiSettingsViewModel(ai.Settings, new NoOpStore(), ai.Routing, ai.Client, new ImmediateDispatcher());
            var (view, window, _) = Create(300, new SettingsViewModel(ai.Settings, new NoOpStore(), _ => { }, ai: aiSettings));
            try
            {
                view.Navigation!.Open(SettingsPage.AiProviders);
                aiSettings.ToggleCustomModelCommand.Execute(null);
                window.UpdateLayout();
                Drain();
                var box = Descendants(view.Page(SettingsPage.AiProviders)).OfType<TextBox>()
                    .Single(candidate => candidate.IsVisible && System.Windows.Automation.AutomationProperties.GetName(candidate) == "Default model identifier");
                var textHost = (ScrollViewer)box.Template.FindName("PART_ContentHost", box);
                Assert.Equal(30, box.ActualHeight, 1);
                Assert.True(textHost.ViewportHeight >= textHost.ExtentHeight - 0.5, $"{textHost.ViewportHeight} < {textHost.ExtentHeight}");
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(300, "Light", FlowDirection.LeftToRight)]
    [InlineData(300, "Dark", FlowDirection.RightToLeft)]
    [InlineData(460, "Light", FlowDirection.RightToLeft)]
    [InlineData(560, "Dark", FlowDirection.LeftToRight)]
    public void PermissionNames_KeepTheirRoomBesideTheirChoice(double width, string theme, FlowDirection flow)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var appSettings = new AppSettings();
            var name = "FloatingTools.Controller-Nav" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
            var host = new ControllerHost(() => new ControllerPipeServer(name, request =>
                Task.FromResult(ControllerRequestParser.Error(request.RequestId, ControllerStatus.Succeeded, null!, null!))));
            var controller = new ControllerSettingsViewModel(appSettings, new NoOpStore(), host)
            {
                Permissions = new ControllerPermissions(appSettings.Controller, () => { }),
            };
            var (view, window, _) = Create(width, new SettingsViewModel(appSettings, new NoOpStore(), _ => { }) { Controller = controller });
            try
            {
                view.FlowDirection = flow;
                var list = (ItemsControl)view.FindPageElement("ControllerPermissionsList")!;
                window.UpdateLayout();
                var rows = Descendants(list).OfType<Grid>().Where(row => row.Name == "PermissionRow").ToArray();
                Assert.Equal(ControllerPermissions.Categories.Count, rows.Length);
                foreach (var row in rows)
                {
                    var label = Descendants(row).OfType<StackPanel>().Single(panel => panel.Name == "PermissionLabel");
                    var title = Descendants(label).OfType<TextBlock>().First();
                    // The name has most of the row; a word never breaks letter by letter.
                    Assert.True(label.ActualWidth >= row.ActualWidth - 124 - 8 - 1, $"{title.Text}: {label.ActualWidth} of {row.ActualWidth}");
                    Assert.True(label.ActualWidth >= 120, $"{title.Text}: {label.ActualWidth}");
                    title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    var longestWord = title.Text.Split(' ').Max(word => word.Length);
                    Assert.True(title.ActualWidth >= title.DesiredSize.Width / title.Text.Length * longestWord, title.Text);
                    // Its choice sits in the same row, vertically centred on it.
                    var choice = Descendants(row).OfType<FrameworkElement>().First(element => element is ComboBox { IsVisible: true } || element is TextBlock { Text: "Off", IsVisible: true });
                    var labelBounds = label.TransformToAncestor(row).TransformBounds(new Rect(label.RenderSize));
                    var choiceBounds = choice.TransformToAncestor(row).TransformBounds(new Rect(choice.RenderSize));
                    Assert.False(labelBounds.IntersectsWith(choiceBounds) && labelBounds.Width > 0 && Rect.Intersect(labelBounds, choiceBounds).Width > 1);
                    Assert.InRange(choiceBounds.Top + choiceBounds.Height / 2, labelBounds.Top, labelBounds.Bottom);
                }
            }
            finally
            {
                window.Close();
                _ = host.ApplyAsync(false);
            }
        });

    [Fact]
    public void SaveLimitsFeedback_IsUnderSaveLimits_AndStopFeedbackUnderStop()
        => WpfTestApplication.Run(() =>
        {
            using var ai = TestAi.NoNetwork();
            var spending = new AiSpendingSettingsViewModel(ai.Spending, ai.Client, ai.Settings, new NoOpStore());
            spending.Refresh();
            var (view, window, _) = Create(300, new SettingsViewModel(ai.Settings, new NoOpStore(), _ => { }) { AiSpending = spending });
            try
            {
                var limits = (FrameworkElement)view.FindPageElement("AiSpendingLimitsFeedback")!;
                var actions = (FrameworkElement)view.FindPageElement("AiSpendingActionFeedback")!;
                var save = (Button)view.FindPageElement("AiSpendingSaveButton")!;
                var daily = (TextBox)view.FindPageElement("AiSpendingDailyLimitBox")!;
                var unsaved = (FrameworkElement)view.FindPageElement("AiSpendingUnsavedText")!;

                Assert.False(unsaved.IsVisible);
                // Each amount fits its box (the shared bordered template used to cut the line to 12 of 17).
                foreach (var name in new[] { "AiSpendingDailyLimitBox", "AiSpendingMonthlyLimitBox", "AiSpendingRequestLimitBox" })
                {
                    var textHost = Descendants((TextBox)view.FindPageElement(name)!).OfType<ScrollViewer>().First();
                    Assert.True(textHost.ViewportHeight >= textHost.ExtentHeight - 0.5, $"{name}: {textHost.ViewportHeight} < {textHost.ExtentHeight}");
                }

                daily.Text = "not money";
                window.UpdateLayout();
                Assert.True(unsaved.IsVisible);           // "Not saved yet" beside Save limits

                save.Command.Execute(null);
                window.UpdateLayout();
                var error = (TextBlock)view.FindPageElement("AiSpendingLimitsErrorText")!;
                Assert.True(error.IsVisible);
                Assert.False(actions.IsVisible);
                var saveBottom = save.TransformToAncestor(view).Transform(new Point(0, save.ActualHeight)).Y;
                var errorTop = error.TransformToAncestor(view).Transform(new Point()).Y;
                Assert.InRange(errorTop - saveBottom, 0, 24); // right under the button

                spending.StopAllCommand.Execute(null);
                window.UpdateLayout();
                Assert.False(limits.IsVisible);
                Assert.True(actions.IsVisible);
                spending.ResumeCommand.Execute(null);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ThemeOrLanguageThatCannotBeSaved_SaysSoOnGeneral()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, settings) = Create(560, new SettingsViewModel(new AppSettings(), new FailingStore(), _ => { }));
            try
            {
                settings.SelectedAppearance = settings.SelectedAppearance == AppAppearanceMode.Dark ? AppAppearanceMode.Light : AppAppearanceMode.Dark;
                window.UpdateLayout();
                var error = (TextBlock)view.FindPageElement("GeneralErrorText")!;
                Assert.Equal(SettingsPage.General, view.Navigation!.ShownPage);
                Assert.True(error.IsVisible);
                Assert.Equal("Could not save settings.", error.Text);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ControllerPageOpen_ShowsThePage_AndSettingsShowsTheHomeList()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _) = Create(300);
            try
            {
                view.ShowSection(ControllerPage.SettingsShortcuts);
                Assert.Equal(SettingsPage.Shortcuts, view.Navigation!.ShownPage);
                view.ShowSection(ControllerPage.SettingsToolOrder);
                Assert.Equal(SettingsPage.Tools, view.Navigation.ShownPage);
                view.ShowSection(ControllerPage.SettingsAi);
                Assert.Equal(SettingsPage.AiProviders, view.Navigation.ShownPage);
                view.ShowSection(ControllerPage.SettingsController);
                Assert.Equal(SettingsPage.AiMenuControl, view.Navigation.ShownPage);
                view.ShowSection(ControllerPage.SettingsGeneral);
                Assert.Equal(SettingsPage.General, view.Navigation.ShownPage);
                view.ShowSection(ControllerPage.Settings);
                Assert.Null(view.Navigation.ShownPage);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ToolLinks_AskTheAppToOpenThatToolsOwnSettings()
        => WpfTestApplication.Run(() =>
        {
            var settings = new SettingsViewModel(new AppSettings(), new NoOpStore(), _ => { });
            var opened = new List<SettingsToolLink>();
            settings.OpenToolLink = opened.Add;
            var (view, window, _) = Create(300, settings);
            try
            {
                var links = (ItemsControl)view.FindPageElement("ToolSettingsLinks")!;
                window.UpdateLayout();
                var buttons = Descendants(links).OfType<Button>().ToArray();
                Assert.Equal(4, buttons.Length);
                foreach (var button in buttons) button.Command.Execute(button.CommandParameter);
                Assert.Equal(
                    [SettingsToolLink.TranslationSettings, SettingsToolLink.NotesSettings, SettingsToolLink.QuickChatSettings, SettingsToolLink.CalendarSettings],
                    opened);
            }
            finally { window.Close(); }
        });

    private static (ApplicationSettingsView View, Window Window, SettingsViewModel Settings) Create(double width, SettingsViewModel? settings = null)
    {
        settings ??= new SettingsViewModel(new AppSettings(), new NoOpStore(), _ => { });
        var view = new ApplicationSettingsView { DataContext = settings };
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = 600,
            Left = -10000,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        window.Show();
        window.UpdateLayout();
        Drain();
        return (view, window, settings);
    }

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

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

    private sealed class FailingStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => false;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }
}
