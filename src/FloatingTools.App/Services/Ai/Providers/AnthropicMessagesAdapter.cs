using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FloatingTools.App.Services.Ai.Providers;

/// <summary>
/// Anthropic Messages API (POST /v1/messages, API version 2026-10-21). Instructions go in
/// <c>system</c>; structured replies use <c>output_config.format</c> (json_schema); thinking
/// depth is <c>output_config.effort</c>, and <c>thinking</c> itself is left out (current
/// models think adaptively and reject the older settings). No sampling parameters are sent:
/// this API version rejects them.
/// </summary>
public sealed class AnthropicMessagesAdapter(HttpClient httpClient, Uri? baseAddress = null) : IAiProviderAdapter
{
    public static readonly Uri DefaultBaseAddress = new("https://api.anthropic.com/v1/");

    public const string ApiVersion = "2026-10-21";

    /// <summary>The output limit of a conversation reply when the caller sets none (max_tokens is required).</summary>
    public const int DefaultMaxTokens = 16_000;

    /// <summary>
    /// Thinking counts toward max_tokens on Claude. A caller's limit is sized for the visible
    /// answer, so this much room is added for thinking before it.
    /// </summary>
    public const int ThinkingAllowance = 2_048;

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly Uri _baseAddress = baseAddress ?? DefaultBaseAddress;

    public AiProviderId Provider => AiProviderId.Anthropic;

    public async Task<AiResult> CompleteAsync(string model, AiRequest request, string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Post, "messages", apiKey);
        message.Content = AiHttp.Json(CreateBody(model, request, stream: false));
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        using var document = await AiHttp.ReadJsonAsync(response, Provider, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw AiHttp.Error(AiErrorKind.InvalidResponse, Provider);
        ThrowForStopReason(AiHttp.String(root, "stop_reason"));
        var text = new StringBuilder();
        var content = AiHttp.Property(root, "content");
        if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (AiHttp.String(block, "type") == "text" && AiHttp.String(block, "text") is { } value) text.Append(value);
            }
        }

        if (string.IsNullOrWhiteSpace(text.ToString())) throw AiHttp.Error(AiErrorKind.EmptyResponse, Provider);
        return new AiResult(text.ToString(), ReadUsage(AiHttp.Property(root, "usage"), null));
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(
        string model,
        AiRequest request,
        string apiKey,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Post, "messages", apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        message.Content = AiHttp.Json(CreateBody(model, request, stream: true));
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        AiUsage? startUsage = null;
        AiUsage? finalUsage = null;
        string? stopReason = null;
        await foreach (var item in AiHttp.ReadEventsAsync(stream, Provider, cancellationToken).ConfigureAwait(false))
        {
            using var document = AiHttp.ParseEvent(item.Data, Provider);
            var root = document.RootElement;
            switch (AiHttp.String(root, "type") ?? item.Name)
            {
                case "message_start":
                    startUsage = ReadUsage(AiHttp.Property(AiHttp.Property(root, "message"), "usage"), null);
                    break;
                case "content_block_delta":
                    var delta = AiHttp.Property(root, "delta");
                    // Thinking and signature deltas are not part of the answer.
                    if (AiHttp.String(delta, "type") == "text_delta" && AiHttp.String(delta, "text") is { Length: > 0 } text)
                    {
                        yield return AiStreamEvent.Delta(text);
                    }

                    break;
                case "message_delta":
                    stopReason = AiHttp.String(AiHttp.Property(root, "delta"), "stop_reason") ?? stopReason;
                    // message_delta usage is cumulative.
                    finalUsage = ReadUsage(AiHttp.Property(root, "usage"), startUsage);
                    break;
                case "message_stop":
                    ThrowForStopReason(stopReason);
                    yield return AiStreamEvent.Done(finalUsage ?? startUsage ?? AiUsage.None);
                    yield break;
                case "error":
                    throw AiHttp.Error(KindForErrorType(AiHttp.String(AiHttp.Property(root, "error"), "type")) ?? AiErrorKind.ProviderUnavailable, Provider);
            }
        }

        throw AiHttp.Error(AiErrorKind.StreamInterrupted, Provider);
    }

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Get, "models?limit=1000", apiKey);
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        using var document = await AiHttp.ReadJsonAsync(response, Provider, cancellationToken).ConfigureAwait(false);
        var data = AiHttp.Property(document.RootElement, "data");
        if (data.ValueKind != JsonValueKind.Array) throw AiHttp.Error(AiErrorKind.InvalidResponse, Provider);
        var models = new List<AiModelInfo>();
        foreach (var item in data.EnumerateArray())
        {
            if (AiHttp.String(item, "id") is not { } id || !AiModelCatalog.IsValidModelId(id)) continue;
            var capabilities = AiHttp.Property(item, "capabilities");
            models.Add(new AiModelInfo(
                Provider,
                id,
                AiHttp.String(item, "display_name") is { Length: > 0 } name ? name : id,
                new AiModelCapabilities(
                    SupportsImages: Supported(capabilities, "image_input"),
                    SupportsStructuredOutput: Supported(capabilities, "structured_outputs"),
                    ContextTokens: AiHttp.Number(item, "max_input_tokens"),
                    MaxOutputTokens: AiHttp.Number(item, "max_tokens"),
                    SupportsReasoningControl: Supported(capabilities, "effort"))));
        }

        return models;
    }

    public async Task VerifyModelAsync(string model, string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Get, $"models/{Uri.EscapeDataString(model)}", apiKey);
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
    }

    internal static JsonObject CreateBody(string model, AiRequest request, bool stream)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = request.MaxOutputTokens is { } limit ? limit + ThinkingAllowance : DefaultMaxTokens
        };
        if (!string.IsNullOrEmpty(request.SystemInstructions)) body["system"] = request.SystemInstructions;
        body["messages"] = CreateMessages(request.EffectiveMessages);
        var outputConfig = new JsonObject();
        if (request.Reasoning is { } reasoning && SupportsEffort(model))
        {
            outputConfig["effort"] = reasoning == AiReasoning.Medium ? "medium" : "low";
        }

        if (request.StructuredOutput is { } structured)
        {
            outputConfig["format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["schema"] = structured.Schema.DeepClone()
            };
        }

        if (outputConfig.Count > 0) body["output_config"] = outputConfig;
        if (stream) body["stream"] = true;
        return body;
    }

    /// <summary>
    /// The effort control exists on current Claude models (5.x and the later 4.x); older models
    /// reject it, so it is sent only where it is known to apply.
    /// </summary>
    internal static bool SupportsEffort(string model) =>
        model.StartsWith("claude-opus-5", StringComparison.Ordinal)
        || model.StartsWith("claude-sonnet-5", StringComparison.Ordinal)
        || model.StartsWith("claude-haiku-5", StringComparison.Ordinal)
        || model.StartsWith("claude-fable-5", StringComparison.Ordinal)
        || model.StartsWith("claude-opus-4-8", StringComparison.Ordinal)
        || model.StartsWith("claude-opus-4-7", StringComparison.Ordinal)
        || model.StartsWith("claude-opus-4-6", StringComparison.Ordinal)
        || model.StartsWith("claude-opus-4-5", StringComparison.Ordinal)
        || model.StartsWith("claude-sonnet-4-6", StringComparison.Ordinal);

    private static JsonArray CreateMessages(IReadOnlyList<AiMessage> messages)
    {
        var result = new JsonArray();
        foreach (var message in AiHttp.Alternating(messages))
        {
            var content = new JsonArray();
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case AiTextPart { Text: var text } when !string.IsNullOrWhiteSpace(text):
                        content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
                        break;
                    case AiImagePart image when message.Role == AiRole.User:
                        content.Add(new JsonObject
                        {
                            ["type"] = "image",
                            ["source"] = new JsonObject
                            {
                                ["type"] = "base64",
                                ["media_type"] = image.MediaType,
                                ["data"] = image.Base64Data
                            }
                        });
                        break;
                }
            }

            if (content.Count == 0) continue;
            result.Add(new JsonObject
            {
                ["role"] = message.Role == AiRole.User ? "user" : "assistant",
                ["content"] = content
            });
        }

        // A request must end with a user turn (a trailing assistant turn would be a prefill).
        while (result.Count > 0 && (string?)result[^1]!["role"] == "assistant") result.RemoveAt(result.Count - 1);
        return result;
    }

    private HttpRequestMessage CreateMessage(HttpMethod method, string path, string apiKey)
    {
        var message = new HttpRequestMessage(method, new Uri(_baseAddress, path));
        message.Headers.Add("x-api-key", apiKey);
        message.Headers.Add("anthropic-version", ApiVersion);
        return message;
    }

    private void ThrowForStopReason(string? stopReason)
    {
        var kind = stopReason switch
        {
            null or "end_turn" or "stop_sequence" => (AiErrorKind?)null,
            "max_tokens" => AiErrorKind.OutputLimit,
            "refusal" => AiErrorKind.Refused,
            "model_context_window_exceeded" => AiErrorKind.ContextTooLong,
            _ => AiErrorKind.Incomplete
        };
        if (kind is { } error) throw AiHttp.Error(error, Provider);
    }

    private static AiUsage ReadUsage(JsonElement usage, AiUsage? start)
    {
        if (usage.ValueKind != JsonValueKind.Object) return start ?? AiUsage.None;
        var input = AiHttp.Number(usage, "input_tokens") ?? start?.InputTokens;
        var cached = AiHttp.Number(usage, "cache_read_input_tokens") ?? start?.CachedInputTokens;
        var written = AiHttp.Number(usage, "cache_creation_input_tokens") ?? 0;
        // input_tokens excludes cache reads and writes; the shared count is the whole prompt.
        long? total = input is null ? null : input + (cached ?? 0) + written;
        return new AiUsage(total, AiHttp.Number(usage, "output_tokens") ?? start?.OutputTokens, cached,
            CacheWriteTokens: AiHttp.Number(usage, "cache_creation_input_tokens") ?? start?.CacheWriteTokens);

    }

    private static bool Supported(JsonElement capabilities, string name) =>
        AiHttp.Property(AiHttp.Property(capabilities, name), "supported").ValueKind == JsonValueKind.True;

    private static AiErrorKind? KindForErrorType(string? type) => type switch
    {
        "authentication_error" => AiErrorKind.InvalidCredentials,
        "permission_error" => AiErrorKind.PermissionDenied,
        "not_found_error" => AiErrorKind.ModelUnavailable,
        "rate_limit_error" => AiErrorKind.RateLimited,
        "billing_error" => AiErrorKind.QuotaExceeded,
        "request_too_large" => AiErrorKind.ContextTooLong,
        "overloaded_error" or "api_error" => AiErrorKind.ProviderUnavailable,
        "timeout_error" => AiErrorKind.Timeout,
        "invalid_request_error" => AiErrorKind.InvalidRequest,
        _ => null
    };

    private static AiErrorKind? Refine(HttpStatusCode status, AiHttp.ErrorDetail detail)
    {
        var kind = KindForErrorType(detail.Type);
        if (kind == AiErrorKind.InvalidRequest && detail.Message is { } message)
        {
            // Read only to choose the kind; the provider's text is never shown.
            if (message.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase)) return AiErrorKind.ContextTooLong;
            if (message.Contains("credit balance", StringComparison.OrdinalIgnoreCase)) return AiErrorKind.QuotaExceeded;
        }

        return kind;
    }
}
