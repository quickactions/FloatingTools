using System.Text;
using FloatingTools.App.Diagnostics;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.Services;

/// <summary>
/// The open Quick Chat conversation: its messages, the one reply that may be generating, and
/// (with a <see cref="IQuickChatLibrary"/>) the other saved conversations.
/// <para>
/// Streaming: text arrives in a buffer and is published to listeners at most every
/// <see cref="DefaultPublishInterval"/> (and always at the end), so a long reply does not
/// rebuild its view for every token; partial text is saved every <see cref="DefaultPartialSaveInterval"/>.
/// A stopped or failed reply keeps the text it had. A reply belongs to the conversation it
/// started in: switching conversations stops it first.
/// </para>
/// </summary>
public sealed class ActiveQuickChatConversation : IActiveQuickChatConversation
{
    public static readonly TimeSpan DefaultPartialSaveInterval =
        TimeSpan.FromMilliseconds(500);

    public static readonly TimeSpan DefaultPublishInterval =
        TimeSpan.FromMilliseconds(50);

    private readonly IQuickChatLibrary? _library;
    private readonly IQuickChatAiService _aiService;
    private readonly IQuickChatImageStore _imageStore;
    private readonly TimeSpan _partialSaveInterval;
    private readonly TimeSpan _publishInterval;
    private readonly TimeProvider _timeProvider;
    private readonly QuickChatAttachmentContentCache? _attachmentContentCache;
    private readonly SemaphoreSlim _stateGate = new(1, 1);

    private IQuickChatStore _store;
    private QuickChatLibraryState? _libraryState;
    private Guid _currentConversationId;

    // Deleted conversations kept for Undo: their images still count as in use.
    private readonly List<QuickChatConversationSummary> _retainedConversations = [];
    private CancellationTokenSource? _generationCancellation;
    private Task? _generationTask;
    private bool _initialized;
    private bool _exclusiveOperation;

    public ActiveQuickChatConversation(
        IQuickChatStore store,
        IQuickChatAiService aiService,
        IQuickChatImageStore imageStore,
        TimeSpan? partialSaveInterval = null,
        TimeProvider? timeProvider = null,
        QuickChatAttachmentContentCache? attachmentContentCache = null,
        TimeSpan? publishInterval = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _aiService = aiService
            ?? throw new ArgumentNullException(nameof(aiService));
        _imageStore = imageStore ?? throw new ArgumentNullException(nameof(imageStore));
        _partialSaveInterval = partialSaveInterval ?? DefaultPartialSaveInterval;
        if (_partialSaveInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(partialSaveInterval));
        }

        _publishInterval = publishInterval ?? DefaultPublishInterval;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _attachmentContentCache = attachmentContentCache;
    }

    /// <summary>Several saved conversations, kept in <paramref name="library"/>.</summary>
    public ActiveQuickChatConversation(
        IQuickChatLibrary library,
        IQuickChatAiService aiService,
        IQuickChatImageStore imageStore,
        TimeSpan? partialSaveInterval = null,
        TimeProvider? timeProvider = null,
        QuickChatAttachmentContentCache? attachmentContentCache = null,
        TimeSpan? publishInterval = null)
        : this(
            new NullStore(),
            aiService,
            imageStore,
            partialSaveInterval,
            timeProvider,
            attachmentContentCache,
            publishInterval)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
    }

    public event EventHandler<QuickChatConversationChangedEventArgs>? Changed;

    public QuickChatConversationState CurrentState { get; private set; } = new();

    public IReadOnlyList<QuickChatMessage> Messages => CurrentState.Messages;

    public string? AdditionalInstructions => CurrentState.AdditionalInstructions;

    public bool IsGenerating { get; private set; }

    public bool IsInitialized => _initialized;

    public Guid CurrentConversationId => _currentConversationId;

    public bool SupportsMultipleConversations => _library is not null;

    public IReadOnlyList<QuickChatConversationSummary> Conversations =>
        _libraryState?.Conversations.ToArray() ?? [];

    public string? CurrentDraft =>
        _libraryState?.Conversations.FirstOrDefault(summary => summary.Id == _currentConversationId)?.Draft
        ?? _pendingDraft;

    // The draft of a conversation that is not in the list yet (nothing sent).
    private string? _pendingDraft;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            if (_library is not null)
            {
                _libraryState = await _library.LoadAsync(cancellationToken);
                // Files set aside for an Undo that a previous session never finished.
                await _library.DeleteAllRetainedConversationsAsync(cancellationToken);
                var id = _libraryState.ActiveConversationId
                    ?? _libraryState.Conversations.FirstOrDefault()?.Id
                    ?? Guid.NewGuid();
                await OpenConversationLockedAsync(id, cancellationToken);
            }
            else
            {
                CurrentState = await _store.LoadAsync(cancellationToken);
            }

            await DeleteUnreferencedAssetsAsync(cancellationToken);
            _initialized = true;
            RaiseChanged(QuickChatConversationChangeKind.Reset);
            RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public Task SendAsync(
        string? text,
        IReadOnlyList<QuickChatAttachment>? attachments = null,
        CancellationToken cancellationToken = default) =>
        SendCoreAsync(text, attachments, keepDraft: false, cancellationToken);

    public Task SendKeepingDraftAsync(
        string? text,
        IReadOnlyList<QuickChatAttachment>? attachments = null,
        CancellationToken cancellationToken = default) =>
        SendCoreAsync(text, attachments, keepDraft: true, cancellationToken);

    private async Task SendCoreAsync(
        string? text,
        IReadOnlyList<QuickChatAttachment>? attachments,
        bool keepDraft,
        CancellationToken cancellationToken)
    {
        attachments ??= [];
        if (string.IsNullOrWhiteSpace(text) && attachments.Count == 0)
        {
            throw new ArgumentException(
                "A Quick Chat message requires text or an image attachment.",
                nameof(text));
        }

        using var timing = DebugAiRequestTiming.Start("quick_chat", "session_pipeline");
        timing.SetHasImages(attachments.Count > 0);
        Task generation;
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsureCanStartGeneration();
            var userMessage = new QuickChatMessage
            {
                Id = Guid.NewGuid(),
                Role = QuickChatMessageRole.User,
                Text = text,
                Attachments = attachments.Select(CloneAttachment).ToList(),
                CreatedAt = _timeProvider.GetUtcNow()
            };
            var assistantMessage = NewAssistantMessage();
            var kept = keepDraft ? CurrentDraft : null;
            var before = (Draft: _pendingDraft, Listed: _libraryState?.Conversations.ToList(), Active: _libraryState?.ActiveConversationId);
            CurrentState.Messages.Add(userMessage);
            CurrentState.Messages.Add(assistantMessage);

            // Both messages are durably saved together, before HTTP starts, in a single write.
            // Only then are they announced: a composer lets go of its text and images on MessageAdded.
            _pendingDraft = null;
            try
            {
                await SaveCurrentAsync(cancellationToken, updateIndex: true, draft: kept ?? string.Empty);
            }
            catch
            {
                // Not saved: the conversation and its place in the list stay exactly as they were.
                CurrentState.Messages.Remove(assistantMessage);
                CurrentState.Messages.Remove(userMessage);
                _pendingDraft = before.Draft;
                if (_libraryState is not null)
                {
                    _libraryState.Conversations = before.Listed!;
                    _libraryState.ActiveConversationId = before.Active;
                }

                await TakeBackUnlistedExchangeAsync();
                throw;
            }

            timing.Mark("pending_exchange_persisted");
            RaiseChanged(QuickChatConversationChangeKind.MessageAdded, userMessage);
            RaiseChanged(QuickChatConversationChangeKind.MessageAdded, assistantMessage);
            generation = StartGenerationLocked(
                assistantMessage,
                cancellationToken,
                timing);
        }
        finally
        {
            _stateGate.Release();
        }

        await generation;
    }

    public Task RetryAsync(
        Guid assistantMessageId,
        CancellationToken cancellationToken = default) =>
        RegenerateCoreAsync(assistantMessageId, errorOnly: true, cancellationToken);

    public Task RegenerateAsync(
        Guid assistantMessageId,
        CancellationToken cancellationToken = default) =>
        RegenerateCoreAsync(assistantMessageId, errorOnly: false, cancellationToken);

    private async Task RegenerateCoreAsync(
        Guid assistantMessageId,
        bool errorOnly,
        CancellationToken cancellationToken)
    {
        using var timing = DebugAiRequestTiming.Start("quick_chat", errorOnly ? "retry_pipeline" : "regenerate_pipeline");
        Task generation;
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsureCanStartGeneration();
            var index = CurrentState.Messages.FindIndex(
                message => message.Id == assistantMessageId);
            if (index <= 0
                || CurrentState.Messages[index].Role != QuickChatMessageRole.Assistant
                || CurrentState.Messages[index - 1].Role != QuickChatMessageRole.User
                || (errorOnly && CurrentState.Messages[index].Status != QuickChatMessageStatus.Error)
                // Only the latest reply is regenerated: later turns built on this one.
                || (!errorOnly && index != CurrentState.Messages.Count - 1))
            {
                throw new InvalidOperationException(errorOnly
                    ? "Only a failed assistant response can be retried."
                    : "Only the latest response can be regenerated.");
            }

            var assistantMessage = CurrentState.Messages[index];
            timing.SetHasImages(CurrentState.Messages[index - 1].Attachments.Count > 0);
            ResetForGeneration(assistantMessage);
            RaiseChanged(QuickChatConversationChangeKind.MessageUpdated, assistantMessage);
            await SaveCurrentAsync(cancellationToken, updateIndex: false);
            timing.Mark("retry_state_persisted");
            generation = StartGenerationLocked(
                assistantMessage,
                cancellationToken,
                timing);
        }
        finally
        {
            _stateGate.Release();
        }

        await generation;
    }

    public async Task EditAndResendAsync(
        Guid userMessageId,
        string text,
        CancellationToken cancellationToken = default)
    {
        using var timing = DebugAiRequestTiming.Start("quick_chat", "edit_pipeline");
        Task generation;
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsureCanStartGeneration();
            var index = CurrentState.Messages.FindIndex(message => message.Id == userMessageId);
            if (index < 0 || CurrentState.Messages[index].Role != QuickChatMessageRole.User)
            {
                throw new InvalidOperationException("Only a sent question can be edited.");
            }

            var userMessage = CurrentState.Messages[index];
            if (string.IsNullOrWhiteSpace(text) && userMessage.Attachments.Count == 0)
            {
                throw new ArgumentException("A Quick Chat message requires text or an image attachment.", nameof(text));
            }

            var removed = CurrentState.Messages.Skip(index + 1).ToList();
            CurrentState.Messages.RemoveRange(index + 1, removed.Count);
            userMessage.Text = text;
            var assistantMessage = NewAssistantMessage();
            CurrentState.Messages.Add(assistantMessage);
            // The later turns are gone: listeners rebuild from the messages that remain.
            RaiseChanged(QuickChatConversationChangeKind.Reset);
            await SaveCurrentAsync(cancellationToken, updateIndex: true);
            await DeleteAssetsAsync(
                removed.SelectMany(message => message.Attachments).Select(attachment => attachment.AssetFileName),
                cancellationToken);
            timing.Mark("edit_state_persisted");
            generation = StartGenerationLocked(assistantMessage, cancellationToken, timing);
        }
        finally
        {
            _stateGate.Release();
        }

        await generation;
    }

    public async Task AppendCompletedExchangeAsync(
        string userText,
        string assistantText,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userText);
        ArgumentException.ThrowIfNullOrWhiteSpace(assistantText);
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsureCanStartGeneration();
            var userMessage = new QuickChatMessage
            {
                Id = Guid.NewGuid(),
                Role = QuickChatMessageRole.User,
                Text = userText,
                CreatedAt = _timeProvider.GetUtcNow()
            };
            var assistantMessage = new QuickChatMessage
            {
                Id = Guid.NewGuid(),
                Role = QuickChatMessageRole.Assistant,
                Text = assistantText,
                CreatedAt = _timeProvider.GetUtcNow(),
                Status = QuickChatMessageStatus.Completed
            };
            CurrentState.Messages.Add(userMessage);
            CurrentState.Messages.Add(assistantMessage);
            try
            {
                await SaveCurrentAsync(cancellationToken, updateIndex: true);
            }
            catch
            {
                // Not saved: the conversation stays exactly as it was.
                CurrentState.Messages.Remove(assistantMessage);
                CurrentState.Messages.Remove(userMessage);
                throw;
            }

            RaiseChanged(QuickChatConversationChangeKind.MessageAdded, userMessage);
            RaiseChanged(QuickChatConversationChangeKind.MessageAdded, assistantMessage);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? generation;
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            _generationCancellation?.Cancel();
            generation = _generationTask;
        }
        finally
        {
            _stateGate.Release();
        }

        if (generation is not null)
        {
            await AwaitExpectedGenerationEndAsync(generation, cancellationToken);
        }
    }

    public async Task SetAdditionalInstructionsAsync(
        string? additionalInstructions,
        CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
            if (_exclusiveOperation)
            {
                throw new InvalidOperationException(
                    "Quick Chat is currently resetting or preparing to exit.");
            }

            CurrentState.AdditionalInstructions = additionalInstructions;
            if (_libraryState is not null)
            {
                // Instructions belong to Quick Chat, not to one conversation.
                _libraryState.AdditionalInstructions = additionalInstructions;
                await _library!.SaveAsync(_libraryState, cancellationToken);
                if (CurrentState.Messages.Count > 0) await _store.SaveAsync(CurrentState, cancellationToken);
            }
            else
            {
                await _store.SaveAsync(CurrentState, cancellationToken);
            }

            RaiseChanged(QuickChatConversationChangeKind.AdditionalInstructionsChanged);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task SaveDraftAsync(string? draft, CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            if (!_initialized || _libraryState is null) return;
            var normalized = string.IsNullOrWhiteSpace(draft) ? null : draft;
            var index = _libraryState.Conversations.FindIndex(summary => summary.Id == _currentConversationId);
            if (index < 0)
            {
                _pendingDraft = normalized;
                return;
            }

            if (string.Equals(_libraryState.Conversations[index].Draft, normalized, StringComparison.Ordinal)) return;
            await SaveListedDraftAsync(index, normalized, cancellationToken);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    /// <summary>Saves a listed conversation's draft (gate held); a failed save leaves the draft as it was, so a retry writes it.</summary>
    private async Task SaveListedDraftAsync(int index, string? draft, CancellationToken cancellationToken)
    {
        var previous = _libraryState!.Conversations[index];
        _libraryState.Conversations[index] = previous with { Draft = draft };
        try
        {
            await _library!.SaveAsync(_libraryState, cancellationToken);
        }
        catch
        {
            _libraryState.Conversations[index] = previous;
            throw;
        }
    }

    public async Task SaveDraftForAsync(Guid conversationId, string? draft, CancellationToken cancellationToken = default)
    {
        if (conversationId == _currentConversationId)
        {
            await SaveDraftAsync(draft, cancellationToken);
            return;
        }

        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            if (!_initialized || _libraryState is null) return;
            var normalized = string.IsNullOrWhiteSpace(draft) ? null : draft;
            var index = _libraryState.Conversations.FindIndex(summary => summary.Id == conversationId);
            if (index < 0
                || string.Equals(_libraryState.Conversations[index].Draft, normalized, StringComparison.Ordinal)) return;
            await SaveListedDraftAsync(index, normalized, cancellationToken);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task DeleteUnsentAttachmentAsync(
        string assetFileName,
        CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsureInitialized();
            if (GetReferencedAssetFileNames().Contains(assetFileName))
            {
                throw new InvalidOperationException(
                    "A persisted conversation attachment cannot be deleted as unsent.");
            }

            await _imageStore.DeleteAsync(assetFileName, cancellationToken);
            _attachmentContentCache?.Remove(assetFileName);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public Task NewChatAsync(CancellationToken cancellationToken = default) => NewChatAsync(cancellationToken, authority: null);

    public Task NewChatForStepAsync(Controller.ControllerStepAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        return NewChatAsync(authority.Token, authority);
    }

    private async Task NewChatAsync(CancellationToken cancellationToken, Controller.ControllerStepAuthority? authority)
    {
        var generation = await BeginExclusiveOperationAsync(cancellationToken, authority: authority);
        try
        {
            await AwaitExpectedGenerationEndAsync(generation, cancellationToken);
            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                authority?.ThrowIfRevoked();
                // Once a Controller step's new chat is open it is saved and shown, even when the step is stopped meanwhile.
                var saving = authority is null ? cancellationToken : CancellationToken.None;
                if (_library is not null)
                {
                    // The current conversation stays in the list; a new, empty one opens.
                    if (CurrentState.Messages.Count == 0)
                    {
                        _pendingDraft = null;
                        RaiseChanged(QuickChatConversationChangeKind.Reset);
                        return;
                    }

                    await OpenConversationLockedAsync(Guid.NewGuid(), cancellationToken, authority: authority);
                    await _library.SaveAsync(_libraryState!, saving);
                    RaiseChanged(QuickChatConversationChangeKind.Reset);
                    RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
                    return;
                }

                var previousAssets = GetReferencedAssetFileNames();
                var additionalInstructions = CurrentState.AdditionalInstructions;
                var freshState = new QuickChatConversationState
                {
                    AdditionalInstructions = additionalInstructions
                };
                await _store.SaveAsync(freshState, cancellationToken);
                CurrentState = freshState;
                RaiseChanged(QuickChatConversationChangeKind.Reset);
                await DeleteAssetsAsync(previousAssets, saving);
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            await EndExclusiveOperationAsync();
        }
    }

    public async Task SwitchToAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        if (_library is null) throw new NotSupportedException();
        await OpenConversationCoreAsync(conversationId, createIfMissing: false, throwIfMissing: true, cancellationToken);
    }

    public async Task<bool> OpenConversationAsync(
        Guid conversationId,
        bool createIfMissing,
        CancellationToken cancellationToken = default)
    {
        if (_library is null) return conversationId == _currentConversationId;
        return await OpenConversationCoreAsync(conversationId, createIfMissing, throwIfMissing: false, cancellationToken);
    }

    private async Task<bool> OpenConversationCoreAsync(
        Guid conversationId, bool createIfMissing, bool throwIfMissing, CancellationToken cancellationToken)
    {
        var generation = await BeginExclusiveOperationAsync(cancellationToken);
        try
        {
            await AwaitExpectedGenerationEndAsync(generation, cancellationToken);
            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                if (conversationId == _currentConversationId) return true;
                if (!createIfMissing && _libraryState!.Conversations.All(summary => summary.Id != conversationId))
                {
                    if (throwIfMissing) throw new InvalidOperationException("That conversation no longer exists.");
                    return false;
                }

                var before = (Id: _currentConversationId, Store: _store, State: CurrentState, Draft: _pendingDraft, Active: _libraryState!.ActiveConversationId);
                try
                {
                    await OpenConversationLockedAsync(conversationId, cancellationToken);
                    await _library!.SaveAsync(_libraryState, cancellationToken);
                }
                catch
                {
                    // Nobody was told about the switch: the conversation on screen stays the open one.
                    _currentConversationId = before.Id;
                    _store = before.Store;
                    CurrentState = before.State;
                    _pendingDraft = before.Draft;
                    _libraryState.ActiveConversationId = before.Active;
                    throw;
                }

                RaiseChanged(QuickChatConversationChangeKind.Reset);
                RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
                return true;
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            await EndExclusiveOperationAsync();
        }
    }

    public async Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        if (_library is null) throw new NotSupportedException();
        var generation = conversationId == _currentConversationId
            ? await BeginExclusiveOperationAsync(cancellationToken)
            : await BeginExclusiveOperationAsync(cancellationToken, stopGeneration: false);
        try
        {
            await AwaitExpectedGenerationEndAsync(conversationId == _currentConversationId ? generation : null, cancellationToken);
            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                var summary = _libraryState!.Conversations.FirstOrDefault(item => item.Id == conversationId);
                var assets = summary?.Assets.ToList() ?? [];
                if (conversationId == _currentConversationId)
                {
                    assets.AddRange(CurrentState.Messages.SelectMany(message => message.Attachments).Select(attachment => attachment.AssetFileName));
                }

                _libraryState.Conversations.RemoveAll(item => item.Id == conversationId);
                await _library.DeleteConversationAsync(conversationId, cancellationToken);
                if (conversationId == _currentConversationId)
                {
                    var next = _libraryState.Conversations.FirstOrDefault()?.Id ?? Guid.NewGuid();
                    await OpenConversationLockedAsync(next, cancellationToken, saveCurrent: false);
                    RaiseChanged(QuickChatConversationChangeKind.Reset);
                }

                await _library.SaveAsync(_libraryState, cancellationToken);
                await DeleteAssetsAsync(assets, cancellationToken);
                RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            await EndExclusiveOperationAsync();
        }
    }

    /// <summary>
    /// Takes conversations out of the list as one step, keeping each one restorable: its file is
    /// set aside (not deleted) and its images stay. A reply streaming in the open conversation is
    /// stopped when that conversation is among them (its partial text is saved first, so Undo
    /// brings it back as it was); a reply elsewhere is not touched. When saving the list fails,
    /// everything is put back and the exception is rethrown.
    /// </summary>
    public async Task<QuickChatRemoval> RemoveConversationsAsync(
        IReadOnlyCollection<Guid> conversationIds,
        CancellationToken cancellationToken = default)
    {
        if (_library is null) throw new NotSupportedException();
        var includesCurrent = conversationIds.Contains(_currentConversationId);
        var generation = await BeginExclusiveOperationAsync(cancellationToken, stopGeneration: includesCurrent);
        try
        {
            await AwaitExpectedGenerationEndAsync(includesCurrent ? generation : null, cancellationToken);
            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                if (includesCurrent && CurrentState.Messages.Count > 0)
                {
                    // The open conversation's file holds what Undo restores (its list entry,
                    // with its date and place, is kept as it is).
                    await _store.SaveAsync(CurrentState, cancellationToken);
                }

                var removed = _libraryState!.Conversations
                    .Select((summary, index) => new RemovedConversation(summary, index))
                    .Where(item => conversationIds.Contains(item.Summary.Id))
                    .ToList();
                if (removed.Count == 0) return new QuickChatRemoval([], null);
                var wasCurrent = removed.Any(item => item.Summary.Id == _currentConversationId) ? _currentConversationId : (Guid?)null;
                var retainedFiles = new List<Guid>();
                try
                {
                    foreach (var item in removed)
                    {
                        await _library.RetainConversationAsync(item.Summary.Id, cancellationToken);
                        retainedFiles.Add(item.Summary.Id);
                    }

                    _libraryState.Conversations.RemoveAll(summary => conversationIds.Contains(summary.Id));
                    if (wasCurrent is not null)
                    {
                        var next = _libraryState.Conversations.FirstOrDefault()?.Id ?? Guid.NewGuid();
                        await OpenConversationLockedAsync(next, cancellationToken, saveCurrent: false);
                    }

                    await _library.SaveAsync(_libraryState, cancellationToken);
                }
                catch
                {
                    foreach (var id in retainedFiles) await TryRestoreRetainedAsync(id);
                    InsertSummaries(removed);
                    if (wasCurrent is { } current && _currentConversationId != current)
                        await OpenConversationLockedAsync(current, CancellationToken.None, saveCurrent: false);
                    if (wasCurrent is not null) RaiseChanged(QuickChatConversationChangeKind.Reset);
                    RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
                    throw;
                }

                _retainedConversations.AddRange(removed.Select(item => item.Summary));
                if (wasCurrent is not null) RaiseChanged(QuickChatConversationChangeKind.Reset);
                RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
                return new QuickChatRemoval(removed, wasCurrent);
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            await EndExclusiveOperationAsync();
        }
    }

    /// <summary>
    /// Puts removed conversations back where they were in the list, with their messages,
    /// drafts and images, and saves the list. The conversation that was open opens again
    /// when the chat open now is the empty one the deletion left. Throws
    /// <see cref="QuickChatRestoreConflictException"/> rather than overwrite a conversation that
    /// exists; any failure leaves everything as it was before the call.
    /// </summary>
    public async Task RestoreConversationsAsync(QuickChatRemoval removal, CancellationToken cancellationToken = default)
    {
        if (_library is null) throw new NotSupportedException();
        if (removal.Removed.Count == 0) return;
        await BeginExclusiveOperationAsync(cancellationToken, stopGeneration: false);
        try
        {
            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                var ids = removal.Removed.Select(item => item.Summary.Id).ToHashSet();
                if (_libraryState!.Conversations.Any(summary => ids.Contains(summary.Id)) || ids.Contains(_currentConversationId))
                    throw new QuickChatRestoreConflictException();
                var restoredFiles = new List<Guid>();
                try
                {
                    foreach (var id in ids)
                    {
                        await _library.RestoreRetainedConversationAsync(id, cancellationToken);
                        restoredFiles.Add(id);
                    }

                    InsertSummaries(removal.Removed);
                    await _library.SaveAsync(_libraryState, cancellationToken);
                }
                catch (System.IO.IOException exception) when (restoredFiles.Count < ids.Count)
                {
                    foreach (var id in restoredFiles) await TryRetainAsync(id);
                    _libraryState.Conversations.RemoveAll(summary => ids.Contains(summary.Id));
                    throw new QuickChatRestoreConflictException(exception);
                }
                catch
                {
                    foreach (var id in restoredFiles) await TryRetainAsync(id);
                    _libraryState.Conversations.RemoveAll(summary => ids.Contains(summary.Id));
                    throw;
                }

                _retainedConversations.RemoveAll(summary => ids.Contains(summary.Id));
                // It opens again only in place of the empty chat the deletion left (nothing typed,
                // nothing streaming): a chat in use is never closed by an Undo.
                if (removal.WasCurrent is { } current && !IsGenerating
                    && CurrentState.Messages.Count == 0 && string.IsNullOrEmpty(CurrentDraft))
                {
                    try
                    {
                        await OpenConversationLockedAsync(current, cancellationToken);
                    }
                    catch (Exception exception) when (exception is System.IO.IOException or System.Text.Json.JsonException)
                    {
                        // Restored and saved; it simply stays closed. It opens from the list.
                        System.Diagnostics.Trace.TraceWarning($"FloatingTools: reopening a restored chat failed: {exception}");
                    }

                    RaiseChanged(QuickChatConversationChangeKind.Reset);
                }

                RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            await EndExclusiveOperationAsync();
        }
    }

    /// <summary>Makes a removal final: the set-aside files and the images no other conversation uses are deleted.</summary>
    public async Task FinishRemovedConversationsAsync(QuickChatRemoval removal, CancellationToken cancellationToken = default)
    {
        if (_library is null || removal.Removed.Count == 0) return;
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            var ids = removal.Removed.Select(item => item.Summary.Id)
                .Where(id => _libraryState?.Conversations.Any(summary => summary.Id == id) != true && id != _currentConversationId)
                .ToHashSet();
            if (ids.Count == 0) return;
            _retainedConversations.RemoveAll(summary => ids.Contains(summary.Id));
            foreach (var id in ids) await _library.DeleteRetainedConversationAsync(id, cancellationToken);
            await DeleteAssetsAsync(
                removal.Removed.Where(item => ids.Contains(item.Summary.Id)).SelectMany(item => item.Summary.Assets),
                cancellationToken);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private void InsertSummaries(IEnumerable<RemovedConversation> removed)
    {
        foreach (var item in removed.OrderBy(item => item.Index))
        {
            if (_libraryState!.Conversations.Any(summary => summary.Id == item.Summary.Id)) continue;
            _libraryState.Conversations.Insert(Math.Clamp(item.Index, 0, _libraryState.Conversations.Count), item.Summary);
        }
    }

    private async Task TryRestoreRetainedAsync(Guid id)
    {
        try { await _library!.RestoreRetainedConversationAsync(id); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException) { }
    }

    private async Task TryRetainAsync(Guid id)
    {
        try { await _library!.RetainConversationAsync(id); }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException) { }
    }

    public async Task PrepareForExitAsync(CancellationToken cancellationToken = default)
    {
        var generation = await BeginExclusiveOperationAsync(cancellationToken);
        try
        {
            await AwaitExpectedGenerationEndAsync(generation, cancellationToken);
            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                if (_library is null || CurrentState.Messages.Count > 0)
                {
                    await _store.SaveAsync(CurrentState, CancellationToken.None);
                }

                if (_libraryState is not null)
                {
                    await _library!.SaveAsync(_libraryState, CancellationToken.None);
                }
            }
            finally
            {
                _stateGate.Release();
            }
        }
        finally
        {
            await EndExclusiveOperationAsync();
        }
    }

    /// <summary>Opens a conversation (gate held): saves the current one, loads the other.</summary>
    private async Task OpenConversationLockedAsync(Guid id, CancellationToken cancellationToken, bool saveCurrent = true,
        Controller.ControllerStepAuthority? authority = null)
    {
        if (saveCurrent && _initialized && CurrentState.Messages.Count > 0)
        {
            await _store.SaveAsync(CurrentState, cancellationToken);
        }

        // Saving the open conversation waited: a Controller step opens the other one only if it may still act.
        authority?.ThrowIfRevoked();
        _attachmentContentCache?.Clear();
        _pendingDraft = null;
        _currentConversationId = id;
        _store = _library!.StoreFor(id);
        var exists = _libraryState!.Conversations.Any(summary => summary.Id == id);
        CurrentState = exists ? await _store.LoadAsync(cancellationToken) : new QuickChatConversationState();
        CurrentState.AdditionalInstructions = _libraryState.AdditionalInstructions;
        _libraryState.ActiveConversationId = exists ? id : null;
    }

    private QuickChatMessage NewAssistantMessage() => new()
    {
        Id = Guid.NewGuid(),
        Role = QuickChatMessageRole.Assistant,
        Text = string.Empty,
        CreatedAt = _timeProvider.GetUtcNow(),
        Status = QuickChatMessageStatus.InProgress
    };

    private static void ResetForGeneration(QuickChatMessage assistantMessage)
    {
        assistantMessage.Text = string.Empty;
        assistantMessage.ErrorMessage = null;
        assistantMessage.Provider = null;
        assistantMessage.Model = null;
        assistantMessage.OmittedMessages = null;
        assistantMessage.Status = QuickChatMessageStatus.InProgress;
    }

    /// <summary>Saves the open conversation (gate held); with a library, also its list entry.</summary>
    private async Task SaveCurrentAsync(CancellationToken cancellationToken, bool updateIndex, string? draft = null)
    {
        await _store.SaveAsync(CurrentState, cancellationToken);
        if (!updateIndex || _libraryState is null) return;
        var index = _libraryState.Conversations.FindIndex(summary => summary.Id == _currentConversationId);
        var existingDraft = index >= 0 ? _libraryState.Conversations[index].Draft : _pendingDraft;
        var summary = JsonQuickChatLibrary.Summarize(
            _currentConversationId,
            CurrentState,
            _timeProvider.GetUtcNow(),
            draft ?? existingDraft);
        if (index >= 0) _libraryState.Conversations.RemoveAt(index);
        _libraryState.Conversations.Insert(0, summary);
        _libraryState.ActiveConversationId = _currentConversationId;
        await _library!.SaveAsync(_libraryState, cancellationToken);
        RaiseChanged(QuickChatConversationChangeKind.ConversationsChanged);
    }

    /// <summary>
    /// After a failed send (gate held, the messages already taken back in memory): the messages may have
    /// reached the conversation's file before its list entry failed. Best effort; the next save writes the
    /// whole conversation anyway.
    /// </summary>
    private async Task TakeBackUnlistedExchangeAsync()
    {
        try
        {
            if (_library is not null && CurrentState.Messages.Count == 0)
                await _library.DeleteConversationAsync(_currentConversationId, CancellationToken.None);
            else
                await _store.SaveAsync(CurrentState, CancellationToken.None);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
        }
    }

    private Task StartGenerationLocked(
        QuickChatMessage assistantMessage,
        CancellationToken callerCancellationToken,
        DebugAiRequestTiming timing)
    {
        _generationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            callerCancellationToken);
        IsGenerating = true;
        RaiseChanged(QuickChatConversationChangeKind.IsGeneratingChanged);
        _generationTask = RunGenerationAsync(
            assistantMessage,
            _generationCancellation,
            timing);
        return _generationTask;
    }

    private async Task RunGenerationAsync(
        QuickChatMessage assistantMessage,
        CancellationTokenSource generationCancellation,
        DebugAiRequestTiming timing)
    {
        await Task.Yield();
        var completed = false;
        var firstDeltaPublished = false;
        var firstPartialStatePersisted = false;
        var outcome = "failure";
        var buffer = new StringBuilder();
        var published = 0;
        long? lastPublish = null;
        DateTimeOffset? lastPartialSave = null;
        try
        {
            timing.Mark("stream_iteration_started");
            await foreach (var streamEvent in _aiService.StreamResponseAsync(
                CurrentState,
                generationCancellation.Token))
            {
                if (streamEvent.Kind == QuickChatStreamEventKind.Started)
                {
                    if (streamEvent.Route is { } route)
                    {
                        assistantMessage.Provider = AiProviderCatalog.Get(route.Provider).SettingsId;
                        assistantMessage.Model = route.Model;
                    }

                    assistantMessage.OmittedMessages = streamEvent.OmittedMessages > 0 ? streamEvent.OmittedMessages : null;
                    continue;
                }

                if (streamEvent.Kind == QuickChatStreamEventKind.TextDelta)
                {
                    buffer.Append(streamEvent.Text);
                    var nowTicks = _timeProvider.GetTimestamp();
                    if (lastPublish is { } previous
                        && _timeProvider.GetElapsedTime(previous, nowTicks) < _publishInterval)
                    {
                        continue;
                    }

                    lastPublish = nowTicks;
                    await _stateGate.WaitAsync(generationCancellation.Token);
                    try
                    {
                        published = PublishLocked(assistantMessage, buffer, published);
                        if (!firstDeltaPublished)
                        {
                            firstDeltaPublished = true;
                            timing.Mark("first_delta_published_to_ui");
                        }

                        var now = _timeProvider.GetUtcNow();
                        if (lastPartialSave is null
                            || now - lastPartialSave >= _partialSaveInterval)
                        {
                            await _store.SaveAsync(
                                CurrentState,
                                generationCancellation.Token);
                            lastPartialSave = now;
                            if (!firstPartialStatePersisted)
                            {
                                firstPartialStatePersisted = true;
                                timing.Mark("first_partial_state_persisted");
                            }
                        }
                    }
                    finally
                    {
                        _stateGate.Release();
                    }
                }
                else if (streamEvent.Kind == QuickChatStreamEventKind.Completed)
                {
                    completed = true;
                    timing.Mark("stream_completion_received");
                }
            }

            if (!completed)
            {
                throw new QuickChatServiceException(
                    QuickChatFailureKind.InvalidResponse,
                    "The Quick Chat response ended before completion.");
            }

            await SetTerminalStateAsync(
                assistantMessage,
                buffer,
                QuickChatMessageStatus.Completed,
                errorMessage: null);
            timing.Mark("terminal_state_persisted");
            outcome = "success";
        }
        catch (OperationCanceledException) when (
            generationCancellation.IsCancellationRequested)
        {
            await SetTerminalStateAsync(
                assistantMessage,
                buffer,
                QuickChatMessageStatus.Interrupted,
                errorMessage: null);
            timing.Mark("terminal_state_persisted");
            outcome = "cancelled";
        }
        catch (Exception exception)
        {
            await SetTerminalStateAsync(
                assistantMessage,
                buffer,
                QuickChatMessageStatus.Error,
                CreateSafeErrorMessage(exception));
            timing.Mark("terminal_state_persisted");
            outcome = "failure";
            throw;
        }
        finally
        {
            await _stateGate.WaitAsync();
            try
            {
                if (ReferenceEquals(_generationCancellation, generationCancellation))
                {
                    _generationCancellation = null;
                    _generationTask = null;
                    IsGenerating = false;
                    RaiseChanged(QuickChatConversationChangeKind.IsGeneratingChanged);
                    timing.Mark("generation_state_cleared");
                }
            }
            finally
            {
                _stateGate.Release();
                generationCancellation.Dispose();
                timing.Complete(outcome);
            }
        }
    }

    /// <summary>Shows the buffered text (gate held); returns how much of the buffer is now shown.</summary>
    private int PublishLocked(QuickChatMessage assistantMessage, StringBuilder buffer, int published)
    {
        if (buffer.Length == published) return published;
        assistantMessage.Text = buffer.ToString();
        RaiseChanged(QuickChatConversationChangeKind.MessageUpdated, assistantMessage);
        return buffer.Length;
    }

    private async Task SetTerminalStateAsync(
        QuickChatMessage assistantMessage,
        StringBuilder buffer,
        QuickChatMessageStatus status,
        string? errorMessage)
    {
        await _stateGate.WaitAsync();
        try
        {
            // Whatever arrived is kept, also when the reply was stopped or failed part way.
            if (buffer.Length > 0) assistantMessage.Text = buffer.ToString();
            assistantMessage.Status = status;
            assistantMessage.ErrorMessage = errorMessage;
            RaiseChanged(QuickChatConversationChangeKind.MessageUpdated, assistantMessage);
            await SaveCurrentAsync(CancellationToken.None, updateIndex: true);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private async Task<Task?> BeginExclusiveOperationAsync(
        CancellationToken cancellationToken,
        bool stopGeneration = true,
        Controller.ControllerStepAuthority? authority = null)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            authority?.ThrowIfRevoked();
            EnsureInitialized();
            if (_exclusiveOperation)
            {
                throw new InvalidOperationException(
                    "A Quick Chat reset or exit operation is already running.");
            }

            _exclusiveOperation = true;
            if (stopGeneration) _generationCancellation?.Cancel();
            return _generationTask;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private async Task EndExclusiveOperationAsync()
    {
        await _stateGate.WaitAsync();
        try
        {
            _exclusiveOperation = false;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private static async Task AwaitExpectedGenerationEndAsync(
        Task? generation,
        CancellationToken cancellationToken)
    {
        if (generation is null)
        {
            return;
        }

        try
        {
            await generation.WaitAsync(cancellationToken);
        }
        catch (QuickChatServiceException)
        {
            // The generation already persisted a safe Error state. Reset/exit
            // remains allowed to finish after an expected provider failure.
        }
    }

    private async Task DeleteUnreferencedAssetsAsync(CancellationToken cancellationToken)
    {
        var referenced = GetReferencedAssetFileNames();
        foreach (var assetFileName in _imageStore.GetManagedAssetFileNames())
        {
            if (!referenced.Contains(assetFileName))
            {
                await _imageStore.DeleteAsync(assetFileName, cancellationToken);
            }
        }
    }

    private async Task DeleteAssetsAsync(IEnumerable<string> assetFileNames, CancellationToken cancellationToken)
    {
        var stillReferenced = GetReferencedAssetFileNames();
        foreach (var assetFileName in assetFileNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(assetFileName) || stillReferenced.Contains(assetFileName)) continue;
            await _imageStore.DeleteAsync(assetFileName, cancellationToken);
            _attachmentContentCache?.Remove(assetFileName);
        }
    }

    /// <summary>Images the open conversation and every saved conversation still use.</summary>
    private HashSet<string> GetReferencedAssetFileNames()
    {
        var names = CurrentState.Messages
            .SelectMany(message => message.Attachments)
            .Select(attachment => attachment.AssetFileName)
            .Where(assetFileName => !string.IsNullOrWhiteSpace(assetFileName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_libraryState is not null)
        {
            foreach (var summary in _libraryState.Conversations)
            {
                if (summary.Id == _currentConversationId) continue;
                names.UnionWith(summary.Assets);
            }
        }

        foreach (var summary in _retainedConversations) names.UnionWith(summary.Assets);

        return names;
    }

    private void EnsureCanStartGeneration()
    {
        EnsureInitialized();
        if (_exclusiveOperation || IsGenerating)
        {
            throw new InvalidOperationException(
                "Quick Chat already has an active operation.");
        }
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
        {
            throw new InvalidOperationException(
                "Quick Chat must be initialized before use.");
        }
    }

    private static QuickChatAttachment CloneAttachment(QuickChatAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return new QuickChatAttachment
        {
            Id = attachment.Id,
            Type = attachment.Type,
            AssetFileName = attachment.AssetFileName,
            MediaType = attachment.MediaType,
            Width = attachment.Width,
            Height = attachment.Height
        };
    }

    private static string CreateSafeErrorMessage(Exception exception) =>
        exception is QuickChatServiceException serviceException
            ? serviceException.FailureKind switch
            {
                // Provider and configuration messages are written for the user and carry no request content.
                QuickChatFailureKind.NotConfigured or QuickChatFailureKind.Provider => serviceException.Message,
                QuickChatFailureKind.MissingManagedImage =>
                    "An attached image is missing or unavailable.",
                QuickChatFailureKind.InvalidResponse =>
                    "Quick Chat received an invalid response.",
                _ => "Quick Chat could not reach the AI service."
            }
            : "Quick Chat could not complete the request.";

    private void RaiseChanged(
        QuickChatConversationChangeKind kind,
        QuickChatMessage? message = null) =>
        Changed?.Invoke(this, new QuickChatConversationChangedEventArgs(kind, message));

    /// <summary>Placeholder before a library conversation is opened.</summary>
    private sealed class NullStore : IQuickChatStore
    {
        public Task<QuickChatConversationState> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new QuickChatConversationState());

        public Task SaveAsync(QuickChatConversationState state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}

public enum QuickChatConversationChangeKind
{
    Reset,
    MessageAdded,
    MessageUpdated,
    IsGeneratingChanged,
    AdditionalInstructionsChanged,
    /// <summary>The list of saved conversations (titles, order, which is open) changed.</summary>
    ConversationsChanged
}

public sealed class QuickChatConversationChangedEventArgs(
    QuickChatConversationChangeKind kind,
    QuickChatMessage? message = null) : EventArgs
{
    public QuickChatConversationChangeKind Kind { get; } = kind;

    public QuickChatMessage? Message { get; } = message;
}

/// <summary>A conversation taken out of the list, with its place there.</summary>
public sealed record RemovedConversation(QuickChatConversationSummary Summary, int Index);

/// <summary>Conversations removed as one step, and the one that was open (if it was among them).</summary>
public sealed record QuickChatRemoval(IReadOnlyList<RemovedConversation> Removed, Guid? WasCurrent);

/// <summary>A restore would overwrite a conversation that exists; nothing was changed.</summary>
public sealed class QuickChatRestoreConflictException(Exception? inner = null)
    : InvalidOperationException("A chat with the same identity exists. Nothing was restored.", inner);
