using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>How a Quick Chat conversation becomes a provider-neutral request (no network).</summary>
public sealed class QuickChatRequestBuilderTests : IDisposable
{
    private static readonly AiModelCapabilities WithImages = new(SupportsImages: true, SupportsStructuredOutput: true);
    private static readonly AiModelCapabilities TextOnly = new(SupportsImages: false, SupportsStructuredOutput: true);

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "FloatingTools.Tests",
        Guid.NewGuid().ToString("N"));

    public QuickChatRequestBuilderTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task WithoutACache_EveryBuildRereadsTheImageFromDisk()
    {
        var imageStore = new CountingImageStore(_directory);
        var attachment = CreateImageAttachment("a.png");
        await File.WriteAllBytesAsync(Path.Combine(_directory, "a.png"), TestImages.Png(4, 3, 1));
        var conversation = Conversation(UserWithImage(attachment));
        var builder = new QuickChatRequestBuilder(imageStore);

        await builder.BuildAsync(conversation, WithImages);
        await builder.BuildAsync(conversation, WithImages);

        Assert.Equal(2, imageStore.GetAbsolutePathCallCount);
    }

    [Fact]
    public async Task WithACache_ASecondBuildForTheSameAttachmentDoesNotRereadTheFile()
    {
        var imageStore = new CountingImageStore(_directory);
        var cache = new QuickChatAttachmentContentCache();
        var attachment = CreateImageAttachment("a.png");
        var filePath = Path.Combine(_directory, "a.png");
        await File.WriteAllBytesAsync(filePath, TestImages.Png(4, 3, 1));
        var conversation = Conversation(UserWithImage(attachment));
        var builder = new QuickChatRequestBuilder(imageStore, cache);

        var first = await builder.BuildAsync(conversation, WithImages);

        // The second build must reuse the cache: the file it would otherwise re-read is gone.
        File.Delete(filePath);
        var second = await builder.BuildAsync(conversation, WithImages);

        Assert.Equal(Image(first), Image(second));
        Assert.Equal("image/png", Image(first).MediaType);
        Assert.Equal(Convert.ToBase64String(TestImages.Png(4, 3, 1)), Image(first).Base64Data); // within the limit: sent unchanged
        Assert.Equal((4, 3), (Image(first).PixelWidth, Image(first).PixelHeight));
    }

    [Fact]
    public async Task CachedContent_IsIdenticalToAFreshlyComputedEncode()
    {
        var cache = new QuickChatAttachmentContentCache();
        var attachment = CreateImageAttachment("a.png");
        await File.WriteAllBytesAsync(Path.Combine(_directory, "a.png"), TestImages.Png(5, 5, 10));
        var conversation = Conversation(UserWithImage(attachment));
        var cachedBuilder = new QuickChatRequestBuilder(new CountingImageStore(_directory), cache);
        var freshBuilder = new QuickChatRequestBuilder(new CountingImageStore(_directory));

        var cached = await cachedBuilder.BuildAsync(conversation, WithImages);
        var fresh = await freshBuilder.BuildAsync(conversation, WithImages);

        Assert.Equal(Image(fresh), Image(cached));
    }

    [Fact]
    public async Task TheProductInstruction_AndTheUsersOwnInstructions_AreSystemInstructions()
    {
        var conversation = Conversation(User("Hi"));
        conversation.AdditionalInstructions = "  Answer in French.  ";

        var prepared = await Builder().BuildAsync(conversation, TextOnly);

        Assert.StartsWith(QuickChatRequestBuilder.ProductInstruction, prepared.Request.SystemInstructions);
        Assert.EndsWith("Additional user instructions:\nAnswer in French.", prepared.Request.SystemInstructions);
    }

    [Fact]
    public async Task FailedAndUnfinishedAnswers_AreNotResent()
    {
        var conversation = Conversation(
            User("First"),
            Assistant("Answer"),
            User("Second"),
            Assistant("Partial", QuickChatMessageStatus.Error),
            User("Third"),
            Assistant("Streaming", QuickChatMessageStatus.InProgress));

        var prepared = await Builder().BuildAsync(conversation, TextOnly);

        Assert.Equal(["First", "Answer", "Second", "Third"], Texts(prepared));
        Assert.Equal([AiRole.User, AiRole.Assistant, AiRole.User, AiRole.User], prepared.Request.Messages.Select(message => message.Role));
        Assert.Equal(0, prepared.OmittedMessages);
    }

    [Fact]
    public async Task ALongConversation_SendsTheNewestMessagesWithinTheBudget_AndCountsTheRest()
    {
        var messages = new List<QuickChatMessage>();
        for (var index = 0; index < 10; index++)
        {
            messages.Add(User($"Question {index} " + new string('q', 9_000)));
            messages.Add(Assistant($"Answer {index} " + new string('a', 9_000)));
        }

        messages.Add(User("Latest"));
        // A 20,000-token window: a 40,000-character history budget.
        var capabilities = TextOnly with { ContextTokens = 20_000 };

        var prepared = await Builder().BuildAsync(Conversation([.. messages]), capabilities);

        var texts = Texts(prepared);
        Assert.Equal("Latest", texts[^1]);
        Assert.Equal(AiRole.User, prepared.Request.Messages[0].Role);
        Assert.True(texts.Sum(text => text.Length) <= 40_000);
        Assert.Equal(21 - prepared.Request.Messages.Count, prepared.OmittedMessages);
        Assert.True(prepared.OmittedMessages > 0);
    }

    [Fact]
    public async Task TheNewestQuestion_IsAlwaysSent_EvenBeyondTheBudget()
    {
        var huge = new string('x', QuickChatRequestBuilder.DefaultHistoryCharacterBudget + 10);

        var prepared = await Builder().BuildAsync(Conversation(User("Old"), Assistant("Reply"), User(huge)), TextOnly);

        Assert.Equal([huge], Texts(prepared));
        Assert.Equal(2, prepared.OmittedMessages);
    }

    [Fact]
    public async Task HistoryIsCappedByMessageCount()
    {
        var messages = new List<QuickChatMessage>();
        for (var index = 0; index < 40; index++)
        {
            messages.Add(User($"Q{index}"));
            messages.Add(Assistant($"A{index}"));
        }

        messages.Add(User("Latest"));

        var prepared = await Builder().BuildAsync(Conversation([.. messages]), TextOnly);

        Assert.True(prepared.Request.Messages.Count <= QuickChatRequestBuilder.MaximumHistoryMessages + 1);
        Assert.Equal(81 - prepared.Request.Messages.Count, prepared.OmittedMessages);
    }

    [Fact]
    public async Task OlderImages_GoToAnImageModelOnlyFromTheMostRecentTurns()
    {
        var messages = new List<QuickChatMessage>();
        for (var index = 0; index < 5; index++)
        {
            var name = $"{index}.png";
            await File.WriteAllBytesAsync(Path.Combine(_directory, name), TestImages.Png(2, 2, (byte)index));
            messages.Add(UserWithImage(CreateImageAttachment(name), $"Image {index}"));
            messages.Add(Assistant($"Seen {index}"));
        }

        messages.Add(User("Compare them"));

        var prepared = await Builder().BuildAsync(Conversation([.. messages]), WithImages);

        var userTurns = prepared.Request.Messages.Where(message => message.Role == AiRole.User).ToList();
        Assert.Equal(QuickChatRequestBuilder.MaximumImageTurns, userTurns.Count(message => message.HasImages));
        Assert.False(userTurns[0].HasImages);
        Assert.Contains(userTurns[0].Parts, part => part is AiTextPart { Text: QuickChatRequestBuilder.OmittedImageNote });
        Assert.True(userTurns[4].HasImages);
    }

    [Fact]
    public async Task AModelNotKnownToAcceptImages_GetsNoEarlierImages()
    {
        await File.WriteAllBytesAsync(Path.Combine(_directory, "a.png"), TestImages.Png(2, 2, 1));
        var conversation = Conversation(
            UserWithImage(CreateImageAttachment("a.png"), "What is this?"),
            Assistant("A cat."),
            User("And its color?"));

        var prepared = await Builder().BuildAsync(conversation, TextOnly);

        Assert.False(prepared.Request.HasImages);
        Assert.Contains(prepared.Request.Messages[0].Parts, part => part is AiTextPart { Text: QuickChatRequestBuilder.OmittedImageNote });
    }

    [Fact]
    public async Task AMissingImageFile_IsReportedAsAMissingManagedImage()
    {
        var conversation = Conversation(UserWithImage(CreateImageAttachment("gone.png")));

        var failure = await Assert.ThrowsAsync<QuickChatServiceException>(
            () => Builder().BuildAsync(conversation, WithImages));

        Assert.Equal(QuickChatFailureKind.MissingManagedImage, failure.FailureKind);
    }

    /// <summary>Codex closure review (spending uncertainty): an image is bounded before sending, so its cost can be reserved.</summary>
    [Theory]
    [InlineData("big.png", "image/png")]
    [InlineData("big.jpg", "image/jpeg")]
    public async Task AnImageLargerThanTheLimit_IsScaledDownToFit_InTheSameFormat_KeepingItsShape(string name, string mediaType)
    {
        await File.WriteAllBytesAsync(Path.Combine(_directory, name), name.EndsWith(".png") ? TestImages.Png(3_000, 1_000, 7) : TestImages.Jpeg(3_000, 1_000, 7));
        var cache = new QuickChatAttachmentContentCache();
        var builder = new QuickChatRequestBuilder(new CountingImageStore(_directory), cache);

        var image = Image(await builder.BuildAsync(Conversation(UserWithImage(CreateImageAttachment(name))), WithImages));

        Assert.Equal(mediaType, image.MediaType);
        Assert.Equal((1_568, 522), (image.PixelWidth, image.PixelHeight));
        Assert.True(image.HasBoundedSize);
        var decoded = TestImages.Size(Convert.FromBase64String(image.Base64Data));
        Assert.Equal((image.PixelWidth, image.PixelHeight), decoded);
        // A cached image keeps its bounded size.
        File.Delete(Path.Combine(_directory, name));
        Assert.Equal(image, Image(await builder.BuildAsync(Conversation(UserWithImage(CreateImageAttachment(name))), WithImages)));
    }

    [Fact]
    public async Task AFileThatIsNotADecodableImage_IsNotSent()
    {
        await File.WriteAllBytesAsync(Path.Combine(_directory, "a.png"), [1, 2, 3]);

        var failure = await Assert.ThrowsAsync<QuickChatServiceException>(
            () => Builder().BuildAsync(Conversation(UserWithImage(CreateImageAttachment("a.png"))), WithImages));

        Assert.Equal(QuickChatFailureKind.MissingManagedImage, failure.FailureKind);
    }

    public void Dispose()

    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private QuickChatRequestBuilder Builder() => new(new CountingImageStore(_directory));

    private static AiImagePart Image(QuickChatPreparedRequest prepared) =>
        prepared.Request.Messages.SelectMany(message => message.Parts).OfType<AiImagePart>().Single();

    private static List<string> Texts(QuickChatPreparedRequest prepared) =>
        [.. prepared.Request.Messages.Select(message => string.Concat(message.Parts.OfType<AiTextPart>().Select(part => part.Text)))];

    private static QuickChatAttachment CreateImageAttachment(string assetFileName) =>
        new()
        {
            Id = Guid.NewGuid(),
            Type = QuickChatAttachmentType.Image,
            AssetFileName = assetFileName,
            MediaType = "image/png",
            Width = 10,
            Height = 10
        };

    private static QuickChatConversationState Conversation(params QuickChatMessage[] messages) =>
        new() { Messages = [.. messages] };

    private static QuickChatMessage User(string text) =>
        new() { Id = Guid.NewGuid(), Role = QuickChatMessageRole.User, Text = text, CreatedAt = DateTimeOffset.UtcNow };

    private static QuickChatMessage UserWithImage(QuickChatAttachment attachment, string? text = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Role = QuickChatMessageRole.User,
            Text = text,
            Attachments = [attachment],
            CreatedAt = DateTimeOffset.UtcNow
        };

    private static QuickChatMessage Assistant(string text, QuickChatMessageStatus status = QuickChatMessageStatus.Completed) =>
        new()
        {
            Id = Guid.NewGuid(),
            Role = QuickChatMessageRole.Assistant,
            Text = text,
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow
        };

    private sealed class CountingImageStore(string directory) : IQuickChatImageStore
    {
        public int GetAbsolutePathCallCount { get; private set; }

        public Task<ManagedQuickChatImage> ImportFileAsync(
            string sourcePath,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ManagedQuickChatImage> ImportBytesAsync(
            ReadOnlyMemory<byte> imageBytes,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public string GetAbsolutePath(string assetFileName)
        {
            GetAbsolutePathCallCount++;
            return Path.Combine(directory, assetFileName);
        }

        public IReadOnlyList<string> GetManagedAssetFileNames() => [];

        public Task DeleteAsync(
            string assetFileName,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
