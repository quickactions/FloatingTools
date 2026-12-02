using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Renders Quick Chat and Settings → AI for manual visual acceptance into
/// FLOATINGTOOLS_ACCEPTANCE_DIR: Light and Dark, Standard, Large and top dock, English and
/// Hebrew interface direction. Opt-in: does nothing otherwise. The conversation is synthetic;
/// nothing reaches a provider and no key is involved.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed class QuickChatAcceptanceRenders(ITestOutputHelper output) : IDisposable
{
    private const double PanelHeight = 760;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    private const string Answer = """
        ## Bayes' rule

        For events with \(P(B) > 0\):

        \[
        P(A \mid B) = \frac{P(B \mid A)\,P(A)}{P(B)}
        \]

        - **Prior** \(P(A)\): before the evidence
        - *Likelihood*: how well \(A\) explains \(B\)

        Windows מאפשר לחשב את זה בקלות, וזו שורה שרובה בעברית עם מילה אחת באנגלית.

        | Term | Meaning |
        |---|---|
        | \(P(A)\) | prior |
        | \(P(A \mid B)\) | posterior |

        ```python
        def posterior(prior, likelihood, evidence):
            return likelihood * prior / evidence
        ```

        See https://en.wikipedia.org/wiki/Bayes%27_theorem for more.
        """;

    [Fact]
    public void WriteRenders()
    {
        var folder = Environment.GetEnvironmentVariable("FLOATINGTOOLS_ACCEPTANCE_DIR");
        if (string.IsNullOrWhiteSpace(folder)) { output.WriteLine("Skipped: set FLOATINGTOOLS_ACCEPTANCE_DIR."); return; }
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(_directory);

        // Two saved conversations; the second is open and holds the answer above.
        var library = new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName));
        Task.Run(async () =>
        {
            var session = new ActiveQuickChatConversation(library, new ScriptedAnswers(), new LocalQuickChatImageStore(Path.Combine(_directory, "assets")), publishInterval: TimeSpan.Zero);
            await session.InitializeAsync();
            await session.SendAsync("מה זה DPAPI?");
            await session.NewChatAsync();
            await session.SendAsync("Explain Bayes' rule with a formula, a table and a short code example.");
            await session.PrepareForExitAsync();
        }).Wait(TimeSpan.FromSeconds(30));

        foreach (var (theme, width, top, rtl, page) in new[]
        {
            ("Dark", 300.0, false, false, "chat"),
            ("Light", 300.0, false, false, "chat"),
            ("Dark", 560.0, false, true, "chat"),
            ("Light", 720.0, true, false, "chat"),
            ("Dark", 300.0, false, true, "chats"),
            ("Light", 300.0, false, false, "menu"),
            ("Dark", 300.0, false, false, "settings"),
        })
        {
            WpfTestApplication.RunInTheme(theme, () => RenderQuickChat(folder, library, theme, width, top, rtl, page));
        }

        foreach (var (theme, width, rtl) in new[] { ("Dark", 300.0, false), ("Light", 560.0, false), ("Dark", 300.0, true) })
        {
            WpfTestApplication.RunInTheme(theme, () => RenderAiSettings(folder, theme, width, rtl));
        }

        foreach (var file in Directory.GetFiles(folder, "*.png")) output.WriteLine(file);
    }

    private void RenderQuickChat(string folder, JsonQuickChatLibrary library, string theme, double width, bool top, bool rtl, string page)
    {
        using var ai = TestAi.NoNetwork();
        var aiSettings = new AiSettingsViewModel(ai.Settings, new NoOpStore(), ai.Routing, ai.Client, new ImmediateDispatcher());
        var session = new ActiveQuickChatConversation(library, new ScriptedAnswers(), new LocalQuickChatImageStore(Path.Combine(_directory, "assets")), publishInterval: TimeSpan.Zero);
        var viewModel = new QuickChatViewModel(
            session,
            new LocalQuickChatImageStore(Path.Combine(_directory, "assets")),
            dispatcher: new ImmediateDispatcher(),
            settings: new QuickChatSettingsViewModel(aiSettings.RouteFor(AiPurpose.QuickChat)),
            toolHandoff: UnavailableToolHandoff.Instance);
        Wait(viewModel.InitializeAsync());
        // Quick Chat keeps a left-to-right shell; "he" opens the Hebrew conversation instead.
        if (rtl) Wait(viewModel.SwitchConversationCommand.ExecuteAsync(viewModel.Conversations.First(item => item.Title.StartsWith("מה", StringComparison.Ordinal))));
        switch (page)
        {
            case "chats": viewModel.ToggleConversationListCommand.Execute(null); break;
            case "menu": viewModel.ToggleHeaderCommand.Execute(null); break;
            case "settings": viewModel.OpenSettingsCommand.Execute(null); break;
        }

        var view = new QuickChatToolView { DataContext = viewModel };
        view.SetTopDocked(top);
        Save(folder, $"quickchat-{page}-{theme}-{(top ? "top" : width >= 500 ? "large" : "standard")}-{(rtl ? "he" : "en")}.png",
            view, width, top ? PanelSizeCalculator.TopLargeHeight : PanelHeight);
    }

    private static void RenderAiSettings(string folder, string theme, double width, bool rtl)
    {
        using var ai = TestAi.For(AiProviderId.OpenAI, (_, _) => throw new Xunit.Sdk.XunitException("No request may be sent."), key: "sk-acceptance-render-0000abcd");
        ai.Settings.Ai.NotesFormula.Provider = "Anthropic";
        ai.Settings.Ai.NotesFormula.Model = "claude-sonnet-5-5";
        var viewModel = new AiSettingsViewModel(ai.Settings, new NoOpStore(), ai.Routing, ai.Client, new ImmediateDispatcher());
        viewModel.ToggleToolRoutesCommand.Execute(null);
        var view = new AiSettingsView { DataContext = viewModel, FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        var host = new System.Windows.Controls.ScrollViewer { Content = view, Padding = new Thickness(14, 8, 14, 8) };
        host.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "FloatingToolsBrushSurfaceBase");
        Save(folder, $"ai-settings-{theme}-{(width >= 500 ? "large" : "standard")}-{(rtl ? "he" : "en")}.png", host, width, 1100);
    }

    private static void Save(string folder, string name, FrameworkElement content, double width, double height)
    {
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None
        };
        window.SetResourceReference(Window.BackgroundProperty, "FloatingToolsBrushSurfaceBase");
        try
        {
            window.Show();
            Drain();
            window.UpdateLayout();
            Drain();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(folder, name));
            encoder.Save(stream);
        }
        finally
        {
            window.Close();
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

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class NoOpStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }

    private sealed class ScriptedAnswers : IQuickChatAiService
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
            var question = conversation.Messages.Last(message => message.Role == QuickChatMessageRole.User).Text ?? string.Empty;
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta,
                question.StartsWith("Explain", StringComparison.Ordinal)
                    ? Answer
                    : "DPAPI היא שכבת ההצפנה של Windows שמגינה על מפתחות **לכל משתמש**; FloatingTools שומרת כך מפתח לכל ספק.");
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed);
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
