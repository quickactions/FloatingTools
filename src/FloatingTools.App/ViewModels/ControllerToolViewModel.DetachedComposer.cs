using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// The Controller's composer taken out of the panel (docs/quick-chat-floating-composer.md): the same
/// floating window as Quick Chat's, up to five unsent instructions. A draft sent from there goes through
/// the ordinary submission, approvals and errors, and stays unless AI Menu carried it out or answered it.
/// Like the panel's own draft, the drafts live in memory only.
/// </summary>
public sealed partial class ControllerToolViewModel : IFloatingComposerHost, IFloatingComposerSource
{
    private IRelayCommand? _detachComposerCommand;
    private IAsyncRelayCommand? _returnComposerCommand;

    private static NotesStrings Words => NotesTextSource.Instance.Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComposerDetached), nameof(DetachedComposerNotice))]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    private QuickChatDetachedComposerViewModel? _detachedComposer;

    public bool IsComposerDetached => DetachedComposer is not null;

    public string DetachedComposerNotice => IsComposerDetached ? Words.ControllerFloatingNotice : string.Empty;

    public event EventHandler? ComposerDetached;

    public event EventHandler? ConversationShowRequested;

    public ComposerDestinations? Destinations { get; set; }

    ToolId IFloatingComposerSource.Tool => ToolId.Controller;

    void IFloatingComposerSource.PrepareToShow() { }

    bool IFloatingComposerHost.IsBusy => IsWorking;

    bool IFloatingComposerHost.TakesImages => false;

    int IFloatingComposerHost.MaximumDraftLength => AssistantProtocol.MaximumTextLength;

    FloatingComposerWords IFloatingComposerHost.Words => new(
        Words.ControllerDraftsTitle, Words.ControllerReturnTip, Words.ControllerReturnName, Words.ControllerReturnNothingToSend,
        Words.ControllerFloatingWaiting);

    public IRelayCommand DetachComposerCommand => _detachComposerCommand ??= new RelayCommand(DetachComposer, () => !IsComposerDetached);

    public IAsyncRelayCommand ReturnComposerCommand => _returnComposerCommand ??= new AsyncRelayCommand(
        () => DetachedComposer is { CanReturn: true } composer
            ? ReturnDetachedComposerAsync(composer)
            : Task.CompletedTask,
        () => DetachedComposer is { CanReturn: true });

    partial void OnDetachedComposerChanged(QuickChatDetachedComposerViewModel? oldValue, QuickChatDetachedComposerViewModel? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnDetachedComposerPropertyChanged;
        if (newValue is not null) newValue.PropertyChanged += OnDetachedComposerPropertyChanged;
        DetachComposerCommand.NotifyCanExecuteChanged();
        ReturnComposerCommand.NotifyCanExecuteChanged();
    }

    private void OnDetachedComposerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuickChatDetachedComposerViewModel.CanReturn))
            ReturnComposerCommand.NotifyCanExecuteChanged();
    }

    private void DetachComposer()
    {
        if (IsComposerDetached) return;
        var composer = new QuickChatDetachedComposerViewModel(this, Guid.Empty, anchorIsBlankChat: false, "Controller", DraftText);
        DraftText = string.Empty;
        DetachedComposer = composer;
        ComposerDetached?.Invoke(this, EventArgs.Empty);
        composer.RequestFocus();
    }

    public Task ReturnDetachedComposerAsync(QuickChatDetachedComposerViewModel composer)
    {
        if (!ReferenceEquals(DetachedComposer, composer) || !composer.CanReturn) return Task.CompletedTask;
        var text = composer.CombinedText();
        if (!string.IsNullOrWhiteSpace(text))
            DraftText = string.IsNullOrWhiteSpace(DraftText) ? text : DraftText.TrimEnd() + "\n\n" + text;
        CloseDetachedComposer(composer);
        ConversationShowRequested?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task DiscardDetachedComposerAsync(QuickChatDetachedComposerViewModel composer)
    {
        CloseDetachedComposer(composer);
        return Task.CompletedTask;
    }

    public void CloseDetachedComposer(QuickChatDetachedComposerViewModel composer)
    {
        if (!ReferenceEquals(DetachedComposer, composer)) return;
        DetachedComposer = null;
        composer.Dispose();
    }

    Task<bool> IFloatingComposerHost.AttachClipboardImageToDraftAsync(QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft) =>
        Task.FromResult(false);

    // The Controller takes no images, so its drafts never hold one.
    Task IFloatingComposerHost.RemoveDraftImageAsync(QuickChatPendingAttachmentViewModel attachment) => Task.CompletedTask;

    Task<string?> IFloatingComposerHost.ShowDetachedConversationAsync(QuickChatDetachedComposerViewModel composer) =>
        Task.FromResult<string?>(null);

    public Task<IReadOnlyList<ComposerDestination>> LoadDestinationsAsync(QuickChatDetachedComposerViewModel composer) =>
        Destinations is { } destinations
            ? destinations.QuickChat.ConversationDestinationsAsync(except: null)
            : Task.FromResult<IReadOnlyList<ComposerDestination>>([]);

    Task<DetachedSendResult> IFloatingComposerHost.SendFromDetachedAsync(
        QuickChatDetachedComposerViewModel composer, string text, IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments) =>
        ReferenceEquals(DetachedComposer, composer)
            ? SubmitDraftAsync(text)
            : Task.FromResult(DetachedSendResult.Rejected(Words.ControllerNotAvailable));

    /// <summary>Why this text cannot be an instruction, known before anything is sent.</summary>
    public string? DraftProblem(string text, int imageCount) =>
        imageCount > 0 ? Words.ControllerNoImages
        : text.Trim().Length > AssistantProtocol.MaximumTextLength
            ? string.Format(Words.ControllerDraftTooLong, AssistantProtocol.MaximumTextLength)
            : null;

    /// <summary>
    /// The owner's draft from a floating composer, as an instruction of their own. The panel's composer is
    /// not touched. Accepted only when AI Menu carried it out or answered it (or it may have, and no answer
    /// came back); otherwise the caller keeps the draft, and the Controller tool shows why and what to do.
    /// </summary>
    public async Task<DetachedSendResult> SubmitDraftAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return DetachedSendResult.Rejected(Words.FloatingNothingToSend);
        if (DraftProblem(text, 0) is { } problem) return DetachedSendResult.Rejected(problem);
        if (IsWorking) return DetachedSendResult.Rejected(Words.ControllerStillWorking);

        // Progress, approvals and recovery are all in the Controller tool.
        ConversationShowRequested?.Invoke(this, EventArgs.Empty);
        if (!_controlEnabled()) Availability = ControllerAvailability.ControlOff;
        if (Availability is not ControllerAvailability.Ready)
        {
            // The Controller may not have been opened yet, or the switch turned on since. The check sends
            // no text; control off and another version need the owner's recovery step.
            await CheckAsync();
            if (Availability is ControllerAvailability.ControlOff or ControllerAvailability.VersionMismatch)
                return DetachedSendResult.Rejected(Words.ControllerDraftKept);
            if (IsWorking) return DetachedSendResult.Rejected(Words.ControllerStillWorking);
        }

        return await RunInstructionAsync(text.Trim(), fromDraft: false)
            ? DetachedSendResult.Success
            : DetachedSendResult.Rejected(Words.ControllerDraftKept);
    }
}
