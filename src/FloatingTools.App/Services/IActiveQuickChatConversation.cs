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

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task SendAsync(
        string? text,
        IReadOnlyList<QuickChatAttachment>? attachments = null,
        CancellationToken cancellationToken = default);

    Task RetryAsync(
        Guid assistantMessageId,
        CancellationToken cancellationToken = default);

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

    Task PrepareForExitAsync(CancellationToken cancellationToken = default);
}
