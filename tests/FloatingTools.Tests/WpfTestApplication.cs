using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace FloatingTools.Tests;

/// <summary>
/// Runs resource-backed WPF integration tests on one long-lived STA. WPF permits
/// only one Application per AppDomain, so creating one Application per test makes
/// the full suite order-dependent and can accidentally start the production App.
/// </summary>
internal static class WpfTestApplication
{
    private static readonly Lazy<Dispatcher> AppDispatcher = new(CreateDispatcher);

    // Test collections run in parallel, but they all share this one dispatcher. Without a gate,
    // a test that pumps (Drain, a DispatcherFrame) runs other tests' whole actions inside its
    // own: their Keyboard.ClearFocus, theme swap or windows land in the middle of it (a focused
    // editor lost keyboard focus while hundreds of render tests ran). One action at a time.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan GateTimeout = TimeSpan.FromMinutes(5);

    public static void Run(Action action, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!Gate.Wait(GateTimeout))
            throw new TimeoutException("Another test kept the shared WPF test dispatcher busy.");
        DispatcherOperation operation;
        try
        {
            operation = Invoke(action);
        }
        catch
        {
            Gate.Release();
            throw;
        }

        // Released when the action has really finished, even after this caller timed out.
        operation.Task.ContinueWith(_ => Gate.Release(), TaskScheduler.Default);
        if (!operation.Task.Wait(timeout ?? TimeSpan.FromSeconds(20)))
        {
            throw new TimeoutException("The shared WPF test dispatcher did not complete in time.");
        }

        operation.Task.GetAwaiter().GetResult();
    }

    private static DispatcherOperation Invoke(Action action) =>
        AppDispatcher.Value.InvokeAsync(() =>
        {
            // Keyboard focus is dispatcher-wide and can outlive an individual
            // test window. Keep each resource-backed WPF invocation isolated.
            Keyboard.ClearFocus();
            // The Notes words follow one process-wide app language: a test that switched it to Hebrew
            // must not leave the next test's menus and labels in Hebrew.
            FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.English;
            try { action(); }
            finally
            {
                FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.English;
                Keyboard.ClearFocus();
                CloseLeftOverPopups();
            }
        });

    // A test that closes its window while a dropdown (or any popup) is still open leaves the
    // popup's own window behind, open and on screen (WPF moves it onto a monitor), for the rest
    // of the run. Close what a test left open.
    private static void CloseLeftOverPopups()
    {
        foreach (var source in System.Windows.Interop.HwndSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().ToList())
        {
            // Only this dispatcher's own popups: other tests run windows on threads of their own.
            if (!source.CheckAccess() || source.IsDisposed || source.RootVisual is not { } root
                || !string.Equals(root.GetType().Name, "PopupRoot", StringComparison.Ordinal)) continue;
            var popup = Owner(root);
            if (popup is null) continue;
            if (popup.TemplatedParent is System.Windows.Controls.ComboBox combo) combo.SetCurrentValue(System.Windows.Controls.ComboBox.IsDropDownOpenProperty, false);
            if (popup.IsOpen) popup.SetCurrentValue(System.Windows.Controls.Primitives.Popup.IsOpenProperty, false);
        }

        static System.Windows.Controls.Primitives.Popup? Owner(System.Windows.Media.Visual root)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement { Parent: System.Windows.Controls.Primitives.Popup popup }) return popup;
                if (child is System.Windows.Media.Visual visual && Owner(visual) is { } found) return found;
            }

            return null;
        }
    }

    public static void RunInTheme(string theme, Action action)
    {
        if (theme is not ("Dark" or "Light"))
            throw new ArgumentOutOfRangeException(nameof(theme));
        Run(() =>
        {
            var dictionary = new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/FloatingTools.App;component/SharedUi/Tokens/Colors.{theme}.xaml",
                    UriKind.Absolute)
            };
            var merged = Application.Current.Resources.MergedDictionaries;
            merged.Add(dictionary);
            try { action(); }
            finally { merged.Remove(dictionary); }
        });
    }

    private static Dispatcher CreateDispatcher()
    {
        Dispatcher? dispatcher = null;
        Exception? failure = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                var application = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };
                LoadResources(application);
                // No test ever opens the user's browser: inline links open into a recorder.
                FloatingTools.App.Notes.Formatting.NoteLinks.Launcher = TestLinkLauncher.Instance;
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
                GC.KeepAlive(application);
            }
            catch (Exception exception)
            {
                failure = exception;
                ready.Set();
            }
        })
        {
            IsBackground = true,
            Name = "FloatingTools WPF test dispatcher"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
        return dispatcher ?? throw new InvalidOperationException(
            "The shared WPF test dispatcher did not initialize.");
    }

    private static void LoadResources(Application application)
    {
        foreach (var source in new[]
        {
            "SharedUi/Tokens/Colors.Dark.xaml",
            "SharedUi/Tokens/Typography.xaml",
            "SharedUi/Tokens/Spacing.xaml",
            "SharedUi/Tokens/Radii.xaml",
            "SharedUi/Styles/Buttons.xaml",
            "SharedUi/Styles/ContextMenus.xaml",
            "SharedUi/Styles/ScrollBars.xaml",
            "SharedUi/Styles/SettingsPageShell.xaml",
            "SharedUi/Styles/SettingsComboBoxes.xaml",
            "SharedUi/Styles/Settings.xaml",
            "SharedUi/Styles/TextBoxes.xaml",
            "SharedUi/Styles/Inputs.xaml",
            "SharedUi/Styles/NotesPaper.xaml",
            "SharedUi/Styles/ToolHeader.xaml",
            "SharedUi/Styles/TopDockContent.xaml",
            "SharedUi/Styles/Tooltips.xaml",
            "Resources/SharedWindowStyles.xaml"
        })
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/FloatingTools.App;component/{source}",
                    UriKind.Absolute)
            });
        }
    }
}
