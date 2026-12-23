using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Services;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The Controller tool's approvals and copying in a real, laid-out view, in both themes and both
/// languages: an approval is answered only after a press on that very button, once it has been shown
/// for a moment (a bare Click raised by code or UI Automation Invoke is refused). The press here is
/// itself raised in-process, which is the guard's limit: it stops accidental and bare-Invoke answers,
/// not synthesized input. Messages can be copied one at a time, all at once, or chosen, without
/// anything moving.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class ControllerToolViewRuntimeTests
{
    [Theory]
    [InlineData("Light", ApplicationDisplayLanguage.English)]
    [InlineData("Dark", ApplicationDisplayLanguage.English)]
    [InlineData("Light", ApplicationDisplayLanguage.Hebrew)]
    [InlineData("Dark", ApplicationDisplayLanguage.Hebrew)]
    public void Approval_IsAnsweredOnlyByTheOwnersOwnPress(string theme, ApplicationDisplayLanguage language)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (view, window, model, approvals, _) = Create(language);
            try
            {
                var asking = approvals.AskAsync(Request());
                Drain();
                var entry = Assert.Single(model.Entries);
                var allow = Named<Button>(view, "AllowOnceButton");
                Assert.True(allow.IsVisible);
                Assert.Equal(language == ApplicationDisplayLanguage.Hebrew ? "אישור הפעם" : "Allow once", allow.Content);
                Assert.Equal(language == ApplicationDisplayLanguage.Hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, view.FlowDirection);
                Assert.Same(view.FindResource("FloatingToolsSharedActionButtonStyle"), allow.Style.BasedOn);
                var surface = Named<Border>(view, "EntrySurface");
                var accent = (SolidColorBrush)view.FindResource("FloatingToolsBrushAccent");
                Assert.Equal(accent.Color, ((SolidColorBrush)surface.BorderBrush).Color);

                // Code and UI Automation cannot answer.
                Thread.Sleep(ControllerToolView.ApprovalArmDelay + TimeSpan.FromMilliseconds(50));
                allow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                ((IInvokeProvider)new ButtonAutomationPeer(allow).GetPattern(PatternInterface.Invoke)!).Invoke();
                allow.Command?.Execute(null);
                Drain();
                Assert.True(entry.IsApprovalPending);
                // Not answered, not even a moment later (an answer completes through the thread pool).
                Assert.False(PumpUntil(() => asking.IsCompleted, TimeSpan.FromMilliseconds(300)));

                // The owner's press, then its click: answered.
                Press(allow);
                Drain();
                Assert.False(entry.IsApprovalPending);
                Assert.True(PumpUntil(() => asking.IsCompleted, TimeSpan.FromSeconds(5)));
                Assert.Equal(ControllerApprovalAnswer.AllowOnce, asking.Result.Answer);
                Assert.False(allow.IsVisible);
                Assert.True(Named<TextBlock>(view, "ApprovalOutcomeText").IsVisible);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Approval_PressedTheMomentItAppears_IsIgnored()
        => WpfTestApplication.Run(() =>
        {
            var (view, window, model, approvals, _) = Create(ApplicationDisplayLanguage.English);
            try
            {
                var asking = approvals.AskAsync(Request());
                Drain();
                Press(Named<Button>(view, "DenyButton"));
                Drain();
                Assert.True(Assert.Single(model.Entries).IsApprovalPending);
                Assert.False(PumpUntil(() => asking.IsCompleted, TimeSpan.FromMilliseconds(300)));

                // Pressing one button and clicking another does not count either.
                Thread.Sleep(ControllerToolView.ApprovalArmDelay + TimeSpan.FromMilliseconds(50));
                var deny = Named<Button>(view, "DenyButton");
                deny.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                Named<Button>(view, "AllowOnceButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Drain();
                Assert.False(PumpUntil(() => asking.IsCompleted, TimeSpan.FromMilliseconds(300)));

                Press(deny);
                Drain();
                Assert.True(PumpUntil(() => asking.IsCompleted, TimeSpan.FromSeconds(5)));
                Assert.Equal(ControllerApprovalAnswer.Deny, asking.Result.Answer);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData("Light", ApplicationDisplayLanguage.English)]
    [InlineData("Dark", ApplicationDisplayLanguage.Hebrew)]
    public void Copying_OneMessage_OrChosenMessages_UsesTheSharedControls(string theme, ApplicationDisplayLanguage language)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (view, window, model, approvals, clipboard) = Create(language);
            try
            {
                _ = approvals.AskAsync(Request());
                Drain();
                var area = Named<Grid>(view, "ConversationArea");
                var before = area.ActualHeight;

                var copy = Named<Button>(view, "EntryCopyButton");
                Assert.Same(view.FindResource("FloatingToolsSharedRevealIconButtonStyle"), copy.Style);
                Assert.Equal(0, copy.Opacity); // quiet until the message is pointed at or the button has focus
                copy.Focus();
                Drain();
                Assert.Equal(1, copy.Opacity);
                copy.Command.Execute(copy.CommandParameter);
                Assert.Contains("“milk, חלב”", clipboard.Text, StringComparison.Ordinal);

                var surface = Named<Border>(view, "EntrySurface");
                Assert.Same(view.FindResource("FloatingToolsSharedContextMenuStyle"), surface.ContextMenu.Style);
                // Copy, copy all, the two "Add to Notes" choices (only where Notes can take them), select.
                Assert.Equal(5, surface.ContextMenu.Items.Count);
                surface.ContextMenu.PlacementTarget = surface;
                surface.ContextMenu.IsOpen = true;
                Drain();
                Assert.Equal(2, surface.ContextMenu.Items.OfType<MenuItem>().Count(item => item.Visibility == Visibility.Collapsed));
                surface.ContextMenu.IsOpen = false;
                Drain();

                model.StartSelectingCommand.Execute(model.Entries[0]);
                Drain();
                var check = Named<CheckBox>(view, "EntrySelect");
                Assert.True(check.IsVisible);
                Assert.Same(view.FindResource("FloatingToolsSharedSelectionCheckStyle"), check.Style);
                var bar = Named<Border>(view, "SelectionBar");
                Assert.True(bar.IsVisible);
                Assert.Equal(before, area.ActualHeight); // the bar floats; nothing moves
                Assert.Equal(language == ApplicationDisplayLanguage.Hebrew ? "נבחרו 1" : "1 selected", Named<TextBlock>(view, "SelectionCountText").Text);

                Named<Button>(view, "CopySelectedButton").Command.Execute(null);
                Assert.StartsWith(language == ApplicationDisplayLanguage.Hebrew ? "AI Menu מבקש" : "AI Menu wants", clipboard.Text, StringComparison.Ordinal);
                Named<Button>(view, "DoneSelectingButton").Command.Execute(null);
                Drain();
                Assert.False(bar.IsVisible);
                Assert.False(check.IsVisible);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData("Light", ApplicationDisplayLanguage.English)]
    [InlineData("Dark", ApplicationDisplayLanguage.English)]
    [InlineData("Light", ApplicationDisplayLanguage.Hebrew)]
    [InlineData("Dark", ApplicationDisplayLanguage.Hebrew)]
    public void AnAnswer_IsFormatted_AndTheConversationCanGoToNotes(string theme, ApplicationDisplayLanguage language)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var assistant = new AnsweringAssistant("**Beautiful** means:" + "\n\n" + "- יפה" + "\n" + "- נאה");
            var (view, window, model, _, clipboard) = Create(language, assistant, new NotesHandoff());
            try
            {
                Wait(model.ActivateAsync());
                model.DraftText = "**what** does beautiful mean?";
                Wait(model.SubmitCommand.ExecuteAsync(null));
                Drain();

                // The instruction is plain text, shown as typed; the answer is formatted, its markers gone.
                var texts = Descendants(view).OfType<TextBox>().Where(box => box.Name == "EntryText").ToList();
                Assert.Contains(texts, box => box.IsVisible && box.Text == "**what** does beautiful mean?");
                var answer = Descendants(view).OfType<ChatMarkdownView>().Single(element => element.Name == "AnswerMarkdown" && element.IsVisible);
                var shown = new TextRange(answer.Document.ContentStart, answer.Document.ContentEnd).Text;
                Assert.DoesNotContain("**", shown, StringComparison.Ordinal);
                Assert.Contains("Beautiful", shown, StringComparison.Ordinal);
                Assert.Contains(answer.Document.Blocks, block => block is List);
                // A right-click on the text of either message opens the message's own menu (copy, Add to Notes,
                // select), not an editor menu or the renderer's own.
                var instruction = texts.Single(box => box.IsVisible && box.Text.StartsWith("**what**", StringComparison.Ordinal));
                Assert.Same(MenuOwner(instruction).ContextMenu, Ancestor<Border>(instruction, "EntrySurface").ContextMenu);
                Assert.Same(MenuOwner(answer).ContextMenu, Ancestor<Border>(answer, "EntrySurface").ContextMenu);

                // Copying it gives the text a reader sees.
                model.CopyEntryCommand.Execute(model.Entries[^1]);
                Assert.Equal("Beautiful means:" + Environment.NewLine + "• יפה" + Environment.NewLine + "• נאה", clipboard.Text);

                // "Add to Notes" for one message and for the conversation, and for the chosen messages.
                var surface = Descendants(view).OfType<Border>().Last(element => element.Name == "EntrySurface");
                surface.ContextMenu.PlacementTarget = surface;
                surface.ContextMenu.IsOpen = true;
                Drain();
                Assert.All(surface.ContextMenu.Items.OfType<MenuItem>(), item => Assert.Equal(Visibility.Visible, item.Visibility));
                surface.ContextMenu.IsOpen = false;
                model.StartSelectingCommand.Execute(model.Entries[^1]);
                Drain();
                var add = Named<Button>(view, "AddSelectedToNotesButton");
                Assert.True(add.IsVisible);
                Assert.Same(view.FindResource("FloatingToolsSharedActionButtonStyle"), add.Style.BasedOn);
                Assert.Equal(language == ApplicationDisplayLanguage.Hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, view.FlowDirection);
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>
    /// The element whose menu a right-click on <paramref name="source"/> opens, found the way WPF
    /// finds it: the opening event is raised on the source and bubbles; an element may handle it
    /// (a text box opening its editing menu); otherwise the first element up the tree with a menu
    /// is the owner.
    /// </summary>
    private static FrameworkElement MenuOwner(FrameworkElement source)
    {
        var args = (ContextMenuEventArgs)typeof(ContextMenuEventArgs)
            .GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, [typeof(object), typeof(bool), typeof(double), typeof(double)])!
            .Invoke([source, true, -1.0, -1.0]);
        args.RoutedEvent = FrameworkElement.ContextMenuOpeningEvent;
        source.RaiseEvent(args);
        Assert.False(args.Handled); // nothing opened a menu of its own
        DependencyObject? element = source;
        while (element is not null && (element as FrameworkElement)?.ContextMenu is null) element = VisualTreeHelper.GetParent(element);
        return Assert.IsAssignableFrom<FrameworkElement>(element);
    }

    private static T Ancestor<T>(DependencyObject element, string name) where T : FrameworkElement
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T match && match.Name == name) return match;
        throw new InvalidOperationException(name + " not found");
    }

    private static void Wait(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < until) Drain();
        Assert.True(task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void Press(Button button)
    {
        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static ControllerApprovalRequest Request() =>
        new([new ControllerApprovalItem(ControllerPermissionCategory.ItemCreate, ControllerOperations.NotesAppend,
            "Add text to the end of “Journal”", "הוספת טקסט בסוף „Journal”", "milk, חלב")], canAlwaysAllow: true, @"C:\Apps\AiMenu.exe");

    private static (ControllerToolView View, Window Window, ControllerToolViewModel Model, ControllerApprovals Approvals, RecordingClipboard Clipboard)
        Create(ApplicationDisplayLanguage language, IAiMenuAssistant? assistant = null, IToolHandoff? handoff = null)
    {
        var approvals = new ControllerApprovals { Timeout = TimeSpan.FromMinutes(1) };
        var clipboard = new RecordingClipboard();
        var model = new ControllerToolViewModel(assistant ?? new UnavailableAssistant(), () => true, () => { })
        {
            Handoff = handoff,
            UiLanguage = language,
            Approvals = approvals,
            Instruction = new ControllerInstructionScope(),
            Clipboard = clipboard,
        };
        var view = new ControllerToolView { DataContext = model };
        var window = new Window { Content = view, Width = 380, Height = 560, Left = -10000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        Drain();
        return (view, window, model, approvals, clipboard);
    }

    private static T Named<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Descendants(root).OfType<T>().First(element => element.Name == name);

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

    /// <summary>
    /// Keeps the dispatcher running until <paramref name="condition"/> holds or the time is up. An answered
    /// approval completes AskAsync through the thread pool and back onto this dispatcher, so one Drain
    /// can come too early (the cause of the intermittent Light/English failure); this waits for it
    /// without blocking the thread it needs.
    /// </summary>
    private static bool PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) return false;
            Thread.Sleep(10);
            Drain();
        }

        return true;
    }

    private sealed class RecordingClipboard : IClipboardService
    {
        public string? Text { get; private set; }

        public void SetText(string text) => Text = text;
    }

    /// <summary>AI Menu answering every instruction with the same Markdown.</summary>
    private sealed class AnsweringAssistant(string answer) : IAiMenuAssistant
    {
        public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken) =>
            Task.FromResult(new AssistantCallResult(AssistantCallKind.Answered, new AssistantResponse(AssistantProtocol.Name, AssistantProtocol.Version, requestId,
                AssistantStatus.Completed, null, operation == AssistantOperations.Hello ? null : answer, null, null,
                operation == AssistantOperations.Hello ? new AssistantHello("AI Menu", "1.0", [1], AssistantOperations.All, true) : null), ""));
    }

    /// <summary>Notes that take anything (the note opened last is "Journal").</summary>
    private sealed class NotesHandoff : IToolHandoff
    {
        public NoteHandoffTarget? LastOpenedNote { get; } = new(Guid.NewGuid(), "Journal");

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, NotesContentKind kind, Guid? appendTo, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult<Guid>.Success(appendTo ?? Guid.NewGuid()));

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default) => AddToNotesAsync(text, NotesContentKind.PlainText, null, cancellationToken);
        public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("Light", ApplicationDisplayLanguage.English, "Open AI Menu")]
    [InlineData("Dark", ApplicationDisplayLanguage.Hebrew, "פתיחת AI Menu")]
    public void OpenAiMenu_IsOfferedInTheRecoveryStrip_AndShowsWhyItCouldNot(string theme, ApplicationDisplayLanguage language, string label)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var model = new ControllerToolViewModel(new UnavailableAssistant(), () => true)
            {
                UiLanguage = language,
                Launcher = new PairedAiMenuLauncher(() => null),
                OpenSettingsLink = _ => { },
            };
            var view = new ControllerToolView { DataContext = model };
            var window = new Window { Width = 330, Height = 520, Left = -10_000, Top = -10_000, ShowActivated = false, ShowInTaskbar = false, Content = view };
            try
            {
                window.Show();
                Drain();
                var open = Named<Button>(view, "OpenAiMenuButton");
                Assert.True(PumpUntil(() => open.IsVisible, TimeSpan.FromSeconds(5)));
                Assert.Equal(label, open.Content);
                Assert.Same(view.FindResource("ControllerSmallActionButtonStyle"), open.Style);
                Assert.False(Named<TextBlock>(view, "OpenAiMenuStatusText").IsVisible);

                open.Command.Execute(null);
                Assert.True(PumpUntil(() => !model.IsOpeningAiMenu && model.HasOpenAiMenuStatus, TimeSpan.FromSeconds(5)));
                Drain();

                Assert.True(Named<TextBlock>(view, "OpenAiMenuStatusText").IsVisible);
                Assert.True(Named<Button>(view, "RecoverySettingsLinkButton").IsVisible);
                SavePng(window, "open-ai-menu-" + theme);
            }
            finally
            {
                window.Close();
            }
        });

    private static void SavePng(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("FT_RENDER_DIR") is not { Length: > 0 } folder) return;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth * 2, (int)window.ActualHeight * 2, 192, 192,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render((Visual)window.Content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }

    private sealed class UnavailableAssistant : IAiMenuAssistant
    {
        public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken) =>
            Task.FromResult(new AssistantCallResult(AssistantCallKind.Unavailable, null, "not_running"));
    }
}
