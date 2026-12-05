using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    /// <summary>
    /// The Controller is a tool like the others: its view is created the first time it is shown,
    /// showing it only asks whether AI Menu is there (a panel without the app's client is a
    /// disconnected one, so the recovery path appears), and switching away and back keeps the same
    /// view and the draft.
    /// </summary>
    [Fact]
    public void Controller_IsCreatedOnFirstShow_ShowsRecovery_AndKeepsItsDraftAcrossSwitches()
        => WpfTestApplication.Run(() =>
        {
            var viewModel = new FloatingToolbarViewModel(ToolId.Translation);
            viewModel.SelectToolCommand.Execute(ToolId.Translation);
            using var fixture = PanelFixture.Create(viewModel);
            DrainDispatcher();
            Assert.Null(fixture.HostContent(ToolId.Controller)); // lazy: nothing built before it is opened

            viewModel.SelectToolCommand.Execute(ToolId.Controller);
            fixture.Window.UpdateLayout();
            DrainDispatcher();

            Assert.Equal(Visibility.Visible, fixture.VisibilityOf(ToolId.Controller));
            Assert.Equal(Visibility.Collapsed, fixture.VisibilityOf(ToolId.Translation));
            var view = Assert.IsType<ControllerToolView>(fixture.HostContent(ToolId.Controller));
            var controller = Assert.IsType<ControllerToolViewModel>(view.DataContext);
            Assert.Equal(ControllerAvailability.ControlOff, controller.Availability);
            var banner = (FrameworkElement)view.FindName("RecoveryBanner");
            Assert.Equal(Visibility.Visible, banner.Visibility);
            Assert.Equal("Controller", viewModel.ActivePanelTitle);
            // The header has no menu: it shows no menu-state text and is not a focus target.
            var header = Descendants(view).OfType<FloatingTools.App.SharedUi.Controls.ToolHeaderControl>().Single();
            Assert.False(header.Focusable);
            Assert.DoesNotContain(Descendants(header).OfType<TextBlock>(), block => block.Text is "False" or "True");

            // A used button (Retry waits, Send becomes Stop) hands focus back to the composer, never to the frame.
            var composer = (TextBox)view.FindName("ComposerTextBox");
            var retry = (Button)view.FindName("RetryButton");
            retry.Focus();
            retry.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            DrainDispatcher();
            Assert.Same(composer, System.Windows.Input.FocusManager.GetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(composer)));

            controller.DraftText = "dock left";
            viewModel.SelectToolCommand.Execute(ToolId.Notes);
            DrainDispatcher();
            viewModel.ReturnToPreviousToolCommand.Execute(null);
            DrainDispatcher();

            Assert.Equal(ToolId.Controller, viewModel.ActiveTool);
            Assert.Same(view, fixture.HostContent(ToolId.Controller));
            Assert.Equal("dock left", ((TextBox)view.FindName("ComposerTextBox")).Text);
        }, TimeSpan.FromMinutes(1));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
