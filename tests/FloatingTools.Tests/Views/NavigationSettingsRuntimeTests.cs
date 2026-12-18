using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Settings → Tool order and Keyboard shortcuts in a real, laid-out settings page: the order
/// list's arrows and Reset (undoable, never activating a tool), the drop target maths, and the
/// shortcut recorder (Esc cancels, Backspace turns off, a conflict is refused and named).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NavigationSettingsRuntimeTests
{
    [Fact]
    public void ToolOrder_ListsTheToolsInOrder_AndTheArrowsMoveThem()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, toolbar, history, _) = Create();
            try
            {
                Assert.Equal(["Controller", "Translation", "Notes", "Quick Chat", "Calendar"], RowNames(view));
                var firstUp = Buttons(view, "Move up").First();
                Assert.False(firstUp.IsEnabled);                               // the first tool cannot go up
                var reset = Buttons(view, "Reset the tool order to the default").Single();
                Assert.False(reset.IsEnabled);

                Invoke(Buttons(view, "Move down").First());                    // Controller ↓
                Assert.Equal(["Translation", "Controller", "Notes", "Quick Chat", "Calendar"], RowNames(view));
                Assert.Equal([ToolId.Translation, ToolId.Controller, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar], toolbar.OrderedTools);
                Assert.True(reset.IsEnabled);
                Assert.Equal(PanelState.Closed, toolbar.PanelState);          // reordering activates nothing

                Invoke(reset);
                Assert.Equal(ToolOrder.Default, toolbar.OrderedTools);
                Assert.True(history.UndoAsync(HistoryContext.ToolOrder).GetAwaiter().GetResult().Succeeded);
                Assert.Equal(ToolId.Translation, toolbar.OrderedTools[0]);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ToolOrder_DropTarget_IsTheNearestGap()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _, _, _) = Create();
            try
            {
                var list = (ItemsControl)view.FindPageElement("ToolOrderList");
                var first = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
                var rowHeight = first.ActualHeight;
                Assert.Equal(0, ((FloatingTools.App.Views.Settings.ToolsSettingsPage)view.Page(SettingsPage.Tools)).DropTarget(new Point(10, 2)).Index);
                Assert.Equal(1, ((FloatingTools.App.Views.Settings.ToolsSettingsPage)view.Page(SettingsPage.Tools)).DropTarget(new Point(10, rowHeight * 0.75)).Index);
                Assert.Equal(5, ((FloatingTools.App.Views.Settings.ToolsSettingsPage)view.Page(SettingsPage.Tools)).DropTarget(new Point(10, list.ActualHeight + 20)).Index);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void Recorder_EscCancels_BackspaceTurnsOff_AndAConflictIsRefused()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _, _, registry) = Create();
            try
            {
                var settings = (ShortcutSettingsViewModel)((FrameworkElement)view.FindPageElement("ShortcutsSection")).DataContext;
                var guideRow = settings.Items.Single(item => item.Id == ShortcutIds.ShortcutGuide);
                var recorder = Recorder(view, guideRow);
                Assert.Equal("F1", guideRow.GestureText);

                Invoke(recorder);
                Assert.True(guideRow.IsRecording);
                Assert.True(ApplicationShortcutRouter.IsRecording);
                Press(recorder, Key.Escape);
                Assert.False(guideRow.IsRecording);
                Assert.False(ApplicationShortcutRouter.IsRecording);
                Assert.Equal("F1", registry.DisplayText(ShortcutIds.ShortcutGuide));

                Invoke(recorder);
                Press(recorder, Key.F6);                                      // a function key alone is allowed
                Assert.Equal("F6", registry.DisplayText(ShortcutIds.ShortcutGuide));
                Assert.True(guideRow.IsCustomized);

                Invoke(recorder);
                Press(recorder, Key.F3);                                      // Notes' Find next: taken
                Assert.True(settings.IsStatusError);
                Assert.Contains("already used", settings.StatusMessage);
                Assert.Equal("F6", registry.DisplayText(ShortcutIds.ShortcutGuide));

                Invoke(recorder);
                Press(recorder, Key.Back);
                Assert.True(registry.IsDisabled(ShortcutIds.ShortcutGuide));
                Assert.Equal(string.Empty, guideRow.GestureText);

                Invoke(Buttons(view, "Restore the default keys of all shortcuts").Single());
                Assert.Equal("F1", registry.DisplayText(ShortcutIds.ShortcutGuide));
            }
            finally
            {
                ApplicationShortcutRouter.IsRecording = false;
                window.Close();
            }
        });

    [Fact]
    public void Recorder_LosingFocus_CancelsRecording()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _, _, _) = Create();
            try
            {
                var settings = (ShortcutSettingsViewModel)((FrameworkElement)view.FindPageElement("ShortcutsSection")).DataContext;
                var row = settings.Items.First();
                var recorder = Recorder(view, row);
                recorder.Focus();
                Invoke(recorder);
                Assert.True(row.IsRecording);

                Keyboard.ClearFocus();
                Drain();

                Assert.False(row.IsRecording);
                Assert.False(ApplicationShortcutRouter.IsRecording);
            }
            finally
            {
                ApplicationShortcutRouter.IsRecording = false;
                window.Close();
            }
        });

    [Fact]
    public void ShortcutsSection_ListsOnlyChangeableShortcuts_WithTheirScope()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, _, _, _) = Create();
            try
            {
                var settings = (ShortcutSettingsViewModel)((FrameworkElement)view.FindPageElement("ShortcutsSection")).DataContext;
                Assert.All(settings.Items, item => Assert.True(item.Definition.IsCustomizable));
                Assert.Contains(settings.Items, item => item.Id == ShortcutIds.ToggleVisibility && item.ScopeText == "Anywhere in Windows");
                Assert.Contains(settings.Items, item => item.Id == ShortcutIds.NextTool && item.ScopeText == "In FloatingTools");
                Assert.DoesNotContain(settings.Items, item => item.Id == ShortcutIds.Undo);
            }
            finally { window.Close(); }
        });

    private static (ApplicationSettingsView View, Window Window, FloatingToolbarViewModel Toolbar, ApplicationHistory History, ShortcutRegistry Registry) Create()
    {
        var appSettings = new AppSettings();
        var toolbar = new FloatingToolbarViewModel(ToolId.Translation);
        var history = new ApplicationHistory();
        var service = new ToolOrderService(toolbar, appSettings, () => { }) { History = history };
        var registry = new ShortcutRegistry();
        var settings = new SettingsViewModel(appSettings, new NoOpStore(), _ => { })
        {
            ToolOrder = new ToolOrderSettingsViewModel(service),
            Shortcuts = new ShortcutSettingsViewModel(registry)
        };
        var view = new ApplicationSettingsView { DataContext = settings };
        var window = new Window { Content = view, Width = 360, Height = 1400, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        Drain();
        return (view, window, toolbar, history, registry);
    }

    private static List<string> RowNames(ApplicationSettingsView view)
    {
        view.UpdateLayout();
        var list = (ItemsControl)view.FindPageElement("ToolOrderList");
        return list.Items.OfType<ToolOrderItem>().Select(item => item.Name).ToList();
    }

    private static Button Recorder(ApplicationSettingsView view, ShortcutSettingItem item) =>
        Descendants(view).OfType<Button>().Single(button => button.Name == "ShortcutRecorderButton" && ReferenceEquals(button.DataContext, item));

    private static IEnumerable<Button> Buttons(DependencyObject root, string name) =>
        Descendants(root).OfType<Button>().Where(button => AutomationProperties.GetName(button) == name && button.IsVisible);

    private static void Press(UIElement element, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element), Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        element.RaiseEvent(args);
        Drain();
    }

    private static void Invoke(Button button)
    {
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
        Drain();
    }

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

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
