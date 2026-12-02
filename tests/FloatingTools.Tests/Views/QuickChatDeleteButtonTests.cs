using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Glyph = System.Windows.Shapes.Path;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

/// <summary>
/// The chat list's delete button: the shared remove-item style (a symmetrical drawn X centred in
/// a square target from the size tokens, quiet at rest, the error colour on hover and keyboard
/// focus), named and explained for each chat, and still only asking — the confirmation decides.
/// Also the shared "Add to Notes" submenu every tool uses.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class QuickChatDeleteButtonTests : IDisposable
{
    private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void TheDeleteButton_IsASymmetricalCentredX_WithAComfortableTarget_AndOnlyAsks() => WpfTestApplication.Run(() =>
    {
        var library = new JsonQuickChatLibrary(System.IO.Path.Combine(_directory, JsonQuickChatStore.StorageFileName));
        var viewModel = CreateViewModel(library, "First question", "שאלה שנייה");
        viewModel.ToggleConversationListCommand.Execute(null);
        var view = new QuickChatToolView { DataContext = viewModel };
        var window = Show(view);
        try
        {
            var buttons = Descendants<Button>(view).Where(button => AutomationProperties.GetName(button).StartsWith("Delete chat ", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, buttons.Count);
            var style = (Style)view.FindResource("FloatingToolsSharedRemoveItemButtonStyle");
            foreach (var button in buttons)
            {
                Assert.Same(style, button.Style);
                Assert.Equal((double)view.FindResource("FloatingToolsSizeRowActionButton"), button.ActualWidth);
                Assert.Equal(button.ActualWidth, button.ActualHeight);
                Assert.Equal("Delete this chat (Ctrl+Z restores it)", button.ToolTip);
                Assert.True(button.Focusable);

                var glyph = Assert.Single(Descendants<Glyph>(button));
                Assert.Equal(glyph.ActualWidth, glyph.ActualHeight);                  // square
                var center = glyph.TranslatePoint(new Point(glyph.ActualWidth / 2, glyph.ActualHeight / 2), button);
                Assert.Equal(button.ActualWidth / 2, center.X, 0.6);                   // centred
                Assert.Equal(button.ActualHeight / 2, center.Y, 0.6);
                var bounds = glyph.Data.Bounds;
                Assert.Equal(bounds.Width, bounds.Height);                            // the two strokes cross at its centre

                // The row's own vertical middle.
                var row = (FrameworkElement)VisualTreeHelper.GetParent(button);
                var middle = button.TranslatePoint(new Point(0, button.ActualHeight / 2), row).Y;
                Assert.Equal(row.ActualHeight / 2, middle, 1.0);
            }

            var first = buttons[0];
            var restBrush = ((Glyph)Descendants<Glyph>(first).Single()).Stroke;
            Assert.Equal(((SolidColorBrush)view.FindResource("FloatingToolsBrushForegroundMuted")).Color, ((SolidColorBrush)restBrush).Color);
            first.Focus();
            Drain();
            Assert.True(first.IsKeyboardFocused);
            Assert.Equal(((SolidColorBrush)view.FindResource("FloatingToolsBrushStatusError")).Color,
                ((SolidColorBrush)Descendants<Glyph>(first).Single().Stroke).Color);

            first.Command.Execute(first.CommandParameter);
            Assert.True(viewModel.IsDeleteConversationConfirmationOpen);              // asks first
            Assert.Equal(2, viewModel.Conversations.Count);                           // nothing deleted yet
            viewModel.CancelDeleteConversationCommand.Execute(null);
            Assert.Equal(2, viewModel.Conversations.Count);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void AnAnswersActions_StayWhileItsAddToNotesMenuIsOpen_AndFadeWhenItCloses() => WpfTestApplication.Run(() =>
    {
        var library = new JsonQuickChatLibrary(System.IO.Path.Combine(_directory, JsonQuickChatStore.StorageFileName));
        var viewModel = CreateViewModel(library, "A question");
        var view = new QuickChatToolView { DataContext = viewModel };
        var window = Show(view);
        try
        {
            var button = Descendants<Button>(view).Single(candidate => AutomationProperties.GetName(candidate) == "Add answer to Notes" && candidate.Tag is "An answer.");
            var row = (StackPanel)VisualTreeHelper.GetParent(button);
            Assert.Equal(0, row.Opacity);                    // not hovered: hidden
            var height = row.ActualHeight;

            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Drain();
            var menu = OpenMenus().Single();
            Assert.Same(button, menu.PlacementTarget);       // anchored to the button
            Assert.True(InteractionState.GetIsMenuOpen(button));
            // The row shows (and takes clicks) while the menu is open, without the pointer over it.
            Assert.True(AnchoredMenuTests.WaitFor(() => row.Opacity == 1 && row.IsHitTestVisible), $"opacity {row.Opacity}");
            Assert.Equal(height, row.ActualHeight);          // nothing moves

            menu.IsOpen = false;
            Assert.True(AnchoredMenuTests.WaitFor(() => row.Opacity == 0 && !row.IsHitTestVisible), $"opacity {row.Opacity}");
            Assert.False(InteractionState.GetIsMenuOpen(button));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void TheHeaderMenu_OpensOverTheChatsPage_OnTheFirstClick_AndClosesAgain() => WpfTestApplication.Run(() =>
    {
        var library = new JsonQuickChatLibrary(System.IO.Path.Combine(_directory, JsonQuickChatStore.StorageFileName));
        var viewModel = CreateViewModel(library, "First question", "Second question");
        var view = new QuickChatToolView { DataContext = viewModel };
        var window = Show(view);
        try
        {
            viewModel.ToggleConversationListCommand.Execute(null);
            Drain();
            Assert.True(viewModel.IsConversationListOpen);
            var header = Descendants<ToolHeaderControl>(view).Single();

            Press(header);
            Drain();
            window.UpdateLayout();

            Assert.True(viewModel.IsHeaderExpanded);
            var content = (FrameworkElement)view.FindName("QuickChatHeaderExpandedContent");
            Assert.True(content.IsVisible);
            // Above the chats list: what is under each of its items is that item, not the list.
            foreach (var item in Descendants<Button>(content).Where(button => button.IsVisible))
            {
                var center = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), view);
                var hit = view.InputHitTest(center) as DependencyObject;
                Assert.True(IsWithin(hit, item), $"{item.ToolTip}: hit {hit?.GetType().Name}");
            }

            Press(header);
            Drain();
            Assert.False(viewModel.IsHeaderExpanded);       // no stuck state
            Assert.True(viewModel.IsConversationListOpen);  // the page it opened over is still there
            Press(header);
            Drain();
            Assert.True(viewModel.IsHeaderExpanded);        // and opens again every time
        }
        finally
        {
            window.Close();
        }
    });

    // As a press does: the button's own click, which runs its command.
    private static void Press(Button button)
    {
        var peer = (System.Windows.Automation.Peers.ButtonAutomationPeer)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(button);
        ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
        Drain();
    }

    private static IEnumerable<ContextMenu> OpenMenus() =>
        PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(source => source.CheckAccess()).Select(source => source.RootVisual).OfType<Visual>()
            .SelectMany(root => Descendants<DependencyObject>(root).Prepend(root)).OfType<ContextMenu>()
            .Where(menu => menu.IsOpen);

    private static bool IsWithin(DependencyObject? element, DependencyObject root)
    {
        for (var current = element; current is not null;
             current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (ReferenceEquals(current, root)) return true;
        return false;
    }

    [Fact]
    public void TheAddToNotesSubmenu_IsBuiltWhenItOpens_FromTheCurrentLastNote() => WpfTestApplication.Run(() =>
    {
        var last = new NoteHandoffTarget(Guid.NewGuid(), "Before");
        var source = new Source { Last = last };
        var item = new MenuItem { Header = "Add to Notes" };
        NotesDestinationMenu.SetSource(item, source);
        Assert.Single(item.Items);                               // a placeholder so the submenu can open

        source.Last = last with { Title = "Renamed" };
        item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, item));

        var choices = item.Items.Cast<MenuItem>().ToList();
        Assert.Equal(["Add to “Renamed”", "New note"], choices.Select(choice => (string)choice.Header));
        Assert.Empty(source.Added);
    });

    [Fact]
    public async Task TheSharedSource_ReadsTheTextWhenChosen_AndReportsTheOutcome()
    {
        var handoff = new RecordingHandoff();
        var text = "first";
        OperationResult<Guid>? reported = null;
        var source = new NotesDestinationSource(handoff, () => text, NotesContentKind.PlainText, result => reported = result);
        text = "second";

        await source.AddToNotesAsync(null);

        Assert.Equal(("second", NotesContentKind.PlainText, (Guid?)null), Assert.Single(handoff.Calls));
        Assert.True(reported!.Succeeded);
    }

    // ------------------------------------------------------------------ helpers

    private QuickChatViewModel CreateViewModel(JsonQuickChatLibrary library, params string[] questions) =>
        CreateViewModel(library, System.IO.Path.Combine(_directory, "assets"), null, questions);

    /// <summary>A Quick Chat whose chats were asked (one chat per question, each answered "An answer." by a fake AI).</summary>
    internal static QuickChatViewModel CreateViewModel(JsonQuickChatLibrary library, string assets, IToolHandoff? handoff, params string[] questions)
    {
        var images = new LocalQuickChatImageStore(assets);
        Wait(Task.Run(async () =>
        {
            var session = new ActiveQuickChatConversation(library, new EchoAnswers(), images, publishInterval: TimeSpan.Zero);
            await session.InitializeAsync();
            for (var index = 0; index < questions.Length; index++)
            {
                if (index > 0) await session.NewChatAsync();
                await session.SendAsync(questions[index]);
            }

            await session.PrepareForExitAsync();
        }));
        var viewModel = new QuickChatViewModel(
            new ActiveQuickChatConversation(library, new EchoAnswers(), images, publishInterval: TimeSpan.Zero),
            images,
            dispatcher: new ImmediateDispatcher(),
            toolHandoff: handoff);
        Wait(viewModel.InitializeAsync());
        return viewModel;
    }

    private static Window Show(FrameworkElement content)
    {
        var window = new Window
        {
            Content = content,
            Width = 320,
            Height = 600,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None
        };
        window.Show();
        Drain();
        window.UpdateLayout();
        Drain();
        return window;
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

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class Source : INotesDestinationSource
    {
        public NoteHandoffTarget? Last { get; set; }
        public List<Guid?> Added { get; } = [];
        public NoteHandoffTarget? LastOpenedNote => Last;

        public Task AddToNotesAsync(Guid? appendTo)
        {
            Added.Add(appendTo);
            return Task.CompletedTask;
        }
    }

    internal sealed class RecordingHandoff : IToolHandoff
    {
        public List<(string, NotesContentKind, Guid?)> Calls { get; } = [];

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, NotesContentKind kind, Guid? appendTo, CancellationToken cancellationToken = default)
        {
            Calls.Add((text, kind, appendTo));
            return Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid()));
        }

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }

    private sealed class EchoAnswers : IQuickChatAiService
    {
        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Started)
            {
                Route = new AiRoute(AiPurpose.QuickChat, AiProviderId.OpenAI, TestAi.Model)
            };
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta, "An answer.");
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed);
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
