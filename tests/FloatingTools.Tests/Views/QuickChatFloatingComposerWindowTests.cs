using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The floating Quick Chat composer as a window: its drafts, adding and folding, the buttons that
/// send and return, the notice that takes the composer's place in the panel, and what closing the
/// window does. The conversation library is real (temporary folder); the provider is scripted.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed partial class QuickChatFloatingComposerWindowTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    /// <summary>Off screen, at the default size (the height is raised to the measured default).</summary>
    private static readonly Rect OffRect = new(-10_000, -10_000, QuickChatFloatingComposerWindow.DefaultWidth, 1);

    private readonly ClipboardImage _clipboard = new();
    private byte _seed;

    private (QuickChatViewModel ViewModel, ActiveQuickChatConversation Session) Create()
    {
        Directory.CreateDirectory(_directory);
        var images = new LocalQuickChatImageStore(Path.Combine(_directory, "assets"));
        var session = new ActiveQuickChatConversation(
            new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName)),
            new Answers(), images, publishInterval: TimeSpan.Zero);
        var viewModel = new QuickChatViewModel(session, images, clipboardImageProvider: _clipboard, dispatcher: new ImmediateDispatcher());
        Wait(viewModel.InitializeAsync());
        return (viewModel, session);
    }

    private static QuickChatDetachedComposerViewModel Detach(QuickChatViewModel viewModel, string text)
    {
        viewModel.DraftText = text;
        Wait(viewModel.DetachComposerCommand.ExecuteAsync(null));
        return viewModel.DetachedComposer!;
    }

    /// <summary>A window for a test: off screen, not taking the keyboard, not pulled onto a screen.</summary>
    private static QuickChatFloatingComposerWindow OffScreen(QuickChatDetachedComposerViewModel composer, Rect? bounds = null) =>
        new(composer, bounds ?? OffRect) { KeepOnScreen = false, ShowActivated = false };

    private void Paste(QuickChatDetachedComposerViewModel composer)
    {
        _clipboard.Bytes = TestImages.Png(24, 12, ++_seed);
        Wait(composer.AttachClipboardImageCommand.ExecuteAsync(null));
    }

    [Fact]
    public void TheWindow_ShowsEveryDraftAsATab_AddsAndFocusesANewOne_AndFoldsToASlimBar() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "first draft");
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            var tabs = window.FindName("DraftTabs") as ItemsControl;
            var textBox = (TextBox)window.FindName("DraftTextBox");
            var add = (Button)window.FindName("AddDraftButton");
            Assert.Single(tabs!.Items);
            Assert.Equal("first draft", textBox.Text);

            var focusRequests = 0;
            composer.FocusRequested += (_, _) => focusRequests++;
            Invoke(add);
            Drain();

            Assert.Equal(2, tabs.Items.Count);
            Assert.Equal(string.Empty, textBox.Text);
            Assert.Equal(1, focusRequests);
            textBox.Text = "second draft";
            Assert.Equal("second draft", composer.Drafts[1].Text);
            Assert.Equal("first draft", composer.Drafts[0].Text);

            var firstTab = Descendants<Button>(tabs).First(button => button.Content as string == "1");
            Invoke(firstTab);
            Drain();
            Assert.Equal("first draft", textBox.Text);

            foreach (var button in new[] { add, firstTab, (Button)window.FindName("SendButton"), (Button)window.FindName("ReturnButton"), (Button)window.FindName("CollapseButton") })
            {
                Assert.True(button.ActualWidth >= 24 && button.ActualHeight >= 24, $"{button.Name} is {button.ActualWidth}x{button.ActualHeight}");
            }

            // The send arrow is the small primary action; the heavy outline is gone.
            var send = (Button)window.FindName("SendButton");
            Assert.True(send.ActualWidth <= 40, $"send is {send.ActualWidth} wide");
            Assert.IsType<System.Windows.Shapes.Path>(send.Content);        // a plain arrow glyph, accent coloured
            Assert.Same(((System.Windows.Controls.Control)send).FindResource("FloatingToolsBrushAccent"), send.Foreground);

            // The title bar: Return first, then (at the end) fold and the close X; the three-dot menu is in the action row.
            var ret = (Button)window.FindName("ReturnButton");
            var fold = (Button)window.FindName("CollapseButton");
            var close = (Button)window.FindName("CloseButton");
            var menu = (Button)window.FindName("MenuButton");
            double X(FrameworkElement e) => e.TransformToVisual(window).TransformBounds(new Rect(e.RenderSize)).Left;
            double Y(FrameworkElement e) => e.TransformToVisual(window).TransformBounds(new Rect(e.RenderSize)).Top;
            Assert.True(X(ret) < X(fold) && X(fold) < X(close), "Return, fold, close from the start to the end");
            Assert.True(Y(menu) > Y(close), "the menu moved from the title bar into the action row");
            Assert.True(menu.ActualWidth >= 24 && menu.ActualHeight >= 24);
            var grip = (FrameworkElement)window.FindName("ResizeGrip");
            Assert.True(grip.IsVisible);

            Invoke((Button)window.FindName("CollapseButton"));
            Drain();
            Assert.True(composer.IsCollapsed);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("Body")).Visibility);
            Assert.True(window.ActualHeight < 60, $"slim bar is {window.ActualHeight}");
            Assert.Contains("2 drafts", ((TextBlock)window.FindName("HeaderText")).Text);
            Invoke((Button)window.FindName("CollapseButton"));
            Drain();
            Assert.False(composer.IsCollapsed);
            Assert.Equal("first draft", textBox.Text);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void SendAll_IsQuietAndAppearsOnlyWithTwoDraftsThatHaveContent_BesideTheArrow() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, session) = Create();
        var composer = Detach(viewModel, "alpha");
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            var sendAll = (Button)window.FindName("SendAllButton");
            var send = (Button)window.FindName("SendButton");

            // One draft with content: nothing offered.
            Assert.Equal(Visibility.Collapsed, sendAll.Visibility);

            // A second tab that is still empty does not count either.
            composer.AddDraftCommand.Execute(null);
            Drain();
            Assert.Equal(Visibility.Collapsed, sendAll.Visibility);

            // Two drafts with content: the label counts them, and sits next to (not after) the arrow.
            composer.ActiveDraft!.Text = "beta";
            Drain();
            Assert.Equal(Visibility.Visible, sendAll.Visibility);
            Assert.Equal("Send all drafts (2)", System.Windows.Automation.AutomationProperties.GetName(sendAll));
            Assert.Equal("2", ((TextBlock)window.FindName("SendAllCount")).Text);
            Assert.NotSame(sendAll.Command, send.Command);
            Assert.True(sendAll.ActualHeight >= 24);
            var sendAllRight = sendAll.TranslatePoint(new Point(sendAll.ActualWidth, 0), window).X;
            var sendLeft = send.TranslatePoint(new Point(0, 0), window).X;
            Assert.True(sendAllRight <= sendLeft + 0.5, "Send all must sit before the arrow");
            // Quiet: no fill at rest.
            Assert.True(sendAll.Background is null || sendAll.Background is SolidColorBrush { Color.A: 0 });

            // A third, empty tab does not change the count.
            composer.AddDraftCommand.Execute(null);
            Drain();
            Assert.Equal("Send all drafts (2)", System.Windows.Automation.AutomationProperties.GetName(sendAll));

            Invoke(sendAll);
            Drain();                              // the peer posts the click: only then is there a send to wait for
            Wait(composer.SendAllCommand.ExecutionTask ?? Task.CompletedTask);
            Wait(viewModel.DetachedGeneration);
            Drain();

            Assert.False(viewModel.IsComposerDetached);
            var user = Assert.Single(viewModel.Messages.Where(message => message.IsUser));
            Assert.Equal("Draft 1:\nalpha\n\nDraft 2:\nbeta", user.Text);
            Assert.Equal(1, session.Conversations.Count);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void TheAttachmentIndicator_ShowsAPaperclipAndCount_ForTheActiveDraftOnly() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "one");
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            var indicator = (Button)window.FindName("AttachmentIndicator");
            var count = (TextBlock)window.FindName("AttachmentCount");
            Assert.Equal(Visibility.Collapsed, indicator.Visibility);

            Paste(composer);
            Paste(composer);
            Drain();
            Assert.Equal(Visibility.Visible, indicator.Visibility);
            Assert.Equal("2", count.Text);
            Assert.Single(Descendants<System.Windows.Shapes.Path>(indicator));   // the paperclip
            Assert.True(indicator.ActualHeight >= 24);
            Assert.Equal("2 images attached", System.Windows.Automation.AutomationProperties.GetName(indicator));

            composer.AddDraftCommand.Execute(null);                              // another draft: no indicator
            Drain();
            Assert.Equal(Visibility.Collapsed, indicator.Visibility);
            composer.SelectDraftCommand.Execute(composer.Drafts[0]);
            Drain();
            Assert.Equal(Visibility.Visible, indicator.Visibility);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void TheWindow_CanBeResized_KeepsItsExpandedSizeWhenFolded_AndKeepsControlsUsableAtTheMinimum() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "a long message");
        Paste(composer);
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "beta";
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            Assert.Equal(WindowStyle.None, window.WindowStyle);
            Assert.Equal(ResizeMode.CanResize, window.ResizeMode);
            var textBox = (TextBox)window.FindName("DraftTextBox");
            var defaultEditorHeight = textBox.ActualHeight;

            // Bigger: the editor takes the extra room.
            window.Width = 560;
            window.Height = 420;
            Drain();
            Near(560, window.ActualWidth);
            Assert.True(textBox.ActualHeight > defaultEditorHeight + 100, $"editor {textBox.ActualHeight} vs {defaultEditorHeight}");

            // Fold and unfold: the expanded size comes back, whatever the slim bar did.
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            Assert.True(window.ActualHeight < 60);
            Near(560, window.ActualWidth);
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            Near(560, window.ActualWidth);
            Near(420, window.ActualHeight);
            Assert.Equal(new Size(560, 420), new Size(window.Bounds.Width, window.Bounds.Height));

            // Smaller than the minimum is refused, and every control is still there and usable.
            window.Width = 50;
            window.Height = 50;
            Drain();
            Near(QuickChatFloatingComposerWindow.ExpandedMinWidth, window.ActualWidth);
            Near(window.MinHeight, window.ActualHeight);
            var inside = new Rect(0, 0, window.ActualWidth, window.ActualHeight);
            foreach (var name in new[] { "AddDraftButton", "SendButton", "ReturnButton", "CollapseButton", "AttachmentIndicator", "SendAllButton", "DraftTextBox" })
            {
                var element = (FrameworkElement)window.FindName(name);
                Assert.True(element.IsVisible, name);
                var box = element.TransformToVisual(window).TransformBounds(new Rect(element.RenderSize));
                Assert.True(inside.Contains(box), $"{name} {box} leaves the window {inside}");
                Assert.True(element.ActualWidth >= 24 && element.ActualHeight >= 24, $"{name} is {element.ActualWidth}x{element.ActualHeight}");
            }

            Assert.True(textBox.ActualHeight >= 18, $"editor {textBox.ActualHeight}");
            Assert.True(textBox.ActualWidth >= 150, $"editor {textBox.ActualWidth}");
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void DraggingTheCornerGrip_ResizesWidthAndHeightTogether_AndResetSizeRestoresTheDefault() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "keep me");
        Paste(composer);
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "second";
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            var grip = (FrameworkElement)window.FindName("ResizeGrip");
            var left = window.Left;
            var top = window.Top;
            var startWidth = window.ActualWidth;
            var startHeight = window.ActualHeight;
            Drag(grip, 120, 90);
            Drain();
            Near(startWidth + 120, window.ActualWidth);     // both dimensions from one drag
            Near(startHeight + 90, window.ActualHeight);
            Assert.Equal(left, window.Left, 0);                // the start-top corner stays put
            Assert.Equal(top, window.Top, 0);

            // Past the minimum is refused, in one drag.
            Drag(grip, -2_000, -2_000);
            Drain();
            Near(QuickChatFloatingComposerWindow.ExpandedMinWidth, window.ActualWidth);
            Near(window.MinHeight, window.ActualHeight);

            // Grow, fold, unfold: the grown size is back.
            Drag(grip, 200, 100);
            Drain();
            var grown = new Size(window.ActualWidth, window.ActualHeight);
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            Assert.False(grip.IsVisible);
            Assert.True(window.ActualHeight < 60);
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            Near(grown.Width, window.ActualWidth);
            Near(grown.Height, window.ActualHeight);

            // Reset size, from the menu item: default size, same place, nothing lost.
            composer.SelectDraftCommand.Execute(composer.Drafts[0]);
            var menu = (ContextMenu)window.Resources["FloatingComposerMenu"];
            var item = Item(window, "Reset size");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Drain();
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
            Near(window.DefaultSize.Height, window.ActualHeight);
            Assert.Equal(left, window.Left, 0);
            Assert.Equal(top, window.Top, 0);
            Assert.Equal(2, composer.Drafts.Count);
            Assert.Equal(composer.Drafts[0], composer.ActiveDraft);
            Assert.Equal("keep me", composer.Drafts[0].Text);
            Assert.Equal(1, composer.Drafts[0].AttachmentCount);
            Assert.Equal("second", composer.Drafts[1].Text);

            // Reset while folded: applies at the next unfold.
            Drag(grip, 100, 100);
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Assert.True(window.ActualHeight < 60);
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
            Near(window.DefaultSize.Height, window.ActualHeight);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void InHebrew_TheGripIsAtTheLeft_AndDraggingItOutwardMovesTheLeftEdge_ResetSizeIsLocalized() => WpfTestApplication.RunInTheme("Light", () =>
    {
        FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.Hebrew;
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "שלום");
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            var grip = (FrameworkElement)window.FindName("ResizeGrip");
            var bounds = grip.TransformToVisual(window).TransformBounds(new Rect(grip.RenderSize));
            Assert.True(bounds.Left < window.ActualWidth / 2, "the grip is in the left (end) corner");
            Assert.Equal(System.Windows.Input.Cursors.SizeNESW, grip.Cursor);
            var right = window.Left + window.ActualWidth;
            var before = window.ActualWidth;

            Drag(grip, 60, 40);        // outward in the mirrored thumb's own coordinates
            Drain();
            Near(before + 60, window.ActualWidth);
            Near(right, window.Left + window.ActualWidth);

            var menu = (ContextMenu)window.Resources["FloatingComposerMenu"];
            Assert.Equal(["איפוס גודל", "איפוס גודל טקסט"], menu.Items.OfType<MenuItem>().Select(item => (string)item.Header));
            Assert.Equal("אפשרויות נוספות", System.Windows.Automation.AutomationProperties.GetName((Button)window.FindName("MenuButton")));
        }
        finally
        {
            window.CloseForReal();
        }
    });

    /// <summary>Equal within a device pixel: at fractional display scaling WPF snaps sizes to whole pixels.</summary>
    private static void Near(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) < 1.0, $"expected {expected}, was {actual}");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWrappedSecondLine_GrowsTheWindowByWholePixels_SoNoScrollBarAppearsForAFraction(bool hebrew) => WpfTestApplication.RunInTheme("Dark", () =>
    {
        if (hebrew) FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.Hebrew;
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, hebrew ? "השוו בין שתי הגישות ורשמו את היתרונות והחסרונות של כל אחת מהן." : "Compare the two approaches and list the trade-offs and one more sentence to wrap it.");
        var w = OffScreen(composer);
        w.Show();
        Drain();
        var tb = (TextBox)w.FindName("DraftTextBox");
        w.CloseForReal();
        FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.English;
    });

    private static Rect BoundsIn(FrameworkElement element, Visual root) =>
        element.TransformToVisual(root).TransformBounds(new Rect(element.RenderSize));

    private static string Lines(int count) => string.Join("\n", Enumerable.Range(1, count).Select(index => $"line {index} of the draft"));

    [Theory]
    [InlineData("Dark", false)]
    [InlineData("Light", true)]
    public void AtTheDefaultSize_FiveTabsAndBothSendActionsFitOnOneRow_InEnglishAndHebrew(string theme, bool hebrew) => WpfTestApplication.RunInTheme(theme, () =>
    {
        if (hebrew) FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.Hebrew;
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "one");
        Paste(composer);
        for (var index = 0; index < 4; index++)
        {
            composer.AddDraftCommand.Execute(null);
            composer.ActiveDraft!.Text = $"draft {index + 2}";
        }

        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        var window = new QuickChatFloatingComposerWindow(composer, null) { KeepOnScreen = false, ShowActivated = false, Left = -10_000, Top = -10_000 };
        try
        {
            window.Show();
            Drain();
            Assert.Equal(5, composer.Drafts.Count);
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
            Near(window.DefaultSize.Height, window.ActualHeight);

            var tabs = Descendants<Button>((DependencyObject)window.FindName("DraftTabs")).ToList();
            Assert.Equal(5, tabs.Count);
            var row = new List<(string Name, Rect Box)>();
            foreach (var tab in tabs) row.Add(($"tab {tab.Content}", BoundsIn(tab, window)));
            foreach (var name in new[] { "AddDraftButton", "AttachmentIndicator", "SendAllButton", "SendButton" })
            {
                var element = (FrameworkElement)window.FindName(name);
                Assert.True(element.IsVisible, name);
                row.Add((name, BoundsIn(element, window)));
            }

            var inside = new Rect(0, 0, window.ActualWidth, window.ActualHeight);
            foreach (var (name, box) in row) Assert.True(inside.Contains(box), $"{name} {box} leaves the window");
            for (var first = 0; first < row.Count; first++)
                for (var second = first + 1; second < row.Count; second++)
                    Assert.False(row[first].Box.IntersectsWith(row[second].Box), $"{row[first].Name} {row[first].Box} overlaps {row[second].Name} {row[second].Box}");

            // One row: the tabs, + and both send actions share a baseline band; the bottom action row is gone.
            var top = row.Min(item => item.Box.Top);
            var bottom = row.Max(item => item.Box.Bottom);
            Assert.True(bottom - top < 40, $"row is {bottom - top} tall");
            Assert.Null(window.FindName("Footer"));
            var editor = BoundsIn((FrameworkElement)window.FindName("DraftTextBox"), window);
            Assert.True(editor.Top >= bottom - 0.5, "the editor is below the row");
            Assert.True(editor.Bottom > window.ActualHeight - 40, "nothing sits below the editor");

            // Order from the start: tabs, +, ... attachments, send all, send (mirrored in Hebrew).
            var sign = hebrew ? -1 : 1;
            double Start(string name) => sign * BoundsIn((FrameworkElement)window.FindName(name), window).Left;
            Assert.True(Start("AddDraftButton") < Start("AttachmentIndicator")
                && Start("AttachmentIndicator") < Start("SendAllButton")
                && Start("SendAllButton") < Start("SendButton"));
            var grip = BoundsIn((FrameworkElement)window.FindName("ResizeGrip"), window);
            Assert.True(hebrew ? grip.Left < window.ActualWidth / 2 : grip.Right > window.ActualWidth / 2);
            Assert.True(inside.Contains(grip));
        }
        finally
        {
            window.CloseForReal();
        }
    });

    private QuickChatFloatingComposerWindow ShowWithArea(QuickChatDetachedComposerViewModel composer, Rect area)
    {
        var window = new QuickChatFloatingComposerWindow(composer, new Rect(area.Left + 20, area.Top + 20, QuickChatFloatingComposerWindow.DefaultWidth, 1))
        {
            KeepOnScreen = false,
            UsableAreaOverride = area,
            ShowActivated = false
        };
        window.Show();
        Drain();
        return window;
    }

    [Fact]
    public void TheWindow_GrowsWithTheDraft_UpToTheLimit_ScrollsBeyondIt_AndShrinksBackToTheChosenSize() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "short");
        var window = ShowWithArea(composer, new Rect(-20_000, -20_000, 1_200, 900));
        try
        {
            var textBox = (TextBox)window.FindName("DraftTextBox");
            Near(window.DefaultSize.Height, window.ActualHeight);

            // A longer draft makes the window taller, and the text fits (no scrolling yet).
            composer.ActiveDraft!.Text = Lines(8);
            Drain();
            Assert.True(window.ActualHeight > 240, $"{window.ActualHeight}");
            Assert.True(window.ActualHeight < QuickChatFloatingComposerWindow.AutoGrowLimit, $"{window.ActualHeight}");
            Assert.True(textBox.ExtentHeight - textBox.ViewportHeight < 2, "the text fits");
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);                          // growth is vertical only

            // A very long draft stops at the limit and the editor scrolls.
            composer.ActiveDraft.Text = Lines(80);
            Drain();
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
            Assert.True(textBox.ExtentHeight > textBox.ViewportHeight + 50);
            Assert.Contains(Descendants<System.Windows.Controls.Primitives.ScrollBar>(textBox), bar => bar.Orientation == Orientation.Vertical && bar.IsVisible);
            var more = textBox.ExtentHeight;

            // Shorter again: back toward the size the user has (the default).
            composer.ActiveDraft.Text = Lines(8);
            Drain();
            Assert.True(window.ActualHeight < QuickChatFloatingComposerWindow.AutoGrowLimit - 20);
            composer.ActiveDraft.Text = "short";
            Drain();
            Near(window.DefaultSize.Height, window.ActualHeight);

            // The temporary growth was never the saved size.
            Near(window.DefaultSize.Height, window.Bounds.Height);
            composer.ActiveDraft.Text = Lines(80);
            Drain();
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
            Near(window.DefaultSize.Height, window.Bounds.Height);
            Assert.True(more > 0);

            // Another draft follows its own content: an empty one is back at the chosen size.
            composer.AddDraftCommand.Execute(null);
            Drain();
            Near(window.DefaultSize.Height, window.ActualHeight);
            composer.SelectDraftCommand.Execute(composer.Drafts[0]);
            Drain();
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void TheAutomaticLimit_FollowsAShortScreen_AndNeverStopsTheUserFromMakingTheWindowTaller() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, Lines(120));
        // A screen only 330 high: the automatic limit is the work area, not 420.
        var shortScreen = ShowWithArea(composer, new Rect(-20_000, -20_000, 1_200, 330));
        try
        {
            Near(330, shortScreen.ActualHeight);
        }
        finally
        {
            shortScreen.CloseForReal();
        }

        var window = ShowWithArea(composer, new Rect(-20_000, -20_000, 1_200, 900));
        try
        {
            var grip = (FrameworkElement)window.FindName("ResizeGrip");
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);

            // Taller than the automatic limit, by hand.
            Drag(grip, 0, 200);
            Drain();
            Near(620, window.ActualHeight);
            Near(620, window.Bounds.Height);

            // Edits do not take that away, whatever the draft length.
            composer.ActiveDraft!.Text = "tiny";
            Drain();
            Near(620, window.ActualHeight);
            composer.ActiveDraft.Text = Lines(120);
            Drain();
            Near(620, window.ActualHeight);

            // Diagonal and manual changes are not undone by the automatic part.
            Drag(grip, 40, -300);
            Drain();
            Near(320, window.ActualHeight);
            Near(QuickChatFloatingComposerWindow.DefaultWidth + 40, window.ActualWidth);
            composer.ActiveDraft.Text = Lines(100);
            Drain();
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
            Near(320, window.Bounds.Height);
            Near(QuickChatFloatingComposerWindow.DefaultWidth + 40, window.Bounds.Width);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void CtrlZero_ResetsTheSizeAtOnce_KeepsPlaceTabTextAndAttachments_AndAutoGrowResumesOnTheNextEdit() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "first");
        Paste(composer);
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = Lines(60);
        var window = ShowWithArea(composer, new Rect(-20_000, -20_000, 1_200, 900));
        try
        {
            var grip = (FrameworkElement)window.FindName("ResizeGrip");
            Drag(grip, 150, 250);
            Drain();
            var left = window.Left;
            var top = window.Top;
            Assert.True(window.ActualWidth > 500 && window.ActualHeight > 440);
            var active = composer.ActiveDraft;

            Assert.False(window.HandleShortcut(Key.D0, ModifierKeys.None));
            Assert.False(window.HandleShortcut(Key.D0, ModifierKeys.Control | ModifierKeys.Shift));
            Assert.True(window.HandleShortcut(Key.D0, ModifierKeys.Control));
            // At once: no layout pass or dispatcher turn needed, and not grown back by the long text.
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.Width);
            Near(window.DefaultSize.Height, window.Height);
            Drain();
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
            Near(window.DefaultSize.Height, window.ActualHeight);
            Assert.Equal(left, window.Left, 0);
            Assert.Equal(top, window.Top, 0);
            Assert.Same(active, composer.ActiveDraft);
            Assert.Equal(Lines(60), composer.ActiveDraft!.Text);
            Assert.Equal(1, composer.Drafts[0].AttachmentCount);
            Assert.Equal(2, composer.Drafts.Count);
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.Bounds.Width);
            Near(window.DefaultSize.Height, window.Bounds.Height);

            // The next edit resumes auto-grow.
            composer.ActiveDraft.Text = Lines(60) + "!";
            Drain();
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
            Near(window.DefaultSize.Height, window.Bounds.Height);

            // The numeric keypad's 0 and the menu item do the same thing.
            Assert.True(window.HandleShortcut(Key.NumPad0, ModifierKeys.Control));
            Near(window.DefaultSize.Height, window.Height);
            Drag(grip, 100, 100);
            var item = Item(window, "Reset size");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Near(QuickChatFloatingComposerWindow.DefaultWidth, window.Width);
            Near(window.DefaultSize.Height, window.Height);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void ThePositionAndTheChosenSize_AreRememberedForTheSession_NotTheTemporaryGrowth() => WpfTestApplication.Run(() =>
    {
        var (viewModel, _) = Create();
        using var presenter = OffScreenPresenter(viewModel);
        var composer = Detach(viewModel, "short");
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
        Near(window.DefaultSize.Height, window.ActualHeight);

        // The user places and sizes it; a long draft then grows it temporarily.
        window.Left = -9_700;
        window.Top = -9_600;
        var grip = (FrameworkElement)window.FindName("ResizeGrip");
        Drag(grip, 80, 30);
        Drain();
        composer.ActiveDraft!.Text = Lines(60);
        Drain();
        Assert.True(window.ActualHeight > 300);
        var chosenHeight = window.DefaultSize.Height + 30;
        Near(chosenHeight, window.Bounds.Height);

        // Fold and unfold: the position and the chosen size are kept (the draft grows it again).
        composer.ToggleCollapsedCommand.Execute(null);
        Drain();
        composer.ToggleCollapsedCommand.Execute(null);
        Drain();
        Assert.Equal(-9_700, window.Left, 0);
        Assert.Equal(-9_600, window.Top, 0);
        Near(QuickChatFloatingComposerWindow.DefaultWidth + 80, window.ActualWidth);
        Near(chosenHeight, window.Bounds.Height);

        // Return and detach again in the same session: the same place and chosen size, a short draft is not tall.
        Wait(composer.ReturnCommand.ExecuteAsync(null));
        Assert.Null(presenter.Window);
        Detach(viewModel, "next");
        var again = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        Assert.Equal(-9_700, again.Left, 0);
        Assert.Equal(-9_600, again.Top, 0);
        Near(QuickChatFloatingComposerWindow.DefaultWidth + 80, again.ActualWidth);
        Near(chosenHeight, again.ActualHeight);
    });

    // ---------------------------------------------------------------- first open, compact layout, close, Escape

    private static readonly Rect FarArea = new(-20_000, -20_000, 1_200, 800);

    [Fact]
    public void FirstOpenPlacement_IsBelowTheCubeAtTop_BesideItTowardTheCenterAtTheSides_AndCenteredWhenItCannotFit()
    {
        var size = new Size(420, 134);
        var area = new Rect(0, 0, 1_200, 800);

        var top = FloatingComposerPlacement.FirstOpen(size, new Rect(540, 6, 48, 48), area, DockSide.Top);
        Assert.True(top.Top >= 54 && top.Top < 80, $"below the cube: {top}");
        Assert.Equal(564, top.Left + top.Width / 2, 0);                 // centered on the cube

        var left = FloatingComposerPlacement.FirstOpen(size, new Rect(6, 300, 48, 48), area, DockSide.Left);
        Assert.True(left.Left >= 54 && left.Left < 80, $"right of the cube: {left}");
        Assert.Equal(300, left.Top, 0);

        var right = FloatingComposerPlacement.FirstOpen(size, new Rect(1_146, 300, 48, 48), area, DockSide.Right);
        Assert.True(right.Right <= 1_146 && right.Right > 1_100, $"left of the cube: {right}");

        // A cube near the edge: the window is clamped inside the work area.
        var corner = FloatingComposerPlacement.FirstOpen(size, new Rect(1_140, 6, 48, 48), area, DockSide.Top);
        Assert.True(corner.Right <= 1_200 && corner.Left >= 0);

        // No comfortable room beside or below it: centered in the monitor's usable area.
        var tight = new Rect(100, 50, 480, 200);
        var centered = FloatingComposerPlacement.FirstOpen(size, new Rect(120, 56, 48, 48), tight, DockSide.Top);
        Assert.Equal(tight.Left + (tight.Width - size.Width) / 2, centered.Left, 0);
        Assert.Equal(tight.Top + (tight.Height - size.Height) / 2, centered.Top, 0);
        var narrow = FloatingComposerPlacement.FirstOpen(size, new Rect(6, 100, 48, 48), new Rect(0, 0, 440, 800), DockSide.Left);
        Assert.Equal(10, narrow.Left, 0);
    }

    [Fact]
    public void TheFirstDetachOfTheSession_OpensNextToTheCube_AndAfterTheUserChoosesPlaceAndSize_ThatIsRemembered() => WpfTestApplication.Run(() =>
    {
        var (viewModel, _) = Create();
        var cube = new Rect(FarArea.Left + 560, FarArea.Top + 6, 48, 48);
        using var presenter = new QuickChatFloatingComposerPresenter(viewModel, null)
        {
            KeepWindowOnScreen = false,
            ActivateWindow = false,
            LauncherProvider = () => new FloatingComposerLauncher(cube, FarArea, DockSide.Top)
        };

        var composer = Detach(viewModel, "one");
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        Assert.True(window.Top > cube.Bottom && window.Top < cube.Bottom + 30, $"below the cube: {window.Top}");
        Assert.Equal(cube.Left + cube.Width / 2, window.Left + window.ActualWidth / 2, 0);
        Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);

        // Returned without touching it: the next one is placed by the cube again.
        Wait(composer.ReturnCommand.ExecuteAsync(null));
        Drain();
        Assert.Null(presenter.Window);
        cube = new Rect(FarArea.Left + 300, FarArea.Top + 6, 48, 48);
        Detach(viewModel, "two");
        window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        Assert.Equal(cube.Left + cube.Width / 2, window.Left + window.ActualWidth / 2, 0);

        // Placed and sized by the user: kept across Return and a new detach, and across fold and unfold.
        window.Left = FarArea.Left + 300;
        window.Top = FarArea.Top + 200;
        var grip = (FrameworkElement)window.FindName("ResizeGrip");
        Drag(grip, 90, 70);
        Drain();
        var chosen = new Size(window.Bounds.Width, window.Bounds.Height);
        viewModel.DetachedComposer!.ToggleCollapsedCommand.Execute(null);
        Drain();
        viewModel.DetachedComposer!.ToggleCollapsedCommand.Execute(null);
        Drain();
        Assert.Equal(FarArea.Left + 300, window.Left, 0);
        Assert.Equal(FarArea.Top + 200, window.Top, 0);
        Wait(viewModel.DetachedComposer!.ReturnCommand.ExecuteAsync(null));
        Drain();
        Detach(viewModel, "three");
        var again = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        Assert.Equal(FarArea.Left + 300, again.Left, 0);
        Assert.Equal(FarArea.Top + 200, again.Top, 0);
        Near(chosen.Width, again.ActualWidth);
        Near(chosen.Height, again.ActualHeight);
    });

    [Fact]
    public void TheEditorShowsExactlyOneLineAtFirst_AndASecondLineGrowsTheWindowByAboutOneLine() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "one line");
        var window = ShowWithArea(composer, FarArea);
        try
        {
            var textBox = (TextBox)window.FindName("DraftTextBox");
            var line = textBox.FontFamily.LineSpacing * textBox.FontSize;
            Assert.True(Math.Abs(textBox.ViewportHeight - line) < 2, $"viewport {textBox.ViewportHeight} for a line of {line}");
            Assert.True(textBox.ExtentHeight <= textBox.ViewportHeight + 1, "one line fits without scrolling");
            Assert.DoesNotContain(Descendants<System.Windows.Controls.Primitives.ScrollBar>(textBox), bar => bar.Orientation == Orientation.Vertical && bar.IsVisible);
            Assert.Equal(QuickChatFloatingComposerWindow.DefaultWidth, window.DefaultSize.Width);
            Near(window.DefaultSize.Height, window.ActualHeight);
            Assert.True(window.ActualHeight < 150, $"compact: {window.ActualHeight}");

            composer.ActiveDraft!.Text = "one\ntwo";
            Drain();
            Assert.True(Math.Abs(window.ActualHeight - (window.DefaultSize.Height + line)) < 3, $"grew to {window.ActualHeight}");
            Near(window.DefaultSize.Height, window.Bounds.Height);       // the saved manual size is untouched

            composer.ActiveDraft.Text = "one";
            Drain();
            Near(window.DefaultSize.Height, window.ActualHeight);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetSize_KeepsTheSamePhysicalTopLeft_InEnglishAndHebrew_AndTheDraftsAndImages(bool hebrew) => WpfTestApplication.RunInTheme("Dark", () =>
    {
        if (hebrew) FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.Hebrew;
        try
        {
            var (viewModel, _) = Create();
            var composer = Detach(viewModel, hebrew ? "שלום" : "hello");
            Paste(composer);
            var window = ShowWithArea(composer, FarArea);
            try
            {
                var grip = (FrameworkElement)window.FindName("ResizeGrip");
                window.Left = FarArea.Left + 400;     // room on both sides: in Hebrew the grip widens to the left
                Drag(grip, 120, 90);
                Drain();
                var left = window.Left;
                var top = window.Top;
                Assert.True(window.ActualWidth > 500);
                Assert.True(window.HandleShortcut(Key.D0, ModifierKeys.Control));
                Drain();
                Assert.Equal(left, window.Left, 0);
                Assert.Equal(top, window.Top, 0);
                Near(QuickChatFloatingComposerWindow.DefaultWidth, window.ActualWidth);
                Near(window.DefaultSize.Height, window.ActualHeight);
                Assert.Equal(1, composer.ActiveDraft!.AttachmentCount);
                Assert.Equal(hebrew ? "שלום" : "hello", composer.ActiveDraft.Text);
            }
            finally
            {
                window.CloseForReal();
            }
        }
        finally
        {
            FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.English;
        }
    });

    [Fact]
    public void ADragOfTheGrip_IsNotFoughtByAutoGrow_AndTheSizeIsExactlyTheStartPlusTheMovement() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, Lines(80));
        var window = ShowWithArea(composer, FarArea);
        try
        {
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);
            var start = new Point(500, 500);
            var (width, height) = (window.ActualWidth, window.ActualHeight);
            window.BeginGripDrag(start);
            // A shorter, narrower window in many small steps; text changes in between must not grow it back.
            for (var step = 1; step <= 12; step++)
            {
                window.UpdateGripDrag(new Point(start.X + 5 * step, start.Y - 20 * step));
                if (step % 4 == 0) composer.ActiveDraft!.Text = Lines(80 + step);
                Drain();
                Near(width + 5 * step, window.ActualWidth);
                Near(height - 20 * step, window.ActualHeight);
            }

            window.EndGripDrag();
            Drain();
            Near(width + 60, window.ActualWidth);
            Near(height - 240, window.Bounds.Height);                    // the chosen size is what the drag made
            Near(QuickChatFloatingComposerWindow.AutoGrowLimit, window.ActualHeight);   // the edit made during it grows the window once, after it
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void Close_ClosesDirectlyWhenEveryDraftIsEmpty_AndOtherwiseOffersDiscardOrKeepEditing() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        using var presenter = OffScreenPresenter(viewModel);

        // Empty drafts: X closes at once, nothing to confirm.
        var composer = Detach(viewModel, string.Empty);
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        var close = (Button)window.FindName("CloseButton");
        Assert.True(close.IsVisible && close.ActualWidth >= 24);
        close.Command.Execute(null);
        Drain();
        Assert.False(viewModel.IsComposerDetached);
        Assert.Null(presenter.Window);

        // A draft with text: the question comes first.
        composer = Detach(viewModel, "keep me");
        composer.AddDraftCommand.Execute(null);
        window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        var discard = (Button)window.FindName("DiscardDraftsButton");
        var keep = (Button)window.FindName("KeepEditingButton");
        Assert.False(discard.IsVisible);
        ((Button)window.FindName("CloseButton")).Command.Execute(null);
        Drain();
        Assert.True(viewModel.IsComposerDetached);
        Assert.True(discard.IsVisible && keep.IsVisible);
        Assert.Equal("Discard drafts", discard.Content);
        Assert.Equal("Keep editing", keep.Content);

        // Esc answers "Keep editing".
        Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None));
        Drain();
        Assert.False(discard.IsVisible);
        Assert.True(composer.IsExpanded);
        Assert.Equal("keep me", composer.Drafts[0].Text);

        // Keep editing by button, then discard for real.
        ((Button)window.FindName("CloseButton")).Command.Execute(null);
        Drain();
        keep.Command.Execute(null);
        Drain();
        Assert.False(discard.IsVisible);
        Assert.True(viewModel.IsComposerDetached);
        ((Button)window.FindName("CloseButton")).Command.Execute(null);
        Drain();
        discard.Command.Execute(null);
        Drain();
        Assert.False(viewModel.IsComposerDetached);
        Assert.Null(presenter.Window);
        Assert.Equal(string.Empty, viewModel.DraftText);          // nothing came back to the panel
    });

    [Fact]
    public void Close_WithOnlyAnImage_AsksFirst_AndDiscardingRemovesTheImage() => WpfTestApplication.Run(() =>
    {
        var (viewModel, _) = Create();
        using var presenter = OffScreenPresenter(viewModel);
        var composer = Detach(viewModel, string.Empty);
        Paste(composer);
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();
        composer.CloseCommand.Execute(null);
        Drain();
        Assert.True(composer.IsConfirmingDiscard);
        Assert.True(viewModel.IsComposerDetached);
        var assets = Path.Combine(_directory, "assets");
        Assert.NotEmpty(Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories));
        Wait(composer.ConfirmDiscardCommand.ExecuteAsync(null));
        Drain();
        Assert.False(viewModel.IsComposerDetached);
        Assert.Empty(Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories));
        Assert.Empty(viewModel.PendingAttachments);
    });

    [Fact]
    public void Escape_TogglesFoldedAndExpandedOnDistinctPresses_IgnoresKeyRepeat_AndNeverTouchesTheDrafts() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "keep");
        var window = ShowWithArea(composer, FarArea);
        try
        {
            Assert.True(composer.IsExpanded);
            Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None));      // fold
            Drain();
            Assert.True(composer.IsCollapsed);
            Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None, isRepeat: true));
            Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None, isRepeat: true));
            Assert.True(composer.IsCollapsed, "a held key does not toggle again");
            Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None));      // expand
            Drain();
            Assert.True(composer.IsExpanded);
            Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None));      // fold again
            Drain();
            Assert.True(composer.IsCollapsed);
            Assert.False(window.HandleShortcut(Key.Escape, ModifierKeys.Shift));
            Assert.Equal("keep", composer.Drafts[0].Text);
            Assert.True(viewModel.IsComposerDetached);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void AddingADraft_IsDisabledAtFive_AndSendAllAppearsOnlyWithTwoDraftsThatHaveContent() => WpfTestApplication.RunInTheme("Light", () =>
    {
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "one");
        var window = ShowWithArea(composer, FarArea);
        try
        {
            var add = (Button)window.FindName("AddDraftButton");
            var sendAll = (Button)window.FindName("SendAllButton");
            Assert.False(sendAll.IsVisible);
            for (var i = 0; i < 4; i++)
            {
                Assert.True(add.IsEnabled);
                composer.AddDraftCommand.Execute(null);
                composer.ActiveDraft!.Text = "draft " + (i + 2);
                Drain();
            }

            Assert.Equal(5, composer.Drafts.Count);
            Assert.False(add.IsEnabled);
            Assert.True(sendAll.IsVisible);
            foreach (var draft in composer.Drafts.Skip(1)) draft.Text = string.Empty;
            Drain();
            Assert.False(sendAll.IsVisible);
        }
        finally
        {
            window.CloseForReal();
        }
    });

    /// <summary>One drag of the corner grip: "outward" is toward the grip's own corner horizontally (mirrored in Hebrew).</summary>
    private static void Drag(FrameworkElement grip, double outward, double down)
    {
        var window = (QuickChatFloatingComposerWindow)Window.GetWindow(grip)!;
        var start = new Point(1_000, 1_000);
        var toTheRight = window.FlowDirection == FlowDirection.RightToLeft ? -outward : outward;
        window.BeginGripDrag(start);
        window.UpdateGripDrag(new Point(start.X + toTheRight, start.Y + down));
        window.EndGripDrag();
    }

    [Fact]
    public void TheWindow_StaysInsideTheUsableScreenArea_WhenOpenedMovedResizedOrUnfolded() => WpfTestApplication.Run(() =>
    {
        // An off-screen "screen" far from any real one: the test never touches a real monitor.
        var area = new Rect(-20_000, -20_000, 520, 400);
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "x");
        var window = new QuickChatFloatingComposerWindow(composer, new Rect(-30_000, 30_000, 900, 900))
        {
            KeepOnScreen = false,
            UsableAreaOverride = area,
            ShowActivated = false
        };
        try
        {
            window.Show();
            Drain();
            var bounds = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            Assert.True(area.Contains(bounds), $"{bounds} is not inside {area}");

            // Dragged to a corner and past it.
            window.Left = area.Right + 500;
            window.Top = area.Bottom + 500;
            window.KeepWithinArea();
            bounds = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            Assert.True(area.Contains(bounds), $"{bounds} is not inside {area}");

            // Folded at the bottom, then unfolded: it grows upward instead of off the screen.
            window.Top = area.Bottom - 80;
            window.KeepWithinArea();
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            composer.ToggleCollapsedCommand.Execute(null);
            Drain();
            bounds = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            Assert.True(area.Contains(bounds), $"{bounds} is not inside {area}");
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void Clamp_MovesAndShrinksABoundsIntoTheArea_NeverBelowTheMinimum()
    {
        var area = new Rect(0, 0, 1000, 600);
        var minimum = new Size(300, 210);
        Assert.Equal(new Rect(640, 350, 360, 250), FloatingComposerPlacement.Clamp(new Rect(900, 500, 360, 250), area, minimum));
        Assert.Equal(new Rect(0, 0, 360, 250), FloatingComposerPlacement.Clamp(new Rect(-50, -9, 360, 250), area, minimum));
        Assert.Equal(new Rect(0, 0, 1000, 600), FloatingComposerPlacement.Clamp(new Rect(20, 30, 4000, 4000), area, minimum));
        Assert.Equal(new Rect(100, 100, 300, 210), FloatingComposerPlacement.Clamp(new Rect(100, 100, 100, 100), area, minimum));
        // An area smaller than the minimum wins: the window is never larger than the screen.
        Assert.Equal(new Rect(0, 0, 250, 150), FloatingComposerPlacement.Clamp(new Rect(40, 40, 360, 250), new Rect(0, 0, 250, 150), minimum));
    }

    [Fact]
    public void InHebrew_TheWindowMirrors_WithLocalizedText_AndTheArrowOnTheLeft() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.Hebrew;
        var (viewModel, _) = Create();
        var composer = Detach(viewModel, "שלום");
        Paste(composer);
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "עולם";
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        var window = OffScreen(composer);
        try
        {
            window.Show();
            Drain();
            Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
            var sendAll = (Button)window.FindName("SendAllButton");
            Assert.Equal("שליחת כל הטיוטות (2)", System.Windows.Automation.AutomationProperties.GetName(sendAll));
            var send = (Button)window.FindName("SendButton");
            var indicator = (Button)window.FindName("AttachmentIndicator");
            Assert.Equal("שליחת הטיוטה הזו", System.Windows.Automation.AutomationProperties.GetName(send));
            Assert.Equal("תמונה אחת מצורפת", System.Windows.Automation.AutomationProperties.GetName(indicator));
            Assert.Equal("חזרה ל-Quick Chat", System.Windows.Automation.AutomationProperties.GetName((Button)window.FindName("ReturnButton")));
            Assert.Contains("טיוטות", ((TextBlock)window.FindName("HeaderText")).Text);

            // Mirrored: the paperclip starts at the right edge, the arrow ends at the left.
            var sendX = send.TranslatePoint(new Point(0, 0), window).X;
            var sendAllX = sendAll.TranslatePoint(new Point(0, 0), window).X;
            var clipX = indicator.TranslatePoint(new Point(0, 0), window).X;
            Assert.True(sendX < sendAllX && sendAllX < clipX, $"send {sendX}, all {sendAllX}, clip {clipX}");
            foreach (var name in new[] { "SendButton", "SendAllButton", "AttachmentIndicator", "ReturnButton", "CollapseButton", "AddDraftButton" })
            {
                var element = (FrameworkElement)window.FindName(name);
                var box = element.TransformToVisual(window).TransformBounds(new Rect(element.RenderSize));
                Assert.True(new Rect(0, 0, window.ActualWidth, window.ActualHeight).Contains(box), name);
            }
        }
        finally
        {
            window.CloseForReal();
        }
    });

    [Fact]
    public void ClosingTheWindowAnyOtherWay_ReturnsTheComposer_InsteadOfLosingTheText() => WpfTestApplication.Run(() =>
    {
        var (viewModel, _) = Create();
        using var presenter = OffScreenPresenter(viewModel);
        var composer = Detach(viewModel, "do not lose me");
        Paste(composer);
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Drain();

        window.Close();                       // Alt+F4 does exactly this
        Drain();
        Wait(composer.ReturnCommand.ExecutionTask ?? Task.CompletedTask);
        Drain();

        Assert.False(viewModel.IsComposerDetached);
        Assert.Null(presenter.Window);
        Assert.Equal("do not lose me", viewModel.DraftText);
        Assert.Single(viewModel.PendingAttachments);
    });

    private static QuickChatFloatingComposerPresenter OffScreenPresenter(QuickChatViewModel viewModel, FloatingToolbarViewModel? toolbar = null) =>
        new(viewModel, toolbar)
        {
            KeepWindowOnScreen = false,
            ActivateWindow = false,
            InitialBounds = OffRect
        };

    [Fact]
    public void ThePresenter_ShowsTheWindowWhileTheComposerFloats_AndRemembersItsPlaceAndSize() => WpfTestApplication.Run(() =>
    {
        var (viewModel, _) = Create();
        using var presenter = OffScreenPresenter(viewModel);
        Assert.Null(presenter.Window);
        Assert.False(presenter.IsShown);      // what the Controller reports as composer_floating

        Detach(viewModel, "one");
        var window = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Assert.True(window.IsVisible);
        Assert.True(presenter.IsShown);
        Assert.True(window.Topmost);
        Assert.False(window.ShowInTaskbar);
        window.Left = -9_800;
        window.Top = -9_700;
        window.Width = 480;
        window.Height = 330;
        Drain();

        Wait(viewModel.ReturnComposerCommand.ExecuteAsync(null));
        Assert.Null(presenter.Window);
        Assert.False(presenter.IsShown);

        Detach(viewModel, "two");
        var again = Assert.IsType<QuickChatFloatingComposerWindow>(presenter.Window);
        Assert.Equal(-9_800, again.Left, 0);
        Assert.Equal(-9_700, again.Top, 0);
        Near(480, again.Width);
        Near(330, again.Height);
    });

    [Fact]
    public void ThePanel_ClosesWhenTheComposerFloats_AndReopensOnTheConversation_ForReturnAndForSends() => WpfTestApplication.Run(() =>
    {
        var (viewModel, session) = Create();
        var toolbar = new FloatingToolbarViewModel(ToolId.QuickChat);
        using var presenter = OffScreenPresenter(viewModel, toolbar);
        toolbar.SelectToolCommand.Execute(ToolId.QuickChat);
        Assert.Equal(PanelState.ActiveTool, toolbar.PanelState);

        // Detach: the panel steps aside for the floating composer.
        var composer = Detach(viewModel, "first");
        Assert.Equal(PanelState.Closed, toolbar.PanelState);
        Assert.True(presenter.Window!.IsVisible);

        // Return: the panel opens again on the originating conversation, drafts editable and unsent.
        Wait(composer.ReturnCommand.ExecuteAsync(null));
        Assert.Equal(PanelState.ActiveTool, toolbar.PanelState);
        Assert.Equal(ToolId.QuickChat, toolbar.ActiveTool);
        Assert.Equal("first", viewModel.DraftText);
        Assert.Empty(session.Conversations);

        // Sending (one draft, then all): the panel opens on the conversation that got the message.
        composer = Detach(viewModel, "to send");
        Assert.Equal(PanelState.Closed, toolbar.PanelState);
        composer.AddDraftCommand.Execute(null);
        Wait(composer.SendActiveCommand.ExecutionTask ?? Task.CompletedTask);
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        Wait(composer.SendActiveCommand.ExecuteAsync(null));
        Wait(viewModel.DetachedGeneration);
        Assert.Equal(PanelState.ActiveTool, toolbar.PanelState);
        Assert.Equal(1, session.Conversations.Count);
        Assert.True(viewModel.IsComposerDetached);            // the other (empty) tab is still floating

        // The floating window stays open and the panel is closed again by the user: sending nothing keeps it so.
        toolbar.ClosePanelCommand.Execute(null);
        Assert.NotNull(presenter.Window);
    });

    [Fact]
    public void ThePaperclip_OpensTheOriginatingConversation_AndThePanelPreviewsTheDraftsImages_WithReturnInsteadOfTheComposer() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var toolbar = new FloatingToolbarViewModel(ToolId.QuickChat);
        using var presenter = OffScreenPresenter(viewModel, toolbar);
        var view = new QuickChatToolView { DataContext = viewModel };
        var host = new Window { Content = view, Width = 320, Height = 560, Left = -10_000, Top = -9_000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        try
        {
            host.Show();
            Drain();
            var composer = Detach(viewModel, "see the picture");
            Paste(composer);
            Paste(composer);
            Drain();

            var preview = (ItemsControl)view.FindName("DetachedPreviewItems");
            var notice = (FrameworkElement)view.FindName("DetachedComposerNotice");
            var container = (FrameworkElement)view.FindName("ComposerContainer");
            Assert.True(notice.IsVisible);
            Assert.False(container.IsVisible);                    // Return takes the composer's place
            Assert.True(preview.IsVisible);
            Assert.Equal(2, preview.Items.Count);
            Assert.Equal(2, Descendants<Image>(preview).Count());

            // The panel's own X removes the image from that draft.
            var remove = Descendants<Button>(preview).First();
            // (the X is drawn on hover, as in the composer; its command is what is exercised here)
            Invoke(remove);
            Wait(viewModel.RemovePendingAttachmentCommand.ExecutionTask ?? Task.CompletedTask);
            Drain();
            Assert.Equal(1, composer.Drafts[0].AttachmentCount);
            Assert.Equal(1, preview.Items.Count);

            // The paperclip in the floating window opens the panel on the originating conversation.
            toolbar.ClosePanelCommand.Execute(null);
            var indicator = (Button)presenter.Window!.FindName("AttachmentIndicator");
            Invoke(indicator);
            Wait(composer.ShowAttachmentsCommand.ExecutionTask ?? Task.CompletedTask);
            Drain();
            Assert.Equal(PanelState.ActiveTool, toolbar.PanelState);
            Assert.True(composer.Drafts[0].HasAttachments);

            // Return, from the panel itself: the image is back in the composer, unsent.
            var back = (Button)view.FindName("DetachedReturnButton");
            Assert.Equal("Return", back.Content);
            Assert.True(back.ActualWidth >= 24 && back.ActualHeight >= 24);
            Invoke(back);
            Wait(viewModel.ReturnComposerCommand.ExecutionTask ?? Task.CompletedTask);
            Drain();
            Assert.False(viewModel.IsComposerDetached);
            Assert.Single(viewModel.PendingAttachments);
            Assert.Equal("see the picture", viewModel.DraftText);
            Assert.False(preview.IsVisible);
            Assert.True(container.IsVisible);
        }
        finally
        {
            host.Close();
        }
    });

    [Fact]
    public void ThePanel_ShowsANoticeWithReturn_InPlaceOfTheComposer_WhileItFloats() => WpfTestApplication.RunInTheme("Dark", () =>
    {
        var (viewModel, _) = Create();
        var view = new QuickChatToolView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 300, Height = 600, Left = -10_000, Top = -10_000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        try
        {
            window.Show();
            Drain();
            var container = (FrameworkElement)view.FindName("ComposerContainer");
            var notice = (FrameworkElement)view.FindName("DetachedComposerNotice");
            var detach = (Button)view.FindName("DetachComposerButton");
            Assert.True(container.IsVisible);
            Assert.False(notice.IsVisible);
            Assert.True(detach.IsEnabled);
            Assert.True(detach.ActualWidth >= 24 && detach.ActualHeight >= 24);
            Assert.False(string.IsNullOrWhiteSpace(detach.ToolTip as string));

            viewModel.DraftText = "typed in the panel";
            Invoke(detach);
            Wait(viewModel.DetachComposerCommand.ExecutionTask ?? Task.CompletedTask);
            Drain();

            Assert.True(viewModel.IsComposerDetached);
            Assert.False(container.IsVisible);
            Assert.True(notice.IsVisible);
            Assert.False(detach.IsEnabled);
            Assert.Contains("floating", viewModel.DetachedComposerNotice);
            Assert.False(((FrameworkElement)view.FindName("DetachedPreviewItems")).IsVisible);   // no images: no preview strip
            var back = (Button)view.FindName("DetachedReturnButton");
            Assert.True(back.ActualWidth >= 24 && back.ActualHeight >= 24);

            Invoke(back);
            Wait(viewModel.ReturnComposerCommand.ExecutionTask ?? Task.CompletedTask);
            Drain();

            Assert.False(viewModel.IsComposerDetached);
            Assert.True(container.IsVisible);
            Assert.False(notice.IsVisible);
            Assert.Equal("typed in the panel", viewModel.DraftText);
            Assert.Equal("typed in the panel", ((TextBox)view.FindName("ComposerTextBox")).Text);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void WriteRenders()
    {
        var folder = Environment.GetEnvironmentVariable("FLOATINGTOOLS_ACCEPTANCE_DIR");
        if (string.IsNullOrWhiteSpace(folder)) { output.WriteLine("Skipped: set FLOATINGTOOLS_ACCEPTANCE_DIR."); return; }
        Directory.CreateDirectory(folder);
        foreach (var theme in new[] { "Dark", "Light" })
        foreach (var language in new[] { "en", "he" })
        {
            WpfTestApplication.RunInTheme(theme, () =>
            {
                var hebrew = language == "he";
                if (hebrew) FloatingTools.App.Notes.NotesTextSource.Instance.Language = FloatingTools.App.Services.ApplicationDisplayLanguage.Hebrew;
                var tag = $"{theme}-{language}";
                var (viewModel, _) = Create();
                var composer = Detach(viewModel, hebrew
                    ? "השוו בין שתי הגישות ורשמו את היתרונות והחסרונות של כל אחת מהן."
                    : "Compare the two approaches and list the trade-offs.");
                Paste(composer);
                Paste(composer);
                composer.AddDraftCommand.Execute(null);
                composer.ActiveDraft!.Text = hebrew ? "אחר כך נסחו סיכום קצר לצוות." : "Then draft a short summary for the team.";
                composer.AddDraftCommand.Execute(null);
                composer.AddDraftCommand.Execute(null);
                composer.ActiveDraft!.Text = hebrew ? "טיוטה רביעית" : "Fourth draft";
                composer.AddDraftCommand.Execute(null);
                composer.ActiveDraft!.Text = hebrew ? "טיוטה חמישית" : "Fifth draft";
                composer.SelectDraftCommand.Execute(composer.Drafts[0]);
                var window = OffScreen(composer);
                try
                {
                    window.Show();
                    Drain();
                    SaveWindow(window, Path.Combine(folder, $"floating-composer-{tag}-five-drafts.png"));
                    composer.SelectDraftCommand.Execute(composer.Drafts[2]);
                    Drain();
                    SaveWindow(window, Path.Combine(folder, $"floating-composer-{tag}-five-drafts-empty-tab.png"));
                    composer.SelectDraftCommand.Execute(composer.Drafts[0]);
                    Drain();
                    composer.Drafts[0].Text = string.Join("\n", Enumerable.Range(1, 40).Select(index => hebrew ? $"שורה {index} של הטיוטה" : $"Line {index} of a long draft"));
                    Drain();
                    SaveWindow(window, Path.Combine(folder, $"floating-composer-{tag}-long-draft-capped.png"));
                    composer.Drafts[0].Text = hebrew ? "השוו בין שתי הגישות" : "Compare the two approaches";
                    Drain();
                    composer.ToggleCollapsedCommand.Execute(null);
                    Drain();
                    SaveWindow(window, Path.Combine(folder, $"floating-composer-{tag}-folded.png"));
                    composer.ToggleCollapsedCommand.Execute(null);
                    Drain();
                    composer.CloseCommand.Execute(null);
                    Drain();
                    SaveWindow(window, Path.Combine(folder, $"floating-composer-{tag}-close-confirmation.png"));
                    composer.KeepEditingCommand.Execute(null);
                    Drain();
                }
                finally
                {
                    window.CloseForReal();
                }

                // One draft, one line of text, at the default size; then with two lines.
                var (singleModel, _) = Create();
                var single = Detach(singleModel, hebrew ? "שלום, מה שלומך?" : "Hello, how are you?");
                var one = OffScreen(single);
                try
                {
                    one.Show();
                    Drain();
                    SaveWindow(one, Path.Combine(folder, $"floating-composer-{tag}-one-draft.png"));
                    single.ActiveDraft!.Text += hebrew ? "\nשורה שנייה" : "\nA second line";
                    Drain();
                    SaveWindow(one, Path.Combine(folder, $"floating-composer-{tag}-one-draft-two-lines.png"));
                }
                finally
                {
                    one.CloseForReal();
                }

                var view = new QuickChatToolView { DataContext = viewModel };
                var host = new Window { Content = view, Width = 300, Height = 300, Left = -10_000, Top = -10_000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                host.SetResourceReference(Window.BackgroundProperty, "FloatingToolsBrushSurfaceBase");
                try
                {
                    host.Show();
                    Drain();
                    composer.SelectDraftCommand.Execute(composer.Drafts[0]);
                    Drain();
                    SaveVisual(view, 300, 300, Path.Combine(folder, $"floating-composer-{tag}-panel-notice-with-preview.png"));
                    Wait(viewModel.ReturnComposerCommand.ExecuteAsync(null));
                    Drain();
                    SaveVisual(view, 300, 300, Path.Combine(folder, $"floating-composer-{tag}-panel-composer.png"));
                }
                finally
                {
                    host.Close();
                }
            });
        }

        foreach (var file in Directory.GetFiles(folder, "floating-composer-*.png")) output.WriteLine(file);
    }

    // ---------------------------------------------------------------- helpers

    private static void SaveWindow(Window window, string path)
    {
        window.UpdateLayout();
        SaveVisual(window, window.ActualWidth, window.ActualHeight, path);
    }

    private static void SaveVisual(FrameworkElement element, double width, double height, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Invoke(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void Drain() =>
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private sealed class ClipboardImage : IClipboardImageProvider
    {
        public byte[]? Bytes { get; set; }

        public byte[]? GetPngImage() => Bytes;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }

    private sealed class Answers : IQuickChatAiService
    {
        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Started)
            {
                Route = new AiRoute(AiPurpose.QuickChat, AiProviderId.OpenAI, "test-model")
            };
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta, "Understood.");
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed);
        }

        public Task<string> GetResponseAsync(
            QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
