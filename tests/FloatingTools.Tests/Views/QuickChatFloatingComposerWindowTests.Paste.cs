using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Ctrl+V with only an image on the clipboard, through WPF's own input path; the window is told that
/// Ctrl is held and what the clipboard holds, so no real key or clipboard is touched.
/// </summary>
public sealed partial class QuickChatFloatingComposerWindowTests
{
    private static void PressCtrlV(QuickChatFloatingComposerWindow window)
    {
        window.ModifierKeysProvider = () => ModifierKeys.Control;
        try
        {
            var press = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.V)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            InputManager.Current.ProcessInput(press);
            Assert.True(press.Handled, "the window did not take Ctrl+V");
        }
        finally
        {
            window.ModifierKeysProvider = () => Keyboard.Modifiers;
        }
    }

    private static void TypeText(TextBox box, string text) =>
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, text));

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", true)]
    public void CtrlV_OfAnImage_InTheControllersComposer_IsRefused_AndTheEditorStaysUsable(string theme, bool hebrew)
        => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) NotesTextSource.Instance.Language = ApplicationDisplayLanguage.Hebrew;
        var controller = new ControllerToolViewModel(DisconnectedAiMenuAssistant.Instance, () => true)
        {
            DraftText = hebrew ? "עגון שמאלה" : "dock left",
        };
        controller.DetachComposerCommand.Execute(null);
        var composer = controller.DetachedComposer!;
        var window = OffScreen(composer);
        window.ClipboardHasImage = () => true;
        window.ClipboardHasText = () => false;
        try
        {
            window.Show();
            Drain();
            var editor = Find<TextBox>(window, "DraftTextBox");
            editor.Focus();
            Keyboard.Focus(editor);
            Drain();
            Assert.Same(editor, Keyboard.FocusedElement);
            var length = editor.Text.Length;
            editor.Select(1, 3);
            var selected = editor.SelectedText;
            var (height, viewport, compact) = (editor.ActualHeight, editor.ViewportHeight, window.ActualHeight);
            Render(window, $"paste-{(hebrew ? "he" : "en")}-before");

            PressCtrlV(window);
            Drain();
            Drain();

            Render(window, $"paste-{(hebrew ? "he" : "en")}-after");
            var error = Find<TextBlock>(window, "ErrorText");
            Assert.True(error.IsVisible);
            Assert.Equal(NotesTextSource.Instance.Text.ControllerNoImagesPaste, error.Text);
            Assert.Equal(0, composer.ActiveDraft!.AttachmentCount);
            Assert.Equal(hebrew ? "עגון שמאלה" : "dock left", editor.Text);
            Assert.Equal(1, editor.SelectionStart);
            Assert.Equal(selected, editor.SelectedText);
            Assert.Same(editor, Keyboard.FocusedElement);
            Assert.True(editor.ActualHeight >= height - 0.5, $"editor {editor.ActualHeight} was {height}");
            Assert.True(editor.ViewportHeight >= viewport - 0.5, $"viewport {editor.ViewportHeight} was {viewport}");
            AssertInside(window, error);
            AssertInside(window, editor);

            // Typing goes on where the selection was.
            editor.Select(length, 0);
            TypeText(editor, "!");
            Drain();
            Assert.EndsWith("!", composer.ActiveDraft.Text);
            Assert.Equal(length + 1, editor.CaretIndex);

            // With the message gone the window gives the room back.
            composer.ErrorMessage = null;
            Drain();
            Drain();
            Near(compact, window.ActualHeight);
        }
        finally
        {
            window.CloseForReal();
            NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English;
        }
    });
}
