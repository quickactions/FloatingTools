using System.Runtime.CompilerServices;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.Tests.Services.Operations;

/// <summary>
/// The AI and Quick Chat operations: reading state never exposes a key or message text, choosing
/// a model saves like Settings (and rolls back when saving fails), and sending needs the user's
/// explicit approval. Nothing here reaches a provider.
/// </summary>
public sealed class AiOperationsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    public AiOperationsTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Routes_ListEveryPurpose_WithReadiness_AndNoKeyMaterial()
    {
        using var ai = TestAi.NoNetwork(key: "sk-secret-value-1234");
        var operations = new AiOperations(ai.Client, ai.Settings, new RecordingStore(), ai.Routing);

        var routes = operations.Routes();
        var providers = operations.Providers();

        Assert.Equal(AiRouting.Purposes.Count, routes.Count);
        Assert.All(routes, route => Assert.True(route.IsReady, route.Problem));
        var openAi = providers.Single(provider => provider.Provider == AiProviderId.OpenAI);
        Assert.True(openAi.HasKey);
        Assert.False(providers.Single(provider => provider.Provider == AiProviderId.Anthropic).HasKey);
        var serialized = JsonSerializer.Serialize(new { routes, providers });
        Assert.DoesNotContain("sk-secret", serialized);
        Assert.DoesNotContain("1234", serialized);
    }

    [Fact]
    public void Routes_SayWhatIsMissing_WithoutSendingAnything()
    {
        using var ai = TestAi.NoNetwork(key: null);
        var operations = new AiOperations(ai.Client, ai.Settings, new RecordingStore(), ai.Routing);

        var quickChat = operations.Routes().Single(route => route.Purpose == AiPurpose.QuickChat);

        Assert.False(quickChat.IsReady);
        Assert.Contains("OpenAI", quickChat.Problem);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public void SelectModel_ForOneTool_SavesOnlyThatTool_AndOthersStillInherit()
    {
        using var ai = TestAi.NoNetwork();
        var store = new RecordingStore();
        var operations = new AiOperations(ai.Client, ai.Settings, store, ai.Routing);
        var changed = 0;
        ai.Routing.Changed += (_, _) => changed++;

        var result = operations.SelectModel(AiPurpose.QuickChat, AiProviderId.Anthropic, "claude-sonnet-5-5");

        Assert.True(result.Succeeded);
        Assert.Equal(AiProviderId.Anthropic, result.Value!.Provider);
        Assert.Equal("claude-sonnet-5-5", result.Value.Model);
        Assert.True(result.Value.IsOverride);
        Assert.False(result.Value.IsReady); // no Anthropic key: said, not hidden
        Assert.Equal(1, store.Saves);
        Assert.Equal(1, changed);
        var translation = operations.Routes().Single(route => route.Purpose == AiPurpose.Translation);
        Assert.Equal(AiProviderId.OpenAI, translation.Provider);
        Assert.False(translation.IsOverride);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public void SelectModel_ForTheDefault_NormalizesTheGeminiPrefix()
    {
        using var ai = TestAi.NoNetwork();
        var operations = new AiOperations(ai.Client, ai.Settings, new RecordingStore(), ai.Routing);

        var result = operations.SelectModel(null, AiProviderId.Gemini, "models/gemini-3.8-flash");

        Assert.True(result.Succeeded);
        Assert.Equal("Gemini", ai.Settings.Ai.DefaultProvider);
        Assert.Equal("gemini-3.8-flash", ai.Settings.Ai.DefaultModel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("gpt 5")]
    [InlineData("../models")]
    public void SelectModel_RefusesSomethingThatIsNotAModelIdentifier(string model)
    {
        using var ai = TestAi.NoNetwork();
        var store = new RecordingStore();
        var operations = new AiOperations(ai.Client, ai.Settings, store, ai.Routing);

        var result = operations.SelectModel(null, AiProviderId.OpenAI, model);

        Assert.Equal(OperationStatus.InvalidInput, result.Status);
        Assert.Equal(0, store.Saves);
        Assert.Equal(TestAi.Model, ai.Settings.Ai.DefaultModel);
    }

    [Fact]
    public void SelectModel_WhenSavingFails_LeavesEverythingAsItWas()
    {
        using var ai = TestAi.NoNetwork();
        var operations = new AiOperations(ai.Client, ai.Settings, new RecordingStore { Fail = true }, ai.Routing);
        var before = ai.Client.Resolve(AiPurpose.QuickChat);

        var tool = operations.SelectModel(AiPurpose.QuickChat, AiProviderId.Gemini, "gemini-3.8-flash");
        var application = operations.SelectModel(null, AiProviderId.Anthropic, "claude-opus-5-5");

        Assert.Equal(OperationStatus.Failed, tool.Status);
        Assert.Equal(OperationStatus.Failed, application.Status);
        Assert.Equal(before, ai.Client.Resolve(AiPurpose.QuickChat));
        Assert.Equal("OpenAI", ai.Settings.Ai.DefaultProvider);
        Assert.Equal(TestAi.Model, ai.Settings.Ai.DefaultModel);
        Assert.True(ai.Settings.Ai.QuickChat.IsInherited);
    }

    [Fact]
    public async Task Send_WithoutTheUsersApproval_IsRefused_AndNothingIsSent()
    {
        var (operations, session, quickChat) = CreateQuickChat();
        await session.InitializeAsync();

        var refused = await operations.SendAsync("Summarize my notes", userApproved: false);

        Assert.Equal(OperationStatus.InvalidInput, refused.Status);
        Assert.Equal(QuickChatOperations.AuthorizationRequiredMessage, refused.Message);
        Assert.Equal(0, quickChat.Calls);
        Assert.Empty(session.Messages);
    }

    [Fact]
    public async Task Send_WithApproval_AsksOnce_AndStateCarriesCountsNotText()
    {
        var (operations, session, quickChat) = CreateQuickChat();

        var sent = await operations.SendAsync("What is DPAPI?", userApproved: true);
        var state = operations.State();

        Assert.True(sent.Succeeded);
        Assert.Equal(1, quickChat.Calls);
        Assert.Equal(2, state.MessageCount);
        Assert.Equal(1, state.ConversationCount);
        Assert.False(state.IsGenerating);
        var serialized = JsonSerializer.Serialize(state);
        Assert.DoesNotContain("DPAPI", serialized);
        Assert.DoesNotContain("Answer", serialized);
    }

    [Fact]
    public async Task Send_WhenNotConfigured_SaysSo_WithoutCallingTheService()
    {
        var (operations, _, quickChat) = CreateQuickChat(configurationProblem: "Add an OpenAI API key in Settings → AI.");

        var result = await operations.SendAsync("Hello", userApproved: true);

        Assert.Equal(OperationStatus.NotConfigured, result.Status);
        Assert.Equal("Add an OpenAI API key in Settings → AI.", result.Message);
        Assert.Equal(0, quickChat.Calls);
    }

    [Fact]
    public async Task Send_RefusesEmptyText_AndASecondSendWhileAnswering()
    {
        var (operations, session, quickChat) = CreateQuickChat();
        await session.InitializeAsync();

        Assert.Equal(OperationStatus.InvalidInput, (await operations.SendAsync("   ", userApproved: true)).Status);

        quickChat.HoldNext = true;
        var first = operations.SendAsync("Long question", userApproved: true);
        await quickChat.Holding.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await operations.SendAsync("Another", userApproved: true);
        Assert.Equal(OperationStatus.Unavailable, second.Status);

        var cancelled = await operations.CancelAsync();
        Assert.True(cancelled.Value);
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, quickChat.Calls);
        Assert.False((await operations.CancelAsync()).Value); // nothing left to stop
    }

    [Fact]
    public async Task CreateConversation_KeepsTheOpenOne_AndPrepareDraftNeverSends()
    {
        var handoff = new RecordingHandoff();
        var (operations, session, quickChat) = CreateQuickChat(handoff: handoff);
        await operations.SendAsync("First", userApproved: true);
        var first = session.CurrentConversationId;

        var created = await operations.CreateConversationAsync();
        var draft = await operations.PrepareDraftAsync("Explain this paragraph");

        Assert.True(created.Succeeded);
        Assert.NotEqual(first, created.Value);
        Assert.Contains(session.Conversations, summary => summary.Id == first);
        Assert.True(draft.Succeeded);
        Assert.Equal(["Explain this paragraph"], handoff.Drafts);
        Assert.Equal(1, quickChat.Calls);
    }

    [Fact]
    public async Task Handoff_ValidatesText_AndANewNoteFromAnAnswerGoesThroughMarkdown()
    {
        var plain = new List<string>();
        var markdown = new List<string>();
        var translation = new List<string>();
        var drafts = new List<string>();
        var handoff = new ApplicationToolHandoff(
            (text, _) => { plain.Add(text); return Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid())); },
            text => { drafts.Add(text); return OperationResult<bool>.Success(true); },
            text => { translation.Add(text); return OperationResult<bool>.Success(true); },
            (text, _) => { markdown.Add(text); return Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid())); });

        Assert.True((await handoff.AddMarkdownToNotesAsync("# Title\n\n- $x^2$")).Succeeded);
        Assert.True((await handoff.OpenInTranslationAsync("שלום")).Succeeded);
        Assert.Equal(OperationStatus.InvalidInput, (await handoff.AddMarkdownToNotesAsync("  ")).Status);
        Assert.Equal(OperationStatus.InvalidInput,
            (await handoff.OpenInTranslationAsync(new string('a', ApplicationToolHandoff.MaximumHandoffLength + 1))).Status);

        Assert.Equal(["# Title\n\n- $x^2$"], markdown);
        Assert.Empty(plain);
        Assert.Equal(["שלום"], translation);
        Assert.Empty(drafts);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private (QuickChatOperations Operations, ActiveQuickChatConversation Session, ScriptedQuickChat QuickChat) CreateQuickChat(
        string? configurationProblem = null,
        IToolHandoff? handoff = null)
    {
        var quickChat = new ScriptedQuickChat();
        var session = new ActiveQuickChatConversation(
            new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName)),
            quickChat,
            new LocalQuickChatImageStore(Path.Combine(_directory, "quickchat-assets")),
            publishInterval: TimeSpan.Zero);
        var operations = new QuickChatOperations(
            session,
            handoff ?? UnavailableToolHandoff.Instance,
            () => OperationResult<bool>.Success(true),
            () => configurationProblem);
        return (operations, session, quickChat);
    }

    private sealed class RecordingStore : IAppSettingsStore
    {
        public bool Fail { get; init; }

        public int Saves { get; private set; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (Fail) return false;
            Saves++;
            return true;
        }
    }

    private sealed class RecordingHandoff : IToolHandoff
    {
        public List<string> Drafts { get; } = [];

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult<Guid>.Failure(OperationStatus.Unavailable, "Not here."));

        public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default)
        {
            Drafts.Add(text);
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default) =>
            Task.FromResult(OperationResult<bool>.Failure(OperationStatus.Unavailable, "Not here."));
    }

    /// <summary>Answers "Answer N"; when told to hold, streams "Partial" and waits until cancelled.</summary>
    private sealed class ScriptedQuickChat : IQuickChatAiService
    {
        public int Calls { get; private set; }

        public bool HoldNext { get; set; }

        public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Started)
            {
                Route = new AiRoute(AiPurpose.QuickChat, AiProviderId.OpenAI, "test-model")
            };
            if (HoldNext)
            {
                HoldNext = false;
                yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta, "Partial");
                Holding.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta, $"Answer {Calls}");
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed);
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
