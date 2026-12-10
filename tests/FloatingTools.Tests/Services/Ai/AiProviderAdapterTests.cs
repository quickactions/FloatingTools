using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.Services.Ai.Providers;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// Each provider's wire format, against recorded-shape HTTP fixtures (nothing reaches a
/// provider): where the request goes, where the key goes, the body, and how replies, streams
/// and errors map to the shared contracts.
/// </summary>
public sealed class AiProviderAdapterTests
{
    private static readonly AiRequest Structured = new()
    {
        SystemInstructions = "Be brief.",
        Prompt = "Hello",
        MaxOutputTokens = 300,
        Reasoning = AiReasoning.Low,
        StructuredOutput = new AiStructuredOutput("answer", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string" } }
        })
    };

    private static readonly AiRequest Conversation = new()
    {
        SystemInstructions = "You are helpful.",
        Messages =
        [
            AiMessage.UserText("First"),
            AiMessage.AssistantText("Reply"),
            new AiMessage(AiRole.User, [new AiTextPart("Look"), new AiImagePart("image/png", "AAAA", 4, 3)])
        ]
    };

    // ---- OpenAI ----

    [Fact]
    public async Task OpenAi_Complete_SendsTheResponsesRequestFloatingToolsHasAlwaysSent()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        var result = await ai.Client.CompleteAsync(Route(AiProviderId.OpenAI, "gpt-5.6-luna"), Structured, CancellationToken.None);

        Assert.Equal("Hi", result.Text);
        Assert.Equal((10L, 5L), (result.Usage.InputTokens!.Value, result.Usage.OutputTokens!.Value));
        var request = ai.LastRequest;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.openai.com/v1/responses", request.Uri.ToString());
        Assert.Equal("Bearer test-key", request.Headers["Authorization"]);
        var body = request.Json();
        Assert.Equal("gpt-5.6-luna", body.GetProperty("model").GetString());
        Assert.Equal("Be brief.", body.GetProperty("instructions").GetString());
        Assert.Equal("Hello", body.GetProperty("input").GetString());
        Assert.False(body.GetProperty("store").GetBoolean());
        Assert.Equal(300, body.GetProperty("max_output_tokens").GetInt32());
        Assert.Equal("low", body.GetProperty("reasoning").GetProperty("effort").GetString());
        var format = body.GetProperty("text").GetProperty("format");
        Assert.Equal(("json_schema", "answer", true), (format.GetProperty("type").GetString(), format.GetProperty("name").GetString(), format.GetProperty("strict").GetBoolean()));
    }

    [Fact]
    public async Task OpenAi_Conversation_SendsRolesAndImagesAsDataUrls()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.OpenAiStream("Hel", "lo")));
        ai.Models.SetListed(AiProviderId.OpenAI, [new AiModelInfo(AiProviderId.OpenAI, "gpt-5.6-luna", "Luna", new AiModelCapabilities(true, true))], DateTimeOffset.UtcNow);

        var events = await Collect(ai.Client.StreamAsync(Route(AiProviderId.OpenAI, "gpt-5.6-luna"), Conversation, CancellationToken.None));

        Assert.Equal(["Hel", "lo"], events.Where(e => e.Kind == AiStreamEventKind.TextDelta).Select(e => e.Text));
        Assert.Equal(AiStreamEventKind.Completed, events[^1].Kind);
        var body = ai.LastRequest.Json();
        Assert.True(body.GetProperty("stream").GetBoolean());
        var input = body.GetProperty("input");
        Assert.Equal(["user", "assistant", "user"], input.EnumerateArray().Select(item => item.GetProperty("role").GetString()));
        Assert.Equal("Reply", input[1].GetProperty("content").GetString());
        var image = input[2].GetProperty("content")[1];
        Assert.Equal("input_image", image.GetProperty("type").GetString());
        Assert.Equal("data:image/png;base64,AAAA", image.GetProperty("image_url").GetString());
    }

    [Fact]
    public async Task OpenAi_ReasoningEffort_IsSentOnlyToReasoningModels()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        // The adapter itself: FloatingTools no longer sends to gpt-4.1 (it has no listed price), but the
        // adapter must still shape a request for an older model correctly.
        await new OpenAiResponsesAdapter(ai.HttpForTests).CompleteAsync("gpt-4.1", Structured, TestAi.Key, CancellationToken.None);

        Assert.False(ai.LastRequest.Json().TryGetProperty("reasoning", out _));
    }

    [Theory]
    [InlineData("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}""", AiErrorKind.OutputLimit)]
    [InlineData("""{"status":"completed","output":[{"content":[{"type":"refusal","refusal":"No."}]}]}""", AiErrorKind.Refused)]
    [InlineData("""{"status":"completed","output":[]}""", AiErrorKind.EmptyResponse)]
    [InlineData("""not json""", AiErrorKind.InvalidResponse)]
    public async Task OpenAi_UnusableReplies_MapToSharedKinds(string reply, AiErrorKind expected)
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, reply)));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.OpenAI, "gpt-5.6-luna"), Structured, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"code":"invalid_api_key","message":"Incorrect API key sk-...abcd"}}""", AiErrorKind.InvalidCredentials)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"code":"insufficient_quota"}}""", AiErrorKind.QuotaExceeded)]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":"model_not_found"}}""", AiErrorKind.ModelUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":"context_length_exceeded"}}""", AiErrorKind.ContextTooLong)]
    [InlineData(HttpStatusCode.InternalServerError, "", AiErrorKind.ProviderUnavailable)]
    public async Task OpenAi_HttpErrors_MapToSharedKinds_WithoutTheProvidersText(HttpStatusCode status, string body, AiErrorKind expected)
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(status, body)));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.OpenAI, "gpt-5.6-luna"), Structured, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
        Assert.DoesNotContain("sk-", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("test-key", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenAi_AStreamThatStopsBeforeCompleting_IsInterrupted()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(Stream(
            ("response.output_text.delta", """{"type":"response.output_text.delta","delta":"Par"}"""))));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => Collect(ai.Client.StreamAsync(Route(AiProviderId.OpenAI, "gpt-5.6-luna"), Conversation with { Messages = [AiMessage.UserText("Hi")] }, CancellationToken.None)));

        Assert.Equal(AiErrorKind.StreamInterrupted, failure.Kind);
    }

    [Fact]
    public async Task OpenAi_ModelList_KeepsTextModelsOnly_AndAssumesNoImages()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """{"data":[{"id":"gpt-5.6-luna"},{"id":"text-embedding-3-large"},{"id":"gpt-realtime"},{"id":"o4-mini"},{"id":"dall-e-3"}]}""")));

        var models = await ai.Client.RefreshModelsAsync(AiProviderId.OpenAI, CancellationToken.None);

        Assert.Equal("https://api.openai.com/v1/models", ai.LastRequest.Uri.ToString());
        Assert.Contains(models, model => model.Id == "o4-mini");
        Assert.DoesNotContain(models, model => model.Id.Contains("embedding", StringComparison.Ordinal) || model.Id == "gpt-realtime" || model.Id == "dall-e-3");
        Assert.False(ai.Models.CapabilitiesOf(AiProviderId.OpenAI, "o4-mini").SupportsImages);
    }

    // ---- Anthropic ----

    [Fact]
    public async Task Anthropic_Complete_SendsAMessagesRequest_WithTheKeyInItsHeader()
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """{"type":"message","stop_reason":"end_turn","content":[{"type":"text","text":"Hi"}],"usage":{"input_tokens":7,"cache_read_input_tokens":3,"output_tokens":2}}""")));

        var result = await ai.Client.CompleteAsync(Route(AiProviderId.Anthropic, "claude-opus-5-5"), Structured, CancellationToken.None);

        Assert.Equal("Hi", result.Text);
        Assert.Equal((10L, 2L, 3L), (result.Usage.InputTokens!.Value, result.Usage.OutputTokens!.Value, result.Usage.CachedInputTokens!.Value));
        var request = ai.LastRequest;
        Assert.Equal("https://api.anthropic.com/v1/messages", request.Uri.ToString());
        Assert.Equal("test-key", request.Headers["x-api-key"]);
        Assert.Equal(App.Services.Ai.Providers.AnthropicMessagesAdapter.ApiVersion, request.Headers["anthropic-version"]);
        Assert.False(request.Headers.ContainsKey("Authorization"));
        var body = request.Json();
        Assert.Equal("claude-opus-5-5", body.GetProperty("model").GetString());
        Assert.Equal("Be brief.", body.GetProperty("system").GetString());
        Assert.Equal(300 + App.Services.Ai.Providers.AnthropicMessagesAdapter.ThinkingAllowance, body.GetProperty("max_tokens").GetInt32());
        Assert.Equal("low", body.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("json_schema", body.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.False(body.TryGetProperty("thinking", out _));
        Assert.False(body.TryGetProperty("temperature", out _));
        var message = Assert.Single(body.GetProperty("messages").EnumerateArray());
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal("Hello", message.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Anthropic_Conversation_SendsBase64Images_AndEndsWithTheUser()
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(Stream(
            ("message_start", """{"type":"message_start","message":{"usage":{"input_tokens":20,"output_tokens":1}}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"hidden"}}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"A "}}"""),
            ("ping", """{"type":"ping"}"""),
            ("content_block_delta", """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"cat."}}"""),
            ("message_delta", """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":9}}"""),
            ("message_stop", """{"type":"message_stop"}"""))));

        var events = await Collect(ai.Client.StreamAsync(Route(AiProviderId.Anthropic, "claude-opus-5-5"), Conversation, CancellationToken.None));

        Assert.Equal(["A ", "cat."], events.Where(e => e.Kind == AiStreamEventKind.TextDelta).Select(e => e.Text));
        Assert.Equal((20L, 9L), (events[^1].Usage!.InputTokens!.Value, events[^1].Usage!.OutputTokens!.Value));
        var body = ai.LastRequest.Json();
        Assert.True(body.GetProperty("stream").GetBoolean());
        Assert.Equal(App.Services.Ai.Providers.AnthropicMessagesAdapter.DefaultMaxTokens, body.GetProperty("max_tokens").GetInt32());
        var messages = body.GetProperty("messages");
        Assert.Equal(["user", "assistant", "user"], messages.EnumerateArray().Select(item => item.GetProperty("role").GetString()));
        var image = messages[2].GetProperty("content")[1];
        Assert.Equal("image", image.GetProperty("type").GetString());
        Assert.Equal(("base64", "image/png", "AAAA"), (
            image.GetProperty("source").GetProperty("type").GetString(),
            image.GetProperty("source").GetProperty("media_type").GetString(),
            image.GetProperty("source").GetProperty("data").GetString()));
    }

    [Fact]
    public async Task Anthropic_EffortIsNotSentToModelsThatPredateIt()
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """{"stop_reason":"end_turn","content":[{"type":"text","text":"Hi"}]}""")));

        // The adapter itself: an older model has no listed price, so FloatingTools would not send to it.
        await new AnthropicMessagesAdapter(ai.HttpForTests).CompleteAsync("claude-3-5-haiku-20241022", Structured with { StructuredOutput = null }, TestAi.Key, CancellationToken.None);

        Assert.False(ai.LastRequest.Json().TryGetProperty("output_config", out _));
    }

    [Theory]
    [InlineData("max_tokens", AiErrorKind.OutputLimit)]
    [InlineData("refusal", AiErrorKind.Refused)]
    [InlineData("model_context_window_exceeded", AiErrorKind.ContextTooLong)]
    [InlineData("pause_turn", AiErrorKind.Incomplete)]
    public async Task Anthropic_StopReasons_MapToSharedKinds(string stopReason, AiErrorKind expected)
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            $$"""{"stop_reason":"{{stopReason}}","content":[{"type":"text","text":"Partial"}]}""")));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.Anthropic, "claude-opus-5-5"), Structured, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", "invalid x-api-key", AiErrorKind.InvalidCredentials)]
    [InlineData(HttpStatusCode.Forbidden, "permission_error", "", AiErrorKind.PermissionDenied)]
    [InlineData(HttpStatusCode.NotFound, "not_found_error", "model: x", AiErrorKind.ModelUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "prompt is too long: 300000 tokens", AiErrorKind.ContextTooLong)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", "Your credit balance is too low", AiErrorKind.QuotaExceeded)]
    [InlineData((HttpStatusCode)529, "overloaded_error", "Overloaded", AiErrorKind.ProviderUnavailable)]
    public async Task Anthropic_HttpErrors_MapToSharedKinds(HttpStatusCode status, string type, string message, AiErrorKind expected)
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(TestAi.Json(status,
            $$$"""{"type":"error","error":{"type":"{{{type}}}","message":"{{{message}}}"}}""")));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.Anthropic, "claude-opus-5-5"), Structured, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
        if (message.Length > 0) Assert.DoesNotContain(message, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anthropic_AnErrorEventMidStream_EndsTheReply()
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(Stream(
            ("content_block_delta", """{"type":"content_block_delta","delta":{"type":"text_delta","text":"Par"}}"""),
            ("error", """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}"""))));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => Collect(ai.Client.StreamAsync(Route(AiProviderId.Anthropic, "claude-opus-5-5"), new AiRequest { Prompt = "Hi" }, CancellationToken.None)));

        Assert.Equal(AiErrorKind.ProviderUnavailable, failure.Kind);
    }

    [Fact]
    public async Task Anthropic_ModelList_ReadsDisplayNamesAndCapabilities()
    {
        using var ai = TestAi.For(AiProviderId.Anthropic, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """
            {"data":[{"id":"claude-future-6","display_name":"Claude Future 6","max_input_tokens":1000000,"max_tokens":128000,
              "capabilities":{"image_input":{"supported":true},"structured_outputs":{"supported":true},"effort":{"supported":true}}},
             {"id":"claude-text-only","display_name":"Text","capabilities":{"image_input":{"supported":false}}}]}
            """)));

        await ai.Client.RefreshModelsAsync(AiProviderId.Anthropic, CancellationToken.None);

        Assert.Equal("https://api.anthropic.com/v1/models?limit=1000", ai.LastRequest.Uri.ToString());
        var opus = ai.Models.Describe(AiProviderId.Anthropic, "claude-future-6");
        Assert.Equal("Claude Future 6", opus.DisplayName);
        Assert.True(opus.Capabilities.SupportsImages);
        Assert.Equal(1_000_000, opus.Capabilities.ContextTokens);
        Assert.False(ai.Models.CapabilitiesOf(AiProviderId.Anthropic, "claude-text-only").SupportsImages);
    }

    // ---- Gemini ----

    [Fact]
    public async Task Gemini_Complete_SendsGenerateContent_WithTheKeyInAHeaderNotTheUrl()
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """
            {"candidates":[{"content":{"role":"model","parts":[{"text":"thinking...","thought":true},{"text":"Hi"}]},"finishReason":"STOP"}],
             "usageMetadata":{"promptTokenCount":8,"candidatesTokenCount":2,"thoughtsTokenCount":5}}
            """)));

        var result = await ai.Client.CompleteAsync(Route(AiProviderId.Gemini, "gemini-3.8-flash"), Structured, CancellationToken.None);

        Assert.Equal("Hi", result.Text);
        Assert.Equal((8L, 7L), (result.Usage.InputTokens!.Value, result.Usage.OutputTokens!.Value));
        var request = ai.LastRequest;
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.8-flash:generateContent", request.Uri.ToString());
        Assert.Equal("test-key", request.Headers["x-goog-api-key"]);
        Assert.DoesNotContain("test-key", request.Uri.ToString(), StringComparison.Ordinal);
        var body = request.Json();
        Assert.Equal("Be brief.", body.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        var generation = body.GetProperty("generationConfig");
        Assert.Equal(300 + App.Services.Ai.Providers.GeminiAdapter.ThinkingAllowance, generation.GetProperty("maxOutputTokens").GetInt32());
        Assert.Equal("application/json", generation.GetProperty("responseMimeType").GetString());
        Assert.True(generation.TryGetProperty("responseJsonSchema", out _));
        Assert.Equal("low", generation.GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString());
    }

    [Fact]
    public async Task Gemini_Stream_UsesSse_AndSendsModelTurnsAndInlineImages()
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(Stream(
            (null, """{"candidates":[{"content":{"parts":[{"text":"A "}]}}]}"""),
            (null, """{"candidates":[{"content":{"parts":[{"text":"cat."}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":30,"candidatesTokenCount":3}}"""))));

        var events = await Collect(ai.Client.StreamAsync(Route(AiProviderId.Gemini, "gemini-3.8-flash"), Conversation, CancellationToken.None));

        Assert.Equal(["A ", "cat."], events.Where(e => e.Kind == AiStreamEventKind.TextDelta).Select(e => e.Text));
        Assert.Equal(30L, events[^1].Usage!.InputTokens);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.8-flash:streamGenerateContent?alt=sse", ai.LastRequest.Uri.ToString());
        var contents = ai.LastRequest.Json().GetProperty("contents");
        Assert.Equal(["user", "model", "user"], contents.EnumerateArray().Select(item => item.GetProperty("role").GetString()));
        var image = contents[2].GetProperty("parts")[1].GetProperty("inlineData");
        Assert.Equal(("image/png", "AAAA"), (image.GetProperty("mimeType").GetString(), image.GetProperty("data").GetString()));
    }

    [Theory]
    [InlineData("MAX_TOKENS", AiErrorKind.OutputLimit)]
    [InlineData("SAFETY", AiErrorKind.Refused)]
    [InlineData("OTHER", AiErrorKind.Incomplete)]
    public async Task Gemini_FinishReasons_MapToSharedKinds(string finishReason, AiErrorKind expected)
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            $$"""{"candidates":[{"content":{"parts":[{"text":"x"}]},"finishReason":"{{finishReason}}"}]}""")));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.Gemini, "gemini-3.8-flash"), Structured, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
    }

    [Fact]
    public async Task Gemini_ABlockedPrompt_IsRefused()
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """{"promptFeedback":{"blockReason":"SAFETY"}}""")));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.Gemini, "gemini-3.8-flash"), Structured, CancellationToken.None));

        Assert.Equal(AiErrorKind.Refused, failure.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "INVALID_ARGUMENT", "API_KEY_INVALID", AiErrorKind.InvalidCredentials)]
    [InlineData(HttpStatusCode.Forbidden, "PERMISSION_DENIED", null, AiErrorKind.PermissionDenied)]
    [InlineData(HttpStatusCode.NotFound, "NOT_FOUND", null, AiErrorKind.ModelUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, "RESOURCE_EXHAUSTED", null, AiErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadRequest, "INVALID_ARGUMENT", null, AiErrorKind.InvalidRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "UNAVAILABLE", null, AiErrorKind.ProviderUnavailable)]
    public async Task Gemini_HttpErrors_MapToSharedKinds(HttpStatusCode status, string code, string? reason, AiErrorKind expected)
    {
        var details = reason is null ? "" : $$""","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"{{reason}}"}]""";
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(TestAi.Json(status,
            $$$"""{"error":{"code":{{{(int)status}}},"message":"API key not valid.","status":"{{{code}}}"{{{details}}}}}""")));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(Route(AiProviderId.Gemini, "gemini-3.8-flash"), Structured, CancellationToken.None));

        Assert.Equal(expected, failure.Kind);
        Assert.DoesNotContain("API key not valid", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gemini_ModelList_KeepsGenerativeGeminiModels_WithoutThePrefix()
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            """
            {"models":[
              {"name":"models/gemini-3.8-flash","displayName":"Gemini 3.8 Flash","inputTokenLimit":1048576,"supportedGenerationMethods":["generateContent","countTokens"],"thinking":true},
              {"name":"models/text-embedding-004","supportedGenerationMethods":["embedContent"]},
              {"name":"models/gemini-embedding-001","supportedGenerationMethods":["embedContent"]}
            ]}
            """)));

        var models = await ai.Client.RefreshModelsAsync(AiProviderId.Gemini, CancellationToken.None);

        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000", ai.LastRequest.Uri.ToString());
        Assert.Contains(models, model => model.Id == "gemini-3.8-flash" && model.DisplayName == "Gemini 3.8 Flash");
        Assert.DoesNotContain(models, model => model.Id.Contains("embedding", StringComparison.Ordinal));
    }

    // ---- shared ----

    [Theory]
    [InlineData(AiProviderId.OpenAI, "https://api.openai.com/v1/models/gpt-5.6-luna")]
    [InlineData(AiProviderId.Anthropic, "https://api.anthropic.com/v1/models/claude-opus-5-5")]
    [InlineData(AiProviderId.Gemini, "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.8-flash")]
    public async Task ConnectionTest_ReadsModelMetadataOnly_AndNeverShowsTheKey(AiProviderId provider, string expectedUri)
    {
        const string key = "private-key-0123456789";
        using var ai = TestAi.For(provider, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, "{}")), key: key);
        var model = AiProviderCatalog.Get(provider).RecommendedModel;

        var result = await ai.Client.TestConnectionAsync(provider, model, CancellationToken.None);

        Assert.True(result.Succeeded);
        var request = Assert.Single(ai.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(expectedUri, request.Uri.ToString());
        Assert.Empty(request.Body);
        Assert.DoesNotContain(key, result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, AiErrorKind.InvalidCredentials, "The OpenAI API key is invalid or is not authorized.")]
    [InlineData(HttpStatusCode.TooManyRequests, AiErrorKind.RateLimited, "The OpenAI rate limit was reached. Please try again later.")]
    [InlineData(HttpStatusCode.NotFound, AiErrorKind.ModelUnavailable, "The selected model is not available for this OpenAI key. Choose another model in Settings.")]
    public async Task ConnectionTest_Failures_AreFriendly(HttpStatusCode status, AiErrorKind kind, string message)
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(status, "")));

        var result = await ai.Client.TestConnectionAsync(AiProviderId.OpenAI, "gpt-5.6-luna", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(kind, result.Error);
        Assert.Equal(message, result.Message);
    }

    /// <summary>
    /// The emergency stop covers all provider traffic: while external AI is stopped (or its rules
    /// cannot be read), neither a connection test nor a model list is sent, before any key is read.
    /// </summary>
    [Fact]
    public async Task WhileStopped_NoConnectionTestOrModelListIsSent()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, "{\"data\":[]}")));
        ai.Spending.Stop();

        var test = await ai.Client.TestConnectionAsync(AiProviderId.OpenAI, "gpt-5.6-luna", CancellationToken.None);
        var refresh = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.RefreshModelsAsync(AiProviderId.OpenAI, CancellationToken.None));

        Assert.False(test.Succeeded);
        Assert.Equal(AiErrorKind.AiDisabled, test.Error);
        Assert.Equal(AiErrorKind.AiDisabled, refresh.Kind);
        Assert.Contains("not even to list models", refresh.Message, StringComparison.Ordinal);
        Assert.Empty(ai.Requests);

        // Unreadable rules count as stopped too.
        ai.Spending.Resume();
        ai.Spending.PutRawForTests(AiSpendingFiles.PolicyFileName, "{ not json");
        Assert.Equal(AiErrorKind.AiDisabled, (await ai.Client.TestConnectionAsync(AiProviderId.OpenAI, "gpt-5.6-luna", CancellationToken.None)).Error);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task Gemini_IsBlocked_ForMetadataToo_BeforeAnythingIsSent()
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, "{}")), geminiAdapterTests: false);

        var test = await ai.Client.TestConnectionAsync(AiProviderId.Gemini, "gemini-3.8-flash", CancellationToken.None);
        var refresh = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.RefreshModelsAsync(AiProviderId.Gemini, CancellationToken.None));

        Assert.False(test.Succeeded);
        Assert.Equal(AiErrorKind.PrivacyBlocked, refresh.Kind);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task ConnectionTest_WithoutAKey_SendsNothing()
    {
        using var ai = TestAi.NoNetwork(key: null);

        var result = await ai.Client.TestConnectionAsync(AiProviderId.Anthropic, "claude-opus-5-5", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(AiErrorKind.NotConfigured, result.Error);
        Assert.Equal("Anthropic API key is missing. Add it in Settings.", result.Message);
    }

    [Theory]
    [InlineData("../secrets")]
    [InlineData("model?key=x")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task UnsafeModelIdentifiers_AreRefusedBeforeAnyRequest(string model)
    {
        using var ai = TestAi.NoNetwork();

        var test = await ai.Client.TestConnectionAsync(AiProviderId.OpenAI, model, CancellationToken.None);
        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(new AiRoute(AiPurpose.QuickChat, AiProviderId.OpenAI, model), Structured, CancellationToken.None));

        Assert.False(test.Succeeded);
        Assert.Equal(AiErrorKind.ModelUnavailable, failure.Kind);
        Assert.Empty(ai.Requests);
    }

    private static AiRoute Route(AiProviderId provider, string model) => new(AiPurpose.QuickChat, provider, model);

    private static async Task<List<AiStreamEvent>> Collect(IAsyncEnumerable<AiStreamEvent> events)
    {
        var list = new List<AiStreamEvent>();
        await foreach (var item in events) list.Add(item);
        return list;
    }

    private static HttpResponseMessage Stream(params (string? Name, string Data)[] events)
    {
        var builder = new StringBuilder();
        foreach (var (name, data) in events)
        {
            if (name is not null) builder.Append("event: ").Append(name).Append('\n');
            builder.Append("data: ").Append(data).Append("\n\n");
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(builder.ToString(), Encoding.UTF8, "text/event-stream")
        };
    }
}
