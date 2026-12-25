using System.Windows;
using System.Windows.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>"Send to…" and the Controller's floating composer as windows, in both languages.</summary>
public sealed partial class QuickChatFloatingComposerWindowTests
{
    /// <summary>With FT_RENDER_DIR set, the windows are saved there to be looked at.</summary>
    private static void Render(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("FT_RENDER_DIR") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        window.UpdateLayout();
        SaveWindow(window, Path.Combine(folder, name + ".png"));
    }

    private static T Find<T>(FrameworkElement root, string name) where T : FrameworkElement => (T)root.FindName(name)!;

    private static void AssertInside(Window window, FrameworkElement element)
    {
        var bounds = BoundsIn(element, (System.Windows.Media.Visual)window.Content);
        var content = (FrameworkElement)window.Content;
        Assert.True(element.IsVisible, element.Name + " is not visible");
        Assert.True(bounds.Height > 0 && bounds.Bottom <= content.ActualHeight + 0.5 && bounds.Right <= content.ActualWidth + 0.5
            && bounds.Left >= -0.5 && bounds.Top >= -0.5, $"{element.Name} {bounds} is outside {content.ActualWidth}x{content.ActualHeight}");
    }

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", true)]
    public void SendTo_ShowsTheDestinationFirst_FitsTheCompactWindow_AndGivesTheRoomBack(string theme, bool hebrew)
        => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) NotesTextSource.Instance.Language = ApplicationDisplayLanguage.Hebrew;
        var tag = hebrew ? "he" : "en";
        var (viewModel, _) = Create();
        var controller = new ControllerToolViewModel(DisconnectedAiMenuAssistant.Instance, () => true);
        var destinations = new ComposerDestinations(viewModel, controller);
        viewModel.Destinations = destinations;
        controller.Destinations = destinations;
        viewModel.DraftText = "Alpha question";
        Wait(viewModel.SendCommand.ExecuteAsync(null));
        Wait(viewModel.NewChatAsync());
        var composer = Detach(viewModel, hebrew ? "עגון שמאלה" : "dock left");
        var window = OffScreen(composer, new Rect(-10_000, -10_000, QuickChatFloatingComposerWindow.ExpandedMinWidth, 1));
        try
        {
            window.Show();
            Drain();
            var compact = window.ActualHeight;

            var menu = (ContextMenu)window.Resources["FloatingComposerMenu"];
            Wait(window.FillSendToAsync(menu));
            var sendTo = menu.Items.OfType<MenuItem>().First(item => Equals(item.Tag, "SendTo"));
            Assert.Equal(hebrew ? "שליחה אל…" : "Send to…", sendTo.Header);
            var choices = sendTo.Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Controller", "Alpha question"], choices.Select(item => ((TextBlock)item.Header).Text));
            Assert.All(choices, item => Assert.Same(window.FindResource("FloatingToolsSharedMenuItemStyle"), item.Style));

            choices[0].Command.Execute(choices[0].CommandParameter);
            Drain();
            Assert.True(Find<Border>(window, "DestinationConfirmation").IsVisible);
            Assert.Contains("Controller", Find<TextBlock>(window, "DestinationQuestion").Text);
            AssertInside(window, Find<Button>(window, "ConfirmDestinationButton"));
            AssertInside(window, Find<Button>(window, "CancelDestinationButton"));
            Render(window, $"send-to-{tag}-question");

            composer.CancelDestinationCommand.Execute(null);
            Drain();
            Assert.False(Find<Border>(window, "DestinationConfirmation").IsVisible);
            Near(compact, window.ActualHeight);

            // The longest explanation: an image, to the Controller, at the narrowest width.
            Paste(composer);
            Drain();
            composer.ChooseDestinationCommand.Execute(new ComposerDestination(null, "Controller"));
            Drain();
            var problem = Find<TextBlock>(window, "DestinationProblem");
            Assert.False(string.IsNullOrEmpty(problem.Text));
            AssertInside(window, problem);
            AssertInside(window, Find<Button>(window, "CancelDestinationButton"));
            Assert.False(Find<Button>(window, "ConfirmDestinationButton").IsEnabled);
            Render(window, $"send-to-{tag}-cannot");

            Assert.True(window.HandleShortcut(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None));
            Drain();
            Assert.False(composer.IsConfirmingDestination);
            Assert.True(composer.IsExpanded);
        }
        finally
        {
            window.CloseForReal();
            NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English;
        }
    });

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", true)]
    public void TheControllersComposer_FloatsInTheSameWindow_AndItsPanelShowsTheWayBack(string theme, bool hebrew)
        => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) NotesTextSource.Instance.Language = ApplicationDisplayLanguage.Hebrew;
        var tag = hebrew ? "he" : "en";
        var controller = new ControllerToolViewModel(DisconnectedAiMenuAssistant.Instance, () => true)
        {
            UiLanguage = hebrew ? ApplicationDisplayLanguage.Hebrew : ApplicationDisplayLanguage.English,
            DraftText = hebrew ? "עגון שמאלה" : "dock left",
        };
        var panel = new ControllerToolView { DataContext = controller };
        var host = new Window { Width = 330, Height = 420, Left = -10_000, Top = -10_000, ShowActivated = false, ShowInTaskbar = false, Content = panel };
        using var presenter = new QuickChatFloatingComposerPresenter(controller)
        {
            KeepWindowOnScreen = false, ActivateWindow = false, InitialBounds = OffRect,
        };
        try
        {
            host.Show();
            Drain();
            var float_ = Find<Button>(panel, "DetachComposerButton");
            AssertInside(host, float_);
            Render(host, $"controller-{tag}-panel");

            float_.Command.Execute(null);
            Drain();

            var window = (QuickChatFloatingComposerWindow)presenter.Window!;
            Assert.Equal(hebrew ? "טיוטות Controller" : "Controller drafts", window.Title);
            Assert.Equal(hebrew ? "חזרה ל-Controller" : "Return to Controller",
                System.Windows.Automation.AutomationProperties.GetName(Find<Button>(window, "ReturnButton")));
            Assert.Equal(AssistantProtocol.MaximumTextLength, Find<TextBox>(window, "DraftTextBox").MaxLength);
            Assert.False(Find<Border>(panel, "ComposerContainer").IsVisible);
            Assert.True(Find<Border>(panel, "DetachedComposerNotice").IsVisible);
            AssertInside(host, Find<Button>(panel, "DetachedReturnButton"));
            Assert.True(Find<Button>(panel, "DetachedReturnButton").IsEnabled);
            Render(window, $"controller-{tag}-floating");
            Render(host, $"controller-{tag}-notice");

            Find<Button>(panel, "DetachedReturnButton").Command.Execute(null);
            Drain();
            Assert.Null(presenter.Window);
            Assert.True(Find<Border>(panel, "ComposerContainer").IsVisible);
            Assert.True(float_.IsEnabled);
            Assert.Equal(hebrew ? "עגון שמאלה" : "dock left", controller.DraftText);
        }
        finally
        {
            host.Close();
            NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English;
        }
    });
}
