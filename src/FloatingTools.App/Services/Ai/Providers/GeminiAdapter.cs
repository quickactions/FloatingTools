using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FloatingTools.App.Services.Ai.Providers;

/// <summary>
/// Google Gemini API (v1beta generateContent; streamGenerateContent?alt=sse for streaming), with
/// the key in the x-goog-api-key header (never in the URL). Structured replies use
/// <c>responseMimeType</c> + <c>responseJsonSchema</c>; thought parts are never shown.
/// </summary>
public sealed class GeminiAdapter(HttpClient httpClient, Uri? baseAddress = null) : IAiProviderAdapter
{
    public static readonly Uri DefaultBaseAddress = new("https://generativelanguage.googleapis.com/v1beta/");

    /// <summary>Thinking counts toward the output limit; a caller's limit is sized for the answer alone.</summary>
    public const int ThinkingAllowance = 2_048;

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly Uri _baseAddress = baseAddress ?? DefaultBaseAddress;

    public AiProviderId Provider => AiProviderId.Gemini;

    public async Task<AiResult> CompleteAsync(string model, AiRequest request, string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Post, $"models/{Uri.EscapeDataString(model)}:generateContent", apiKey);
        message.Content = AiHttp.Json(CreateBody(model, request));
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        using var document = await AiHttp.ReadJsonAsync(response, Provider, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw AiHttp.Error(AiErrorKind.InvalidResponse, Provider);
        ThrowIfBlocked(root);
        var candidate = FirstCandidate(root);
        if (candidate.ValueKind != JsonValueKind.Object) throw AiHttp.Error(AiErrorKind.EmptyResponse, Provider);
        ThrowForFinishReason(AiHttp.String(candidate, "finishReason"));
        var text = new StringBuilder();
        AppendText(candidate, text);
        if (string.IsNullOrWhiteSpace(text.ToString())) throw AiHttp.Error(AiErrorKind.EmptyResponse, Provider);
        return new AiResult(text.ToString(), ReadUsage(AiHttp.Property(root, "usageMetadata")));
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(
        string model,
        AiRequest request,
        string apiKey,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Post, $"models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse", apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        message.Content = AiHttp.Json(CreateBody(model, request));
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var usage = AiUsage.None;
        var text = new StringBuilder();
        await foreach (var item in AiHttp.ReadEventsAsync(stream, Provider, cancellationToken).ConfigureAwait(false))
        {
            using var document = AiHttp.ParseEvent(item.Data, Provider);
            var root = document.RootElement;
            if (AiHttp.Property(root, "error").ValueKind == JsonValueKind.Object)
            {
                throw AiHttp.Error(KindForStatus(AiHttp.String(AiHttp.Property(root, "error"), "status")) ?? AiErrorKind.ProviderUnavailable, Provider);
            }

            ThrowIfBlocked(root);
            if (AiHttp.Property(root, "usageMetadata").ValueKind == JsonValueKind.Object)
            {
                usage = ReadUsage(AiHttp.Property(root, "usageMetadata"));
            }

            var candidate = FirstCandidate(root);
            text.Clear();
            AppendText(candidate, text);
            if (text.Length > 0) yield return AiStreamEvent.Delta(text.ToString());
            if (AiHttp.String(candidate, "finishReason") is { } finishReason)
            {
                ThrowForFinishReason(finishReason);
                yield return AiStreamEvent.Done(usage);
                yield break;
            }
        }

        throw AiHttp.Error(AiErrorKind.StreamInterrupted, Provider);
    }

    public async Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(string apiKey, CancellationToken cancellationToken)
    {
        var models = new List<AiModelInfo>();
        string? pageToken = null;
        // Bounded: a few pages are far more than the provider's model list.
        for (var page = 0; page < 5; page++)
        {
            var path = "models?pageSize=1000" + (pageToken is null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(pageToken));
            using var message = CreateMessage(HttpMethod.Get, path, apiKey);
            using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
            using var document = await AiHttp.ReadJsonAsync(response, Provider, cancellationToken).ConfigureAwait(false);
            var list = AiHttp.Property(document.RootElement, "models");
            if (list.ValueKind != JsonValueKind.Array) break;
            foreach (var item in list.EnumerateArray())
            {
                if (AiHttp.String(item, "name") is not { } name) continue;
                var id = AiModelCatalog.NormalizeModelId(Provider, name);
                if (!id.StartsWith("gemini-", StringComparison.Ordinal) || !AiModelCatalog.IsValidModelId(id)) continue;
                if (!SupportsGenerateContent(item)) continue;
                models.Add(new AiModelInfo(
                    Provider,
                    id,
                    AiHttp.String(item, "displayName") is { Length: > 0 } display ? display : id,
                    new AiModelCapabilities(
                        SupportsImages: false, // not stated by the list
                        SupportsStructuredOutput: true,
                        ContextTokens: AiHttp.Number(item, "inputTokenLimit"),
                        MaxOutputTokens: AiHttp.Number(item, "outputTokenLimit"),
                        SupportsReasoningControl: AiHttp.Property(item, "thinking").ValueKind == JsonValueKind.True)));
            }

            pageToken = AiHttp.String(document.RootElement, "nextPageToken");
            if (string.IsNullOrEmpty(pageToken)) break;
        }

        return models;
    }

    public async Task VerifyModelAsync(string model, string apiKey, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(HttpMethod.Get, $"models/{Uri.EscapeDataString(model)}", apiKey);
        using var response = await AiHttp.SendAsync(_httpClient, message, Provider, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await AiHttp.FailureAsync(response, Provider, Refine, cancellationToken).ConfigureAwait(false);
    }

    internal static JsonObject CreateBody(string model, AiRequest request)
    {
        var body = new JsonObject();
        if (!string.IsNullOrEmpty(request.SystemInstructions))
        {
            body["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = request.SystemInstructions })
            };
        }

        body["contents"] = CreateContents(request.EffectiveMessages);
        var generation = new JsonObject();
        if (request.MaxOutputTokens is { } limit) generation["maxOutputTokens"] = limit + ThinkingAllowance;
        if (request.StructuredOutput is { } structured)
        {
            generation["responseMimeType"] = "application/json";
            generation["responseJsonSchema"] = structured.Schema.DeepClone();
        }

        if (request.Reasoning is { } reasoning && ThinkingLevel(model, reasoning) is { } level)
        {
            generation["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = level };
        }

        if (generation.Count > 0) body["generationConfig"] = generation;
        return body;
    }

    /// <summary>
    /// thinkingLevel is the Gemini 3 control (earlier models use a token budget and are left at
    /// their default). Flash models accept minimal/low/medium; other Gemini 3 models low/high, so
    /// only "low" is sent to those, and a larger request uses the model's default.
    /// </summary>
    internal static string? ThinkingLevel(string model, AiReasoning reasoning)
    {
        if (!model.StartsWith("gemini-3", StringComparison.Ordinal)) return null;
        var flash = model.Contains("flash", StringComparison.Ordinal);
        return reasoning switch
        {
            AiReasoning.Minimal => flash ? "minimal" : "low",
            AiReasoning.Low => "low",
            _ => flash ? "medium" : null
        };
    }

    private static JsonArray CreateContents(IReadOnlyList<AiMessage> messages)
    {
        var contents = new JsonArray();
        foreach (var message in AiHttp.Alternating(messages))
        {
            var parts = new JsonArray();
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case AiTextPart { Text: var text } when !string.IsNullOrWhiteSpace(text):
                        parts.Add(new JsonObject { ["text"] = text });
                        break;
                    case AiImagePart image when message.Role == AiRole.User:
                        parts.Add(new JsonObject
                        {
                            ["inlineData"] = new JsonObject
                            {
                                ["mimeType"] = image.MediaType,
                                ["data"] = image.Base64Data
                            }
                        });
                        break;
                }
            }

            if (parts.Count == 0) continue;
            contents.Add(new JsonObject
            {
                ["role"] = message.Role == AiRole.User ? "user" : "model",
                ["parts"] = parts
            });
        }

        while (contents.Count > 0 && (string?)contents[^1]!["role"] == "model") contents.RemoveAt(contents.Count - 1);
        return contents;
    }

    private HttpRequestMessage CreateMessage(HttpMethod method, string path, string apiKey)
    {
        var message = new HttpRequestMessage(method, new Uri(_baseAddress, path));
        message.Headers.Add("x-goog-api-key", apiKey);
        return message;
    }

    private static JsonElement FirstCandidate(JsonElement root)
    {
        var candidates = AiHttp.Property(root, "candidates");
        return candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0 ? candidates[0] : default;
    }

    private static void AppendText(JsonElement candidate, StringBuilder text)
    {
        var parts = AiHttp.Property(AiHttp.Property(candidate, "content"), "parts");
        if (parts.ValueKind != JsonValueKind.Array) return;
        foreach (var part in parts.EnumerateArray())
        {
            if (AiHttp.Property(part, "thought").ValueKind == JsonValueKind.True) continue;
            if (AiHttp.String(part, "text") is { } value) text.Append(value);
        }
    }

    private void ThrowIfBlocked(JsonElement root)
    {
        if (AiHttp.String(AiHttp.Property(root, "promptFeedback"), "blockReason") is not null)
        {
            throw AiHttp.Error(AiErrorKind.Refused, Provider);
        }
    }

    private void ThrowForFinishReason(string? finishReason)
    {
        var kind = finishReason switch
        {
            null or "STOP" or "FINISH_REASON_UNSPECIFIED" => (AiErrorKind?)null,
            "MAX_TOKENS" => AiErrorKind.OutputLimit,
            "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" or "IMAGE_SAFETY" or "LANGUAGE" => AiErrorKind.Refused,
            _ => AiErrorKind.Incomplete
        };
        if (kind is { } error) throw AiHttp.Error(error, Provider);
    }

    private static AiUsage ReadUsage(JsonElement usage) => usage.ValueKind != JsonValueKind.Object
        ? AiUsage.None
        : new AiUsage(
            AiHttp.Number(usage, "promptTokenCount"),
            AiHttp.Number(usage, "candidatesTokenCount") is { } candidates
                ? candidates + (AiHttp.Number(usage, "thoughtsTokenCount") ?? 0)
                : null,
            AiHttp.Number(usage, "cachedContentTokenCount"),
            AiHttp.Number(usage, "thoughtsTokenCount"));

    private static bool SupportsGenerateContent(JsonElement model)
    {
        var methods = AiHttp.Property(model, "supportedGenerationMethods");
        if (methods.ValueKind != JsonValueKind.Array) return false;
        foreach (var method in methods.EnumerateArray())
        {
            if (method.ValueKind == JsonValueKind.String && method.GetString() == "generateContent") return true;
        }

        return false;
    }

    private static AiErrorKind? KindForStatus(string? status) => status switch
    {
        "UNAUTHENTICATED" => AiErrorKind.InvalidCredentials,
        "PERMISSION_DENIED" => AiErrorKind.PermissionDenied,
        "NOT_FOUND" => AiErrorKind.ModelUnavailable,
        "RESOURCE_EXHAUSTED" => AiErrorKind.RateLimited,
        "FAILED_PRECONDITION" => AiErrorKind.PermissionDenied,
        "INVALID_ARGUMENT" => AiErrorKind.InvalidRequest,
        "DEADLINE_EXCEEDED" => AiErrorKind.Timeout,
        "UNAVAILABLE" or "INTERNAL" => AiErrorKind.ProviderUnavailable,
        _ => null
    };

    private static AiErrorKind? Refine(HttpStatusCode status, AiHttp.ErrorDetail detail)
    {
        // An invalid key is a 400 INVALID_ARGUMENT with the reason API_KEY_INVALID.
        if (detail.Reason is "API_KEY_INVALID" or "API_KEY_EXPIRED") return AiErrorKind.InvalidCredentials;
        if (detail.Reason is "API_KEY_SERVICE_BLOCKED") return AiErrorKind.PermissionDenied;
        return KindForStatus(detail.Status);
    }
}
