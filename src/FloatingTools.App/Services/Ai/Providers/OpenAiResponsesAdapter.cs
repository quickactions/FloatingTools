using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FloatingTools.App.Services.Ai.Providers;

/// <summary>
/// OpenAI Responses API (POST /v1/responses). Request bodies are those FloatingTools has always
/// sent: <c>store: false</c>, a strict <c>json_schema</c> text format for structured replies,
/// a plain string input for a single prompt and a role/content array for a conversation.
/// </summary>
public sealed class OpenAiResponsesAdapter(HttpClient httpClient, Uri? baseAddress = null) : IAiProviderAdapter
{
    public static readonly Uri DefaultBaseAddress = new("https://api.openai.com/v1/");

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly Uri _baseAddress = baseAddress ?? DefaultBaseAddress;

    public AiProviderId Provider => AiProviderId.OpenAI;

    public async Task<AiResult> CompleteAsync(string model, AiRequest request, string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Post, "responses", apiKey);
        message.Content = AiHttp.Json(CreateBody(model, request, stream: false));
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        using var document = await AiHttp.ReadJsonAsync(response, Provider, cancellationToken).ConfigureAwait(false);
        return ReadResponse(document.RootElement);
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(
        string model,
        AiRequest request,
        string apiKey,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Post, "responses", apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        message.Content = AiHttp.Json(CreateBody(model, request, stream: true));
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var refused = false;
        var receivedText = false;
        await foreach (var item in AiHttp.ReadEventsAsync(stream, Provider, cancellationToken).ConfigureAwait(false))
        {
            if (item.Data == "[DONE]") continue;
            using var document = AiHttp.ParseEvent(item.Data, Provider);
            var root = document.RootElement;
            switch (AiHttp.String(root, "type"))
            {
                case "response.output_text.delta":
                    if (AiHttp.String(root, "delta") is not { } delta) throw AiHttp.Error(AiErrorKind.InvalidResponse, Provider);
                    if (delta.Length == 0) break;
                    receivedText = true;
                    yield return AiStreamEvent.Delta(delta);
                    break;
                case "response.refusal.delta":
                    refused = true;
                    break;
                case "response.completed":
                    if (refused && !receivedText) throw AiHttp.Error(AiErrorKind.Refused, Provider);
                    yield return AiStreamEvent.Done(ReadUsage(AiHttp.Property(AiHttp.Property(root, "response"), "usage")));
                    yield break;
                case "response.incomplete":
                    throw IncompleteError(AiHttp.Property(root, "response"));
                case "response.failed":
                    throw FailedError(AiHttp.Property(AiHttp.Property(root, "response"), "error"));
                case "error":
                    throw FailedError(root);
            }
        }

        throw AiHttp.Error(AiErrorKind.StreamInterrupted, Provider);
    }

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Get, "models", apiKey);
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        using var document = await AiHttp.ReadJsonAsync(response, Provider, cancellationToken).ConfigureAwait(false);
        var models = new List<AiModelInfo>();
        var data = AiHttp.Property(document.RootElement, "data");
        if (data.ValueKind != JsonValueKind.Array) throw AiHttp.Error(AiErrorKind.InvalidResponse, Provider);
        foreach (var item in data.EnumerateArray())
        {
            if (AiHttp.String(item, "id") is { } id && IsTextModel(id) && AiModelCatalog.IsValidModelId(id))
            {
                // The list carries no capabilities: images are not assumed.
                models.Add(new AiModelInfo(Provider, id, id, AiModelCapabilities.Unknown));
            }
        }

        return [.. models.OrderBy(model => model.Id, StringComparer.Ordinal)];
    }

    public async Task VerifyModelAsync(string model, string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Get, $"models/{Uri.EscapeDataString(model)}", apiKey);
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The request body (internal for tests: its shape is the contract and privacy surface).</summary>
    internal static JsonObject CreateBody(string model, AiRequest request, bool stream)
    {
        var body = new JsonObject { ["model"] = model };
        if (!string.IsNullOrEmpty(request.SystemInstructions)) body["instructions"] = request.SystemInstructions;
        body["input"] = request.Prompt is { } prompt ? JsonValue.Create(prompt) : CreateInput(request.Messages);
        if (request.Reasoning is { } reasoning && SupportsReasoningEffort(model))
        {
            body["reasoning"] = new JsonObject { ["effort"] = ReasoningEffort(reasoning) };
        }

        if (request.MaxOutputTokens is { } limit) body["max_output_tokens"] = limit;
        if (stream) body["stream"] = true;
        body["store"] = false;
        if (request.StructuredOutput is { } structured)
        {
            body["text"] = new JsonObject
            {
                ["format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["name"] = structured.Name,
                    ["strict"] = true,
                    ["schema"] = structured.Schema.DeepClone()
                }
            };
        }

        return body;
    }

    private static JsonArray CreateInput(IReadOnlyList<AiMessage> messages)
    {
        var input = new JsonArray();
        foreach (var message in messages)
        {
            if (message.Role == AiRole.Assistant)
            {
                var text = string.Concat(message.Parts.OfType<AiTextPart>().Select(part => part.Text));
                if (string.IsNullOrWhiteSpace(text)) continue;
                input.Add(new JsonObject { ["role"] = "assistant", ["content"] = text });
                continue;
            }

            var content = new JsonArray();
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case AiTextPart { Text: var text } when !string.IsNullOrWhiteSpace(text):
                        content.Add(new JsonObject { ["type"] = "input_text", ["text"] = text });
                        break;
                    case AiImagePart image:
                        content.Add(new JsonObject
                        {
                            ["type"] = "input_image",
                            ["image_url"] = $"data:{image.MediaType};base64,{image.Base64Data}",
                            ["detail"] = "auto"
                        });
                        break;
                }
            }

            if (content.Count > 0) input.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        }

        return input;
    }

    /// <summary>
    /// Reasoning effort is a reasoning-model parameter (GPT-5 family and o-series); other models
    /// reject it, so it is sent only to those.
    /// </summary>
    internal static bool SupportsReasoningEffort(string model) =>
        model.StartsWith("gpt-5", StringComparison.Ordinal)
        || (model.Length > 1 && model[0] == 'o' && char.IsAsciiDigit(model[1]));

    private static string ReasoningEffort(AiReasoning reasoning) => reasoning switch
    {
        AiReasoning.Minimal => "none",
        AiReasoning.Low => "low",
        _ => "medium"
    };

    private HttpRequestMessage CreateMessage(HttpMethod method, string path, string apiKey)
    {
        var message = new HttpRequestMessage(method, new Uri(_baseAddress, path));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return message;
    }

    private AiResult ReadResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw AiHttp.Error(AiErrorKind.InvalidResponse, Provider);
        if (string.Equals(AiHttp.String(root, "status"), "incomplete", StringComparison.OrdinalIgnoreCase))
        {
            throw IncompleteError(root);
        }

        string? outputText = null;
        var refused = false;
        var output = AiHttp.Property(root, "output");
        if (output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                var content = AiHttp.Property(item, "content");
                if (content.ValueKind != JsonValueKind.Array) continue;
                foreach (var part in content.EnumerateArray())
                {
                    switch (AiHttp.String(part, "type"))
                    {
                        case "refusal":
                            refused = true;
                            break;
                        case "output_text":
                            outputText ??= AiHttp.String(part, "text");
                            break;
                    }
                }
            }
        }

        if (refused && string.IsNullOrWhiteSpace(outputText)) throw AiHttp.Error(AiErrorKind.Refused, Provider);
        if (string.IsNullOrWhiteSpace(outputText)) throw AiHttp.Error(AiErrorKind.EmptyResponse, Provider);
        return new AiResult(outputText, ReadUsage(AiHttp.Property(root, "usage")));
    }

    private AiProviderException IncompleteError(JsonElement response)
    {
        var reason = AiHttp.String(AiHttp.Property(response, "incomplete_details"), "reason");
        return AiHttp.Error(reason switch
        {
            "max_output_tokens" => AiErrorKind.OutputLimit,
            "content_filter" => AiErrorKind.Refused,
            _ => AiErrorKind.Incomplete
        }, Provider);
    }

    private AiProviderException FailedError(JsonElement error)
    {
        var code = AiHttp.String(error, "code");
        return AiHttp.Error(code switch
        {
            "rate_limit_exceeded" => AiErrorKind.RateLimited,
            "insufficient_quota" => AiErrorKind.QuotaExceeded,
            "context_length_exceeded" => AiErrorKind.ContextTooLong,
            "invalid_prompt" => AiErrorKind.InvalidRequest,
            _ => AiErrorKind.ProviderUnavailable
        }, Provider);
    }

    internal static AiUsage ReadUsage(JsonElement usage) => usage.ValueKind != JsonValueKind.Object
        ? AiUsage.None
        : new AiUsage(
            AiHttp.Number(usage, "input_tokens"),
            AiHttp.Number(usage, "output_tokens"),
            AiHttp.Number(AiHttp.Property(usage, "input_tokens_details"), "cached_tokens"),
            AiHttp.Number(AiHttp.Property(usage, "output_tokens_details"), "reasoning_tokens"));

    private static AiErrorKind? Refine(HttpStatusCode status, AiHttp.ErrorDetail detail) => detail.Code switch
    {
        "insufficient_quota" => AiErrorKind.QuotaExceeded,
        "model_not_found" => AiErrorKind.ModelUnavailable,
        "context_length_exceeded" => AiErrorKind.ContextTooLong,
        "invalid_api_key" => AiErrorKind.InvalidCredentials,
        _ => null
    };

    /// <summary>Models that produce text through the Responses API (the list also has embeddings, speech and images).</summary>
    private static bool IsTextModel(string id)
    {
        var textFamily = id.StartsWith("gpt-", StringComparison.Ordinal)
            || id.StartsWith("chatgpt-", StringComparison.Ordinal)
            || (id.Length > 1 && id[0] == 'o' && char.IsAsciiDigit(id[1]));
        if (!textFamily) return false;
        string[] excluded = ["audio", "realtime", "tts", "transcribe", "image", "search", "embedding", "instruct"];
        return !excluded.Any(word => id.Contains(word, StringComparison.Ordinal));
    }
}
