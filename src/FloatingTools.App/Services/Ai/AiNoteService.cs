using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Diagnostics;
using FloatingTools.App.Notes.Ai;

namespace FloatingTools.App.Services.Ai;

/// <summary>
/// Notes AI on the shared AI client: one structured request per action, routed by purpose
/// (Rewrite/Correct/Translate = Notes editing, Formula, Other), and a complete, validated reply.
/// Nothing of the selection, the instruction or the reply is logged: diagnostics carry timings only.
/// </summary>
public sealed class AiNoteService(IAiClient client) : INoteAiService
{
    private readonly IAiClient _client = client ?? throw new ArgumentNullException(nameof(client));

    /// <summary>At least one Notes AI route has its provider's key.</summary>
    public bool IsConfigured =>
        new[] { AiPurpose.NotesEditing, AiPurpose.NotesFormula, AiPurpose.NotesOther }
            .Any(purpose => _client.CheckReady(_client.Resolve(purpose)) is null);

    public static AiPurpose PurposeOf(NoteAiAction action) => action switch
    {
        NoteAiAction.Formula => AiPurpose.NotesFormula,
        NoteAiAction.Custom => AiPurpose.NotesOther,
        _ => AiPurpose.NotesEditing
    };

    public async Task<NoteAiResponse> RunAsync(NoteAiRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var timing = DebugAiRequestTiming.Start("notes_ai", request.Action.ToString().ToLowerInvariant());
        var route = _client.Resolve(PurposeOf(request.Action));
        if (_client.CheckReady(route) is { } problem)
        {
            throw new NoteAiException(NoteAiFailureKind.NotConfigured, problem.Message, problem);
        }

        timing.SetModel(route.Model);
        timing.Mark("configuration_resolved");
        try
        {
            timing.Mark("http_request_started");
            var result = await _client.CompleteAsync(route, CreateRequest(request), cancellationToken).ConfigureAwait(false);
            timing.Mark("response_body_parsed");
            var response = ReadResponse(result.Text);
            timing.Complete("success");
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            timing.Complete("cancelled");
            throw;
        }
        catch (AiProviderException exception)
        {
            timing.Complete(exception.Kind.ToString().ToLowerInvariant());
            throw ToNoteAiException(exception);
        }
    }

    /// <summary>The provider-neutral request (internal for tests: its shape is the contract and privacy surface).</summary>
    internal static AiRequest CreateRequest(NoteAiRequest request) => new()
    {
        SystemInstructions = NoteAiPrompts.Instructions(request),
        Prompt = NoteAiPrompts.Input(request),
        // Edits are direct transformations; a formula or a free instruction may need a little thought.
        Reasoning = request.Action is NoteAiAction.Formula or NoteAiAction.Custom ? AiReasoning.Low : AiReasoning.Minimal,
        MaxOutputTokens = MaxOutputTokens(request),
        StructuredOutput = new AiStructuredOutput("notes_ai_result", ResultSchema())
    };

    internal static JsonObject ResultSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["kind"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray("replacement", "formula", "answer", "clarification")
            },
            ["text"] = new JsonObject { ["type"] = "string" },
            ["formulas"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
            ["isLong"] = new JsonObject { ["type"] = "boolean" }
        },
        ["required"] = new JsonArray("kind", "text", "formulas", "isLong"),
        ["additionalProperties"] = false
    };

    internal static int MaxOutputTokens(NoteAiRequest request) => request.Action switch
    {
        NoteAiAction.Formula => 2000,
        NoteAiAction.Custom => Math.Clamp(3000 + request.SelectedText.Length * 2, 3000, 12000),
        // A replacement is about as long as the selection (Hebrew is several tokens a word).
        _ => Math.Clamp(600 + request.SelectedText.Length * 2, 800, 12000),
    };

    internal static NoteAiException ToNoteAiException(AiProviderException exception) => exception.Kind switch
    {
        AiErrorKind.NotConfigured => new(NoteAiFailureKind.NotConfigured, exception.Message, exception),
        AiErrorKind.InvalidCredentials or AiErrorKind.PermissionDenied =>
            new(NoteAiFailureKind.Unauthorized, exception.Message, exception),
        AiErrorKind.RateLimited or AiErrorKind.QuotaExceeded =>
            new(NoteAiFailureKind.RateLimited, exception.Message, exception),
        AiErrorKind.Timeout => new(NoteAiFailureKind.Timeout, "The AI request timed out.", exception),
        AiErrorKind.Network => new(NoteAiFailureKind.Offline, "The AI service could not be reached.", exception),
        AiErrorKind.OutputLimit or AiErrorKind.Incomplete or AiErrorKind.StreamInterrupted =>
            new(NoteAiFailureKind.Incomplete, "The AI response was cut short.", exception),
        AiErrorKind.EmptyResponse or AiErrorKind.InvalidResponse or AiErrorKind.Refused =>
            new(NoteAiFailureKind.InvalidResponse, "The AI provider returned an unusable response.", exception),
        // Refused before anything was sent, by a setting the owner controls: the notice says which
        // (the shared exception stays inside, so Notes can offer the way to that setting).
        AiErrorKind.SpendingLimit or AiErrorKind.AiDisabled or AiErrorKind.PrivacyBlocked =>
            new(NoteAiFailureKind.Blocked, exception.Message, exception),
        AiErrorKind.ModelUnavailable or AiErrorKind.UnsupportedInput =>
            new(NoteAiFailureKind.ModelUnavailable, exception.Message, exception),
        AiErrorKind.InvalidRequest or AiErrorKind.ContextTooLong =>
            new(NoteAiFailureKind.Rejected, exception.Message, exception),
        _ => new(NoteAiFailureKind.ProviderUnavailable, exception.Message, exception),
    };

    /// <summary>The structured reply; anything that does not match the schema is unusable.</summary>
    internal static NoteAiResponse ReadResponse(string outputText)
    {
        if (string.IsNullOrWhiteSpace(outputText)) throw Invalid();
        JsonDocument payload;
        try
        {
            payload = JsonDocument.Parse(outputText);
        }
        catch (JsonException exception)
        {
            throw new NoteAiException(NoteAiFailureKind.InvalidResponse, "The AI response was not valid JSON.", exception);
        }

        using (payload)
        {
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
    }

    private static NoteAiException Invalid() =>
        new(NoteAiFailureKind.InvalidResponse, "The AI provider returned an unusable response.");
}
