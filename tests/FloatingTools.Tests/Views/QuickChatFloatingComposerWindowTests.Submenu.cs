using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>The open "Send to…" submenu with many chats, and removing a draft's images in the window.</summary>
public sealed partial class QuickChatFloatingComposerWindowTests
{
    private static void Press(Key key)
    {
        var focused = (Visual)Keyboard.FocusedElement;
        InputManager.Current.ProcessInput(new KeyEventArgs(
            Keyboard.PrimaryDevice, PresentationSource.FromVisual(focused)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Drain();
    }

    private static void WheelOver(UIElement over, int delta)
    {
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        over.RaiseEvent(preview);
        if (!preview.Handled)
            over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        Drain();
    }

    /// <summary>The popup's own root: it carries the right-to-left mirroring that its child is drawn through.</summary>
    private static FrameworkElement Whole(Visual inside) => (FrameworkElement)PresentationSource.FromVisual(inside)!.RootVisual;

    private static bool IsInView(FrameworkElement item, ScrollViewer scroller)
    {
        var top = item.TranslatePoint(new Point(0, 0), scroller).Y;
        return top >= -0.5 && top + item.ActualHeight <= scroller.ActualHeight + 0.5;
    }

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", true)]
    public void SendTo_TheOpenSubmenuWithManyChats_ScrollsByWheel_AndTheKeyboardReachesTheLast(string theme, bool hebrew)
        => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) NotesTextSource.Instance.Language = ApplicationDisplayLanguage.Hebrew;
        var tag = hebrew ? "he" : "en";
        var (viewModel, session) = Create();
        var controller = new ControllerToolViewModel(DisconnectedAiMenuAssistant.Instance, () => true);
        var destinations = new ComposerDestinations(viewModel, controller);
        viewModel.Destinations = destinations;
        controller.Destinations = destinations;
        for (var index = 1; index <= 14; index++)
        {
            Wait(viewModel.NewChatAsync());
            viewModel.DraftText = hebrew ? $"שיחה מספר {index}" : $"Chat number {index}";
            Wait(viewModel.SendCommand.ExecuteAsync(null));
        }

        var composer = Detach(viewModel, hebrew ? "טיוטה" : "a draft");    // from chat 14
        var origin = composer.AnchorConversationId;
        Wait(viewModel.SwitchConversationCommand.ExecuteAsync(viewModel.Conversations.First(item => item.Id != origin)));
        var window = OffScreen(composer);
        ContextMenu? menu = null;
        try
        {
            window.Show();
            Drain();
            menu = (ContextMenu)window.Resources["FloatingComposerMenu"];
            Wait(window.FillSendToAsync(menu));
            App.SharedUi.Controls.AnchoredMenu.Open(menu, Find<Button>(window, "MenuButton"));
            Drain();
            var sendTo = menu.Items.OfType<MenuItem>().First(item => Equals(item.Tag, "SendTo"));
            var choices = sendTo.Items.OfType<MenuItem>().ToList();
            Assert.Equal(14, choices.Count);        // Controller and the 13 other chats
            Assert.DoesNotContain(choices, item => ((ComposerDestination)item.CommandParameter).ConversationId == origin);

            // Down to "Send to…", then into the submenu (towards the left in Hebrew).
            menu.Focus();
            Drain();
            Press(Key.Down);
            Assert.Same(sendTo, Keyboard.FocusedElement);
            Press(hebrew ? Key.Left : Key.Right);
            var popup = (Popup)sendTo.Template.FindName("PART_Popup", sendTo);
            Assert.True(popup.IsOpen);
            var root = (FrameworkElement)popup.Child;
            var scroller = Descendants<ScrollViewer>(root).First();
            Assert.True(scroller.ActualHeight <= 320.5, $"{scroller.ActualHeight}");
            Assert.True(scroller.ScrollableHeight > 0, "the list does not scroll");
            Assert.Same(choices[0], Keyboard.FocusedElement);
            Assert.False(IsInView(choices[^1], scroller));
            if (Environment.GetEnvironmentVariable("FT_RENDER_DIR") is { Length: > 0 } folder)
                SaveVisual(Whole(root), root.ActualWidth, root.ActualHeight, Path.Combine(folder, $"submenu-{tag}-top.png"));

            // The wheel, over an item of the list.
            WheelOver(choices[1], -120);
            Assert.True(scroller.VerticalOffset > 0, "the wheel did not scroll");
            for (var notch = 0; notch < 20; notch++) WheelOver(choices[7], -120);
            Assert.Equal(scroller.ScrollableHeight, scroller.VerticalOffset, 1);
            Assert.True(IsInView(choices[^1], scroller));
            for (var notch = 0; notch < 20; notch++) WheelOver(choices[7], 120);
            Assert.Equal(0, scroller.VerticalOffset, 1);

            // The arrows, one item at a time to the end, and the focused item stays in view.
            choices[0].Focus();
            for (var index = 1; index < choices.Count; index++)
            {
                Press(Key.Down);
                Assert.Same(choices[index], Keyboard.FocusedElement);
                Assert.True(IsInView(choices[index], scroller), $"item {index} is out of view");
            }

            if (Environment.GetEnvironmentVariable("FT_RENDER_DIR") is { Length: > 0 } rendered)
                SaveVisual(Whole(root), root.ActualWidth, root.ActualHeight, Path.Combine(rendered, $"submenu-{tag}-bottom.png"));
            Press(Key.Down);                         // wraps to the first
            Press(Key.Up);                           // and back to the last
            Assert.Same(choices[^1], Keyboard.FocusedElement);
            Assert.True(IsInView(choices[^1], scroller));

            Press(Key.Enter);
            Assert.Equal((ComposerDestination)choices[^1].CommandParameter, composer.PendingDestination);
            Assert.False(menu.IsOpen);
        }
        finally
        {
            if (menu is not null) menu.IsOpen = false;
            window.CloseForReal();
            NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English;
        }
    });

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", true)]
    public void TheXBesideTheImageCount_RemovesOne_OffersEachAndAll_AndTheQuestionOffersRemoveImages(string theme, bool hebrew)
        => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) NotesTextSource.Instance.Language = ApplicationDisplayLanguage.Hebrew;
        var tag = hebrew ? "he" : "en";
        var (viewModel, _) = Create();
        var controller = new ControllerToolViewModel(DisconnectedAiMenuAssistant.Instance, () => true);
        var destinations = new ComposerDestinations(viewModel, controller);
        viewModel.Destinations = destinations;
        controller.Destinations = destinations;
        var composer = Detach(viewModel, hebrew ? "עם תמונה" : "with a picture");
        var window = OffScreen(composer, new Rect(-10_000, -10_000, QuickChatFloatingComposerWindow.ExpandedMinWidth, 1));
        try
        {
            window.Show();
            Drain();
            var x = Find<Button>(window, "RemoveImagesButton");
            Assert.False(x.IsVisible);
            Paste(composer);
            Drain();

            // One image: the X removes it at once.
            Assert.Equal(hebrew ? "הסרת התמונה" : "Remove image", System.Windows.Automation.AutomationProperties.GetName(x));
            var editor = Find<TextBox>(window, "DraftTextBox");
            editor.Focus();
            Drain();
            editor.Select(1, 2);
            x.Focus();
            Invoke(x);
            Drain();
            Drain();
            Assert.Equal(0, composer.ActiveDraft!.AttachmentCount);
            Assert.False(x.IsVisible);
            Assert.Same(editor, Keyboard.FocusedElement);
            Assert.Equal((1, 2), (editor.SelectionStart, editor.SelectionLength));

            // Five drafts, two of them with images: the narrowest row still holds everything.
            Add(composer, "two");
            Add(composer, "three");
            Add(composer, "four");
            Add(composer, "five");
            Paste(composer);
            composer.SelectDraftCommand.Execute(composer.Drafts[0]);
            Paste(composer);
            Paste(composer);
            Drain();
            foreach (var name in new[] { "AddDraftButton", "MenuButton", "AttachmentIndicator", "RemoveImagesButton", "SendAllButton", "SendButton" })
                AssertInside(window, Find<Button>(window, name));
            Rect Row(string name) => BoundsIn(Find<FrameworkElement>(window, name), (Visual)window.Content);
            Assert.False(Row("DraftTabs").IntersectsWith(Rect.Inflate(Row("MenuButton"), -1, -1)), "the row overlaps");
            Render(window, $"remove-{tag}-row");

            // Several images: a menu names each, then all.
            var menu = window.RemoveImagesMenu(composer.ActiveDraft!);
            var entries = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(
                hebrew ? ["הסרת תמונה 1", "הסרת תמונה 2", "הסרת כל התמונות"] : new[] { "Remove image 1", "Remove image 2", "Remove all images" },
                entries.Select(System.Windows.Automation.AutomationProperties.GetName));
            App.SharedUi.Controls.AnchoredMenu.Open(menu, x);
            Drain();
            if (Environment.GetEnvironmentVariable("FT_RENDER_DIR") is { Length: > 0 } folder)
                SaveVisual(menu, menu.ActualWidth, menu.ActualHeight, Path.Combine(folder, $"remove-{tag}-menu.png"));
            var second = composer.ActiveDraft!.Attachments[1];
            var first = composer.ActiveDraft.Attachments[0];
            entries[1].Command.Execute(entries[1].CommandParameter);
            menu.IsOpen = false;
            Drain();
            Assert.Equal([first], composer.ActiveDraft.Attachments);
            Assert.False(File.Exists(second.RuntimePath));
            Assert.Equal(1, composer.Drafts[4].AttachmentCount);

            // The question that cannot send because of the image offers to remove it.
            composer.ChooseDestinationCommand.Execute(new ComposerDestination(null, "Controller"));
            Drain();
            var remove = Find<Button>(window, "RemoveDestinationImagesButton");
            foreach (var element in new FrameworkElement[]
                     { remove, Find<Button>(window, "ConfirmDestinationButton"), Find<Button>(window, "CancelDestinationButton"), Find<TextBlock>(window, "DestinationProblem") })
                AssertInside(window, element);
            Assert.False(Find<Button>(window, "ConfirmDestinationButton").IsEnabled);
            Render(window, $"remove-{tag}-question");

            Invoke(remove);
            Drain();
            Drain();
            Assert.True(composer.IsConfirmingDestination);
            Assert.False(remove.IsVisible);
            Assert.True(Find<Button>(window, "ConfirmDestinationButton").IsEnabled);
            Assert.Same(Find<Button>(window, "CancelDestinationButton"), Keyboard.FocusedElement);
            Assert.Equal(hebrew ? "עם תמונה" : "with a picture", composer.ActiveDraft.Text);
            Render(window, $"remove-{tag}-question-after");
        }
        finally
        {
            window.CloseForReal();
            NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English;
        }
    });

    private static void Add(QuickChatDetachedComposerViewModel composer, string text)
    {
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = text;
    }
}
