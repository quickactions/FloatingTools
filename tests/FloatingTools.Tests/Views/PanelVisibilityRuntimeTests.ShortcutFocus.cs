using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The "open" shortcuts, "return" with the guide up, and Escape then Escape again, on a real
/// toolbar, panel and window coordinator: where the panel ends up and who has the keyboard.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    private static ApplicationShortcutRouter Wire(ShortcutHarness harness, ShortcutRegistry? registry = null)
    {
        var history = new FloatingTools.App.Services.History.ApplicationHistory();
        var router = new ApplicationShortcutRouter(registry ?? new ShortcutRegistry(), harness.ViewModel)
        {
            ShowGuide = harness.Panel.ShowShortcutGuide,
            DismissGuide = harness.Panel.TryDismissShortcutGuide
        };
        harness.Panel.AttachNavigation(history, new FloatingTools.App.Services.History.UndoNoticeModel(history), router);
        harness.Toolbar.ShortcutRouter = router;
        return router;
    }

    private static TextBox ControllerComposer(ShortcutHarness harness) => harness.Panel.ExistingControllerView!.Composer;

    private static TextBox NamedInput(FrameworkElement? view, string name) => (TextBox)view!.FindName(name);

    private static FrameworkElement PanelSurface(ShortcutHarness harness) =>
        (FrameworkElement)harness.Panel.FindName("VisiblePanelHost");

    private static void AssertFocused(object expected)
    {
        DrainDispatcher();
        Assert.Same(expected, Keyboard.FocusedElement);
    }

    private static void Settle(ShortcutHarness harness, Action action)
    {
        action();
        DrainDispatcher();
        DrainDispatcher();
    }

    private static KeyEventArgs PressEscape(bool repeat = false)
    {
        var target = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
        if (!repeat)
        {
            var pressed = RaiseEscape(target);
            DrainDispatcher();
            return pressed;
        }

        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target),
            Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };
        typeof(KeyEventArgs).GetMethod("SetRepeat",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(args, [true]);
        target.RaiseEvent(args);
        DrainDispatcher();
        return args;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturnWithTheGuideUp_ClosesIt_AndTheControllerComposerHasTheKeyboardAgain(bool fromNowhere)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var router = Wire(harness);
            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Controller));
            var composer = ControllerComposer(harness);
            if (fromNowhere) Keyboard.ClearFocus();
            else composer.Focus();
            Settle(harness, harness.Panel.ShowShortcutGuide);
            AssertFocused(harness.Panel.ShortcutGuide!.SearchBox);

            Settle(harness, () => Assert.True(router.Execute(ShortcutIds.ReturnToPreviousTool)));

            Assert.False(harness.Panel.IsShortcutGuideOpen);
            Assert.Equal(ToolId.Controller, harness.ViewModel.ActiveTool);
            Assert.Equal(ToolId.Translation, harness.ViewModel.PreviouslyActiveTool);
            AssertFocused(composer);

            // With the guide gone, the same keys return between tools again.
            Settle(harness, () => router.Execute(ShortcutIds.ReturnToPreviousTool));
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
        });

    [Fact]
    public void OpenController_FindsItByIdentity_FromAClosedPanel_AndWhenItIsAlreadyOpen()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            harness.ViewModel.SetToolOrder([ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar, ToolId.Controller]);
            harness.ClosePanel();

            Settle(harness, () => harness.Coordinator.OpenTool(ToolId.Controller));

            Assert.True(harness.Panel.IsVisible);
            Assert.Equal((PanelState.ActiveTool, ToolId.Controller), (harness.ViewModel.PanelState, harness.ViewModel.ActiveTool));
            var composer = ControllerComposer(harness);
            AssertFocused(composer);

            composer.Text = "half written";
            Keyboard.ClearFocus();
            Settle(harness, () => harness.Coordinator.OpenTool(ToolId.Controller));

            AssertFocused(composer);
            Assert.Equal("half written", composer.Text);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState); // never toggles closed
        });

    [Fact]
    public void OpenCurrentTool_FromSettingsAndFromClosed_FocusesItsInput()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            Settle(harness, () => harness.ViewModel.OpenApplicationSettingsCommand.Execute(null));

            Settle(harness, () => harness.Coordinator.OpenTool(null));

            Assert.Equal((PanelState.ActiveTool, ToolId.Translation), (harness.ViewModel.PanelState, harness.ViewModel.ActiveTool));
            var composer = NamedInput(harness.Panel.ExistingTranslationView, "ComposerTextBox");
            AssertFocused(composer);

            harness.ClosePanel();
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            Assert.True(harness.Panel.IsVisible);
            AssertFocused(composer);
        });

    [Fact]
    public void OpenCurrentTool_KeepsAPageWithoutAnInput_AndAnInputThatIsInUse()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null);
            Wire(harness);
            DrainDispatcher();

            Settle(harness, () => harness.Coordinator.OpenTool(null));
            AssertFocused(PanelSurface(harness)); // the month: nothing is expanded to find a box

            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation));
            var translation = (TranslationToolViewModel)harness.Panel.ExistingTranslationView!.DataContext;
            Settle(harness, () => translation.OpenSettingsCommand.Execute(null));
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            Assert.True(translation.IsSettingsPage);
            AssertFocused(PanelSurface(harness));

            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes));
            var notes = harness.Fixture.Notes;
            Settle(harness, () => notes.IsMenuOpen = true);
            Keyboard.ClearFocus();
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            var search = NamedInput(harness.Panel.ExistingNotesView, "NotesSearchTextBox");
            AssertFocused(search);
            search.Text = "half";
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            AssertFocused(search);
            Assert.Equal("half", search.Text);
        });

    [Fact]
    public void OpenController_WhileTheAppIsHidden_ShowsItAndFocusesTheComposer()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            harness.ToggleApplicationVisibility();
            Assert.False(harness.Panel.IsVisible);

            Settle(harness, () => harness.Coordinator.OpenTool(ToolId.Controller));
            Wait(() => harness.Panel.IsVisible && ReferenceEquals(Keyboard.FocusedElement, harness.Panel.ExistingControllerView?.Composer));

            Assert.False(harness.Coordinator.IsApplicationHidden);
            Assert.Equal(ToolId.Controller, harness.ViewModel.ActiveTool);
            AssertFocused(ControllerComposer(harness));
        });

    [Theory]
    [InlineData(PanelState.ActiveTool)]
    [InlineData(PanelState.ApplicationSettings)]
    public void EscapeInThePanel_ClosesIt_AndASecondPressOnTheToolbarReopensIt(PanelState page)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Controller, null);
            Wire(harness);
            if (page == PanelState.ApplicationSettings)
                Settle(harness, () => harness.ViewModel.OpenApplicationSettingsCommand.Execute(null));
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            if (page == PanelState.ApplicationSettings)
                Settle(harness, () => harness.ViewModel.OpenApplicationSettingsCommand.Execute(null));
            if (page == PanelState.ActiveTool) ControllerComposer(harness).Focus();
            else PanelSurface(harness).MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            DrainDispatcher();

            PressEscape();

            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.False(harness.Panel.IsVisible);
            Assert.True(harness.Toolbar.IsKeyboardFocusWithin, $"focus: {Keyboard.FocusedElement}");
            Assert.True(harness.Toolbar.IsEscapeReopenArmed);

            Assert.True(PressEscape(repeat: true).Handled); // a held key does nothing further
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.True(harness.Toolbar.IsEscapeReopenArmed);

            PressEscape();

            Assert.Equal(page, harness.ViewModel.PanelState);
            Assert.True(harness.Panel.IsVisible);
            Assert.False(harness.Toolbar.IsEscapeReopenArmed);

            // And once more: close, reopen, close, on successive distinct presses (a held key adds nothing).
            DrainDispatcher();
            PressEscape();
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.True(harness.Toolbar.IsEscapeReopenArmed);
            Assert.True(PressEscape(repeat: true).Handled);
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
        });

    [Fact]
    public void EscapeOnTheToolbar_ClosesAndReopens_UntilSomethingElseHappens()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            var button = (Button)harness.Toolbar.FindName("MainTileButton");
            void FocusToolbar()
            {
                harness.Toolbar.Activate();
                button.Focus();
                DrainDispatcher();
            }

            FocusToolbar();
            PressEscape();
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.True(harness.Toolbar.IsEscapeReopenArmed);
            PressEscape();
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);

            // Reopened another way, then closed without Escape: nothing to reopen.
            FocusToolbar();
            PressEscape();
            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation));
            Settle(harness, () => harness.ViewModel.ClosePanelCommand.Execute(null));
            FocusToolbar();
            Assert.False(PressEscape().Handled);
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);

            // The keyboard left the toolbar.
            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Translation));
            FocusToolbar();
            PressEscape();
            Assert.True(harness.Toolbar.IsEscapeReopenArmed);
            Settle(harness, Keyboard.ClearFocus);
            Assert.False(harness.Toolbar.IsEscapeReopenArmed);
            FocusToolbar();
            PressEscape();
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);

            // The tool menu closes, and is not offered back.
            Settle(harness, () => harness.ViewModel.ToggleToolMenuCommand.Execute(null));
            FocusToolbar();
            PressEscape();
            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.False(harness.Toolbar.IsEscapeReopenArmed);
        });

    [Fact]
    public void ClosingWithTheCloseButton_OffersNoEscapeReopen()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            var close = EscapeDescendants(harness.Panel).OfType<Button>()
                .First(button => button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(button).Contains("Close", StringComparison.Ordinal));

            Invoke(close);

            Assert.Equal(PanelState.Closed, harness.ViewModel.PanelState);
            Assert.False(harness.Toolbar.IsEscapeReopenArmed);
        });

    [Fact]
    public void EscapeOnTheToolbar_WithTheGuideUp_ClosesOnlyTheGuide()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            Settle(harness, harness.Panel.ShowShortcutGuide);
            harness.Toolbar.Activate();
            ((Button)harness.Toolbar.FindName("MainTileButton")).Focus();
            DrainDispatcher();

            PressEscape();

            Assert.False(harness.Panel.IsShortcutGuideOpen);
            Assert.Equal(PanelState.ActiveTool, harness.ViewModel.PanelState);
        });

    [Fact]
    public void Guide_ListsTheOpenActionsAsNotSet()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            Settle(harness, harness.Panel.ShowShortcutGuide);
            var guide = harness.Panel.ShortcutGuide!;

            Assert.Contains(guide.VisibleRows, row => row.Name == "Open Controller" && row.Keys == "Not set");
            Assert.Contains(guide.VisibleRows, row => row.Name == "Open current tool" && row.Keys == "Not set");

            guide.GuideLanguage = ApplicationDisplayLanguage.Hebrew;
            Assert.Contains(guide.VisibleRows, row => row.Name == "פתיחת הכלי הנוכחי" && row.Keys == "לא הוגדר");
        });
}

public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void OpenCurrentTool_FocusesTheInputOfTheShownPage_InEachTool()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            Wire(harness);
            DrainDispatcher();
            var translation = (TranslationToolViewModel)harness.Panel.ExistingTranslationView!.DataContext;
            var feedComposer = NamedInput(harness.Panel.ExistingTranslationView, "ComposerTextBox");
            feedComposer.Focus();

            // Saved words is laid over the feed: the composer under it must not get the typing.
            Settle(harness, () => translation.OpenSavedWordsCommand.Execute(null));
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            AssertFocused(NamedInput(harness.Panel.ExistingTranslationView, "SavedWordsSearchTextBox"));

            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.QuickChat));
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            AssertFocused(NamedInput(harness.Panel.ExistingQuickChatView, "ComposerTextBox"));

            var quickChat = (QuickChatViewModel)harness.Panel.ExistingQuickChatView!.DataContext;
            Settle(harness, () => quickChat.OpenSettingsCommand.Execute(null));
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            Assert.True(quickChat.IsSettingsPage);
            AssertFocused(PanelSurface(harness));

            // A note: the keyboard goes into its text.
            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes));
            var notes = harness.Fixture.Notes;
            Settle(harness, () => notes.IsMenuOpen = false);
            Assert.NotNull(notes.ActiveNote);
            Keyboard.ClearFocus();
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            var editor = Assert.IsAssignableFrom<TextBoxBase>(Keyboard.FocusedElement);
            Assert.Equal("TextBlockEditor", editor.Name);
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            AssertFocused(editor);
        });
}

public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void OpenCurrentTool_NeverPutsTheKeyboardUnderAnotherPageOrDialog()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.QuickChat, null);
            Wire(harness);
            DrainDispatcher();
            var composer = NamedInput(harness.Panel.ExistingQuickChatView, "ComposerTextBox");
            var quickChat = (QuickChatViewModel)harness.Panel.ExistingQuickChatView!.DataContext;
            composer.Focus();

            Settle(harness, () => quickChat.IsConversationListOpen = true);
            Settle(harness, () => harness.Coordinator.OpenTool(null));
            Assert.NotSame(composer, Keyboard.FocusedElement);
        });
}

public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void TheHeldKeyThatClosedTheGuide_DoesNotGoOnToSwitchTools()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            var registry = new ShortcutRegistry();
            // A function key needs no modifier, so a raised event carries the whole gesture.
            Assert.True(registry.TrySet(ShortcutIds.ReturnToPreviousTool, new ShortcutGesture(Key.F9, ModifierKeys.None)).Succeeded);
            var router = Wire(harness, registry);
            Settle(harness, () => harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes));
            Settle(harness, harness.Panel.ShowShortcutGuide);

            KeyEventArgs Press(bool repeat)
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(harness.Panel),
                    Environment.TickCount, Key.F9) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                if (repeat)
                {
                    typeof(KeyEventArgs).GetMethod("SetRepeat",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(args, [true]);
                }

                Assert.True(router.TryHandle(args));
                DrainDispatcher();
                return args;
            }

            Press(repeat: false);
            Assert.False(harness.Panel.IsShortcutGuideOpen);
            Press(repeat: true);
            Press(repeat: true);
            Assert.Equal(ToolId.Notes, harness.ViewModel.ActiveTool);

            Press(repeat: false);
            Assert.Equal(ToolId.Translation, harness.ViewModel.ActiveTool);
        });
}
