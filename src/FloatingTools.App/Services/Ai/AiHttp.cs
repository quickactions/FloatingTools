using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FloatingTools.App.Services.Ai;

/// <summary>A provider adapter: one provider's wire format, behind the shared contracts.</summary>
public interface IAiProviderAdapter
{
    AiProviderId Provider { get; }

    /// <exception cref="AiProviderException">The provider gave no usable reply.</exception>
    Task<AiResult> CompleteAsync(string model, AiRequest request, string apiKey, CancellationToken cancellationToken);

    /// <summary>Text as it arrives, then exactly one Completed event; an incomplete stream throws.</summary>
    IAsyncEnumerable<AiStreamEvent> StreamAsync(string model, AiRequest request, string apiKey, CancellationToken cancellationToken);

    /// <summary>The provider's model list (a free metadata request; never a generation).</summary>
    Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(string apiKey, CancellationToken cancellationToken);

    /// <summary>Reads one model's metadata: verifies the key and that it can use the model, without generating anything.</summary>
    Task VerifyModelAsync(string model, string apiKey, CancellationToken cancellationToken);
}

/// <summary>What the adapters share: sending, status mapping and server-sent events.</summary>
public static class AiHttp
{
    /// <summary>A provider error body is read for its type only, and never beyond this size.</summary>
    private const int MaximumErrorBodyCharacters = 64 * 1024;

    /// <summary>One server-sent event's data beyond this size is not a reply this application can use.</summary>
    public const int MaximumEventCharacters = 4 * 1024 * 1024;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static StringContent Json(JsonNode body) =>
        new(body.ToJsonString(JsonOptions), Encoding.UTF8, "application/json");

    /// <summary>Sends; network failures and timeouts become <see cref="AiProviderException"/>; the caller's cancellation stays a cancellation.</summary>
    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        AiProviderId provider,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        try
        {
            return await client.SendAsync(request, completion, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            throw new AiProviderException(AiErrorKind.Timeout, provider, AiErrorMessages.For(AiErrorKind.Timeout, provider), exception);
        }
        catch (HttpRequestException exception)
        {
            throw new AiProviderException(AiErrorKind.Network, provider, AiErrorMessages.For(AiErrorKind.Network, provider), exception)
            {
                // The request never reached the provider.
                IsRejectedBeforeProcessing = exception.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            };
        }
    }

    /// <summary>A provider's error code, read from its error body.</summary>
    public sealed record ErrorDetail(string? Type, string? Code, string? Status, string? Reason, string? Message);

    /// <summary>Maps an unsuccessful response to the shared kinds; the provider's text never reaches the user.</summary>
    public static async Task<AiProviderException> FailureAsync(
        HttpResponseMessage response,
        AiProviderId provider,
        Func<HttpStatusCode, ErrorDetail, AiErrorKind?>? refine,
        CancellationToken cancellationToken)
    {
        var detail = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
        var status = response.StatusCode;
        var kind = refine?.Invoke(status, detail) ?? DefaultKind(status);
        return new AiProviderException(kind, provider, AiErrorMessages.For(kind, provider), statusCode: status)
        {
            RetryAfter = RetryAfter(response),
            IsRejectedBeforeProcessing = kind is AiErrorKind.RateLimited or AiErrorKind.InvalidCredentials
                or AiErrorKind.PermissionDenied or AiErrorKind.QuotaExceeded or AiErrorKind.ModelUnavailable
                or AiErrorKind.InvalidRequest or AiErrorKind.ContextTooLong
                || (int)status is 503 or 529
        };
    }

    public static AiErrorKind DefaultKind(HttpStatusCode status) => (int)status switch
    {
        400 => AiErrorKind.InvalidRequest,
        401 => AiErrorKind.InvalidCredentials,
        402 => AiErrorKind.QuotaExceeded,
        403 => AiErrorKind.InvalidCredentials,
        404 => AiErrorKind.ModelUnavailable,
        408 or 504 => AiErrorKind.Timeout,
        413 => AiErrorKind.ContextTooLong,
        429 => AiErrorKind.RateLimited,
        _ => AiErrorKind.ProviderUnavailable
    };

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    private static async Task<ErrorDetail> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var buffer = new char[MaximumErrorBodyCharacters];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(new string(buffer, 0, read));
            var error = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var inner) ? inner : document.RootElement;
            if (error.ValueKind != JsonValueKind.Object) return new(null, null, null, null, null);
            string? reason = null;
            if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in details.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object && String(item, "reason") is { } found)
                    {
                        reason = found;
                        break;
                    }
                }
            }

            return new(String(error, "type"), String(error, "code"), String(error, "status"), reason, String(error, "message"));
        }
        catch (Exception exception) when (exception is JsonException or IOException or HttpRequestException or DecoderFallbackException)
        {
            return new(null, null, null, null, null);
        }
    }

    public static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var number)
            ? number
            : null;

    public static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    /// <summary>Parses a complete JSON reply body; anything else is an invalid response.</summary>
    public static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, AiProviderId provider, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new AiProviderException(AiErrorKind.InvalidResponse, provider, AiErrorMessages.For(AiErrorKind.InvalidResponse, provider), exception);
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException)
        {
            throw new AiProviderException(AiErrorKind.Network, provider, AiErrorMessages.For(AiErrorKind.Network, provider), exception);
        }
    }

    /// <summary>One server-sent event: its name (if any) and its data lines joined by newlines.</summary>
    public readonly record struct ServerSentEvent(string? Name, string Data);

    /// <summary>
    /// Server-sent events from a stream, in order. The stream ending (null) ends the sequence;
    /// whether that is a complete reply is the adapter's decision. A transport failure while
    /// reading is a <see cref="AiErrorKind.StreamInterrupted"/>.
    /// </summary>
    public static async IAsyncEnumerable<ServerSentEvent> ReadEventsAsync(
        Stream stream,
        AiProviderId provider,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? name = null;
        var data = new StringBuilder();
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException)
            {
                throw new AiProviderException(AiErrorKind.StreamInterrupted, provider, AiErrorMessages.For(AiErrorKind.StreamInterrupted, provider), exception);
            }

            if (line is null)
            {
                if (data.Length > 0) yield return new ServerSentEvent(name, data.ToString());
                yield break;
            }

            if (line.Length == 0)
            {
                if (data.Length > 0) yield return new ServerSentEvent(name, data.ToString());
                name = null;
                data.Clear();
                continue;
            }

            if (line.StartsWith(':')) continue; // a comment (keep-alive)
            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                name = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan(5).TrimStart());
                if (data.Length > MaximumEventCharacters)
                {
                    throw new AiProviderException(AiErrorKind.InvalidResponse, provider, AiErrorMessages.For(AiErrorKind.InvalidResponse, provider));
                }
            }
        }
    }

    public static JsonDocument ParseEvent(string data, AiProviderId provider)
    {
        try
        {
            return JsonDocument.Parse(data);
        }
        catch (JsonException exception)
        {
            throw new AiProviderException(AiErrorKind.InvalidResponse, provider, AiErrorMessages.For(AiErrorKind.InvalidResponse, provider), exception);
        }
    }

    public static AiProviderException Error(AiErrorKind kind, AiProviderId provider, Exception? inner = null) =>
        new(kind, provider, AiErrorMessages.For(kind, provider), inner);

    /// <summary>Text messages merged so roles alternate (consecutive turns of one role become one), starting with the user.</summary>
    public static IReadOnlyList<AiMessage> Alternating(IReadOnlyList<AiMessage> messages)
    {
        var merged = new List<AiMessage>();
        foreach (var message in messages)
        {
            if (message.Parts.Count == 0) continue;
            if (merged.Count == 0 && message.Role != AiRole.User) continue;
            if (merged.Count > 0 && merged[^1].Role == message.Role)
            {
                merged[^1] = merged[^1] with { Parts = [.. merged[^1].Parts, .. message.Parts] };
                continue;
            }

            merged.Add(message);
        }

        return merged;
    }
}
