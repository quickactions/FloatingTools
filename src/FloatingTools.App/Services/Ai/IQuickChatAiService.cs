using System.Net;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Ai;

/// <summary>Quick Chat's request boundary: one conversation in, a streamed reply out.</summary>
public interface IQuickChatAiService
{
    /// <summary>
    /// Streams a reply to the conversation as it stands. The first event may be
    /// <see cref="QuickChatStreamEventKind.Started"/> (which provider and model answer);
    /// text deltas follow, then exactly one <see cref="QuickChatStreamEventKind.Completed"/>.
    /// </summary>
    IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
        QuickChatConversationState conversation,
        CancellationToken cancellationToken = default);

    Task<string> GetResponseAsync(
        QuickChatConversationState conversation,
        CancellationToken cancellationToken = default);
}

public enum QuickChatStreamEventKind
{
    TextDelta,
    Completed,
    /// <summary>The request was sent: <see cref="QuickChatStreamEvent.Route"/> names who answers.</summary>
    Started
}

public sealed record QuickChatStreamEvent(
    QuickChatStreamEventKind Kind,
    string? Text = null)
{
    public AiRoute? Route { get; init; }

    /// <summary>Earlier messages left out of the request to keep it within the context budget.</summary>
    public int OmittedMessages { get; init; }

    public AiUsage? Usage { get; init; }
}

public enum QuickChatFailureKind
{
    NotConfigured,
    HttpFailure,
    InvalidResponse,
    MissingManagedImage,
    /// <summary>The AI provider could not answer; the message says why and is safe to show.</summary>
    Provider
}

public sealed class QuickChatServiceException : Exception
{
    public QuickChatServiceException(
        QuickChatFailureKind failureKind,
        string message,
        Exception? innerException = null,
        HttpStatusCode? statusCode = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        StatusCode = statusCode;
    }

    public QuickChatFailureKind FailureKind { get; }

    public HttpStatusCode? StatusCode { get; }

    /// <summary>The shared error kind when the failure came from the AI provider.</summary>
    public AiErrorKind? ProviderErrorKind => (InnerException as AiProviderException)?.Kind;
}
