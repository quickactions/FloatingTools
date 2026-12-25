using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>The paperclip, its count and the remove X as one control; and the text drawn unfiltered.</summary>
public sealed partial class QuickChatFloatingComposerWindowTests
{
    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", true)]
    public void TheRemoveX_ShowsOnlyWhileItsGroupIsPointedAtOrFocused_AndNothingMoves(string theme, bool hebrew)
        => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) NotesTextSource.Instance.Language = ApplicationDisplayLanguage.Hebrew;
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "one");
        var window = OffScreen(composer, new Rect(-10_000, -10_000, QuickChatFloatingComposerWindow.ExpandedMinWidth, 1));
        DependencyObject? pointed = null;
        void PointAt(DependencyObject? element)
        {
            Hover(pointed, element);
            pointed = element;
            Drain();
        }

        try
        {
            window.Show();
            Drain();
            foreach (var text in new[] { "two", "three", "four", "five" }) Add(composer, text);
            composer.SelectDraftCommand.Execute(composer.Drafts[0]);
            Paste(composer);
            Drain();

            var group = Find<Border>(window, "AttachmentGroup");
            var clip = Find<Button>(window, "AttachmentIndicator");
            var x = Find<Button>(window, "RemoveImagesButton");
            var editor = Find<TextBox>(window, "DraftTextBox");
            var sendAll = Find<Button>(window, "SendAllButton");
            editor.Focus();
            Drain();

            string[] row = ["DraftTabs", "AddDraftButton", "MenuButton", "AttachmentGroup", "AttachmentIndicator", "RemoveImagesButton", "SendAllButton", "SendButton"];
            Rect[] Places() => row.Select(name => BoundsIn(Find<FrameworkElement>(window, name), (Visual)window.Content)).ToArray();
            var rest = Places();
            foreach (var name in row.Skip(1)) AssertInside(window, Find<FrameworkElement>(window, name));
            var clipBounds = BoundsIn(clip, (Visual)window.Content);
            var xBounds = BoundsIn(x, (Visual)window.Content);
            var overlap = Rect.Intersect(clipBounds, xBounds);
            Assert.True(overlap.IsEmpty || overlap.Width < 0.5, $"the two targets overlap: {clipBounds} {xBounds}");
            Assert.Equal(hebrew ? "הסרת התמונה" : "Remove image", System.Windows.Automation.AutomationProperties.GetName(x));

            // At rest: the room is there, the X is not shown, the group has no surface.
            Assert.True(x.IsVisible);
            Assert.Equal(0, x.Opacity);
            Assert.Equal(Colors.Transparent, ((SolidColorBrush)group.Background).Color);

            // From the paperclip, over the group, to the X: shown all the way.
            foreach (var element in new DependencyObject[] { clip, group, x })
            {
                PointAt(element);
                Assert.True(group.IsMouseOver);
                Assert.Equal(1, x.Opacity);
                Assert.Same(window.FindResource("FloatingToolsBrushSurfaceControl"), group.Background);
                Assert.Equal(rest, Places());
            }

            PointAt(editor);
            Assert.Equal(0, x.Opacity);
            Assert.Equal(Colors.Transparent, ((SolidColorBrush)group.Background).Color);

            // The keyboard: the paperclip reveals it, Tab reaches it, Tab leaves it behind, Shift+Tab finds it.
            clip.Focus();
            Drain();
            Assert.Equal(1, x.Opacity);
            clip.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Drain();
            Assert.Same(x, Keyboard.FocusedElement);
            Assert.Equal(1, x.Opacity);
            Assert.Equal(rest, Places());
            x.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Drain();
            Assert.Same(sendAll, Keyboard.FocusedElement);
            Assert.Equal(0, x.Opacity);
            sendAll.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
            Drain();
            Assert.Same(x, Keyboard.FocusedElement);
            Assert.Equal(1, x.Opacity);

            // Several images: the X opens the menu, and the group stays revealed under it.
            editor.Focus();
            Drain();
            Paste(composer);
            Drain();
            editor.Select(1, 1);
            PointAt(x);
            Invoke(x);
            Drain();
            PointAt(null);
            Assert.True(InteractionState.GetIsMenuOpen(group));
            Assert.Equal(1, x.Opacity);
            Assert.Equal(2, composer.ActiveDraft!.AttachmentCount);
            var menu = OpenMenu(group);
            Assert.Equal(3, menu.Items.Count);                  // each image, then all
            menu.IsOpen = false;
            Wait(Task.Delay(400));                             // the popup reports itself closed after its fade
            Drain();
            Assert.False(InteractionState.GetIsMenuOpen(group));
            editor.Focus();
            Drain();
            Assert.Equal(0, x.Opacity);
            Assert.Equal("one", composer.ActiveDraft.Text);
            Assert.Equal((1, 1), (editor.SelectionStart, editor.SelectionLength));
            Assert.Equal(["one", "two", "three", "four", "five"], composer.Drafts.Select(draft => draft.Text));

            composer.SelectDraftCommand.Execute(composer.Drafts[1]);
            Drain();
            Assert.False(group.IsVisible);
        }
        finally
        {
            PointAt(null);
            window.CloseForReal();
            NotesTextSource.Instance.Language = ApplicationDisplayLanguage.English;
        }
    });

    [Fact]
    public void NoEffectWrapsTheText_SoItIsNotRedrawnThroughAnOffScreenBitmap() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "sharp");
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            foreach (var name in new[] { "DraftTextBox", "HeaderText", "SendButton" })
                for (DependencyObject? element = Find<FrameworkElement>(window, name); element is not null; element = VisualTreeHelper.GetParent(element))
                    Assert.Null((element as UIElement)?.Effect);
            // The shadow is still cast, by the surface behind.
            Assert.NotNull(Find<Border>(window, "Shadow").Effect);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    /// <summary>The menu now open over an element.</summary>
    private static ContextMenu OpenMenu(UIElement target) => PresentationSource.CurrentSources.OfType<PresentationSource>()
        .SelectMany(source => source.RootVisual is { } root ? Descendants<ContextMenu>(root) : [])
        .Single(menu => menu.IsOpen && ReferenceEquals(menu.PlacementTarget, target));

    /// <summary>Marks an element as under the pointer, as WPF does on a mouse move; the real cursor is left alone.</summary>
    private static void Hover(DependencyObject? from, DependencyObject? to)
    {
        var property = typeof(UIElement).GetField("MouseOverProperty", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var method = property.GetType().BaseType!
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(candidate => candidate.Name == "OnOriginValueChanged" && candidate.GetParameters().Length == 3);
        method.Invoke(property, [from, to, null]);
    }
}
