using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

public interface IActiveQuickChatConversation
{
    event EventHandler<QuickChatConversationChangedEventArgs>? Changed;

    QuickChatConversationState CurrentState { get; }

    IReadOnlyList<QuickChatMessage> Messages { get; }

    string? AdditionalInstructions { get; }

    bool IsGenerating { get; }

    bool IsInitialized { get; }

    /// <summary>The open conversation's identifier (Guid.Empty without a conversation library).</summary>
    Guid CurrentConversationId => Guid.Empty;

    /// <summary>Saved conversations, most recent first (empty without a conversation library).</summary>
    IReadOnlyList<QuickChatConversationSummary> Conversations => [];

    /// <summary>The open conversation's unsent composer text, as last saved.</summary>
    string? CurrentDraft => null;

    /// <summary>True when conversations are kept side by side (New chat keeps the old one).</summary>
    bool SupportsMultipleConversations => false;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task SendAsync(
        string? text,
        IReadOnlyList<QuickChatAttachment>? attachments = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="SendAsync"/> for a message written outside this conversation's composer: the unsent
    /// text saved for the conversation stays.
    /// </summary>
    Task SendKeepingDraftAsync(
        string? text,
        IReadOnlyList<QuickChatAttachment>? attachments = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(text, attachments, cancellationToken);

    Task RetryAsync(
        Guid assistantMessageId,
        CancellationToken cancellationToken = default);

    /// <summary>A new reply in place of the last one (completed, stopped or failed). The previous reply is replaced.</summary>
    Task RegenerateAsync(
        Guid assistantMessageId,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException());

    /// <summary>
    /// Changes a sent question and asks again: every message after it is removed (they answered
    /// the old wording), then a new reply is generated.
    /// </summary>
    Task EditAndResendAsync(
        Guid userMessageId,
        string text,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException());

    Task StopAsync(CancellationToken cancellationToken = default);

    Task SetAdditionalInstructionsAsync(
        string? additionalInstructions,
        CancellationToken cancellationToken = default);

    Task DeleteUnsentAttachmentAsync(
        string assetFileName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a finished exchange made elsewhere in the app (Notes AI hands a long answer over
    /// this way): the question and its already generated answer join the conversation as if
    /// asked here, saved, with no request to the provider. Refused while a response is generating.
    /// </summary>
    Task AppendCompletedExchangeAsync(
        string userText,
        string assistantText,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException());

    Task NewChatAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="NewChatAsync"/> for a Controller step: its authority is asked again after every wait,
    /// right before a running reply is stopped and before the new conversation opens.
    /// </summary>
    Task NewChatForStepAsync(Controller.ControllerStepAuthority authority)
    {
        authority.ThrowIfRevoked();
        return NewChatAsync(authority.Token);
    }

    /// <summary>Opens another saved conversation; a reply still streaming is stopped and kept as it is.</summary>
    Task SwitchToAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException());

    /// <summary>Deletes a saved conversation and its images.</summary>
    Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException());

    /// <summary>Removes conversations as one undoable step (files set aside, images kept).</summary>
    Task<QuickChatRemoval> RemoveConversationsAsync(IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default) =>
        Task.FromException<QuickChatRemoval>(new NotSupportedException());

    /// <summary>Puts removed conversations back; never overwrites one that exists.</summary>
    Task RestoreConversationsAsync(QuickChatRemoval removal, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException());

    /// <summary>Makes a removal final (files and unused images deleted).</summary>
    Task FinishRemovedConversationsAsync(QuickChatRemoval removal, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>Remembers the open conversation's unsent composer text.</summary>
    Task SaveDraftAsync(string? draft, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Opens the conversation a detached composer was taken from. A conversation that is not saved
    /// yet (a blank chat, nothing sent) is opened again as a blank chat with the same identifier
    /// only when <paramref name="createIfMissing"/> is set; a saved conversation that was deleted
    /// is never replaced silently (false). A reply still streaming elsewhere is not stopped for
    /// this: callers check <see cref="IsGenerating"/> first.
    /// </summary>
    async Task<bool> OpenConversationAsync(
        Guid conversationId,
        bool createIfMissing,
        CancellationToken cancellationToken = default)
    {
        if (conversationId == CurrentConversationId) return true;
        if (Conversations.All(summary => summary.Id != conversationId)) return false;
        await SwitchToAsync(conversationId, cancellationToken);
        return true;
    }

    /// <summary>Remembers the unsent text of a conversation that is not necessarily the open one.</summary>
    Task SaveDraftForAsync(Guid conversationId, string? draft, CancellationToken cancellationToken = default) =>
        conversationId == CurrentConversationId
            ? SaveDraftAsync(draft, cancellationToken)
            : Task.CompletedTask;

    Task PrepareForExitAsync(CancellationToken cancellationToken = default);
}
