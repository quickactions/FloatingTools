using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FloatingTools.App.Diagnostics;
using FloatingTools.App.Notes.Ai;

namespace FloatingTools.App.Services.OpenAI;

/// <summary>
/// Notes AI on the OpenAI Responses API: one request with a strict JSON schema, nothing stored
/// by the provider (<c>store: false</c>). The key and model are those the user configured in
/// FloatingTools (resolved per request, so a key added in Settings works at once). Nothing of
/// the selection, the instruction or the reply is ever logged: diagnostics carry timings only.
/// </summary>
public sealed class OpenAiNoteAiService(
    HttpClient httpClient,
    IOpenAiConfigurationProvider configurationProvider,
    TimeSpan? timeout = null) : INoteAiService
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly IOpenAiConfigurationProvider _configurationProvider =
        configurationProvider ?? throw new ArgumentNullException(nameof(configurationProvider));
    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    public bool IsConfigured
    {
        get
        {
            try
            {
                return _configurationProvider.GetConfiguration() is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    public async Task<NoteAiResponse> RunAsync(NoteAiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timing = DebugAiRequestTiming.Start("notes_ai", request.Action.ToString().ToLowerInvariant());
        var configuration = _configurationProvider.GetConfiguration()
            ?? throw new NoteAiException(NoteAiFailureKind.NotConfigured, "OpenAI is not configured.");
        timing.SetModel(configuration.Model);
        timing.Mark("configuration_resolved");

        using var message = new HttpRequestMessage(HttpMethod.Post, "responses")
        {
            Content = JsonContent.Create(CreateRequestBody(configuration.Model, request), options: SerializerOptions)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration.ApiKey);
        timing.Mark("request_prepared");

        // The request's own time limit, apart from the caller's cancellation.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            timing.Mark("http_request_started");
            using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            timing.Mark("response_headers_received");
            if (!response.IsSuccessStatusCode)
            {
                timing.Complete("http_failure");
                throw StatusFailure(response.StatusCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: limit.Token);
            timing.Mark("response_body_parsed");
            var result = ReadResponse(document.RootElement);
            timing.Complete("success");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            timing.Complete("cancelled");
            throw;
        }
        catch (OperationCanceledException exception)
        {
            timing.Complete("timeout");
            throw new NoteAiException(NoteAiFailureKind.Timeout, "The AI request timed out.", exception);
        }
        catch (HttpRequestException exception)
        {
            timing.Complete("network_failure");
            throw new NoteAiException(NoteAiFailureKind.Offline, "The AI service could not be reached.", exception);
        }
        catch (System.IO.IOException exception)
        {
            timing.Complete("network_failure");
            throw new NoteAiException(NoteAiFailureKind.Offline, "The AI response was interrupted.", exception);
        }
        catch (JsonException exception)
        {
            timing.Complete("invalid_response");
            throw new NoteAiException(NoteAiFailureKind.InvalidResponse, "The AI response was not valid JSON.", exception);
        }
    }

    /// <summary>The request body (internal for tests: its shape is the privacy and contract surface).</summary>
    internal static object CreateRequestBody(string model, NoteAiRequest request) => new
    {
        model,
        instructions = NoteAiPrompts.Instructions(request),
        input = NoteAiPrompts.Input(request),
        // Edits are direct transformations; a formula or a free instruction may need a little thought.
        reasoning = new { effort = request.Action is NoteAiAction.Formula or NoteAiAction.Custom ? "low" : "none" },
        max_output_tokens = MaxOutputTokens(request),
        store = false,
        text = new
        {
            format = new
            {
                type = "json_schema",
                name = "notes_ai_result",
                strict = true,
                schema = new
                {
                    type = "object",
                    properties = new
                    {
                        kind = new { type = "string", @enum = new[] { "replacement", "formula", "answer", "clarification" } },
                        text = new { type = "string" },
                        formulas = new { type = "array", items = new { type = "string" } },
                        isLong = new { type = "boolean" }
                    },
                    required = new[] { "kind", "text", "formulas", "isLong" },
                    additionalProperties = false
                }
            }
        }
    };

    internal static int MaxOutputTokens(NoteAiRequest request) => request.Action switch
    {
        NoteAiAction.Formula => 2000,
        NoteAiAction.Custom => Math.Clamp(3000 + request.SelectedText.Length * 2, 3000, 12000),
        // A replacement is about as long as the selection (Hebrew is several tokens a word).
        _ => Math.Clamp(600 + request.SelectedText.Length * 2, 800, 12000),
    };

    private static NoteAiResponse ReadResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw Invalid();
        if (root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
            && string.Equals(status.GetString(), "incomplete", StringComparison.OrdinalIgnoreCase))
            throw new NoteAiException(NoteAiFailureKind.Incomplete, "The AI response was cut short.");

        string? outputText = null;
        if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("content", out var content)
                    || content.ValueKind != JsonValueKind.Array) continue;
                foreach (var part in content.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("type", out var type)) continue;
                    // A refusal is a reply without usable content.
                    if (type.ValueKind == JsonValueKind.String && type.GetString() == "refusal") throw Invalid();
                    if (type.ValueKind == JsonValueKind.String && type.GetString() == "output_text"
                        && part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                        outputText ??= text.GetString();
                }
            }
        }

        if (string.IsNullOrWhiteSpace(outputText)) throw Invalid();
        using var payload = JsonDocument.Parse(outputText);
        var result = payload.RootElement;
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
            throw Invalid();
        var responseKind = kind.GetString() switch
        {
            "replacement" => NoteAiResponseKind.Replacement,
            "formula" => NoteAiResponseKind.Formula,
            "answer" => NoteAiResponseKind.Answer,
            "clarification" => NoteAiResponseKind.Clarification,
            _ => throw Invalid(),
        };
        var body = result.TryGetProperty("text", out var bodyText) && bodyText.ValueKind == JsonValueKind.String
            ? bodyText.GetString() ?? string.Empty
            : string.Empty;
        var formulas = new List<string>();
        if (result.TryGetProperty("formulas", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var formula in list.EnumerateArray())
                if (formula.ValueKind == JsonValueKind.String && formula.GetString() is { Length: > 0 } latex) formulas.Add(latex);
        }

        var isLong = result.TryGetProperty("isLong", out var longAnswer) && longAnswer.ValueKind == JsonValueKind.True;
        return new NoteAiResponse(responseKind, body, formulas, isLong);
    }

    private static NoteAiException Invalid() =>
        new(NoteAiFailureKind.InvalidResponse, "The AI provider returned an unusable response.");

    private static NoteAiException StatusFailure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            new(NoteAiFailureKind.Unauthorized, "The OpenAI API key is invalid or is not authorized."),
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout =>
            new(NoteAiFailureKind.Timeout, "The AI request timed out."),
        HttpStatusCode.TooManyRequests =>
            new(NoteAiFailureKind.RateLimited, "The OpenAI quota or rate limit was exceeded."),
        _ => new(NoteAiFailureKind.ProviderUnavailable, "The AI request could not be completed."),
    };
}
