using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Storage failures around a send: until the message is on disk the floating composer stays open with every
/// draft, its images and the tab that was open, and sending again sends the message once.
/// </summary>
public sealed partial class QuickChatDetachedComposerTests
{
    public enum Unsaved { Messages, List }

    private void FailWrites(Unsaved which, bool fail)
    {
        if (which == Unsaved.Messages) _library.FailMessages = fail;
        else _library.FailIndex = fail;
    }

    private async Task<QuickChatDetachedComposerViewModel> TwoDraftsWithThreeImagesEachAsync()
    {
        var composer = await DetachAsync("one");
        for (var image = 0; image < 3; image++) Assert.True(await PasteAsync(composer));
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = "two";
        for (var image = 0; image < 3; image++) Assert.True(await PasteAsync(composer));
        return composer;
    }

    [Theory]
    [InlineData(Unsaved.Messages, false, false)]
    [InlineData(Unsaved.Messages, true, false)]
    [InlineData(Unsaved.List, false, false)]
    [InlineData(Unsaved.List, true, false)]
    [InlineData(Unsaved.Messages, true, true)]
    [InlineData(Unsaved.List, false, true)]
    [InlineData(Unsaved.List, true, true)]
    public async Task AMessageThatCannotBeSaved_KeepsEveryDraftImageAndTheOpenTab_AndSendingAgainSendsItOnce(
        Unsaved which, bool sendAll, bool blankChat)
    {
        await _viewModel.InitializeAsync();
        if (!blankChat) await SendInPanelAsync("Earlier question");
        var chat = _session.CurrentConversationId;
        var earlier = UserTexts(chat);
        var shown = _viewModel.Messages.Count;
        var calls = _provider.Calls;
        var listed = _session.Conversations.ToList();
        var composer = await TwoDraftsWithThreeImagesEachAsync();
        var drafts = composer.Drafts.ToList();
        var images = composer.CombinedAttachments().Select(item => item.Id).ToList();
        composer.SelectDraftCommand.Execute(drafts[0]);
        var shows = 0;
        _viewModel.ConversationShowRequested += (_, _) => shows++;
        var send = sendAll ? composer.SendAllCommand : composer.SendActiveCommand;

        FailWrites(which, true);
        await send.ExecuteAsync(null);

        Assert.Same(composer, _viewModel.DetachedComposer);
        Assert.Equal(drafts, composer.Drafts);
        Assert.Equal(["one", "two"], composer.Drafts.Select(draft => draft.Text));
        Assert.Equal(images, composer.CombinedAttachments().Select(item => item.Id));
        Assert.All(composer.CombinedAttachments(), item => Assert.True(File.Exists(Path.Combine(_directory, "quickchat-assets", item.AssetFileName))));
        Assert.Same(drafts[0], composer.ActiveDraft);
        Assert.False(string.IsNullOrWhiteSpace(composer.ErrorMessage));
        Assert.True(composer.CanSendActive && composer.CanSendAll && !composer.IsSending);
        // Nothing of it is left behind: not on screen, not in the list, not on disk, and no request was made.
        Assert.Equal(0, shows);
        Assert.Equal(shown, _viewModel.Messages.Count);
        Assert.Equal(shown, _session.Messages.Count);
        Assert.Equal(calls, _provider.Calls);
        Assert.False(_viewModel.IsGenerating);
        Assert.Equal(listed.Select(item => (item.Id, item.Title, item.MessageCount)),
            _session.Conversations.Select(item => (item.Id, item.Title, item.MessageCount)));
        FailWrites(which, false);
        Assert.Equal(earlier, UserTexts(chat));

        await send.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.Equal([.. earlier, sendAll ? "Draft 1:\none\n\nDraft 2:\ntwo" : "one"], UserTexts(chat));
        Assert.Equal(sendAll ? 6 : 3, UserAttachmentCounts(chat)[^1]);
        Assert.Equal(calls + 1, _provider.Calls);
        Assert.Equal(1, shows);
        if (sendAll) Assert.Null(_viewModel.DetachedComposer);
        else
        {
            Assert.Null(composer.ErrorMessage);
            Assert.Same(drafts[1], Assert.Single(composer.Drafts));
            Assert.Equal(3, drafts[1].AttachmentCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhileTheMessageIsBeingSaved_TheDraftsAreStillInTheComposer(bool sendAll)
    {
        await _viewModel.InitializeAsync();
        var composer = await TwoDraftsWithThreeImagesEachAsync();
        _library.HoldNextWrite();

        var sending = (sendAll ? composer.SendAllCommand : composer.SendActiveCommand).ExecuteAsync(null);
        await _library.Waiting.Task;
        await Task.Delay(50);                                    // time for a too early hand-off to show

        Assert.False(sending.IsCompleted);
        Assert.Same(composer, _viewModel.DetachedComposer);
        Assert.Equal(["one", "two"], composer.Drafts.Select(draft => draft.Text));
        Assert.Equal([3, 3], composer.Drafts.Select(draft => draft.AttachmentCount));
        Assert.Equal(0, _provider.Calls);

        _library.Release();
        await sending;
        await _viewModel.DetachedGeneration;
        Assert.Equal(1, _provider.Calls);
        Assert.Equal(!sendAll, _viewModel.IsComposerDetached);
    }

    [Fact]
    public async Task AProviderFailureAfterTheSave_IsRetriedInTheConversation_WithoutASecondMessage()
    {
        await _viewModel.InitializeAsync();
        _provider.FailNext = true;
        var composer = await DetachAsync("asked once");
        Assert.True(await PasteAsync(composer));
        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        Assert.False(_viewModel.IsComposerDetached);
        var failed = Assert.Single(_viewModel.Messages.Where(message => message.IsAssistant));
        Assert.True(failed.CanRetry);

        await _viewModel.RetryCommand.ExecuteAsync(failed);

        Assert.Equal(["asked once"], UserTexts(_session.CurrentConversationId));
        Assert.Equal([1], UserAttachmentCounts(_session.CurrentConversationId));
        Assert.Equal(2, _viewModel.Messages.Count);
        Assert.Equal(QuickChatMessageStatus.Completed, _viewModel.Messages[1].Status);
        Assert.Equal(2, _provider.Calls);
    }

    [Fact]
    public async Task WhenTheDraftsChatCannotBeOpened_ThePanelStaysWhereItWas_AndARetryGoesToTheRightChat()
    {
        await _viewModel.InitializeAsync();
        var alpha = await SendInPanelAsync("Alpha question");
        await _viewModel.NewChatAsync();
        var beta = await SendInPanelAsync("Beta question");
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("for alpha");
        await SwitchPanelToAsync(beta);

        _library.FailIndex = true;
        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.Equal("for alpha", Assert.Single(composer.Drafts).Text);
        Assert.False(string.IsNullOrWhiteSpace(composer.ErrorMessage));
        Assert.Equal(beta, _session.CurrentConversationId);
        Assert.Equal("Beta question", _viewModel.Messages[0].Text);

        _library.FailIndex = false;
        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        Assert.Equal(["Alpha question", "for alpha"], UserTexts(alpha));
        Assert.Equal(["Beta question"], UserTexts(beta));
        Assert.Equal(["Alpha question", "for alpha"],
            _viewModel.Messages.Where(message => message.IsUser).Select(message => message.Text));
    }

    [Theory]
    [InlineData(Unsaved.Messages)]
    [InlineData(Unsaved.List)]
    public async Task ThePanelsOwnComposer_AlsoKeepsAMessageThatCannotBeSaved(Unsaved which)
    {
        await _viewModel.InitializeAsync();
        _clipboard.Bytes = TestImages.Png(24, 12, 90);
        await _viewModel.AttachClipboardImageCommand.ExecuteAsync(null);
        _viewModel.DraftText = "from the panel";

        FailWrites(which, true);
        await _viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal("from the panel", _viewModel.DraftText);
        Assert.Single(_viewModel.PendingAttachments);
        Assert.False(string.IsNullOrWhiteSpace(_viewModel.ErrorMessage));
        Assert.Empty(_viewModel.Messages);
        Assert.Equal(0, _provider.Calls);

        FailWrites(which, false);
        await _viewModel.SendCommand.ExecuteAsync(null);
        Assert.Equal(["from the panel"], UserTexts(_session.CurrentConversationId));
        Assert.Equal([1], UserAttachmentCounts(_session.CurrentConversationId));
        Assert.Equal(string.Empty, _viewModel.DraftText);
        Assert.Null(_viewModel.ErrorMessage);
    }

    [Fact]
    public async Task ADetachWhoseDraftCannotBeSaved_LeavesTheComposerInThePanel_AndCanBeRepeated()
    {
        await _viewModel.InitializeAsync();
        await SendInPanelAsync("Earlier question");
        await _session.SaveDraftAsync("unsent words");
        _viewModel.DraftText = "unsent words";

        _library.FailIndex = true;
        await _viewModel.DetachComposerCommand.ExecuteAsync(null);

        Assert.False(_viewModel.IsComposerDetached);
        Assert.Equal("unsent words", _viewModel.DraftText);
        Assert.Equal("unsent words", _session.CurrentDraft);
        Assert.False(string.IsNullOrWhiteSpace(_viewModel.ErrorMessage));

        _library.FailIndex = false;
        await _viewModel.DetachComposerCommand.ExecuteAsync(null);
        Assert.Equal("unsent words", _viewModel.DetachedComposer!.ActiveDraft!.Text);
        Assert.Equal(string.Empty, _viewModel.DraftText);
        Assert.Null(_viewModel.ErrorMessage);
    }

    [Fact]
    public async Task WordsTypedWhileADetachWaitsForStorage_MoveToTheFloatingComposerToo()
    {
        await _viewModel.InitializeAsync();
        await SendInPanelAsync("Earlier question");
        await _session.SaveDraftAsync("first");
        _viewModel.DraftText = "first";
        _library.HoldNextWrite();

        var detaching = _viewModel.DetachComposerCommand.ExecuteAsync(null);
        await _library.Waiting.Task;
        _viewModel.DraftText = "first and more";
        _library.Release();
        await detaching;

        Assert.Equal("first and more", _viewModel.DetachedComposer!.ActiveDraft!.Text);
        Assert.Equal(string.Empty, _viewModel.DraftText);
    }
}
