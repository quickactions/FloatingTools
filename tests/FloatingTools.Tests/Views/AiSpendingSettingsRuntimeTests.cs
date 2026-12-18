using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Settings → AI spending &amp; privacy in a real, laid-out settings page, in both themes and both flow
/// directions: shared text boxes, buttons and compact select (never the default WPF look), theme
/// brushes, amounts and paths kept left to right, nothing wider than the page.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class AiSpendingSettingsRuntimeTests
{
    [Theory]
    [InlineData("Light", FlowDirection.LeftToRight)]
    [InlineData("Dark", FlowDirection.LeftToRight)]
    [InlineData("Light", FlowDirection.RightToLeft)]
    [InlineData("Dark", FlowDirection.RightToLeft)]
    public void Section_UsesTheSharedControlsAndThemeBrushes(string theme, FlowDirection flow)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var ai = TestAi.NoNetwork();
            var ledger = AiSpendingLedger.InMemory();
            var decision = ledger.Reserve(new AiSpendingRequest(AiSpendingApps.AiMenu, "assistant", AiSpendingProviders.OpenAI, TestAi.Model, 500, 500));
            ledger.Settle(decision.ReservationId!, 500, 0, 500);
            var model = new AiSpendingSettingsViewModel(ledger, ai.Client, ai.Settings, new NoOpStore());
            model.Refresh();
            var view = new ApplicationSettingsView
            {
                FlowDirection = flow,
                DataContext = new SettingsViewModel(ai.Settings, new NoOpStore(), _ => { }) { AiSpending = model }
            };
            var window = new Window { Content = view, Width = 360, Height = 2400, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show();
                var section = (StackPanel)view.FindPageElement("AiSpendingSection");
                section.FlowDirection = flow;
                window.UpdateLayout();

                Assert.Equal(Visibility.Visible, section.Visibility);
                foreach (var name in new[] { "AiSpendingDailyLimitBox", "AiSpendingMonthlyLimitBox", "AiSpendingRequestLimitBox" })
                {
                    var box = (TextBox)view.FindPageElement(name);
                    Assert.Same(view.FindResource("FloatingToolsSharedBorderedTextBoxStyle"), box.Style.BasedOn);
                    Assert.Equal(FlowDirection.LeftToRight, box.FlowDirection);
                    Assert.True(box.ActualWidth > 0);
                }

                foreach (var name in new[] { "AiSpendingStopButton", "AiSpendingSaveButton" })
                {
                    var button = (Button)view.FindPageElement(name);
                    Assert.Same(view.FindResource("FloatingToolsSharedActionButtonStyle"), button.Style);
                    Assert.True(button.IsVisible, name);
                }

                // Recent activity is collapsed by default (Phase 1 progressive disclosure); Clear is inside it.
                var activity = (Expander)view.FindPageElement("AiSpendingActivityExpander");
                Assert.False(activity.IsExpanded);
                activity.IsExpanded = true;
                window.UpdateLayout();
                var clear = (Button)view.FindPageElement("AiSpendingClearButton");
                Assert.Same(view.FindResource("FloatingToolsSharedCompactActionButtonStyle"), clear.Style);
                Assert.True(clear.IsVisible);

                Assert.False(((Button)view.FindPageElement("AiSpendingResumeButton")).IsVisible);
                Assert.False(((Button)view.FindPageElement("AiSpendingNewRecordButton")).IsVisible);
                // Gemini has no switch: an owner's statement is not verification of Google's paid-project terms.
                Assert.Null(view.FindPageElement("AiGeminiPrivacyComboBox"));
                Assert.Contains("Not used", ((AiProviderPrivacyRow)((ItemsControl)view.FindPageElement("AiProviderPrivacyList")).Items[2]).Status, StringComparison.Ordinal);

                var status = (TextBlock)view.FindPageElement("AiSpendingStatusText");
                Assert.StartsWith("Today $", status.Text);
                var secondary = (SolidColorBrush)view.FindResource("FloatingToolsBrushForegroundSecondary");
                Assert.Equal(secondary.Color, ((SolidColorBrush)status.Foreground).Color);
                Assert.Equal(1, ((ItemsControl)view.FindPageElement("AiSpendingActivityList")).Items.Count);
                Assert.Equal(3, ((ItemsControl)view.FindPageElement("AiProviderPrivacyList")).Items.Count);

                foreach (var element in Descendants(section).OfType<FrameworkElement>().Where(element => element.IsVisible && element.ActualWidth > 0))
                {
                    var bounds = element.TransformToAncestor(section).TransformBounds(new Rect(element.RenderSize));
                    Assert.True(bounds.Right <= section.ActualWidth + 1 && bounds.Left >= -1, $"{element.GetType().Name} {element.Name} is outside the page.");
                }
            }
            finally
            {
                window.Close();
                ai.Dispose();
            }
        });

    [Fact]
    public void WithoutSpending_TheSectionIsHidden()
        => WpfTestApplication.Run(() =>
        {
            var view = new ApplicationSettingsView { DataContext = new SettingsViewModel(new AppSettings(), new NoOpStore(), _ => { }) };
            var window = new Window { Content = view, Width = 360, Height = 900, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, ((StackPanel)view.FindPageElement("AiSpendingSection")).Visibility);
            }
            finally { window.Close(); }
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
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
