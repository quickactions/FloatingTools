using System.Runtime.CompilerServices;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services;

/// <summary>
/// Several Quick Chat conversations side by side (on disk in a temporary folder): the upgrade
/// from the single conversation, New chat, switching, drafts, deleting, regenerate and edit.
/// The AI service is scripted; nothing reaches a provider.
/// </summary>
public sealed class QuickChatLibrarySessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    public QuickChatLibrarySessionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    private string LegacyPath => Path.Combine(_directory, JsonQuickChatStore.StorageFileName);

    [Fact]
    public async Task TheUpgrade_MovesTheSingleConversationIntoTheLibrary_AndLeavesTheOldFile()
    {
        var legacy = new QuickChatConversationState
        {
            AdditionalInstructions = "Answer briefly.",
            Messages = [User("What is DPAPI?"), Assistant("Windows data protection.")]
        };
        await new JsonQuickChatStore(LegacyPath).SaveAsync(legacy);
        var before = await File.ReadAllTextAsync(LegacyPath);

        var session = Create(out _);
        await session.InitializeAsync();

        var summary = Assert.Single(session.Conversations);
        Assert.Equal("What is DPAPI?", summary.Title);
        Assert.Equal(summary.Id, session.CurrentConversationId);
        Assert.Equal(["What is DPAPI?", "Windows data protection."], session.Messages.Select(message => message.Text));
        Assert.Equal("Answer briefly.", session.AdditionalInstructions);
        Assert.Equal(before, await File.ReadAllTextAsync(LegacyPath));
    }

    [Fact]
    public async Task NewChat_KeepsTheOldConversation_AndAnEmptyChatIsNotListed()
    {
        var session = Create(out var ai);
        await session.InitializeAsync();
        await session.SendAsync("First question");
        var first = session.CurrentConversationId;

        await session.NewChatAsync();
        await session.NewChatAsync();

        Assert.Empty(session.Messages);
        Assert.NotEqual(first, session.CurrentConversationId);
        Assert.Equal([first], session.Conversations.Select(summary => summary.Id));
        Assert.Equal(1, ai.Calls);
    }

    [Fact]
    public async Task Switching_RestoresEachConversationAndItsDraft_AcrossRestarts()
    {
        var session = Create(out _);
        await session.InitializeAsync();
        await session.SendAsync("Alpha question");
        var alpha = session.CurrentConversationId;
        await session.SaveDraftAsync("unsent alpha text");
        await session.NewChatAsync();
        await session.SendAsync("Beta question");
        var beta = session.CurrentConversationId;

        await session.SwitchToAsync(alpha);

        Assert.Equal("Alpha question", session.Messages[0].Text);
        Assert.Equal("unsent alpha text", session.CurrentDraft);
        Assert.Equal(new[] { alpha, beta }.Order(), session.Conversations.Select(summary => summary.Id).Order());
        await session.PrepareForExitAsync();

        var reopened = Create(out _);
        await reopened.InitializeAsync();
        Assert.Equal(alpha, reopened.CurrentConversationId);
        Assert.Equal("unsent alpha text", reopened.CurrentDraft);
        await reopened.SwitchToAsync(beta);
        Assert.Equal(["Beta question", "Answer 2"], reopened.Messages.Select(message => message.Text));
        Assert.Null(reopened.CurrentDraft);
    }

    [Fact]
    public async Task SwitchingWhileAnAnswerStreams_StopsItAndKeepsWhatArrived()
    {
        var session = Create(out var ai);
        await session.InitializeAsync();
        await session.SendAsync("Saved one");
        var saved = session.CurrentConversationId;
        await session.NewChatAsync();
        ai.HoldNext = true;
        var sending = session.SendAsync("Long question");
        await ai.Holding.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var streaming = session.CurrentConversationId;

        await session.SwitchToAsync(saved);
        await sending;

        Assert.False(session.IsGenerating);
        await session.SwitchToAsync(streaming);
        var partial = session.Messages[^1];
        Assert.Equal(QuickChatMessageStatus.Interrupted, partial.Status);
        Assert.Equal("Partial", partial.Text);
    }

    [Fact]
    public async Task DeletingAConversation_RemovesItsFileAndUnsharedImages_AndOpensTheNext()
    {
        var images = new LocalQuickChatImageStore(Path.Combine(_directory, "quickchat-assets"));
        var session = Create(out _, images);
        await session.InitializeAsync();
        await session.SendAsync("Keep me");
        var keep = session.CurrentConversationId;
        await session.NewChatAsync();
        var image = await images.ImportBytesAsync(PngBytes());
        await session.SendAsync("Delete me", [Attachment(image)]);
        var doomed = session.CurrentConversationId;
        var doomedFile = Path.Combine(_directory, JsonQuickChatLibrary.DirectoryName, doomed.ToString("N") + ".json");
        Assert.True(File.Exists(doomedFile));

        await session.DeleteConversationAsync(doomed);

        Assert.Equal(keep, session.CurrentConversationId);
        Assert.Equal("Keep me", session.Messages[0].Text);
        Assert.Equal([keep], session.Conversations.Select(summary => summary.Id));
        Assert.False(File.Exists(doomedFile));
        Assert.False(File.Exists(image.AbsolutePath));
    }

    [Fact]
    public async Task Regenerate_ReplacesOnlyTheLatestReply()
    {
        var session = Create(out var ai);
        await session.InitializeAsync();
        await session.SendAsync("One");
        await session.SendAsync("Two");
        var firstReply = session.Messages[1].Id;
        var latestReply = session.Messages[3].Id;

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RegenerateAsync(firstReply));
        await session.RegenerateAsync(latestReply);

        Assert.Equal(4, session.Messages.Count);
        Assert.Equal(latestReply, session.Messages[3].Id);
        Assert.Equal("Answer 3", session.Messages[3].Text);
        Assert.Equal(QuickChatMessageStatus.Completed, session.Messages[3].Status);
        Assert.Equal(3, ai.Calls);
        // The regenerated request is the conversation up to the question, without the old reply.
        Assert.Equal(["One", "Answer 1", "Two"], ai.LastConversation);
    }

    [Fact]
    public async Task EditAndResend_DropsLaterTurns_AndAsksOnceWithTheNewWording()
    {
        var session = Create(out var ai);
        await session.InitializeAsync();
        await session.SendAsync("Frist question");
        await session.SendAsync("Follow-up");
        var question = session.Messages[0].Id;

        await session.EditAndResendAsync(question, "First question");

        Assert.Equal(["First question", "Answer 3"], session.Messages.Select(message => message.Text));
        Assert.Equal(3, ai.Calls);
        Assert.Equal(["First question"], ai.LastConversation);
        Assert.Equal("First question", Assert.Single(session.Conversations).Title);
    }

    [Fact]
    public async Task EditingIsRefusedWhileAnAnswerStreams()
    {
        var session = Create(out var ai);
        await session.InitializeAsync();
        await session.SendAsync("Question");
        ai.HoldNext = true;
        var sending = session.SendAsync("Another");
        await ai.Holding.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => session.EditAndResendAsync(session.Messages[0].Id, "Changed"));

        await session.StopAsync();
        await sending;
        Assert.Equal("Question", session.Messages[0].Text);
    }

    [Fact]
    public async Task AnIndexWrittenByANewerVersion_IsNeverOverwritten()
    {
        var root = Path.Combine(_directory, JsonQuickChatLibrary.DirectoryName);
        Directory.CreateDirectory(root);
        var index = Path.Combine(root, JsonQuickChatLibrary.IndexFileName);
        var newer = JsonSerializer.Serialize(new { schemaVersion = 99, conversations = Array.Empty<object>() });
        await File.WriteAllTextAsync(index, newer);

        var session = Create(out _);
        await session.InitializeAsync();
        await session.SendAsync("Hello");
        await session.PrepareForExitAsync();

        Assert.Equal(newer, await File.ReadAllTextAsync(index));
    }

    [Fact]
    public async Task ADamagedIndex_IsRebuiltFromTheConversationFiles()
    {
        var session = Create(out _);
        await session.InitializeAsync();
        await session.SendAsync("Survivor");
        var id = session.CurrentConversationId;
        await session.PrepareForExitAsync();
        await File.WriteAllTextAsync(Path.Combine(_directory, JsonQuickChatLibrary.DirectoryName, JsonQuickChatLibrary.IndexFileName), "{ not json");

        var reopened = Create(out _);
        await reopened.InitializeAsync();

        Assert.Equal(id, reopened.CurrentConversationId);
        Assert.Equal("Survivor", reopened.Messages[0].Text);
    }

    [Theory]
    [InlineData("  Hello\n  world  ", "Hello world")]
    [InlineData("", "New chat")]
    public void Titles_AreTheStartOfTheFirstQuestion(string text, string expected)
    {
        var state = new QuickChatConversationState { Messages = [User(text)] };

        Assert.Equal(expected, JsonQuickChatLibrary.TitleOf(state));
        Assert.Equal(58, JsonQuickChatLibrary.TitleOf(new QuickChatConversationState { Messages = [User(new string('a', 100))] }).Length);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private ActiveQuickChatConversation Create(out ScriptedAi ai, IQuickChatImageStore? images = null)
    {
        ai = new ScriptedAi();
        return new ActiveQuickChatConversation(
            new JsonQuickChatLibrary(LegacyPath),
            ai,
            images ?? new LocalQuickChatImageStore(Path.Combine(_directory, "quickchat-assets")),
            publishInterval: TimeSpan.Zero);
    }

    private static QuickChatMessage User(string? text) =>
        new() { Id = Guid.NewGuid(), Role = QuickChatMessageRole.User, Text = text, CreatedAt = DateTimeOffset.UtcNow };

    private static QuickChatMessage Assistant(string text) =>
        new()
        {
            Id = Guid.NewGuid(),
            Role = QuickChatMessageRole.Assistant,
            Text = text,
            Status = QuickChatMessageStatus.Completed,
            CreatedAt = DateTimeOffset.UtcNow
        };

    private static QuickChatAttachment Attachment(ManagedQuickChatImage image) =>
        new()
        {
            Id = Guid.NewGuid(),
            Type = QuickChatAttachmentType.Image,
            AssetFileName = image.AssetFileName,
            MediaType = image.MediaType,
            Width = image.Width,
            Height = image.Height
        };

    private static byte[] PngBytes()
    {
        var pixels = new byte[4 * 2 * 2];
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 8);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Answers "Answer N"; when told to hold, streams "Partial" and waits until cancelled.</summary>
    private sealed class ScriptedAi : IQuickChatAiService
    {
        public int Calls { get; private set; }

        public bool HoldNext { get; set; }

        public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string?> LastConversation { get; private set; } = [];

        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            LastConversation = conversation.Messages
                .Where(message => message.Status is not QuickChatMessageStatus.InProgress || message.Role == QuickChatMessageRole.User)
                .Where(message => message.Role == QuickChatMessageRole.User || !string.IsNullOrEmpty(message.Text))
                .Select(message => message.Text)
                .ToList();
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
