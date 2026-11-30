using System.Net;
using System.Net.Http;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.OpenAI;

namespace FloatingTools.Tests.Services;

/// <summary>The request the general (any language pair) translation sends. No network: a stub handler answers.</summary>
public sealed class OpenAiTranslationRequestTests
{
    [Fact]
    public async Task AnyPair_DeclaresTheTargetAndEverySupportedSourceLanguage()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("Bonjour", "en", "fr"));

        var result = await service.TranslateAsync(new TranslationRequest("Hello", "en", "fr"), CancellationToken.None);

        Assert.Equal(("Bonjour", "en", "fr"), (result.MainTranslation, result.DetectedLanguage, result.TargetLanguage));
        using var body = JsonDocument.Parse(Assert.Single(bodies));
        var properties = Schema(body);
        Assert.Equal(["fr"], Enum(properties, "targetLanguage"));
        Assert.Equal(SupportedLanguages.Codes, Enum(properties, "detectedSourceLanguage"));
        Assert.Contains("translate English to French", Instructions(body));
        Assert.Equal("Hello", body.RootElement.GetProperty("input").GetString());
        Assert.False(body.RootElement.GetProperty("store").GetBoolean());
    }

    [Fact]
    public async Task UnknownSourceWithAFallback_LetsTheProviderPickBetweenTwoTargets()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("Hello", "fr", "en"));

        var result = await service.TranslateAsync(
            new TranslationRequest("Bonjour", null, "en", FallbackTargetLanguage: "he"), CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(bodies));
        Assert.Equal(["en", "he"], Enum(Schema(body), "targetLanguage"));
        var instructions = Instructions(body);
        Assert.Contains("detect its language", instructions);
        Assert.Contains("If the source is already written in English, translate it into Hebrew instead", instructions);
        Assert.Contains("never return text in its own language", instructions);
        Assert.Equal("en", result.TargetLanguage);
    }

    [Fact]
    public async Task SourceEqualToTheTarget_UsesTheFallbackDirectly()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("שלום", "en", "he"));

        await service.TranslateAsync(
            new TranslationRequest("Hello", "en", "en", FallbackTargetLanguage: "he"), CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(bodies));
        Assert.Equal(["he"], Enum(Schema(body), "targetLanguage"));
        Assert.DoesNotContain("instead", Instructions(body));
    }

    [Fact]
    public async Task AWordInAnotherPair_SendsOnlyTheWordAndItsLabeledContext()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("подать заявку", "en", "ru"));

        await service.TranslateAsync(
            new TranslationRequest("apply", "en", "ru", Context: "I will apply for the job."), CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(bodies));
        Assert.Equal("Selected English word:\napply\n\nContext:\nI will apply for the job.",
            body.RootElement.GetProperty("input").GetString());
        Assert.Contains("Translate only the selected English word into Russian", Instructions(body));
        Assert.Equal(240, body.RootElement.GetProperty("max_output_tokens").GetInt32());
    }

    [Theory]
    [InlineData(1, 240)]
    [InlineData(100, 320)]
    [InlineData(1000, 2120)]
    [InlineData(4000, 4000)]
    public void OutputBudget_GrowsWithTheTextWithinBounds(int length, int expected)
        => Assert.Equal(expected, OpenAiTranslationService.OutputTokensFor(new string('a', length)));

    [Fact]
    public async Task IdenticalConcurrentRequests_SendOnce()
    {
        var bodies = new List<string>();
        var release = new TaskCompletionSource();
        var service = CreateService(bodies, async (_, token) =>
        {
            await release.Task.WaitAsync(token);
            return Answer("שלום", "en", "he");
        });

        var requests = Enumerable.Range(0, 4)
            .Select(_ => service.TranslateAsync(new TranslationRequest("Hello", "en", "he"), CancellationToken.None))
            .ToArray();
        await Task.Delay(50);
        release.SetResult();
        var results = await Task.WhenAll(requests);

        Assert.Single(bodies);
        Assert.All(results, result => Assert.Equal("שלום", result.MainTranslation));
        Assert.Equal(0, service.InFlightCount);
    }

    [Fact]
    public async Task ARepeatedRequest_IsAnsweredFromTheCache_ButADifferentTargetIsNot()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("x", "en", "he"));

        await service.TranslateAsync(new TranslationRequest("Hello", "en", "he"), CancellationToken.None);
        await service.TranslateAsync(new TranslationRequest("  Hello ", "en", "he"), CancellationToken.None);
        await service.TranslateAsync(new TranslationRequest("Hello", "en", "fr"), CancellationToken.None);

        Assert.Equal(2, bodies.Count);
    }

    [Fact]
    public async Task TheCacheIsBounded()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("x", "en", "he"));

        for (var index = 0; index < OpenAiTranslationService.TranslationCacheCapacity + 20; index++)
            await service.TranslateAsync(new TranslationRequest($"word {index}", "en", "he"), CancellationToken.None);

        Assert.Equal(OpenAiTranslationService.TranslationCacheCapacity, service.CachedTranslationCount);
    }

    [Fact]
    public async Task ACancelledCaller_CancelsTheHttpRequest()
    {
        var bodies = new List<string>();
        CancellationToken sent = default;
        var service = CreateService(bodies, async (_, token) =>
        {
            sent = token;
            await Task.Delay(Timeout.Infinite, token);
            return Answer("x", "en", "he");
        });
        using var cancellation = new CancellationTokenSource();

        var pending = service.TranslateAsync(new TranslationRequest("Hello", "en", "he"), cancellation.Token);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (sent == default && DateTime.UtcNow < deadline) await Task.Delay(5);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(sent.IsCancellationRequested);
        Assert.Equal(0, service.CachedTranslationCount);
    }

    [Fact]
    public async Task UnsupportedTarget_IsRefusedWithoutARequest()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => Answer("x", "en", "he"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.TranslateAsync(new TranslationRequest("Hello", "en", "xx"), CancellationToken.None));

        Assert.Empty(bodies);
    }

    [Fact]
    public async Task RateLimit_IsReportedAsQuota()
    {
        var bodies = new List<string>();
        var service = CreateService(bodies, (_, _) => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        var failure = await Assert.ThrowsAsync<TranslationServiceException>(
            () => service.TranslateAsync(new TranslationRequest("Hello", "en", "he"), CancellationToken.None));

        Assert.Equal(TranslationFailureKind.QuotaExceeded, failure.FailureKind);
        Assert.Equal(0, service.CachedTranslationCount);
    }

    private static OpenAiTranslationService CreateService(
        List<string> bodies,
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> answer) =>
        CreateService(bodies, (request, token) => Task.FromResult(answer(request, token)));

    private static OpenAiTranslationService CreateService(
        List<string> bodies,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
    {
        var client = new HttpClient(new Handler(async (request, token) =>
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            lock (bodies) bodies.Add(body);
            return await answer(request, token);
        }))
        {
            BaseAddress = new Uri("https://api.openai.com/v1/")
        };
        return new OpenAiTranslationService(client, new Configuration());
    }

    private static HttpResponseMessage Answer(string translation, string source, string target)
    {
        var payload = JsonSerializer.Serialize(new
        {
            translatedText = translation,
            correctedSourceText = (string?)null,
            correctionStatus = "none",
            detectedSourceLanguage = source,
            targetLanguage = target
        });
        var json = JsonSerializer.Serialize(new
        {
            output = new[] { new { content = new[] { new { type = "output_text", text = payload } } } }
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
    }

    private static JsonElement Schema(JsonDocument body) =>
        body.RootElement.GetProperty("text").GetProperty("format").GetProperty("schema").GetProperty("properties");

    private static string[] Enum(JsonElement properties, string name) =>
        [.. properties.GetProperty(name).GetProperty("enum").EnumerateArray().Select(value => value.GetString()!)];

    private static string Instructions(JsonDocument body) =>
        body.RootElement.GetProperty("instructions").GetString()!;

    private sealed class Configuration : IOpenAiConfigurationProvider
    {
        public OpenAiTranslationConfiguration? GetConfiguration() => new("test-key", "gpt-5.6-luna");
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
