using System.ComponentModel;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// What the floating composer's drafts need from the tool they were taken out of (Quick Chat or the
/// Controller). Each tool sends through its own send path, with its own checks.
/// </summary>
public interface IFloatingComposerHost : INotifyPropertyChanged
{
    /// <summary>Nothing more can be sent until what runs now has finished.</summary>
    bool IsBusy { get; }

    bool TakesImages { get; }

    /// <summary>The longest draft the tool's own composer takes (0: no limit).</summary>
    int MaximumDraftLength { get; }

    FloatingComposerWords Words { get; }

    /// <summary>"Send to…" (null: not offered).</summary>
    ComposerDestinations? Destinations { get; }

    /// <summary>What "Send to…" offers from this composer.</summary>
    Task<IReadOnlyList<ComposerDestination>> LoadDestinationsAsync(QuickChatDetachedComposerViewModel composer);

    Task<DetachedSendResult> SendFromDetachedAsync(
        QuickChatDetachedComposerViewModel composer, string text, IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments);

    /// <summary>Takes the drafts, as they are when they move, back into the panel; nothing while <c>CanReturn</c> is false.</summary>
    Task ReturnDetachedComposerAsync(QuickChatDetachedComposerViewModel composer);

    Task DiscardDetachedComposerAsync(QuickChatDetachedComposerViewModel composer);

    void CloseDetachedComposer(QuickChatDetachedComposerViewModel composer);

    Task<bool> AttachClipboardImageToDraftAsync(QuickChatDetachedComposerViewModel composer, QuickChatDraftViewModel draft);

    /// <summary>Removes one unsent image from the draft that holds it, with the tool's own cleanup of its file.</summary>
    Task RemoveDraftImageAsync(QuickChatPendingAttachmentViewModel attachment);

    /// <summary>Shows the draft's images in the panel; a text when that is not possible.</summary>
    Task<string?> ShowDetachedConversationAsync(QuickChatDetachedComposerViewModel composer);
}

/// <summary>A tool whose composer can float: what the window presenter follows.</summary>
public interface IFloatingComposerSource : INotifyPropertyChanged
{
    QuickChatDetachedComposerViewModel? DetachedComposer { get; }

    /// <summary>The composer has just left the panel.</summary>
    event EventHandler? ComposerDetached;

    /// <summary>The panel should show this tool (a send, a return).</summary>
    event EventHandler? ConversationShowRequested;

    Models.ToolId Tool { get; }

    /// <summary>Called before the panel selects this tool.</summary>
    void PrepareToShow();
}

/// <summary>The words of the floating composer that name its tool.</summary>
public sealed record FloatingComposerWords(
    string WindowTitle, string ReturnTip, string ReturnName, string NothingToSend, string Waiting);

/// <summary>Where "Send to…" can take one draft: the Controller, or one saved Quick Chat conversation.</summary>
/// <param name="ConversationId">Null for the Controller.</param>
public sealed record ComposerDestination(Guid? ConversationId, string Title)
{
    public bool IsController => ConversationId is null;
}

/// <summary>
/// "Send to…": hands one draft to another tool's own send path. It adds no permission and no path of
/// its own; the Controller takes it as an instruction the owner submitted, under the usual checks.
/// </summary>
public sealed class ComposerDestinations(QuickChatViewModel quickChat, ControllerToolViewModel controller)
{
    internal QuickChatViewModel QuickChat { get; } = quickChat;

    internal ControllerToolViewModel Controller { get; } = controller;

    /// <summary>Why this draft cannot go there, said before anything is sent (null: it can).</summary>
    public string? Problem(ComposerDestination destination, string text, int imageCount) => destination.IsController
        ? Controller.DraftProblem(text, imageCount)
        : QuickChat.DraftProblem(destination.ConversationId!.Value, imageCount);

    public Task<DetachedSendResult> SendAsync(
        ComposerDestination destination, string text, IReadOnlyList<QuickChatPendingAttachmentViewModel> attachments) =>
        destination.ConversationId is { } conversation
            ? QuickChat.SendDraftToConversationAsync(conversation, text, attachments)
            : attachments.Count > 0
                ? Task.FromResult(DetachedSendResult.Rejected(Controller.DraftProblem(text, attachments.Count)!))
                : Controller.SubmitDraftAsync(text);
}
