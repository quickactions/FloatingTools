using System.Runtime.CompilerServices;
using System.Text;
using FloatingTools.App.Diagnostics;
using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Ai;

/// <summary>
/// Quick Chat on the shared AI client: the Quick Chat route is read when a reply starts (a
/// Settings change applies to the next reply, never to one already streaming), the request is
/// built within the context budget, and provider failures become safe Quick Chat errors.
/// </summary>
public sealed class QuickChatAiService(IAiClient client, QuickChatRequestBuilder requestBuilder) : IQuickChatAiService
{
    private readonly IAiClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly QuickChatRequestBuilder _requestBuilder = requestBuilder ?? throw new ArgumentNullException(nameof(requestBuilder));

    public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
        QuickChatConversationState conversation,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        using var timing = DebugAiRequestTiming.Start("quick_chat", "stream");
        var route = _client.Resolve(AiPurpose.QuickChat);
        if (_client.CheckReady(route) is { } problem)
        {
            timing.Complete("not_configured");
            throw new QuickChatServiceException(QuickChatFailureKind.NotConfigured, problem.Message, problem);
        }

        timing.SetModel(route.Model);
        var prepared = await _requestBuilder.BuildAsync(
            conversation,
            _client.Models.CapabilitiesOf(route.Provider, route.Model),
            cancellationToken).ConfigureAwait(false);
        timing.SetHasImages(prepared.Request.HasImages);
        timing.Mark("payload_ready");
        yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Started)
        {
            Route = route,
            OmittedMessages = prepared.OmittedMessages
        };

        await using var events = _client.StreamAsync(route, prepared.Request, cancellationToken).GetAsyncEnumerator(cancellationToken);
        var first = true;
        while (true)
        {
            AiStreamEvent current;
            try
            {
                if (!await events.MoveNextAsync().ConfigureAwait(false)) break;
                current = events.Current;
            }
            catch (AiProviderException exception)
            {
                timing.Complete(exception.Kind.ToString().ToLowerInvariant());
                throw new QuickChatServiceException(QuickChatFailureKind.Provider, exception.Message, exception, exception.StatusCode);
            }

            if (current.Kind == AiStreamEventKind.TextDelta)
            {
                if (first)
                {
                    first = false;
                    timing.Mark("first_text_delta_received");
                }

                yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta, current.Text);
            }
            else
            {
                timing.Complete("success");
                yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed) { Route = route, Usage = current.Usage };
                yield break;
            }
        }
    }

    public async Task<string> GetResponseAsync(
        QuickChatConversationState conversation,
        CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        await foreach (var item in StreamResponseAsync(conversation, cancellationToken).ConfigureAwait(false))
        {
            if (item.Kind == QuickChatStreamEventKind.TextDelta) text.Append(item.Text);
        }

        return text.ToString();
    }
}
