using System.Runtime.CompilerServices;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// The Quick Chat composer taken out of the panel: detaching with its text, up to five drafts, an
/// anchor to the conversation it came from, one-draft and send-all sends, returning without a send,
/// and failures that keep the drafts. The conversation library is real (a temporary folder); the
/// provider is scripted and nothing reaches the network.
/// </summary>
[Collection(FloatingTools.Tests.WpfResourceCollection.Name)]
public sealed partial class QuickChatDetachedComposerTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    private string? _configurationProblem;
    private readonly FakeClipboard _clipboard = new();
    private byte _seed;
    private FakeProvider _provider = null!;
    private ScriptedQuickChatLibrary _library = null!;
    private ActiveQuickChatConversation _session = null!;
    private QuickChatViewModel _viewModel = null!;
    private HeldDeletes _deletes = null!;

    public QuickChatDetachedComposerTests()
    {
        Directory.CreateDirectory(_directory);
        Start();
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private void Start()
    {
        _provider = new FakeProvider();
        _library = new ScriptedQuickChatLibrary(new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName)));
        _deletes = new HeldDeletes(new LocalQuickChatImageStore(Path.Combine(_directory, "quickchat-assets")));
        _session = new ActiveQuickChatConversation(
            _library,
            _provider,
            _deletes,
            publishInterval: TimeSpan.Zero);
        _viewModel = new QuickChatViewModel(
            _session,
            new LocalQuickChatImageStore(Path.Combine(_directory, "quickchat-assets")),
            clipboardImageProvider: _clipboard,
            dispatcher: new ImmediateDispatcher(),
            configurationProblem: () => _configurationProblem);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<Guid> SendInPanelAsync(string text)
    {
        _viewModel.DraftText = text;
        await _viewModel.SendCommand.ExecuteAsync(null);
        return _session.CurrentConversationId;
    }

    private async Task<QuickChatDetachedComposerViewModel> DetachAsync(string text)
    {
        _viewModel.DraftText = text;
        await _viewModel.DetachComposerCommand.ExecuteAsync(null);
        return Assert.IsType<QuickChatDetachedComposerViewModel>(_viewModel.DetachedComposer);
    }

    private IReadOnlyList<string?> UserTexts(Guid conversationId) =>
        _session.Conversations.Any(summary => summary.Id == conversationId)
            ? new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName))
                .StoreFor(conversationId).LoadAsync().GetAwaiter().GetResult()
                .Messages.Where(message => message.Role == QuickChatMessageRole.User)
                .Select(message => message.Text).ToList()
            : [];

    private IReadOnlyList<int> UserAttachmentCounts(Guid conversationId) =>
        new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName))
            .StoreFor(conversationId).LoadAsync().GetAwaiter().GetResult()
            .Messages.Where(message => message.Role == QuickChatMessageRole.User)
            .Select(message => message.Attachments.Count).ToList();

    /// <summary>Pastes a new synthetic image into the draft on screen.</summary>
    private async Task<bool> PasteAsync(QuickChatDetachedComposerViewModel composer)
    {
        _clipboard.Bytes = TestImages.Png(24, 12, ++_seed);
        var before = composer.ActiveDraft!.AttachmentCount;
        await composer.AttachClipboardImageCommand.ExecuteAsync(null);
        return composer.ActiveDraft.AttachmentCount > before;
    }

    private async Task SwitchPanelToAsync(Guid conversationId)
    {
        var item = _viewModel.Conversations.First(conversation => conversation.Id == conversationId);
        await _viewModel.SwitchConversationCommand.ExecuteAsync(item);
        Assert.Equal(conversationId, _session.CurrentConversationId);
    }

    // ---------------------------------------------------------------- detaching

    [Fact]
    public async Task Detach_MovesTheUnsentTextIntoTheFloatingComposer()
    {
        await _viewModel.InitializeAsync();

        var composer = await DetachAsync("an unsent thought");

        Assert.True(_viewModel.IsComposerDetached);
        Assert.Equal("an unsent thought", Assert.Single(composer.Drafts).Text);
        Assert.Equal(string.Empty, _viewModel.DraftText);
        Assert.False(_viewModel.CanSend);
        Assert.False(_viewModel.CanDetachComposer);
        Assert.True(composer.AnchorIsBlankChat);
        Assert.Equal(_session.CurrentConversationId, composer.AnchorConversationId);
    }

    [Fact]
    public async Task Detach_AnExistingConversationDraft_KeepsTextAndAnchorsThatConversation()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");

        var composer = await DetachAsync("follow up not sent yet");

        Assert.Equal(alpha, composer.AnchorConversationId);
        Assert.False(composer.AnchorIsBlankChat);
        Assert.Equal("Alpha question", composer.AnchorTitle);
        Assert.Equal("follow up not sent yet", composer.Drafts[0].Text);
        Assert.Equal(1, _provider.Calls);
        Assert.Null(_session.CurrentDraft);
    }

    [Fact]
    public async Task Detach_IsRefusedWhileAQuestionIsBeingEdited()
    {
        await _viewModel.InitializeAsync();
        await SendInPanelAsync("first");
        await _provider.IdleAsync();
        var question = _viewModel.Messages.First(message => message.IsUser);

        _viewModel.BeginEditMessageCommand.Execute(question);

        Assert.False(_viewModel.CanDetachComposer);
        _viewModel.CancelEditCommand.Execute(null);
        Assert.True(_viewModel.CanDetachComposer);
    }

    [Fact]
    public async Task AddDraft_StopsAtFive_FocusesTheNewDraft_AndKeepsTheOthers()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("one");
        var focusRequests = 0;
        composer.FocusRequested += (_, _) => focusRequests++;

        for (var index = 2; index <= QuickChatDetachedComposerViewModel.MaximumDraftCount; index++)
        {
            composer.AddDraftCommand.Execute(null);
            Assert.Equal(index, composer.Drafts.Count);
            Assert.Same(composer.Drafts[^1], composer.ActiveDraft);
            Assert.True(composer.ActiveDraft!.IsActive);
            composer.ActiveDraft.Text = $"text {index}";
        }

        Assert.Equal(4, focusRequests);
        Assert.False(composer.CanAddDraft);
        composer.AddDraftCommand.Execute(null);
        Assert.Equal(5, composer.Drafts.Count);
        Assert.Equal(["1", "2", "3", "4", "5"], composer.Drafts.Select(draft => draft.Label));
        Assert.Equal("one", composer.Drafts[0].Text);

        composer.SelectDraftCommand.Execute(composer.Drafts[1]);
        Assert.Equal("text 2", composer.ActiveDraft!.Text);
        Assert.Single(composer.Drafts, draft => draft.IsActive);
    }

    // ---------------------------------------------------------------- sending one draft

    [Fact]
    public async Task SendingOneOfTwoDrafts_OpensItsConversation_AndLeavesTheOtherIntact()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        var composer = await DetachAsync("first draft");
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "second draft";
        var shown = 0;
        _viewModel.ConversationShowRequested += (_, _) => shown++;
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.True(_viewModel.IsComposerDetached);
        var left = Assert.Single(composer.Drafts);
        Assert.Equal("second draft", left.Text);
        Assert.Equal(1, left.Number);
        Assert.Same(left, composer.ActiveDraft);
        Assert.Equal(["Alpha question", "first draft"], UserTexts(alpha));
        Assert.Equal(2, _provider.Calls);
        Assert.Equal(1, shown);
        Assert.Null(composer.ErrorMessage);
    }

    [Fact]
    public async Task SendingTheFinalDraft_ReturnsTheComposerToQuickChat()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("only draft");

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal(string.Empty, _viewModel.DraftText);
        Assert.Equal(["only draft"], UserTexts(_session.CurrentConversationId));
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task SendingOneDraft_KeepsTheComposerOpen_WhileAnotherTabRemains_EvenAnEmptyOne()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("has text");
        composer.AddDraftCommand.Execute(null);                 // an empty second tab
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.True(_viewModel.IsComposerDetached);
        var left = Assert.Single(composer.Drafts);
        Assert.False(left.HasContent);
        Assert.Equal(1, left.Number);
        Assert.Equal(["has text"], UserTexts(_session.CurrentConversationId));
        Assert.Equal(1, _provider.Calls);

        // That last, empty tab is now the sole empty draft: sending it only returns the composer.
        await composer.SendActiveCommand.ExecuteAsync(null);
        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task SendingTheSoleEmptyDraft_ReturnsTheComposerWithoutSending()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync(string.Empty);
        Assert.True(composer.CanSendActive);

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal(0, _provider.Calls);
        Assert.Empty(_session.Conversations);
        Assert.Equal(string.Empty, _viewModel.DraftText);
    }

    [Fact]
    public async Task AnEmptyDraftAmongSeveral_CannotBeSent()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("text");
        composer.AddDraftCommand.Execute(null);

        Assert.False(composer.CanSendActive);
        Assert.False(composer.SendActiveCommand.CanExecute(null));
        Assert.False(composer.CanSendAll);          // one draft with content is not "all"
    }

    // ---------------------------------------------------------------- send all

    [Fact]
    public async Task SendAll_JoinsTheDraftsWithTextInDisplayedOrder_AsOneMessage_AndClosesTheComposer()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("alpha");
        composer.AddDraftCommand.Execute(null);                  // draft 2 stays empty
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "gamma";

        await composer.SendAllCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.False(_viewModel.IsComposerDetached);
        var sent = Assert.Single(UserTexts(_session.CurrentConversationId));
        Assert.Equal("Draft 1:\nalpha\n\nDraft 3:\ngamma", sent);
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task SendAll_IsOfferedOnlyWithTwoDraftsThatHaveContent_ForTheButtonAndTheShortcut()
    {
        await _viewModel.InitializeAsync();

        // Zero drafts with content.
        var composer = await DetachAsync(string.Empty);
        composer.AddDraftCommand.Execute(null);
        Assert.Equal(0, composer.ContentDraftCount);
        Assert.False(composer.ShowSendAll);
        Assert.False(composer.SendAllCommand.CanExecute(null));

        // One.
        composer.Drafts[0].Text = "only this";
        Assert.Equal(1, composer.ContentDraftCount);
        Assert.False(composer.ShowSendAll);
        Assert.False(composer.SendAllCommand.CanExecute(null));
        Assert.True(composer.SendActiveCommand.CanExecute(null) || composer.ActiveDraft!.Text.Length == 0);

        // Two: the label counts exactly the drafts with content.
        composer.Drafts[1].Text = "and this";
        composer.AddDraftCommand.Execute(null);                 // a third, empty tab does not count
        Assert.Equal(2, composer.ContentDraftCount);
        Assert.True(composer.ShowSendAll);
        Assert.True(composer.SendAllCommand.CanExecute(null));
        Assert.Equal("Send all drafts (2)", composer.SendAllLabel);

        // Text that is only white space is not content.
        composer.ActiveDraft!.Text = "  \n ";
        Assert.Equal(2, composer.ContentDraftCount);
        Assert.Equal(0, _provider.Calls);
    }

    // ---------------------------------------------------------------- return

    [Fact]
    public async Task Return_CombinesTheDraftsIntoEditableText_WithoutSending()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("first");
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "second";

        await composer.ReturnCommand.ExecuteAsync(null);

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal("Draft 1:\nfirst\n\nDraft 2:\nsecond", _viewModel.DraftText);
        Assert.Equal(0, _provider.Calls);
        Assert.Empty(_session.Conversations);
        Assert.True(_viewModel.CanSend);
    }

    [Fact]
    public async Task Return_OfOneDraft_BringsBackTheTextAsWritten()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("   keep my   spacing ");

        await _viewModel.ReturnComposerCommand.ExecuteAsync(null);

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal("   keep my   spacing ", _viewModel.DraftText);
        Assert.Equal(0, _provider.Calls);
        Assert.NotNull(composer);
    }

    // ---------------------------------------------------------------- the anchor

    [Fact]
    public async Task ChangingTheVisibleConversation_DoesNotRedirectASend()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        await _viewModel.NewChatAsync();
        var beta = await SendInPanelAsync("Beta question");
        await _provider.IdleAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("for alpha");

        await SwitchPanelToAsync(beta);
        Assert.True(_viewModel.IsComposerDetached);
        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.Equal(["Alpha question", "for alpha"], UserTexts(alpha));
        Assert.Equal(["Beta question"], UserTexts(beta));
        Assert.Equal(alpha, _session.CurrentConversationId);
        Assert.False(_viewModel.IsComposerDetached);
    }

    [Fact]
    public async Task ChangingTheVisibleConversation_ThenReturning_BringsTheTextBackToTheOriginalChat()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        await _viewModel.NewChatAsync();
        var beta = await SendInPanelAsync("Beta question");
        await _provider.IdleAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("alpha thought");
        await SwitchPanelToAsync(beta);

        await composer.ReturnCommand.ExecuteAsync(null);

        Assert.Equal(alpha, _session.CurrentConversationId);
        Assert.Equal("alpha thought", _viewModel.DraftText);
        Assert.Null(_viewModel.StatusMessage);
        Assert.Equal(1 + 1, _provider.Calls);
    }

    [Fact]
    public async Task ABlankChatAnchor_IsOpenedAgainWithTheSameIdentity_WhenAnotherChatIsShowing()
    {
        await _viewModel.InitializeAsync();
        var beta = await SendInPanelAsync("Beta question");
        await _provider.IdleAsync();
        await _viewModel.NewChatAsync();
        var composer = await DetachAsync("into the new chat");
        Assert.True(composer.AnchorIsBlankChat);
        await SwitchPanelToAsync(beta);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.Equal(composer.AnchorConversationId, _session.CurrentConversationId);
        Assert.Equal(["into the new chat"], UserTexts(composer.AnchorConversationId));
        Assert.Equal(["Beta question"], UserTexts(beta));
    }

    [Fact]
    public async Task ADeletedAnchor_IsNeverReplacedSilently_AndTheDraftsAreKept()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        await _viewModel.NewChatAsync();
        var beta = await SendInPanelAsync("Beta question");
        await _provider.IdleAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("alpha thought");
        await SwitchPanelToAsync(beta);
        await _viewModel.DeleteConversationsAsync([alpha]);

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.True(_viewModel.IsComposerDetached);
        Assert.Equal("alpha thought", Assert.Single(composer.Drafts).Text);
        Assert.Contains("no longer exists", composer.ErrorMessage);
        Assert.Equal(["Beta question"], UserTexts(beta));
        Assert.Equal(2, _provider.Calls);

        await composer.ReturnCommand.ExecuteAsync(null);

        Assert.Equal("alpha thought", _viewModel.DraftText);
        Assert.Equal(beta, _session.CurrentConversationId);
        Assert.NotNull(_viewModel.StatusMessage);
    }

    // ---------------------------------------------------------------- failures and duplicates

    [Fact]
    public async Task ASendRefusedBeforeTheConversationTookIt_KeepsEveryDraft()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("one");
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "two";
        _configurationProblem = "OpenAI is not configured for Quick Chat.";

        await composer.SendAllCommand.ExecuteAsync(null);

        Assert.True(_viewModel.IsComposerDetached);
        Assert.Equal(["one", "two"], composer.Drafts.Select(draft => draft.Text));
        Assert.Equal("OpenAI is not configured for Quick Chat.", composer.ErrorMessage);
        Assert.Equal(0, _provider.Calls);
        Assert.Empty(_session.Conversations);

        // Fixing the cause and sending again works, and clears the message.
        _configurationProblem = null;
        await composer.SendAllCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task AProviderFailureAfterTheMessageWasTaken_LeavesItInTheConversationWithRetry()
    {
        await _viewModel.InitializeAsync();
        _provider.FailNext = true;
        var composer = await DetachAsync("will fail");
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "will not fail";
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        // The text is saved in the conversation (with Retry on the failed reply); the other draft stays.
        Assert.Equal(["will fail"], UserTexts(_session.CurrentConversationId));
        var reply = Assert.Single(_viewModel.Messages.Where(message => message.IsAssistant));
        Assert.Equal(QuickChatMessageStatus.Error, reply.Status);
        Assert.True(reply.CanRetry);
        Assert.Equal("will not fail", Assert.Single(composer.Drafts).Text);
        Assert.True(_viewModel.IsComposerDetached);
        Assert.False(_viewModel.IsGenerating);
    }

    [Fact]
    public async Task WhileAReplyIsBeingWritten_ASecondSendIsRefused_AndTheDraftIsKept()
    {
        await _viewModel.InitializeAsync();
        _provider.HoldNext = true;
        var composer = await DetachAsync("first");
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "second";
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        await composer.SendActiveCommand.ExecuteAsync(null);
        await _provider.Holding.Task;

        Assert.True(composer.IsWaitingForReply);
        Assert.False(composer.CanSendActive);
        var duplicate = await _viewModel.SendFromDetachedAsync(composer, "second", []);

        Assert.False(duplicate.Accepted);
        Assert.Equal("second", Assert.Single(composer.Drafts).Text);
        Assert.Equal(1, _provider.Calls);

        await _viewModel.StopCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        Assert.False(composer.IsWaitingForReply);
        Assert.True(composer.CanSendActive);
    }

    [Fact]
    public async Task TheSameDraftCannotBeSentTwice_WhileASendIsInProgress()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("once only");

        var first = composer.SendActiveCommand.ExecuteAsync(null);
        var second = composer.SendActiveCommand.ExecuteAsync(null);
        await Task.WhenAll(first, second);
        await _viewModel.DetachedGeneration;

        Assert.Equal(["once only"], UserTexts(_session.CurrentConversationId));
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task OnExit_TheDraftsAreKeptWithTheirConversation()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        var composer = await DetachAsync("unsent one");
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "unsent two";

        await _viewModel.DisposeAsync();

        Assert.Equal(alpha, _session.CurrentConversationId);
        Assert.Equal("Draft 1:\nunsent one\n\nDraft 2:\nunsent two", _session.CurrentDraft);
    }

    // ---------------------------------------------------------------- images

    [Fact]
    public async Task APastedImage_BelongsToTheActiveDraftOnly_UpToTheQuickChatLimit()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("one");
        composer.AddDraftCommand.Execute(null);                  // draft 2 is active

        Assert.True(await PasteAsync(composer));

        Assert.Empty(composer.Drafts[0].Attachments);
        Assert.Single(composer.Drafts[1].Attachments);
        Assert.True(composer.HasActiveAttachments);
        Assert.Equal("1 image attached", composer.ActiveAttachmentText);
        Assert.True(await PasteAsync(composer));
        Assert.True(await PasteAsync(composer));
        Assert.False(await PasteAsync(composer));                // the panel's limit of three per message
        Assert.Equal(QuickChatViewModel.MaximumPendingAttachmentCount, composer.Drafts[1].AttachmentCount);
        Assert.Equal("3 images attached", composer.ActiveAttachmentText);
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        Assert.False(composer.HasActiveAttachments);
    }

    [Fact]
    public async Task AnAttachmentOnlyDraft_HasContent_AndIsSentWithItsOwnImage()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync(string.Empty);
        Assert.True(await PasteAsync(composer));
        Assert.True(composer.Drafts[0].HasContent);
        Assert.False(composer.Drafts[0].HasText);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal([1], UserAttachmentCounts(_session.CurrentConversationId));
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task SendingOneDraft_SendsOnlyItsOwnImages_AndTheOtherKeepsItsOwn()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("first");
        Assert.True(await PasteAsync(composer));
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "second";
        Assert.True(await PasteAsync(composer));
        Assert.True(await PasteAsync(composer));
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.Equal([1], UserAttachmentCounts(_session.CurrentConversationId));
        var left = Assert.Single(composer.Drafts);
        Assert.Equal("second", left.Text);
        Assert.Equal(2, left.AttachmentCount);
        Assert.True(_viewModel.IsComposerDetached);
    }

    [Fact]
    public async Task SendAll_WithMixedDrafts_JoinsTextInTabOrder_AndCarriesEveryImage_ClosingTheComposer()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("alpha");              // 1: text + image
        Assert.True(await PasteAsync(composer));
        composer.AddDraftCommand.Execute(null);                 // 2: image only
        Assert.True(await PasteAsync(composer));
        composer.AddDraftCommand.Execute(null);                 // 3: empty, skipped
        composer.AddDraftCommand.Execute(null);                 // 4: text only
        composer.ActiveDraft!.Text = "delta";
        var ids = composer.CombinedAttachments().Select(item => item.Id).ToList();
        Assert.Equal(3, composer.ContentDraftCount);
        Assert.Equal("Send all drafts (3)", composer.SendAllLabel);

        await composer.SendAllCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal(["Draft 1:\nalpha\n\nDraft 4:\ndelta"], UserTexts(_session.CurrentConversationId));
        Assert.Equal([2], UserAttachmentCounts(_session.CurrentConversationId));
        Assert.Equal(1, _provider.Calls);
        Assert.Equal(2, ids.Count);
    }

    [Fact]
    public async Task Return_PreservesTheImagesOfEveryDraft_InTabOrder_WithoutSending()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("alpha");
        Assert.True(await PasteAsync(composer));
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "beta";
        Assert.True(await PasteAsync(composer));
        var expected = composer.CombinedAttachments().Select(item => item.Id).ToList();

        await composer.ReturnCommand.ExecuteAsync(null);

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal("Draft 1:\nalpha\n\nDraft 2:\nbeta", _viewModel.DraftText);
        Assert.Equal(expected, _viewModel.PendingAttachments.Select(item => item.Id).ToList());
        Assert.Equal(0, _provider.Calls);
        Assert.Empty(_session.Conversations);
    }

    [Fact]
    public async Task ARefusedSend_KeepsTheTextAndTheImagesOfEveryDraft()
    {
        await _viewModel.InitializeAsync();
        var composer = await DetachAsync("one");
        Assert.True(await PasteAsync(composer));
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "two";
        Assert.True(await PasteAsync(composer));
        _configurationProblem = "OpenAI is not configured for Quick Chat.";

        await composer.SendActiveCommand.ExecuteAsync(null);
        await composer.SendAllCommand.ExecuteAsync(null);

        Assert.True(_viewModel.IsComposerDetached);
        Assert.Equal(["one", "two"], composer.Drafts.Select(draft => draft.Text));
        Assert.Equal([1, 1], composer.Drafts.Select(draft => draft.AttachmentCount));
        Assert.Equal(0, _provider.Calls);
        Assert.Empty(_session.Conversations);
    }

    [Fact]
    public async Task ThePanelPreview_ShowsTheOpenDraftsImages_OnlyUnderTheirOwnConversation()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _viewModel.NewChatAsync();
        var beta = await SendInPanelAsync("Beta question");
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("for alpha");
        Assert.True(await PasteAsync(composer));
        Assert.True(_viewModel.HasDetachedPreview);                      // the panel shows alpha: preview shown

        await SwitchPanelToAsync(beta);
        Assert.Empty(_viewModel.DetachedPreviewAttachments);             // never under an unrelated conversation
        Assert.False(_viewModel.HasDetachedPreview);

        await SwitchPanelToAsync(alpha);
        var preview = Assert.Single(_viewModel.DetachedPreviewAttachments);
        Assert.Same(composer.Drafts[0].Attachments[0], preview);

        // Another draft is open: its images are the ones previewed.
        composer.AddDraftCommand.Execute(null);
        Assert.False(_viewModel.HasDetachedPreview);
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        Assert.True(_viewModel.HasDetachedPreview);

        // The preview's own remove action takes the image out of that draft.
        await _viewModel.RemovePendingAttachmentCommand.ExecuteAsync(preview);
        Assert.Empty(composer.Drafts[0].Attachments);
        Assert.False(_viewModel.HasDetachedPreview);
    }

    [Fact]
    public async Task Detach_IsRefusedWhileTheComposerHoldsImages_AndRaisesComposerDetachedOtherwise()
    {
        await _viewModel.InitializeAsync();
        _clipboard.Bytes = TestImages.Png(24, 12, 7);
        await _viewModel.AttachClipboardImageCommand.ExecuteAsync(null);
        Assert.False(_viewModel.CanDetachComposer);
        await _viewModel.RemovePendingAttachmentAsync(_viewModel.PendingAttachments[0]);

        var raised = 0;
        _viewModel.ComposerDetached += (_, _) => raised++;
        await DetachAsync("x");
        Assert.Equal(1, raised);
    }

    // ---------------------------------------------------------------- fakes

    private sealed class FakeClipboard : IClipboardImageProvider
    {
        public byte[]? Bytes { get; set; }

        public byte[]? GetPngImage() => Bytes;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }

    private sealed class FakeProvider : IQuickChatAiService
    {
        private TaskCompletionSource _idle = Completed();

        public int Calls { get; private set; }

        public bool FailNext { get; set; }

        public bool HoldNext { get; set; }

        public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task IdleAsync() => _idle.Task;

        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            await Task.Yield();
            if (FailNext)
            {
                FailNext = false;
                throw new QuickChatServiceException(QuickChatFailureKind.Provider, "The provider could not answer.");
            }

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

        public Task<string> GetResponseAsync(
            QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        private static TaskCompletionSource Completed()
        {
            var source = new TaskCompletionSource();
            source.SetResult();
            return source;
        }
    }
}
