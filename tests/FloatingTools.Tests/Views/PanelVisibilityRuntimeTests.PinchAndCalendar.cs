using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    // A touchpad pinch is Ctrl + a ±120 mouse wheel (the N3 probe); the tests cannot press Ctrl,
    // so the panel's modifier source is replaced, and the wheel is raised through the real route.

    private static MouseWheelEventArgs Wheel(UIElement target, int delta)
    {
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = UIElement.PreviewMouseWheelEvent,
            Source = target
        };
        target.RaiseEvent(args);
        return args;
    }

    [Theory]
    [InlineData(DockSide.Top)]
    [InlineData(DockSide.Left)]
    [InlineData(DockSide.Right)]
    public void PinchZoom_StepsThePanelLikeTheZoomShortcutAndControls(DockSide dock)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                topDockLanguage: dock == DockSide.Top ? ApplicationLanguageMode.English : null);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            if (dock != DockSide.Top)
            {
                PrepareDrop(harness, dock);
                harness.Toolbar.CompletePendingDrag();
            }

            DrainDispatcher();
            var vm = harness.ViewModel;
            var host = (FrameworkElement)harness.Panel.FindName("VisiblePanelHost");

            double AfterCommand(Action command)
            {
                vm.ResetZoomCommand.Execute(null);
                command();
                DrainDispatcher();
                return vm.PanelZoomPercentage;
            }

            var zoomedIn = AfterCommand(() => vm.ZoomInCommand.Execute(null));
            var zoomedOut = AfterCommand(() => vm.ZoomOutCommand.Execute(null));

            harness.Panel.ModifierKeysProvider = () => ModifierKeys.Control;
            Assert.Equal(zoomedIn, AfterCommand(() => Assert.True(Wheel(host, 120).Handled)));
            Assert.Equal(zoomedOut, AfterCommand(() => Assert.True(Wheel(host, -120).Handled)));
            // A precision wheel's small steps add up to one.
            Assert.Equal(zoomedIn, AfterCommand(() =>
            {
                for (var i = 0; i < 4; i++) Wheel(host, 30);
            }));
            AssertPanelInsideWorkArea(harness, dock.ToString());

            // Without Ctrl (or with more than Ctrl) the wheel is left to scroll.
            vm.ResetZoomCommand.Execute(null);
            foreach (var modifiers in new[] { ModifierKeys.None, ModifierKeys.Control | ModifierKeys.Shift, ModifierKeys.Alt })
            {
                harness.Panel.ModifierKeysProvider = () => modifiers;
                Assert.False(Wheel(host, 120).Handled);
                Assert.False(Wheel(host, -120).Handled);
                Assert.Equal(100, vm.PanelZoomPercentage);
            }
        });

    [Fact]
    public void PinchZoom_LeavesThePdfReadersOwnZoomAlone()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Notes, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.ModifierKeysProvider = () => ModifierKeys.Control;
            var reader = new NotePdfReaderView();
            var within = typeof(PanelWindow).GetMethod("IsWithinPdfReader",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            Assert.True((bool)within.Invoke(null, [reader.Scroller])!);
            Assert.False((bool)within.Invoke(null, [harness.Panel.FindName("VisiblePanelHost")])!);
        });

    [Fact]
    public void CalendarDayPanel_StartsClosedKeepsItsStateAcrossDocksAndClosesWhenAnotherToolIsChosen()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            DrainDispatcher();
            var view = (CalendarToolView)harness.Fixture.HostContent(ToolId.Calendar)!;
            var calendar = (CalendarToolViewModel)view.DataContext;
            var body = (FrameworkElement)view.FindName("DayPanelExpandedContent");
            Settle(harness);
            Assert.False(calendar.IsDayPanelExpanded);
            Assert.False(body.IsVisible);

            // Opening is the user's: choosing a day opens it, and a dock move keeps it open.
            calendar.SelectDateCommand.Execute(new DateOnly(2026, 9, 17));
            Settle(harness);
            Assert.True(body.IsVisible);
            PressCubeAndDock(harness, DockShortcutClick.Double);
            PressCubeAndDock(harness, DockShortcutClick.Double);
            Settle(harness);
            Assert.True(calendar.IsDayPanelExpanded && body.IsVisible);

            // Closing is the user's too, and a dock move keeps it closed.
            calendar.ToggleDayPanelCommand.Execute(null);
            PressCubeAndDock(harness, DockShortcutClick.Triple);
            Settle(harness);
            Assert.False(calendar.IsDayPanelExpanded);

            // Choosing another tool and coming back starts closed.
            calendar.ToggleDayPanelCommand.Execute(null);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
            Settle(harness);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            Settle(harness);
            Assert.False(calendar.IsDayPanelExpanded);
            Assert.False(body.IsVisible);

            // Closing and reopening the panel keeps whatever the user left (a separate, older rule).
            calendar.ToggleDayPanelCommand.Execute(null);
            harness.ClosePanel();
            ClickCubeOnce(harness);
            Settle(harness);
            Assert.True(calendar.IsDayPanelExpanded);
            calendar.ToggleDayPanelCommand.Execute(null);

            // An event being written is never closed under the user, by a dock move or a visit elsewhere.
            calendar.BeginAddEventCommand.Execute(null);
            Settle(harness);
            Assert.True(calendar.IsEventEditorOpen && body.IsVisible);
            PressCubeAndDock(harness, DockShortcutClick.Double);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
            Settle(harness);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            Settle(harness);
            Assert.True(calendar.IsEventEditorOpen && calendar.IsDayPanelExpanded && body.IsVisible);
        });

    [Theory]
    [InlineData(DockSide.Top)]
    [InlineData(DockSide.Right)]
    public void CalendarDayPanel_KeepsItsStateWhenFloatingToolsIsHiddenAndShown(DockSide dock)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null,
                topDockLanguage: dock == DockSide.Top ? ApplicationLanguageMode.English : null);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            DrainDispatcher();
            var view = (CalendarToolView)harness.Fixture.HostContent(ToolId.Calendar)!;
            var calendar = (CalendarToolViewModel)view.DataContext;
            var body = (FrameworkElement)view.FindName("DayPanelExpandedContent");

            void HideAndShow()
            {
                harness.ToggleApplicationVisibility();
                DrainDispatcher();
                Assert.False(harness.Panel.IsVisible);
                harness.ToggleApplicationVisibility();
                Settle(harness);
                Assert.True(harness.Panel.IsVisible);
            }

            calendar.SelectDateCommand.Execute(new DateOnly(2026, 9, 17));
            Settle(harness);
            Assert.True(body.IsVisible);
            HideAndShow();
            Assert.True(calendar.IsDayPanelExpanded && body.IsVisible);
            Assert.Equal(new DateOnly(2026, 9, 17), calendar.SelectedDate);

            // Closing the panel, then hiding and showing the app around it, changes nothing either.
            harness.ClosePanel();
            harness.ToggleApplicationVisibility();
            harness.ToggleApplicationVisibility();
            harness.ViewModel.ToggleActiveToolPanelCommand.Execute(null);
            Settle(harness);
            Assert.True(calendar.IsDayPanelExpanded && body.IsVisible);

            // Closed by the user, it stays closed.
            calendar.ToggleDayPanelCommand.Execute(null);
            HideAndShow();
            Assert.False(calendar.IsDayPanelExpanded);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CalendarDayPanel_StartsClosedAfterAnotherToolIsChosen_AlsoWhileCalendarIsOutOfSight(bool hideApp)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            DrainDispatcher();
            var view = (CalendarToolView)harness.Fixture.HostContent(ToolId.Calendar)!;
            var calendar = (CalendarToolViewModel)view.DataContext;
            calendar.SelectDateCommand.Execute(new DateOnly(2026, 9, 17));
            Settle(harness);
            Assert.True(calendar.IsDayPanelExpanded);

            if (hideApp) harness.ToggleApplicationVisibility();
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation);
            if (hideApp) harness.ToggleApplicationVisibility();
            Settle(harness);
            harness.ViewModel.SelectToolCommand.Execute(ToolId.Calendar);
            Settle(harness);

            Assert.False(calendar.IsDayPanelExpanded);
        });
}
