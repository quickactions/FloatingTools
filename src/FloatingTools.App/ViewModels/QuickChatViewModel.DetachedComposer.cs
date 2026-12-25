using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

// The composer taken out of the panel (docs/quick-chat-floating-composer.md): its drafts live in a
// QuickChatDetachedComposerViewModel; this file is the only place that talks to the conversation for it.
public partial class QuickChatViewModel : IFloatingComposerHost, IFloatingComposerSource
{
    private bool _detachedSendActive;
    private Task _detachedGeneration = Task.CompletedTask;

    private static NotesStrings Words => NotesTextSource.Instance.Text;

    public ComposerDestinations? Destinations { get; set; }

    /// <summary>Whether the model Quick Chat uses now takes images (asked before "Send to…" takes one there).</summary>
    public Func<bool> AcceptsImages { get; set; } = () => true;

    Models.ToolId IFloatingComposerSource.Tool => Models.ToolId.QuickChat;

    void IFloatingComposerSource.PrepareToShow() => BackToChatCommand.Execute(null);

    bool IFloatingComposerHost.IsBusy => IsGenerating;

    bool IFloatingComposerHost.TakesImages => true;

    int IFloatingComposerHost.MaximumDraftLength => 0;

    FloatingComposerWords IFloatingComposerHost.Words => new(
        Words.QuickChatDraftsTitle, Words.FloatingReturnTip, Words.FloatingReturnName, Words.FloatingReturnNothingToSend,
        Words.FloatingWaitingForReply);

    Task<bool> IFloatingComposerHost.AttachClipboardImageToDraftAsync(QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft) =>
        AttachClipboardImageToDraftAsync(composer, draft);

    Task IFloatingComposerHost.RemoveDraftImageAsync(QuickChatPendingAttachmentViewModel attachment) =>
        RemovePendingAttachmentAsync(attachment);

    Task<string?> IFloatingComposerHost.ShowDetachedConversationAsync(QuickChatDetachedComposerViewModel composer) =>
        ShowDetachedConversationAsync(composer);

    Task<DetachedSendResult> IFloatingComposerHost.SendFromDetachedAsync(
        QuickChatDetachedComposerViewModel composer, string text, IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments) =>
        SendFromDetachedAsync(composer, text, attachments);

    Task IFloatingComposerHost.ReturnDetachedComposerAsync(QuickChatDetachedComposerViewModel composer) =>
        ReturnDetachedComposerAsync(composer);

    Task IFloatingComposerHost.DiscardDetachedComposerAsync(QuickChatDetachedComposerViewModel composer) =>
        DiscardDetachedComposerAsync(composer);

    void IFloatingComposerHost.CloseDetachedComposer(QuickChatDetachedComposerViewModel composer) => CloseDetachedComposer(composer);

    async Task<IReadOnlyList<ComposerDestination>> IFloatingComposerHost.LoadDestinationsAsync(QuickChatDetachedComposerViewModel composer)
    {
        if (Destinations is null) return [];
        var chats = await ConversationDestinationsAsync(composer.AnchorConversationId);
        return [new ComposerDestination(null, "Controller"), .. chats];
    }

    /// <summary>The saved conversations "Send to…" can name, most recent first.</summary>
    internal async Task<IReadOnlyList<ComposerDestination>> ConversationDestinationsAsync(Guid? except)
    {
        if (!SupportsConversations) return [];
        try
        {
            if (!IsInitialized) await InitializeAsync();      // Quick Chat was not opened yet in this session
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return _session.Conversations
            .Where(summary => summary.Id != except)
            .Select(summary => new ComposerDestination(summary.Id,
                string.IsNullOrWhiteSpace(summary.Title) ? Words.FloatingNewChat : summary.Title))
            .ToList();
    }

    /// <summary>Why a draft cannot be taken to a conversation, known before anything is sent.</summary>
    internal string? DraftProblem(Guid conversationId, int imageCount)
    {
        if (IsEditingMessage) return Words.FloatingDestinationEditing;
        // A chat with nothing sent is not saved: opening another one would drop what is typed in it.
        if (conversationId != _session.CurrentConversationId && !string.IsNullOrWhiteSpace(DraftText)
            && _session.Conversations.All(summary => summary.Id != _session.CurrentConversationId))
            return Words.FloatingNewChatHasText;
        if (imageCount > MaximumPendingAttachmentCount) return string.Format(Words.FloatingTooManyImages, MaximumPendingAttachmentCount);
        return imageCount > 0 && !AcceptsImages() ? Words.FloatingModelNoImages : null;
    }

    /// <summary>One draft from a floating composer into a saved conversation the owner picked.</summary>
    internal async Task<DetachedSendResult> SendDraftToConversationAsync(
        Guid conversationId, string text, IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments)
    {
        if (_disposed) return DetachedSendResult.Rejected(Words.FloatingNotAvailable);
        if (DraftProblem(conversationId, attachments.Count) is { } problem) return DetachedSendResult.Rejected(problem);
        return await SendToConversationAsync(conversationId, createIfMissing: false, text, attachments);
    }

    /// <summary>The floating composer, or null while the composer is in the panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsComposerDetached))]
    [NotifyPropertyChangedFor(nameof(CanDetachComposer))]
    [NotifyPropertyChangedFor(nameof(DetachedComposerNotice))]
    private QuickChatDetachedComposerViewModel? _detachedComposer;

    public bool IsComposerDetached => DetachedComposer is not null;

    /// <summary>
    /// A composer with attached images or a question being edited cannot float: both belong to the
    /// panel's composer and would be left behind where they cannot be seen.
    /// </summary>
    public bool CanDetachComposer =>
        !_disposed && IsInitialized && !IsComposerDetached && !IsEditingMessage && PendingAttachments.Count == 0;

    /// <summary>The line shown in the panel in place of the composer.</summary>
    public string DetachedComposerNotice => DetachedComposer is { } composer
        ? string.Format(Words.FloatingNotice, composer.AnchorTitle)
        : string.Empty;

    /// <summary>
    /// The images of the floating draft that is open, shown in the panel's preview area — only while
    /// the panel shows the conversation the drafts belong to, never under another one.
    /// </summary>
    public ObservableCollection<QuickChatPendingAttachmentViewModel> DetachedPreviewAttachments { get; } = [];

    public bool HasDetachedPreview => DetachedPreviewAttachments.Count > 0;

    public IAsyncRelayCommand DetachComposerCommand => _detachComposerCommand ??= new AsyncRelayCommand(
        () => DetachComposerAsync(authority: null), () => CanDetachComposer);

    public IAsyncRelayCommand ReturnComposerCommand => _returnComposerCommand ??= new AsyncRelayCommand(
        () => DetachedComposer is { CanReturn: true } composer
            ? ReturnDetachedComposerAsync(composer)
            : Task.CompletedTask,
        () => DetachedComposer is { CanReturn: true });

    private IAsyncRelayCommand? _detachComposerCommand;
    private IAsyncRelayCommand? _returnComposerCommand;

    /// <summary>Raised when a draft was sent, or the drafts returned, and the panel should show the conversation.</summary>
    public event EventHandler? ConversationShowRequested;

    /// <summary>Raised once the composer has been detached: the panel can step aside for the floating window.</summary>
    public event EventHandler? ComposerDetached;

    /// <summary>Completes when the reply of the last message sent from the floating composer is over.</summary>
    internal Task DetachedGeneration => _detachedGeneration;

    /// <summary>
    /// Takes the composer out of the panel. Its text moves in one step on the UI thread, after the wait for
    /// storage; a Controller step's <paramref name="authority"/> is asked again right there, and if it ended
    /// (OperationCanceledException) nothing has left the panel. False when the composer stays in the panel.
    /// </summary>
    internal async Task<bool> DetachComposerAsync(ControllerStepAuthority? authority)
    {
        if (!CanDetachComposer) return false;
        var anchorId = _session.CurrentConversationId;
        var savedDraft = _session.CurrentDraft;

        // The text is about to live in the floating composer; the conversation's saved draft is cleared
        // so that returning does not bring it back twice.
        try
        {
            await _session.SaveDraftAsync(string.Empty);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            _dispatcher.Invoke(() => ErrorMessage = Words.FloatingNotDetached);
            return false;
        }

        var detached = false;
        try
        {
            _dispatcher.Invoke(() =>
            {
                authority?.ThrowIfRevoked();
                // The wait may have changed what is in the panel: another chat, an image, an edit.
                if (!CanDetachComposer || _session.CurrentConversationId != anchorId) return;
                var summary = _session.Conversations.FirstOrDefault(item => item.Id == anchorId);
                var composer = new QuickChatDetachedComposerViewModel(
                    this,
                    anchorId,
                    anchorIsBlankChat: summary is null,
                    summary?.Title ?? string.Empty,
                    DraftText);
                detached = true;
                ErrorMessage = null;
                ErrorSettingsLink = null;
                ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                DraftText = string.Empty;
                DetachedComposer = composer;
                RefreshComposerState();
                RefreshDetachedPreview();
                ComposerDetached?.Invoke(this, EventArgs.Empty);
                composer.RequestFocus();
            });
        }
        finally
        {
            if (!detached) await PutBackSavedDraftAsync(anchorId, savedDraft);
        }

        return detached;
    }

    /// <summary>The composer stayed in the panel after all: its saved draft is as it was, unless something newer was saved.</summary>
    private async Task PutBackSavedDraftAsync(Guid conversationId, string? savedDraft)
    {
        if (IsComposerDetached || _session.CurrentConversationId != conversationId
            || !string.IsNullOrEmpty(_session.CurrentDraft)) return;
        try
        {
            await _session.SaveDraftAsync(savedDraft);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            // The text is still in the panel's composer, which saves it again when the chat changes or the app closes.
        }
    }

    // ---------------------------------------------------------------- images in a draft

    /// <summary>Pastes the clipboard's image into a draft, with the panel's own image import and limit.</summary>
    internal async Task<bool> AttachClipboardImageToDraftAsync(
        QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft)
    {
        if (!CanAttachToDraft(composer, draft)) return false;
        var pngBytes = _clipboardImageProvider.GetPngImage();
        if (pngBytes is null || pngBytes.Length == 0) return false;
        var managed = await _imageStore.ImportBytesAsync(pngBytes);
        return await AddImportedImageToDraftAsync(composer, draft, managed);
    }

    internal async Task<bool> AttachImageFileToDraftAsync(
        QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft, string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!CanAttachToDraft(composer, draft)) return false;
        var managed = await _imageStore.ImportFileAsync(sourcePath);
        return await AddImportedImageToDraftAsync(composer, draft, managed);
    }

    private bool CanAttachToDraft(QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft) =>
        !_disposed && ReferenceEquals(DetachedComposer, composer) && composer.Drafts.Contains(draft) && draft.CanAttach;

    private async Task<bool> AddImportedImageToDraftAsync(
        QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft, ManagedQuickChatImage managed)
    {
        var pending = CreatePendingAttachment(managed);
        var added = false;
        _dispatcher.Invoke(() =>
        {
            // The draft may have been sent or the composer closed while the image was being read.
            if (CanAttachToDraft(composer, draft))
            {
                draft.Attachments.Add(pending);
                added = true;
            }
        });

        if (!added) await _session.DeleteUnsentAttachmentAsync(managed.AssetFileName);
        return added;
    }

    /// <summary>Brings the originating conversation (and so the draft's image preview) into the panel.</summary>
    internal async Task<string?> ShowDetachedConversationAsync(QuickChatDetachedComposerViewModel composer)
    {
        if (!ReferenceEquals(DetachedComposer, composer)) return Words.FloatingNotAvailable;
        if (composer.AnchorConversationId != _session.CurrentConversationId)
        {
            if (IsGenerating || _detachedSendActive) return Words.FloatingWaitForReply;
            try
            {
                if (!await OpenDetachedAnchorAsync(composer)) return Words.FloatingAnchorGone;
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
            {
                return Words.FloatingAnchorNotOpened;
            }
        }

        _dispatcher.Invoke(() => ConversationShowRequested?.Invoke(this, EventArgs.Empty));
        return null;
    }

    private void RefreshDetachedPreview()
    {
        _dispatcher.Invoke(() =>
        {
            IReadOnlyList<QuickChatPendingAttachmentViewModel> wanted =
                DetachedComposer is { } composer
                && composer.AnchorConversationId == _session.CurrentConversationId
                && composer.ActiveDraft is { } draft
                    ? draft.Attachments.ToList()
                    : [];
            if (!DetachedPreviewAttachments.SequenceEqual(wanted))
            {
                DetachedPreviewAttachments.Clear();
                foreach (var attachment in wanted) DetachedPreviewAttachments.Add(attachment);
            }

            OnPropertyChanged(nameof(HasDetachedPreview));
        });
    }

    // ---------------------------------------------------------------- send

    /// <summary>
    /// Hands one message (text and/or images) from the floating composer to the conversation it
    /// came from. The conversation is opened first when another one is showing. Nothing is cleared
    /// here: the caller removes drafts only after <see cref="DetachedSendResult.Accepted"/>.
    /// </summary>
    internal async Task<DetachedSendResult> SendFromDetachedAsync(
        QuickChatDetachedComposerViewModel composer,
        string text,
        IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments)
    {
        if (_disposed || !ReferenceEquals(DetachedComposer, composer))
            return DetachedSendResult.Rejected(Words.FloatingNotAvailable);
        return await SendToConversationAsync(composer.AnchorConversationId, composer.AnchorIsBlankChat, text, attachments);
    }

    /// <summary>The send path of the floating composers: the conversation's own saved draft is left as it was.</summary>
    private async Task<DetachedSendResult> SendToConversationAsync(
        Guid conversationId,
        bool createIfMissing,
        string text,
        IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments)
    {
        if (string.IsNullOrWhiteSpace(text) && attachments.Count == 0)
            return DetachedSendResult.Rejected(Words.FloatingNothingToSend);
        if (_detachedSendActive || IsGenerating || _session.IsGenerating)
            return DetachedSendResult.Rejected(Words.FloatingWaitForReply);
        if (_configurationProblem() is { } problem)
            return DetachedSendResult.Rejected(problem);

        _detachedSendActive = true;
        var handedOff = false;
        var transfer = new PendingSendTransfer(text, attachments.Select(item => item.Id).ToHashSet());
        try
        {
            try
            {
                if (conversationId == _session.CurrentConversationId)
                    await _session.SaveDraftAsync(DraftText);     // what is typed there stays there
                else if (!await OpenConversationForDraftAsync(conversationId, createIfMissing))
                    return DetachedSendResult.Rejected(Words.FloatingAnchorGone);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
            {
                return DetachedSendResult.Rejected(Words.FloatingAnchorNotOpened);
            }

            _pendingSendTransfer = transfer;
            var sendTask = _session.SendKeepingDraftAsync(text, attachments.Select(item => item.Attachment).ToArray());
            var first = await Task.WhenAny(transfer.Accepted.Task, sendTask);
            if (first != transfer.Accepted.Task && !transfer.Accepted.Task.IsCompleted)
            {
                // The conversation refused the message (it was busy) or could not save it: it kept nothing of it.
                try
                {
                    await sendTask;
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentException
                    or System.IO.IOException or UnauthorizedAccessException)
                {
                    return DetachedSendResult.Rejected(exception switch
                    {
                        InvalidOperationException => Words.FloatingWaitForReply,
                        ArgumentException => Words.FloatingNotSent,
                        _ => Words.MessageNotSaved     // the disk, not the provider: nothing was sent
                    });
                }
                catch (QuickChatServiceException exception)
                {
                    // Taken and failed in one step: the failure is on the assistant turn, as for any send.
                    ErrorSettingsLink = SettingsLinks.For(exception);
                }
            }

            // The message is in the conversation (saved before any request is made). The reply goes on in
            // the background exactly as for the panel's own composer; a failure shows on its assistant turn.
            handedOff = true;
            _detachedGeneration = FinishDetachedGenerationAsync(sendTask, transfer);
            _dispatcher.Invoke(() =>
            {
                StatusMessage = null;
                ConversationShowRequested?.Invoke(this, EventArgs.Empty);
            });
            return DetachedSendResult.Success;
        }
        finally
        {
            if (!handedOff)
            {
                if (ReferenceEquals(_pendingSendTransfer, transfer)) _pendingSendTransfer = null;
                _detachedSendActive = false;
                RefreshComposerState();
            }
        }
    }

    private async Task FinishDetachedGenerationAsync(Task sendTask, PendingSendTransfer transfer)
    {
        try
        {
            await sendTask;
        }
        catch (QuickChatServiceException exception)
        {
            // Same boundary as SendAsync: the failure already sits on the assistant turn with Retry.
            _dispatcher.Invoke(() =>
            {
                ErrorSettingsLink = SettingsLinks.For(exception);
                if (exception.FailureKind == QuickChatFailureKind.NotConfigured) ErrorMessage = exception.Message;
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException
            or UnauthorizedAccessException or ObjectDisposedException)
        {
            _dispatcher.Invoke(() => StatusMessage = Words.FloatingReplyNotSaved);
        }
        finally
        {
            if (ReferenceEquals(_pendingSendTransfer, transfer)) _pendingSendTransfer = null;
            _detachedSendActive = false;
            _dispatcher.Invoke(RefreshComposerState);
        }
    }

    /// <summary>Opens the conversation the drafts came from, saving the visible composer's text first.</summary>
    private Task<bool> OpenDetachedAnchorAsync(QuickChatDetachedComposerViewModel composer) =>
        OpenConversationForDraftAsync(composer.AnchorConversationId, composer.AnchorIsBlankChat);

    private async Task<bool> OpenConversationForDraftAsync(Guid conversationId, bool createIfMissing)
    {
        if (conversationId == _session.CurrentConversationId) return true;
        if (!SupportsConversations) return false;

        CancelEditCore();
        await _session.SaveDraftAsync(DraftText);
        if (!await _session.OpenConversationAsync(conversationId, createIfMissing))
            return false;

        _dispatcher.Invoke(() =>
        {
            ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
            DraftText = _session.CurrentDraft ?? string.Empty;
            IsConversationListOpen = false;
        });
        return true;
    }

    // ---------------------------------------------------------------- return and close

    /// <summary>
    /// Returns the composer to the panel with the drafts as editable text and their images; nothing is
    /// sent. The conversation they came from opens again when it can (not while a reply is being
    /// written elsewhere, and not if it was deleted); otherwise the text lands in the open chat's
    /// composer with a note, never in a send.
    /// </summary>
    internal async Task ReturnDetachedComposerAsync(QuickChatDetachedComposerViewModel composer)
    {
        if (!ReferenceEquals(DetachedComposer, composer) || !composer.CanReturn) return;

        var opened = composer.AnchorConversationId == _session.CurrentConversationId;
        if (!opened && !IsGenerating && !_detachedSendActive)
        {
            try
            {
                opened = await OpenDetachedAnchorAsync(composer);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
            {
                opened = false;
            }
        }

        _dispatcher.Invoke(() =>
        {
            // Asked again after the wait, right before anything moves: an image may be on its way out. The
            // drafts are read only now, so they are what is on screen and name only files that still exist.
            if (!ReferenceEquals(DetachedComposer, composer) || !composer.CanReturn) return;
            var text = composer.CombinedText();
            var attachments = composer.CombinedAttachments();
            if (!string.IsNullOrWhiteSpace(text))
            {
                ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                DraftText = string.IsNullOrWhiteSpace(DraftText) ? text : DraftText.TrimEnd() + "\n\n" + text;
            }

            // The images move into the panel composer's own attachment strip, in tab order.
            foreach (var attachment in attachments)
            {
                foreach (var draft in composer.Drafts) draft.Attachments.Remove(attachment);
                PendingAttachments.Add(attachment);
            }

            CloseDetachedComposer(composer);
            StatusMessage = opened || (string.IsNullOrWhiteSpace(text) && attachments.Count == 0)
                ? null
                : string.Format(Words.FloatingReturnedHere, composer.AnchorTitle);
            ConversationShowRequested?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// The X after the user chose to discard (or when nothing was in the drafts): the drafts' images are
    /// removed and the composer closes. The panel is not opened; nothing is sent.
    /// </summary>
    internal async Task DiscardDetachedComposerAsync(QuickChatDetachedComposerViewModel composer)
    {
        if (!ReferenceEquals(DetachedComposer, composer)) return;
        var attachments = composer.CombinedAttachments();
        _dispatcher.Invoke(() =>
        {
            foreach (var draft in composer.Drafts) draft.Attachments.Clear();
            CloseDetachedComposer(composer);
        });
        foreach (var attachment in attachments)
        {
            try
            {
                await _session.DeleteUnsentAttachmentAsync(attachment.AssetFileName);
            }
            catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Closes the floating composer; whatever its drafts still hold has been moved or sent by the caller.</summary>
    internal void CloseDetachedComposer(QuickChatDetachedComposerViewModel composer)
    {
        if (!ReferenceEquals(DetachedComposer, composer)) return;
        DetachedComposer = null;
        composer.Dispose();
        RefreshComposerState();
        RefreshDetachedPreview();
    }

    partial void OnDetachedComposerChanging(QuickChatDetachedComposerViewModel? value)
    {
        if (DetachedComposer is { } previous)
        {
            previous.PropertyChanged -= OnDetachedComposerPropertyChanged;
            previous.AttachmentsChanged -= OnDetachedAttachmentsChanged;
        }
    }

    partial void OnDetachedComposerChanged(QuickChatDetachedComposerViewModel? value)
    {
        if (value is not null)
        {
            value.PropertyChanged += OnDetachedComposerPropertyChanged;
            value.AttachmentsChanged += OnDetachedAttachmentsChanged;
        }

        ReturnComposerCommand.NotifyCanExecuteChanged();
    }

    private void OnDetachedAttachmentsChanged(object? sender, EventArgs e) => RefreshDetachedPreview();

    private void OnDetachedComposerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuickChatDetachedComposerViewModel.CanReturn))
            ReturnComposerCommand.NotifyCanExecuteChanged();
        else if (string.IsNullOrEmpty(e.PropertyName))
            OnPropertyChanged(nameof(DetachedComposerNotice));
    }

    /// <summary>On exit the drafts' text is kept with the conversation it belongs to; their images are unsent and removed.</summary>
    private async Task SaveDetachedDraftsAsync()
    {
        if (DetachedComposer is not { } composer) return;
        var combined = composer.CombinedText();
        if (!string.IsNullOrWhiteSpace(combined))
            await _session.SaveDraftForAsync(composer.AnchorConversationId, combined);
        foreach (var attachment in composer.CombinedAttachments())
        {
            try
            {
                await _session.DeleteUnsentAttachmentAsync(attachment.AssetFileName);
            }
            catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static QuickChatPendingAttachmentViewModel CreatePendingAttachment(ManagedQuickChatImage managed) =>
        new(
            new QuickChatAttachment
            {
                Id = Guid.NewGuid(),
                Type = QuickChatAttachmentType.Image,
                AssetFileName = managed.AssetFileName,
                MediaType = managed.MediaType,
                Width = managed.Width,
                Height = managed.Height
            },
            managed.AbsolutePath);
}
