using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// The Controller's floating composer and "Send to…" between it and Quick Chat's. The conversation
/// library is real (a temporary folder), the provider and AI Menu are scripted.
/// </summary>
public sealed partial class QuickChatDetachedComposerTests
{
    /// <summary>AI Menu that carries out every instruction unless a test says otherwise.</summary>
    private sealed class FakeAiMenu : IAiMenuAssistant
    {
        public Func<string, AssistantCallResult>? Answer;
        public List<string> Instructions { get; } = [];
        public List<string> Operations { get; } = [];
        public bool Down;

        public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken)
        {
            Operations.Add(operation);
            if (Down) return Task.FromResult(new AssistantCallResult(AssistantCallKind.Unavailable, null, "not_running"));
            if (operation == AssistantOperations.Hello)
                return Task.FromResult(Answered(AssistantStatus.Completed, hello: new AssistantHello("AI Menu", "1.0", [1], AssistantOperations.All, true)));
            var text = ((AssistantSubmitArguments)arguments).Text;
            Instructions.Add(text);
            return Task.FromResult(Answer?.Invoke(text)
                ?? Answered(AssistantStatus.Completed, receipt: new AssistantReceipt("Done.", AssistantOutcome.Applied, null, [])));
        }

        public static AssistantCallResult Answered(AssistantStatus status, string? code = null, AssistantReceipt? receipt = null, AssistantHello? hello = null) =>
            new(AssistantCallKind.Answered, new AssistantResponse(AssistantProtocol.Name, AssistantProtocol.Version, "x", status, code, null,
                null, receipt, hello), code ?? "");
    }

    private readonly FakeAiMenu _aiMenu = new();
    private bool _controlEnabled = true;
    private ControllerToolViewModel _controller = null!;
    private int _controllerShown;

    private async Task StartBothAsync()
    {
        await _viewModel.InitializeAsync();
        _controller = new ControllerToolViewModel(_aiMenu, () => _controlEnabled);
        _controller.ConversationShowRequested += (_, _) => _controllerShown++;
        var destinations = new ComposerDestinations(_viewModel, _controller);
        _viewModel.Destinations = destinations;
        _controller.Destinations = destinations;
    }

    private QuickChatDetachedComposerViewModel DetachController(string text)
    {
        _controller.DraftText = text;
        _controller.DetachComposerCommand.Execute(null);
        return Assert.IsType<QuickChatDetachedComposerViewModel>(_controller.DetachedComposer);
    }

    private static QuickChatDraftViewModel Add(QuickChatDetachedComposerViewModel composer, string text)
    {
        composer.AddDraftCommand.Execute(null);
        composer.ActiveDraft!.Text = text;
        return composer.ActiveDraft;
    }

    /// <summary>Two saved chats; the second is left open.</summary>
    private async Task<(Guid Alpha, Guid Beta)> TwoChatsAsync()
    {
        var alpha = await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        await _viewModel.NewChatAsync();
        var beta = await SendInPanelAsync("Beta question");
        await _provider.IdleAsync();
        return (alpha, beta);
    }

    private string? SavedDraft(Guid conversationId) => _session.Conversations.Single(summary => summary.Id == conversationId).Draft;

    private static async Task<ComposerDestination> ChooseAsync(QuickChatDetachedComposerViewModel composer, Guid? conversation)
    {
        var destination = (await composer.LoadDestinationsAsync()).Single(item => item.ConversationId == conversation);
        composer.ChooseDestinationCommand.Execute(destination);
        return destination;
    }

    // ---------------------------------------------------------------- the Controller's floating composer

    [Fact]
    public async Task Controller_DetachAndReturn_KeepTheUnsentText_AndSendNothing()
    {
        await StartBothAsync();

        var composer = DetachController("dock left");

        Assert.Equal("dock left", composer.ActiveDraft!.Text);
        Assert.Equal(string.Empty, _controller.DraftText);
        Assert.Equal("Controller", composer.AnchorTitle);
        Assert.False(_controller.SubmitCommand.CanExecute(null));
        Assert.False(_controller.DetachComposerCommand.CanExecute(null));
        Add(composer, "and go dark");

        await composer.ReturnCommand.ExecuteAsync(null);

        Assert.False(_controller.IsComposerDetached);
        Assert.Equal("Draft 1:\ndock left\n\nDraft 2:\nand go dark", _controller.DraftText);
        Assert.Equal(1, _controllerShown);
        Assert.Empty(_aiMenu.Instructions);
    }

    [Fact]
    public async Task Controller_SendFromTheFloatingComposer_IsTheOrdinarySubmission()
    {
        await StartBothAsync();
        var composer = DetachController("dock left");
        Add(composer, "open notes");
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.Equal(["dock left"], _aiMenu.Instructions);
        Assert.Equal("open notes", Assert.Single(composer.Drafts).Text);
        Assert.Contains(_controller.Entries, entry => entry.IsInstruction && entry.Text == "dock left");
        Assert.Contains(_controller.Entries, entry => entry.Text == "Done.");
        Assert.Equal(1, _controllerShown);

        await composer.SendActiveCommand.ExecuteAsync(null);
        Assert.False(_controller.IsComposerDetached);
        Assert.Equal(string.Empty, _controller.DraftText);
    }

    [Fact]
    public async Task Controller_AiMenuUnavailable_KeepsTheDraft_AndReconnectingSendsNothing()
    {
        await StartBothAsync();
        _aiMenu.Down = true;
        var composer = DetachController("dock left");

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.Equal("dock left", Assert.Single(composer.Drafts).Text);
        Assert.NotNull(composer.ErrorMessage);
        Assert.Equal(ControllerAvailability.AiMenuNotRunning, _controller.Availability);
        Assert.True(_controller.HasRecovery);
        Assert.True(_controller.RetryCommand.CanExecute(null));
        Assert.Equal(1, _controllerShown);

        _aiMenu.Down = false;
        await _controller.RetryCommand.ExecuteAsync(null);

        Assert.Equal(ControllerAvailability.Ready, _controller.Availability);
        Assert.Empty(_aiMenu.Instructions);
        Assert.Equal("dock left", Assert.Single(composer.Drafts).Text);

        await composer.SendActiveCommand.ExecuteAsync(null);
        Assert.Equal(["dock left"], _aiMenu.Instructions);
    }

    [Theory]
    [InlineData(AssistantStatus.Refused, AssistantAccessCodes.ClientNotAllowed)]
    [InlineData(AssistantStatus.Refused, "invalid_plan")]
    [InlineData(AssistantStatus.Busy, AssistantAccessCodes.RateLimited)]
    [InlineData(AssistantStatus.Unavailable, AssistantAccessCodes.IntegrationOff)]
    [InlineData(AssistantStatus.Failed, "provider_credentials")]
    [InlineData(AssistantStatus.Cancelled, null)]
    public async Task Controller_ASendThatDidNothing_KeepsTheDraft(AssistantStatus status, string? code)
    {
        await StartBothAsync();
        _aiMenu.Answer = _ => FakeAiMenu.Answered(status, code);
        var composer = DetachController("dock left");

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.Equal("dock left", Assert.Single(composer.Drafts).Text);
        Assert.NotNull(composer.ErrorMessage);
        Assert.Equal(string.Empty, _controller.DraftText);
    }

    [Fact]
    public async Task Controller_AnUnknownOutcome_IsNotOfferedAgain_AsForThePanelsOwnSend()
    {
        await StartBothAsync();
        _aiMenu.Answer = _ => new AssistantCallResult(AssistantCallKind.UnknownOutcome, null, "timeout");
        var composer = DetachController("dock left");

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.False(_controller.IsComposerDetached);
        Assert.Contains(_controller.Entries, entry => entry.IsProblem);
    }

    [Fact]
    public async Task Controller_ControlOffOrTooLong_SendsNothing_AndKeepsTheDraft()
    {
        await StartBothAsync();
        _controlEnabled = false;
        var composer = DetachController("dock left");

        await composer.SendActiveCommand.ExecuteAsync(null);

        Assert.Equal(ControllerAvailability.ControlOff, _controller.Availability);
        Assert.Empty(_aiMenu.Operations);
        Assert.Equal("dock left", composer.ActiveDraft!.Text);

        _controlEnabled = true;
        composer.ActiveDraft.Text = new string('a', AssistantProtocol.MaximumTextLength + 1);
        await composer.SendActiveCommand.ExecuteAsync(null);
        Assert.Empty(_aiMenu.Instructions);
        Assert.Contains("2000", composer.ErrorMessage);
        Assert.Equal(AssistantProtocol.MaximumTextLength + 1, composer.ActiveDraft.Text.Length);
    }

    [Fact]
    public async Task Controller_TakesNoImages_AndSaysSo()
    {
        await StartBothAsync();
        var composer = DetachController("dock left");
        _clipboard.Bytes = TestImages.Png(24, 12, 1);

        await composer.AttachClipboardImageCommand.ExecuteAsync(null);

        Assert.Equal(0, composer.ActiveDraft!.AttachmentCount);
        Assert.Contains("text only", composer.ErrorMessage);
    }

    // ---------------------------------------------------------------- Send to…

    [Fact]
    public async Task SendTo_AnotherChat_SendsOnlyThatDraft_KeepsBothSidesDrafts_AndSendStillGoesHome()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("stays for alpha");
        Add(composer, "goes to beta");
        await SwitchPanelToAsync(beta);
        _viewModel.DraftText = "beta has this unsent";           // typed there, not saved yet
        var destinations = await composer.LoadDestinationsAsync();
        Assert.Contains(destinations, item => item.IsController);
        Assert.DoesNotContain(destinations, item => item.ConversationId == alpha);

        await ChooseAsync(composer, beta);

        Assert.True(composer.IsConfirmingDestination);
        Assert.Contains("Beta question", composer.DestinationQuestion);
        Assert.False(composer.CanSendActive);
        Assert.False(composer.CanSendAll);
        Assert.Equal(2, _provider.Calls);                          // choosing sends nothing

        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.Equal(["Beta question", "goes to beta"], UserTexts(beta));
        Assert.Equal(["Alpha question"], UserTexts(alpha));
        Assert.Equal("beta has this unsent", SavedDraft(beta));
        Assert.Equal("beta has this unsent", _viewModel.DraftText);
        Assert.Equal("stays for alpha", Assert.Single(composer.Drafts).Text);
        Assert.Equal(alpha, composer.AnchorConversationId);

        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        Assert.Equal(["Alpha question", "stays for alpha"], UserTexts(alpha));
    }

    [Fact]
    public async Task SendTo_Controller_FromQuickChat_SendsOneDraft_AndLeavesTheControllersOwnDraft()
    {
        await StartBothAsync();
        await SendInPanelAsync("Alpha question");
        await _provider.IdleAsync();
        _controller.DraftText = "typed in Controller";
        var composer = await DetachAsync("keep me");
        Add(composer, "dock left");

        await ChooseAsync(composer, null);
        Assert.Equal("Send draft 2 to Controller?", composer.DestinationQuestion);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);

        Assert.Equal(["dock left"], _aiMenu.Instructions);
        // The Controller was never opened: it is checked before the instruction goes.
        Assert.Equal([AssistantOperations.Hello, AssistantOperations.Submit], _aiMenu.Operations);
        Assert.Equal("keep me", Assert.Single(composer.Drafts).Text);
        Assert.Equal("typed in Controller", _controller.DraftText);
        Assert.False(_controller.IsComposerDetached);
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task SendTo_Refused_KeepsTheSourceDraftAndTheDestinations()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        await SwitchPanelToAsync(beta);
        _viewModel.DraftText = "beta unsent";
        await SwitchPanelToAsync(alpha);
        var composer = DetachController("move me");
        var calls = _provider.Calls;

        _configurationProblem = "No key.";
        await ChooseAsync(composer, beta);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        Assert.Equal("No key.", composer.ErrorMessage);

        _configurationProblem = null;
        _library.FailMessages = true;                              // the chat cannot be saved
        await ChooseAsync(composer, beta);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        Assert.NotNull(composer.ErrorMessage);
        _library.FailMessages = false;

        _aiMenu.Down = true;
        var quick = await DetachAsync("quick draft");
        await ChooseAsync(quick, null);
        await quick.ConfirmDestinationCommand.ExecuteAsync(null);
        Assert.NotNull(quick.ErrorMessage);

        Assert.Equal("move me", Assert.Single(composer.Drafts).Text);
        Assert.Equal("quick draft", Assert.Single(quick.Drafts).Text);
        Assert.Equal("beta unsent", SavedDraft(beta));
        Assert.Equal(["Beta question"], UserTexts(beta));
        Assert.Equal(calls, _provider.Calls);
    }

    [Fact]
    public async Task SendTo_NeverOffersTheOrigin_WhateverChatIsVisible_AlsoForANewChat()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        await _viewModel.NewChatAsync();
        var composer = await DetachAsync("from a new chat");       // the origin has nothing sent yet
        var origin = composer.AnchorConversationId;

        foreach (var visible in new[] { alpha, beta })
        {
            await SwitchPanelToAsync(visible);
            var offered = (await composer.LoadDestinationsAsync()).Select(item => item.ConversationId).ToList();
            Assert.Equal([null, beta, alpha], offered);
            Assert.DoesNotContain(origin, offered);
        }

        // Once sent to, the origin is a saved chat; it is still Send's destination, not "Send to…"'s.
        Add(composer, "second");
        composer.SelectDraftCommand.Execute(composer.Drafts[0]);
        await composer.SendActiveCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        await SwitchPanelToAsync(alpha);
        Assert.Contains(_session.Conversations, summary => summary.Id == origin);
        Assert.DoesNotContain(await composer.LoadDestinationsAsync(), item => item.ConversationId == origin);
    }

    [Fact]
    public async Task RemovingImages_TouchesOnlyTheActiveDraft_AndDeletesTheirFiles()
    {
        await StartBothAsync();
        var composer = await DetachAsync("first");
        Assert.True(await PasteAsync(composer));
        Add(composer, "second");
        Assert.True(await PasteAsync(composer));
        Assert.True(await PasteAsync(composer));
        var (kept, gone) = (composer.ActiveDraft!.Attachments[1], composer.ActiveDraft.Attachments[0]);
        var other = composer.Drafts[0].Attachments[0];
        Assert.True(File.Exists(gone.RuntimePath));
        Assert.Equal("Remove images…", composer.RemoveImagesLabel);

        await composer.RemoveImageCommand.ExecuteAsync(other);       // another draft's image: not this one's to remove
        await composer.RemoveImageCommand.ExecuteAsync(gone);

        Assert.Equal([kept], composer.ActiveDraft.Attachments);
        Assert.False(File.Exists(gone.RuntimePath));
        Assert.True(File.Exists(other.RuntimePath));
        Assert.Equal("Remove image", composer.RemoveImagesLabel);
        Assert.True(await PasteAsync(composer));

        await composer.RemoveAllImagesCommand.ExecuteAsync(null);

        Assert.Empty(composer.ActiveDraft.Attachments);
        Assert.False(File.Exists(kept.RuntimePath));
        Assert.Equal("second", composer.ActiveDraft.Text);
        Assert.Equal([other], composer.Drafts[0].Attachments);
        Assert.False(composer.CanRemoveImages);
        Assert.Equal(0, _provider.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendTo_RemoveImages_KeepsTheDestinationAndText_AndSendsOnlyOnSend(bool toController)
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        _viewModel.AcceptsImages = () => false;
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("with a picture");
        Assert.True(await PasteAsync(composer));
        var picture = composer.ActiveDraft!.Attachments[0];
        var calls = _provider.Calls;
        var destination = await ChooseAsync(composer, toController ? null : beta);
        Assert.True(composer.OffersRemovingImages);
        Assert.False(composer.CanConfirmDestination);

        await composer.RemoveAllImagesCommand.ExecuteAsync(null);

        Assert.Same(destination, composer.PendingDestination);
        Assert.Equal("with a picture", composer.ActiveDraft.Text);
        Assert.False(File.Exists(picture.RuntimePath));
        Assert.Null(composer.DestinationProblem);
        Assert.False(composer.OffersRemovingImages);
        Assert.True(composer.ConfirmDestinationCommand.CanExecute(null));
        Assert.Empty(_aiMenu.Instructions);
        Assert.Equal(calls, _provider.Calls);

        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        if (toController) Assert.Equal(["with a picture"], _aiMenu.Instructions);
        else Assert.Equal([0, 0], UserAttachmentCounts(beta));
    }

    [Fact]
    public async Task SendTo_RemovingAnImageOnlyDraftsImage_LeavesNothingToSend()
    {
        await StartBothAsync();
        var composer = await DetachAsync("");
        Assert.True(await PasteAsync(composer));
        await ChooseAsync(composer, null);

        await composer.RemoveAllImagesCommand.ExecuteAsync(null);

        Assert.True(composer.IsConfirmingDestination);
        Assert.False(composer.CanConfirmDestination);
        Assert.NotNull(composer.DestinationProblem);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        Assert.Empty(_aiMenu.Instructions);
    }

    [Fact]
    public async Task SendTo_SwitchingDrafts_DropsTheQuestion_AndRemoveIsNotOfferedForOtherReasons()
    {
        await StartBothAsync();
        var composer = await DetachAsync(new string('a', 2001));
        await ChooseAsync(composer, null);
        Assert.NotNull(composer.DestinationProblem);
        Assert.False(composer.OffersRemovingImages);

        composer.AddDraftCommand.Execute(null);

        Assert.False(composer.IsConfirmingDestination);
    }

    [Fact]
    public async Task SendTo_AChat_NeverDropsTextTypedInANewChat()
    {
        await StartBothAsync();
        var (alpha, _) = await TwoChatsAsync();
        await _viewModel.NewChatAsync();
        _viewModel.DraftText = "typed in a new chat";
        var composer = DetachController("for alpha");

        await ChooseAsync(composer, alpha);

        Assert.Contains("unsent text", composer.DestinationProblem);
        Assert.False(composer.CanConfirmDestination);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        Assert.Equal("typed in a new chat", _viewModel.DraftText);
        Assert.Equal("for alpha", composer.ActiveDraft!.Text);
        Assert.Equal(["Alpha question"], UserTexts(alpha));
    }

    [Fact]
    public async Task SendTo_AChatFromTheController_DeliversTheDraft_AndClosesTheEmptiedComposer()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        var composer = DetachController("a note for alpha");

        await ChooseAsync(composer, alpha);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;

        Assert.Equal(["Alpha question", "a note for alpha"], UserTexts(alpha));
        Assert.Equal(["Beta question"], UserTexts(beta));
        Assert.False(_controller.IsComposerDetached);
        Assert.Empty(_aiMenu.Instructions);
    }

    [Fact]
    public async Task SendTo_ThatCannotTakeTheImages_SaysSoBeforeSending_AndKeepsEverything()
    {
        await StartBothAsync();
        var (alpha, beta) = await TwoChatsAsync();
        await SwitchPanelToAsync(alpha);
        var composer = await DetachAsync("with a picture");
        Assert.True(await PasteAsync(composer));
        var calls = _provider.Calls;

        await ChooseAsync(composer, null);
        Assert.Contains("text only", composer.DestinationProblem);
        Assert.False(composer.ConfirmDestinationCommand.CanExecute(null));
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        composer.CancelDestinationCommand.Execute(null);

        _viewModel.AcceptsImages = () => false;
        await ChooseAsync(composer, beta);
        Assert.Contains("doesn't accept images", composer.DestinationProblem);
        Assert.False(composer.CanConfirmDestination);
        composer.CancelDestinationCommand.Execute(null);

        Assert.Equal("with a picture", composer.ActiveDraft!.Text);
        Assert.Equal(1, composer.ActiveDraft.AttachmentCount);
        Assert.Empty(_aiMenu.Instructions);
        Assert.Equal(calls, _provider.Calls);

        _viewModel.AcceptsImages = () => true;
        await ChooseAsync(composer, beta);
        Assert.Null(composer.DestinationProblem);
        await composer.ConfirmDestinationCommand.ExecuteAsync(null);
        await _viewModel.DetachedGeneration;
        Assert.Equal([0, 1], UserAttachmentCounts(beta));
        Assert.False(_viewModel.IsComposerDetached);
    }
}
