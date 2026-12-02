using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// Returning to Calendar schedules a scroll-position restore that runs on every layout pass
    /// until it completes. It used to call ScrollToVerticalOffset unconditionally, which
    /// invalidates arrange even for the current offset, so each warm switch to Calendar ran
    /// WPF's layout loop to its limit (about 150 passes, 40–50 ms). Counting passes, not
    /// milliseconds, keeps the check independent of the machine's speed.
    /// </summary>
    [Fact]
    public void WarmSwitchToCalendar_SettlesInAFewLayoutPasses()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            DrainDispatcher();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            DrainDispatcher();
            var view = Assert.IsType<CalendarToolView>(
                ((ContentControl)harness.Panel.FindName("CalendarTool")).Content);
            var passes = 0;
            view.LayoutUpdated += (_, _) => passes++;

            for (var i = 0; i < 3; i++)
            {
                harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
                DrainDispatcher();
                passes = 0;
                harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
                DrainDispatcher();
                Assert.True(view.IsVisible);
                Assert.True(passes <= 10, $"Switch {i}: {passes} layout passes to show Calendar.");
            }
        }, TimeSpan.FromMinutes(1));
}
