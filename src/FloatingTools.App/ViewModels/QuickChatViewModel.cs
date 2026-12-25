using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.Services.Selection;

namespace FloatingTools.App.ViewModels;

public partial class QuickChatViewModel : ObservableObject, IAsyncDisposable, INotesDestinationProvider
{
    public const int MaximumPendingAttachmentCount = 3;

    private readonly IActiveQuickChatConversation _session;
    private readonly IQuickChatImageStore _imageStore;
    private readonly IClipboardService _clipboardService;
    private readonly IClipboardImageProvider _clipboardImageProvider;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<string?> _configurationProblem;
    private readonly IToolHandoff _toolHandoff;
    private PendingSendTransfer? _pendingSendTransfer;
    private bool _disposed;

    [ObservableProperty]
    private string _draftText = string.Empty;

    [ObservableProperty]
    private bool _isGenerating;

    [ObservableProperty]
    private bool _isInitialized;

    [ObservableProperty]
    private string? _additionalInstructions;

    [ObservableProperty]
    private bool _isNewChatConfirmationOpen;

    [ObservableProperty]
    private bool _isHeaderExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChatPage))]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage))]
    private QuickChatPage _currentPage;

    /// <summary>
    /// Compact composer-level error, matching how Translation reports the same
    /// class of problem. A missing API key lives here instead of becoming a
    /// persisted assistant turn in the conversation feed.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    public QuickChatViewModel(
        IActiveQuickChatConversation session,
        IQuickChatImageStore imageStore,
        IClipboardService? clipboardService = null,
        IClipboardImageProvider? clipboardImageProvider = null,
        IUiDispatcher? dispatcher = null,
        QuickChatSettingsViewModel? settings = null,
        Func<string?>? configurationProblem = null,
        IToolHandoff? toolHandoff = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _imageStore = imageStore ?? throw new ArgumentNullException(nameof(imageStore));
        _clipboardService = clipboardService ?? new NullClipboardService();
        _clipboardImageProvider = clipboardImageProvider
            ?? new NullClipboardImageProvider();
        _dispatcher = dispatcher ?? new SynchronizationContextUiDispatcher();
        _configurationProblem = configurationProblem ?? (() => null);
        _toolHandoff = toolHandoff ?? UnavailableToolHandoff.Instance;

        SendCommand = new AsyncRelayCommand(SendAsync, () => CanSend);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsGenerating);
        RetryCommand = new AsyncRelayCommand<QuickChatMessageViewModel>(
            RetryAsync,
            message => message?.CanRetry == true && !IsGenerating);
        Settings = settings;
        NewChatCommand = new AsyncRelayCommand(RequestNewChatAsync);
        ConfirmNewChatCommand = new AsyncRelayCommand(ConfirmNewChatAsync);
        CancelNewChatCommand = new RelayCommand(() => IsNewChatConfirmationOpen = false);
        ToggleHeaderCommand = new RelayCommand(() => IsHeaderExpanded = !IsHeaderExpanded);
        AttachImageFileCommand = new AsyncRelayCommand<string>(
            AttachImageFileCommandAsync,
            path => !string.IsNullOrWhiteSpace(path) && CanAttachImage);
        AttachClipboardImageCommand = new AsyncRelayCommand(
            AttachClipboardImageCommandAsync,
            () => CanAttachImage);
        RemovePendingAttachmentCommand =
            new AsyncRelayCommand<QuickChatPendingAttachmentViewModel>(
                RemovePendingAttachmentCommandAsync);
        CopyMessageCommand = new RelayCommand<QuickChatMessageViewModel>(
            CopyMessage,
            message => message?.CanCopy == true);
        CommitAdditionalInstructionsCommand = new AsyncRelayCommand(
            CommitAdditionalInstructionsAsync);

        PendingAttachments.CollectionChanged += (_, _) => RefreshComposerState();
        _session.Changed += OnSessionChanged;
        if (Settings is not null)
        {
            Settings.Route.PropertyChanged += OnRoutePropertyChanged;
        }
    }

    private void OnRoutePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is null or nameof(AiRouteChoiceViewModel.RouteText))
        {
            OnPropertyChanged(nameof(RouteText));
        }
    }

    public ObservableCollection<QuickChatMessageViewModel> Messages { get; } = [];

    public ObservableCollection<QuickChatPendingAttachmentViewModel>
        PendingAttachments { get; } = [];

    public QuickChatSettingsViewModel? Settings { get; }

    public bool HasConversationContent =>
        Messages.Count > 0
        || !string.IsNullOrWhiteSpace(DraftText)
        || PendingAttachments.Count > 0;

    public bool HasPendingAttachments => PendingAttachments.Count > 0;

    public bool CanAttachImage =>
        !_disposed && PendingAttachments.Count < MaximumPendingAttachmentCount;

    public bool IsChatPage => CurrentPage == QuickChatPage.Chat;

    public bool IsSettingsPage => CurrentPage == QuickChatPage.Settings;

    public bool CanSend =>
        !_disposed
        && IsInitialized
        && !IsGenerating
        && !IsComposerDetached
        && (!string.IsNullOrWhiteSpace(DraftText)
            || PendingAttachments.Count > 0);

    public IAsyncRelayCommand SendCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public IAsyncRelayCommand<QuickChatMessageViewModel> RetryCommand { get; }

    public IAsyncRelayCommand NewChatCommand { get; }

    public IAsyncRelayCommand ConfirmNewChatCommand { get; }

    public IRelayCommand CancelNewChatCommand { get; }

    public IRelayCommand ToggleHeaderCommand { get; }

    public IAsyncRelayCommand<string> AttachImageFileCommand { get; }

    public IAsyncRelayCommand AttachClipboardImageCommand { get; }

    public IAsyncRelayCommand<QuickChatPendingAttachmentViewModel>
        RemovePendingAttachmentCommand { get; }

    public IRelayCommand<QuickChatMessageViewModel> CopyMessageCommand { get; }

    public IAsyncRelayCommand CommitAdditionalInstructionsCommand { get; }

    public event EventHandler? ScrollFollowRequested;
    public event EventHandler? OwnMessageAccepted;
    public event EventHandler? ScrollContextResetRequested;
    public event EventHandler? ComposerHistoryResetRequested;
    public event EventHandler? InstructionsHistoryResetRequested;

    [RelayCommand]
    private void OpenSettings()
    {
        IsHeaderExpanded = false;
        IsConversationListOpen = false;
        CurrentPage = QuickChatPage.Settings;
    }

    [RelayCommand]
    private void BackToChat()
    {
        IsHeaderExpanded = false;
        CurrentPage = QuickChatPage.Chat;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _session.InitializeAsync(cancellationToken);
        _dispatcher.Invoke(() =>
        {
            SynchronizeMessages();
            SynchronizeConversations();
            IsGenerating = _session.IsGenerating;
            AdditionalInstructions = _session.AdditionalInstructions;
            if (string.IsNullOrEmpty(DraftText) && _session.CurrentDraft is { } draft)
            {
                DraftText = draft;
            }

            IsInitialized = true;
        });
    }

    public async Task SendAsync()
    {
        if (!CanSend)
        {
            return;
        }

        ErrorMessage = null;
        ErrorSettingsLink = null;

        // A missing key can never produce a response, so the exchange is not
        // started at all: nothing is added to the conversation or persisted,
        // and the problem is reported next to the composer the way Translation
        // reports it. Retry is deliberately not offered — there is nothing to
        // retry until a key exists.
        if (_configurationProblem() is { } problem)
        {
            ErrorMessage = problem;
            ErrorSettingsLink = ConfigurationLink();
            return;
        }

        if (EditingMessage is { } edited)
        {
            await SendEditAsync(edited);
            return;
        }

        var text = DraftText;
        var pending = PendingAttachments.ToArray();
        var attachments = pending.Select(item => item.Attachment).ToArray();
        var transfer = new PendingSendTransfer(
            text,
            pending.Select(item => item.Id).ToHashSet());
        _pendingSendTransfer = transfer;

        try
        {
            var sendTask = _session.SendAsync(text, attachments);
            var first = await Task.WhenAny(transfer.Accepted.Task, sendTask);
            if (first == transfer.Accepted.Task)
            {
                ApplyAcceptedTransfer(transfer);
            }

            await sendTask;
            if (!transfer.IsApplied)
            {
                ApplyAcceptedTransfer(transfer);
            }
        }
        catch (QuickChatServiceException exception)
        {
            // The conversation has already written a safe, user-facing message
            // onto the assistant turn and cleared its generating state, so the
            // failure is shown inline. Rethrowing here would surface inside
            // AsyncRelayCommand as an unhandled exception and terminate the
            // application (this is what a missing OpenAI key used to do).
            if (transfer.Accepted.Task.IsCompletedSuccessfully && !transfer.IsApplied)
            {
                ApplyAcceptedTransfer(transfer);
            }

            ErrorSettingsLink = SettingsLinks.For(exception);

            // Reached only if configuration disappeared between the pre-send
            // check and the request; keep the composer wording consistent.
            if (exception.FailureKind == QuickChatFailureKind.NotConfigured)
            {
                ErrorMessage = exception.Message;
            }
        }
        catch (Exception exception) when (!transfer.Accepted.Task.IsCompleted
            && exception is System.IO.IOException or UnauthorizedAccessException)
        {
            // The message was not saved, so nothing was sent: its text and images are still in the composer.
            ErrorMessage = Words.MessageNotSaved;
        }
        finally
        {
            if (ReferenceEquals(_pendingSendTransfer, transfer))
            {
                _pendingSendTransfer = null;
            }

            RefreshComposerState();
        }
    }

    public Task StopAsync() => _session.StopAsync();

    // ---- Conversations ------------------------------------------------------------------

    /// <summary>Saved conversations (titles only; messages load when one is opened).</summary>
    public ObservableCollection<QuickChatConversationItemViewModel> Conversations { get; } = [];

    public bool SupportsConversations => _session.SupportsMultipleConversations;

    [ObservableProperty]
    private bool _isConversationListOpen;

    private ItemSelection<QuickChatConversationItemViewModel>? _conversationSelection;

    /// <summary>The chats list's selection; closing the list ends selecting.</summary>
    public ItemSelection<QuickChatConversationItemViewModel> ConversationSelection =>
        _conversationSelection ??= new ItemSelection<QuickChatConversationItemViewModel>(
            () => Conversations,
            items => DeleteConversationsAsync(items.Select(item => item.Id).ToList()),
            "chat", "chats");

    partial void OnIsConversationListOpenChanged(bool value)
    {
        if (!value && _conversationSelection is { IsSelectionMode: true } selection) selection.Exit();
    }

    /// <summary>The conversation waiting for the user to confirm its deletion.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteConversationConfirmationOpen))]
    private QuickChatConversationItemViewModel? _pendingDeleteConversation;

    public bool IsDeleteConversationConfirmationOpen => PendingDeleteConversation is not null;

    /// <summary>A short result line for a handoff or conversation action (never message content).</summary>
    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>Who answers the next message ("OpenAI · GPT-5.6 Luna").</summary>
    public string RouteText => Settings?.Route.RouteText ?? string.Empty;

    [RelayCommand]
    private void ToggleConversationList()
    {
        IsHeaderExpanded = false;
        if (!IsConversationListOpen) CurrentPage = QuickChatPage.Chat;
        IsConversationListOpen = !IsConversationListOpen;
    }

    [RelayCommand]
    private async Task SwitchConversationAsync(QuickChatConversationItemViewModel? item)
    {
        if (item is null || !SupportsConversations) return;
        IsConversationListOpen = false;
        if (item.Id == _session.CurrentConversationId) return;
        CancelEditCore();
        try
        {
            await _session.SaveDraftAsync(DraftText);
            await _session.SwitchToAsync(item.Id);
            _dispatcher.Invoke(() =>
            {
                ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                DraftText = _session.CurrentDraft ?? string.Empty;
                StatusMessage = null;
            });
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = exception.Message;
            SynchronizeConversations();
        }
    }

    /// <summary>The shared item history. With it, deleting a chat is immediate and undoable; without it, a confirmation asks first.</summary>
    public Services.History.ApplicationHistory? History { get; set; }

    [RelayCommand]
    private async Task RequestDeleteConversationAsync(QuickChatConversationItemViewModel? item)
    {
        if (item is null || !SupportsConversations) return;
        if (History is null)
        {
            PendingDeleteConversation = item;
            return;
        }

        await DeleteConversationsAsync([item.Id]);
    }

    /// <summary>
    /// Deletes chats as one undoable action (Ctrl+Z or the notice's Undo brings them back with
    /// their messages, drafts and images). Returns how many were deleted.
    /// </summary>
    public async Task<int> DeleteConversationsAsync(IReadOnlyCollection<Guid> ids)
    {
        if (!SupportsConversations || ids.Count == 0) return 0;
        var includesCurrent = ids.Contains(_session.CurrentConversationId);
        if (includesCurrent)
        {
            CancelEditCore();
            await _session.SaveDraftAsync(DraftText);
        }

        QuickChatRemoval removal;
        try
        {
            removal = await _session.RemoveConversationsAsync(ids);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            StatusMessage = exception is InvalidOperationException ? exception.Message : "Could not delete: the chat list could not be saved. Nothing was deleted.";
            SynchronizeConversations();
            return 0;
        }

        if (removal.Removed.Count == 0) return 0;
        if (removal.WasCurrent is not null) ReloadComposerFromSession();
        var count = removal.Removed.Count;
        var box = new RemovalBox(removal);
        var action = new Services.History.ReversibleAction(
            Services.History.HistoryContext.QuickChat,
            Services.History.ReversibleAction.Count(count, "Chat", "chats", "deleted"),
            () => RestoreConversationsAsync(box),
            () => DeleteConversationsAgainAsync(box),
            () => _session.FinishRemovedConversationsAsync(box.Value));
        if (History is { } history) history.Record(action);
        else await action.ReleaseAsync();
        return count;
    }

    private sealed class RemovalBox(QuickChatRemoval value)
    {
        public QuickChatRemoval Value { get; set; } = value;
    }

    private async Task<Services.History.HistoryResult> RestoreConversationsAsync(RemovalBox box)
    {
        var removal = box.Value;
        // The open chat's unsent text is saved first, so an Undo never loses it.
        await _session.SaveDraftAsync(DraftText);
        var before = _session.CurrentConversationId;
        try
        {
            await _session.RestoreConversationsAsync(removal);
        }
        catch (QuickChatRestoreConflictException exception)
        {
            return Services.History.HistoryResult.Conflict(exception.Message);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            return Services.History.HistoryResult.Failed(exception is InvalidOperationException
                ? exception.Message
                : "Could not restore: the chat list could not be saved. Nothing was restored.");
        }

        if (_session.CurrentConversationId != before) ReloadComposerFromSession();
        SynchronizeConversations();
        return Services.History.HistoryResult.Done(
            Services.History.ReversibleAction.Count(removal.Removed.Count, "Chat", "chats", "restored"));
    }

    private async Task<Services.History.HistoryResult> DeleteConversationsAgainAsync(RemovalBox box)
    {
        var ids = box.Value.Removed.Select(item => item.Summary.Id).ToHashSet();
        if (ids.Contains(_session.CurrentConversationId))
        {
            CancelEditCore();
            await _session.SaveDraftAsync(DraftText);
        }

        QuickChatRemoval again;
        try
        {
            again = await _session.RemoveConversationsAsync(ids);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            return Services.History.HistoryResult.Failed(exception is InvalidOperationException
                ? exception.Message
                : "Could not delete: the chat list could not be saved. Nothing was deleted.");
        }

        if (again.Removed.Count == 0) return Services.History.HistoryResult.Failed("Those chats are no longer in the list.");
        if (again.WasCurrent is not null) ReloadComposerFromSession();
        // Later undo and finishing act on the chats as they are now (places may have changed).
        box.Value = again;
        return Services.History.HistoryResult.Done(
            Services.History.ReversibleAction.Count(again.Removed.Count, "Chat", "chats", "deleted"));
    }

    private void ReloadComposerFromSession() => _dispatcher.Invoke(() =>
    {
        ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
        DraftText = _session.CurrentDraft ?? string.Empty;
    });

    [RelayCommand]
    private void CancelDeleteConversation() => PendingDeleteConversation = null;

    [RelayCommand]
    private async Task ConfirmDeleteConversationAsync()
    {
        var item = PendingDeleteConversation;
        PendingDeleteConversation = null;
        if (item is null) return;
        var wasCurrent = item.Id == _session.CurrentConversationId;
        if (wasCurrent) CancelEditCore();
        try
        {
            await _session.DeleteConversationAsync(item.Id);
            if (wasCurrent)
            {
                _dispatcher.Invoke(() =>
                {
                    ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                    DraftText = _session.CurrentDraft ?? string.Empty;
                });
            }
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = exception.Message;
        }
    }

    // ---- Edit and regenerate ---------------------------------------------------------------

    private string? _draftBeforeEdit;

    /// <summary>The sent question being edited in the composer (Send asks it again).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingMessage))]
    [NotifyPropertyChangedFor(nameof(CanDetachComposer))]
    private QuickChatMessageViewModel? _editingMessage;

    public bool IsEditingMessage => EditingMessage is not null;

    [RelayCommand(CanExecute = nameof(CanEditMessage))]
    private void BeginEditMessage(QuickChatMessageViewModel? message)
    {
        if (!CanEditMessage(message)) return;
        if (EditingMessage is null) _draftBeforeEdit = DraftText;
        EditingMessage = message;
        ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
        DraftText = message!.Text ?? string.Empty;
    }

    private bool CanEditMessage(QuickChatMessageViewModel? message) =>
        message is { IsUser: true } && !IsGenerating && IsInitialized;

    [RelayCommand]
    private void CancelEdit()
    {
        if (EditingMessage is null) return;
        CancelEditCore();
    }

    private void CancelEditCore()
    {
        if (EditingMessage is null) return;
        EditingMessage = null;
        ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
        DraftText = _draftBeforeEdit ?? string.Empty;
        _draftBeforeEdit = null;
    }

    private async Task SendEditAsync(QuickChatMessageViewModel edited)
    {
        var text = DraftText;
        if (string.IsNullOrWhiteSpace(text) && !edited.HasAttachments) return;
        EditingMessage = null;
        ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
        DraftText = _draftBeforeEdit ?? string.Empty;
        _draftBeforeEdit = null;
        try
        {
            await _session.EditAndResendAsync(edited.Id, text);
        }
        catch (QuickChatServiceException exception) when (exception.FailureKind == QuickChatFailureKind.NotConfigured)
        {
            ErrorMessage = exception.Message;
            ErrorSettingsLink = SettingsLinks.For(exception) ?? SettingsLinks.ToApiKeys;
        }
        catch (QuickChatServiceException exception)
        {
            // Shown inline on the new reply.
            ErrorSettingsLink = SettingsLinks.For(exception);
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = exception.Message;
        }
        finally
        {
            RefreshComposerState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRegenerate))]
    private async Task RegenerateAsync(QuickChatMessageViewModel? message)
    {
        if (!CanRegenerate(message)) return;
        ErrorSettingsLink = null;
        if (_configurationProblem() is { } problem)
        {
            ErrorMessage = problem;
            ErrorSettingsLink = ConfigurationLink();
            return;
        }

        try
        {
            await _session.RegenerateAsync(message!.Id);
        }
        catch (QuickChatServiceException exception)
        {
            // Shown inline on the reply.
            ErrorSettingsLink = SettingsLinks.For(exception);
        }
        catch (InvalidOperationException exception)
        {
            StatusMessage = exception.Message;
        }
    }

    private bool CanRegenerate(QuickChatMessageViewModel? message) =>
        message is { IsAssistant: true, IsLatest: true, IsInProgress: false } && !IsGenerating;

    // ---- Handoffs (explicit actions only; nothing is sent anywhere automatically) ----------

    /// <summary>
    /// "Add to Notes" for an answer (or the selected part of it): the note opened last or a new
    /// note, Markdown and formulas kept. Nothing is added until the user chooses.
    /// </summary>
    public INotesDestinationSource For(string text) => new NotesDestinationSource(
        _toolHandoff,
        () => Controls.ChatMarkdown.ChatMarkdownText.NormalizeMathDelimiters(text),
        NotesContentKind.Markdown,
        result => StatusMessage = result.Succeeded ? null : result.Message);

    /// <summary>Notes exists in this window (false in isolated views and tests).</summary>
    public bool CanAddToNotes => _toolHandoff is not UnavailableToolHandoff;

    /// <summary>A new note from an answer (or the selected part of it); Markdown and formulas are kept.</summary>
    [RelayCommand]
    private async Task NewNoteFromTextAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var result = await _toolHandoff.AddMarkdownToNotesAsync(Controls.ChatMarkdown.ChatMarkdownText.NormalizeMathDelimiters(text));
        StatusMessage = result.Succeeded ? null : result.Message;
    }

    /// <summary>Puts text in the Translation composer and shows Translation (nothing is translated until the user sends).</summary>
    [RelayCommand]
    private async Task OpenTextInTranslationAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var result = await _toolHandoff.OpenInTranslationAsync(text.Trim());
        StatusMessage = result.Succeeded ? null : result.Message;
    }

    [RelayCommand]
    private void CopyText(string? text)
    {
        if (!string.IsNullOrEmpty(text)) _clipboardService.SetText(text);
    }

    private void SynchronizeConversations()
    {
        var current = _session.CurrentConversationId;
        var summaries = _session.Conversations;
        // Rows are rebuilt; a selected chat stays selected (by id).
        var selected = Conversations.Where(item => item.IsSelected).Select(item => item.Id).ToHashSet();
        Conversations.Clear();
        foreach (var summary in summaries)
        {
            Conversations.Add(new QuickChatConversationItemViewModel(summary, summary.Id == current)
            {
                IsSelected = selected.Contains(summary.Id)
            });
        }

        _conversationSelection?.Refresh();

        OnPropertyChanged(nameof(HasConversations));
    }

    public bool HasConversations => Conversations.Count > 0;

    private void UpdateLatestFlags()
    {
        for (var index = 0; index < Messages.Count; index++)
        {
            Messages[index].IsLatest = index == Messages.Count - 1;
        }

        RegenerateCommand.NotifyCanExecuteChanged();
    }

    public async Task RetryAsync(QuickChatMessageViewModel? message)
    {
        if (message?.CanRetry != true || IsGenerating)
        {
            return;
        }

        ErrorSettingsLink = null;
        try
        {
            await _session.RetryAsync(message.Id);
        }
        catch (QuickChatServiceException exception)
        {
            ErrorSettingsLink = SettingsLinks.For(exception);
            // Same boundary as SendAsync: the retried assistant turn already
            // carries the inline error, so the failure must not escape into
            // AsyncRelayCommand and take the application down.
        }
    }

    public async Task NewChatAsync()
    {
        ThrowIfDisposed();
        CancelEditCore();
        if (SupportsConversations)
        {
            // The open conversation is kept (with its unsent text); images waiting in the
            // composer are not part of any conversation yet, so they stay where they are.
            await _session.SaveDraftAsync(DraftText);
            await _session.NewChatAsync();
            _dispatcher.Invoke(() =>
            {
                ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                DraftText = _session.CurrentDraft ?? string.Empty;
                StatusMessage = null;
                SynchronizeMessages();
            });
            return;
        }

        await _session.NewChatAsync();
        var pending = PendingAttachments.ToArray();
        await DeletePendingAssetsAsync(pending);
        _dispatcher.Invoke(() =>
        {
            ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
            InstructionsHistoryResetRequested?.Invoke(this, EventArgs.Empty);
            DraftText = string.Empty;
            PendingAttachments.Clear();
            SynchronizeMessages();
            AdditionalInstructions = _session.AdditionalInstructions;
        });
    }

    private async Task RequestNewChatAsync()
    {
        IsHeaderExpanded = false;
        IsConversationListOpen = false;

        // With saved conversations nothing is lost, so no confirmation is needed.
        if (HasConversationContent && !SupportsConversations)
        {
            IsNewChatConfirmationOpen = true;
            return;
        }

        await NewChatAsync();
    }

    private async Task ConfirmNewChatAsync()
    {
        IsNewChatConfirmationOpen = false;
        await NewChatAsync();
    }

    public async Task CommitAdditionalInstructionsAsync()
    {
        ThrowIfDisposed();
        await _session.SetAdditionalInstructionsAsync(AdditionalInstructions);
    }

    public async Task<bool> AttachImageFileAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!CanAttachImage)
        {
            return false;
        }

        var managed = await _imageStore.ImportFileAsync(sourcePath, cancellationToken);
        return await AddPendingImportedImageAsync(managed, cancellationToken);
    }

    public async Task<bool> AttachClipboardImageAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!CanAttachImage)
        {
            return false;
        }

        var pngBytes = _clipboardImageProvider.GetPngImage();
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return false;
        }

        var managed = await _imageStore.ImportBytesAsync(pngBytes, cancellationToken);
        return await AddPendingImportedImageAsync(managed, cancellationToken);
    }

    public async Task RemovePendingAttachmentAsync(
        QuickChatPendingAttachmentViewModel? pending,
        CancellationToken cancellationToken = default)
    {
        if (pending is null) return;
        if (!PendingAttachments.Contains(pending))
        {
            // An image of the floating composer's draft, previewed in the panel: removed from that draft.
            var composer = DetachedComposer;
            var draft = composer?.Drafts.FirstOrDefault(item => item.Attachments.Contains(pending));
            if (composer is null || draft is null || composer.IsSending) return;
            var removal = composer.BeginImageRemoval();     // no send and no return until the file is gone
            try
            {
                await _session.DeleteUnsentAttachmentAsync(pending.AssetFileName, cancellationToken);
                _dispatcher.Invoke(() => draft.Attachments.Remove(pending));
            }
            finally
            {
                _dispatcher.Invoke(removal.Dispose);
            }

            return;
        }

        await _session.DeleteUnsentAttachmentAsync(
            pending.AssetFileName,
            cancellationToken);
        _dispatcher.Invoke(() => PendingAttachments.Remove(pending));
    }

    public void CopyMessage(QuickChatMessageViewModel? message)
    {
        if (message?.CanCopy == true)
        {
            _clipboardService.SetMarkdown(message.Text!);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.Changed -= OnSessionChanged;
        if (Settings is not null)
        {
            Settings.Route.PropertyChanged -= OnRoutePropertyChanged;
        }

        try
        {
            // The unsent text comes back with its conversation next time.
            await _session.SaveDraftAsync(EditingMessage is null ? DraftText : _draftBeforeEdit);
            await SaveDetachedDraftsAsync();
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
        {
        }
        // The floating window goes with the application; its drafts were saved above.
        _dispatcher.Invoke(() =>
        {
            if (DetachedComposer is { } floating) CloseDetachedComposer(floating);
        });
        QuickChatPendingAttachmentViewModel[] pending = [];
        _dispatcher.Invoke(() => pending = PendingAttachments.ToArray());
        await DeletePendingAssetsAsync(pending);
        _dispatcher.Invoke(() =>
        {
            PendingAttachments.Clear();
            RefreshComposerState();
        });
    }

    partial void OnDraftTextChanged(string value)
    {
        RefreshComposerState();
        OnPropertyChanged(nameof(HasConversationContent));
    }

    partial void OnIsGeneratingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSend));
        SendCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        RegenerateCommand.NotifyCanExecuteChanged();
        BeginEditMessageCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsInitializedChanged(bool value) => RefreshComposerState();

    private async Task AttachImageFileCommandAsync(string? sourcePath)
    {
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            await AttachImageFileAsync(sourcePath);
        }
    }

    private async Task AttachClipboardImageCommandAsync() =>
        await AttachClipboardImageAsync();

    private async Task RemovePendingAttachmentCommandAsync(
        QuickChatPendingAttachmentViewModel? pending) =>
        await RemovePendingAttachmentAsync(pending);

    private async Task<bool> AddPendingImportedImageAsync(
        ManagedQuickChatImage managed,
        CancellationToken cancellationToken)
    {
        var pending = new QuickChatPendingAttachmentViewModel(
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
        var added = false;
        _dispatcher.Invoke(() =>
        {
            if (!_disposed
                && PendingAttachments.Count < MaximumPendingAttachmentCount)
            {
                PendingAttachments.Add(pending);
                added = true;
            }
        });

        if (!added)
        {
            await _session.DeleteUnsentAttachmentAsync(
                managed.AssetFileName,
                cancellationToken);
        }

        return added;
    }

    private void OnSessionChanged(
        object? sender,
        QuickChatConversationChangedEventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            switch (args.Kind)
            {
                case QuickChatConversationChangeKind.Reset:
                    SynchronizeMessages();
                    ScrollContextResetRequested?.Invoke(this, EventArgs.Empty);
                    RefreshDetachedPreview();
                    break;
                case QuickChatConversationChangeKind.MessageAdded:
                    if (args.Message is not null)
                    {
                        if (args.Message.Role == QuickChatMessageRole.User
                            && _pendingSendTransfer is not null)
                            OwnMessageAccepted?.Invoke(this, EventArgs.Empty);
                        AddOrUpdateMessage(args.Message);
                        CompletePendingTransferIfAccepted(args.Message);
                        OnPropertyChanged(nameof(HasConversationContent));
                        ScrollFollowRequested?.Invoke(this, EventArgs.Empty);
                    }
                    break;
                case QuickChatConversationChangeKind.MessageUpdated:
                    if (args.Message is not null)
                    {
                        AddOrUpdateMessage(args.Message);
                        ScrollFollowRequested?.Invoke(this, EventArgs.Empty);
                    }
                    break;
                case QuickChatConversationChangeKind.IsGeneratingChanged:
                    IsGenerating = _session.IsGenerating;
                    break;
                case QuickChatConversationChangeKind.AdditionalInstructionsChanged:
                    InstructionsHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                    AdditionalInstructions = _session.AdditionalInstructions;
                    break;
                case QuickChatConversationChangeKind.ConversationsChanged:
                    SynchronizeConversations();
                    break;
            }
        });
    }

    private void SynchronizeMessages()
    {
        for (var targetIndex = 0; targetIndex < _session.Messages.Count; targetIndex++)
        {
            var message = _session.Messages[targetIndex];
            var existingIndex = FindMessageIndex(message.Id);
            if (existingIndex < 0)
            {
                Messages.Insert(targetIndex, CreateMessageViewModel(message));
            }
            else
            {
                var presentation = Messages[existingIndex];
                presentation.UpdateFrom(message);
                if (existingIndex != targetIndex)
                {
                    Messages.Move(existingIndex, targetIndex);
                }
            }
        }

        while (Messages.Count > _session.Messages.Count)
        {
            Messages.RemoveAt(Messages.Count - 1);
        }

        CopyMessageCommand.NotifyCanExecuteChanged();
        UpdateLatestFlags();

        OnPropertyChanged(nameof(HasConversationContent));
    }

    private void AddOrUpdateMessage(QuickChatMessage message)
    {
        var index = FindMessageIndex(message.Id);
        if (index < 0)
        {
            Messages.Add(CreateMessageViewModel(message));
            UpdateLatestFlags();
        }
        else
        {
            Messages[index].UpdateFrom(message);
            if (index == Messages.Count - 1) RegenerateCommand.NotifyCanExecuteChanged();
        }

        CopyMessageCommand.NotifyCanExecuteChanged();
    }

    private QuickChatMessageViewModel CreateMessageViewModel(QuickChatMessage message) =>
        new(message, _imageStore.GetAbsolutePath);

    private int FindMessageIndex(Guid id)
    {
        for (var index = 0; index < Messages.Count; index++)
        {
            if (Messages[index].Id == id)
            {
                return index;
            }
        }

        return -1;
    }

    private void CompletePendingTransferIfAccepted(QuickChatMessage message)
    {
        var transfer = _pendingSendTransfer;
        if (transfer is null
            || message.Role != QuickChatMessageRole.User
            || !string.Equals(message.Text, transfer.Text, StringComparison.Ordinal))
        {
            return;
        }

        var messageAttachmentIds = message.Attachments
            .Select(attachment => attachment.Id)
            .ToHashSet();
        if (messageAttachmentIds.SetEquals(transfer.AttachmentIds))
        {
            transfer.Accepted.TrySetResult();
        }
    }

    private void ApplyAcceptedTransfer(PendingSendTransfer transfer)
    {
        _dispatcher.Invoke(() =>
        {
            if (transfer.IsApplied)
            {
                return;
            }

            transfer.IsApplied = true;
            if (string.Equals(DraftText, transfer.Text, StringComparison.Ordinal))
            {
                ComposerHistoryResetRequested?.Invoke(this, EventArgs.Empty);
                DraftText = string.Empty;
            }

            foreach (var pending in PendingAttachments
                .Where(item => transfer.AttachmentIds.Contains(item.Id))
                .ToArray())
            {
                PendingAttachments.Remove(pending);
            }

            OnPropertyChanged(nameof(HasConversationContent));
        });
    }

    private async Task DeletePendingAssetsAsync(
        IReadOnlyList<QuickChatPendingAttachmentViewModel> pending)
    {
        List<Exception>? failures = null;
        foreach (var item in pending)
        {
            try
            {
                await _session.DeleteUnsentAttachmentAsync(item.AssetFileName);
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(
                "One or more pending Quick Chat images could not be deleted.",
                failures);
        }
    }

    private void RefreshComposerState()
    {
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(HasConversationContent));
        OnPropertyChanged(nameof(HasPendingAttachments));
        OnPropertyChanged(nameof(CanAttachImage));
        OnPropertyChanged(nameof(CanDetachComposer));
        DetachComposerCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
        AttachImageFileCommand.NotifyCanExecuteChanged();
        AttachClipboardImageCommand.NotifyCanExecuteChanged();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private sealed class PendingSendTransfer(
        string text,
        HashSet<Guid> attachmentIds)
    {
        public string Text { get; } = text;

        public HashSet<Guid> AttachmentIds { get; } = attachmentIds;

        public TaskCompletionSource Accepted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsApplied { get; set; }
    }
}
