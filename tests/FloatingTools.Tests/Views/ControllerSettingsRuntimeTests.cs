using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Settings → AI Menu control in a real, laid-out settings page, in both themes and both flow
/// directions: the shared compact select (not the default WPF look), theme brushes, the status
/// line following the endpoint, and access off by default.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class ControllerSettingsRuntimeTests
{
    [Theory]
    [InlineData("Light", FlowDirection.LeftToRight)]
    [InlineData("Dark", FlowDirection.LeftToRight)]
    [InlineData("Light", FlowDirection.RightToLeft)]
    [InlineData("Dark", FlowDirection.RightToLeft)]
    public void Section_UsesTheSharedFormAndThemeBrushes(string theme, FlowDirection flow)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (view, window, controller, host) = Create(flow);
            try
            {
                var section = (StackPanel)view.FindName("ControllerSection");
                Assert.Equal(Visibility.Visible, section.Visibility);
                var combo = (ComboBox)view.FindName("ControllerAccessComboBox");
                Assert.Same(view.FindResource("CompactFormComboBoxStyle"), combo.Style);
                Assert.InRange(combo.ActualWidth, Math.Min(300, section.ActualWidth) - 1, Math.Min(300, section.ActualWidth) + 1);
                Assert.Equal(flow, combo.FlowDirection);
                var bounds = combo.TransformToAncestor(section).TransformBounds(new Rect(combo.RenderSize));
                Assert.InRange(bounds.Left, -1, 1); // the leading edge; the section mirrors in RTL
                Assert.Equal("Off", ((ControllerAccessChoice)combo.SelectedItem).DisplayName);

                var status = (TextBlock)view.FindName("ControllerStatusText");
                Assert.StartsWith("Off.", status.Text);
                var muted = (SolidColorBrush)view.FindResource("FloatingToolsBrushForegroundMuted");
                Assert.Equal(muted.Color, ((SolidColorBrush)status.Foreground).Color);
                Assert.True(status.ActualHeight > 0);
                Assert.True(status.ActualWidth <= section.ActualWidth + 1);

                // Permissions: one row per category; a shared compact select where the owner can choose,
                // theme text everywhere (never the default black).
                var list = (ItemsControl)view.FindName("ControllerPermissionsList");
                Assert.Equal(ControllerPermissions.Categories.Count, list.Items.Count);
                var selects = Descendants(list).OfType<ComboBox>().Where(box => box.IsVisible).ToArray();
                Assert.Equal(6, selects.Length); // content disclosure and destructive are not offered
                Assert.All(selects, box => Assert.Same(view.FindResource("CompactFormComboBoxStyle"), box.Style.BasedOn));
                var primary = (SolidColorBrush)view.FindResource("FloatingToolsBrushForegroundPrimary");
                Assert.All(Descendants(list).OfType<TextBlock>().Where(block => block.IsVisible && block.TemplatedParent is null && block.FontSize == 12),
                    block => Assert.Equal(primary.Color, ((SolidColorBrush)block.Foreground).Color));
                Assert.All(selects, box => Assert.True(box.TransformToAncestor(section).TransformBounds(new Rect(box.RenderSize)).Right <= section.ActualWidth + 1));
            }
            finally
            {
                window.Close();
                _ = host.ApplyAsync(false);
                Wait(() => host.State == ControllerEndpointState.Off);
            }
        });

    [Fact]
    public void ChoosingOn_SavesAndStartsTheEndpoint_AndTheStatusFollows()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, controller, host) = Create(FlowDirection.LeftToRight);
            try
            {
                var combo = (ComboBox)view.FindName("ControllerAccessComboBox");
                combo.SelectedIndex = 1;
                Drain();
                Wait(() => host.State == ControllerEndpointState.Listening);

                Assert.True(controller.IsEnabled);
                Assert.Equal("On. Waiting for AI Menu.", ((TextBlock)view.FindName("ControllerStatusText")).Text);

                combo.SelectedIndex = 0;
                Drain();
                Wait(() => host.State == ControllerEndpointState.Off);
                Assert.StartsWith("Off.", ((TextBlock)view.FindName("ControllerStatusText")).Text);
            }
            finally
            {
                window.Close();
                _ = host.ApplyAsync(false);
                Wait(() => host.State == ControllerEndpointState.Off);
            }
        });

    [Fact]
    public void WithoutAController_TheSectionIsHidden()
        => WpfTestApplication.Run(() =>
        {
            var view = new ApplicationSettingsView { DataContext = new SettingsViewModel(new AppSettings(), new NoOpStore(), _ => { }) };
            var window = new Window { Content = view, Width = 360, Height = 900, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, ((StackPanel)view.FindName("ControllerSection")).Visibility);
            }
            finally { window.Close(); }
        });

    private static (ApplicationSettingsView View, Window Window, ControllerSettingsViewModel Controller, ControllerHost Host) Create(FlowDirection flow)
    {
        var settings = new AppSettings();
        var name = "FloatingTools.Controller-Ui" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var host = new ControllerHost(() => new ControllerPipeServer(name, request =>
            Task.FromResult(ControllerRequestParser.Error(request.RequestId, ControllerStatus.Succeeded, null!, null!))));
        var controller = new ControllerSettingsViewModel(settings, new NoOpStore(), host)
        {
            Permissions = new ControllerPermissions(settings.Controller, () => { }),
        };
        var view = new ApplicationSettingsView
        {
            FlowDirection = flow,
            DataContext = new SettingsViewModel(settings, new NoOpStore(), _ => { }) { Controller = controller }
        };
        var window = new Window { Content = view, Width = 360, Height = 1400, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        // Application Settings has an English shell (as CompactSettingsFormRuntimeTests notes); the
        // section itself must still lay out correctly when it is right to left.
        ((StackPanel)view.FindName("ControllerSection")).FlowDirection = flow;
        window.UpdateLayout();
        Drain();
        return (view, window, controller, host);
    }

    private static void Wait(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
            Drain();
        }

        Assert.True(condition());
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private sealed class NoOpStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }
}
