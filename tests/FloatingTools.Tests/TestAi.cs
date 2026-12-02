using System.Net;
using System.Net.Http;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Providers;

namespace FloatingTools.Tests;

/// <summary>
/// The shared AI platform wired for tests: real routing, real adapters and a real client, with
/// keys in memory and every HTTP request answered by the test (nothing reaches a provider).
/// </summary>
internal sealed class TestAi : IDisposable
{
    public const string Key = "test-key";
    public const string Model = "gpt-5.6-luna";

    private readonly HttpClient _http;

    private TestAi(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        AppSettings settings,
        IReadOnlyDictionary<AiProviderId, string?> keys,
        AiClientOptions? options,
        string? environmentKey)
    {
        Settings = settings;
        Routing = new AiRouting(settings);
        Stores = AiProviderCatalog.All.ToDictionary(
            provider => provider.Id,
            provider => new InMemorySecureApiKeyStore(keys.GetValueOrDefault(provider.Id)));
        Credentials = new AiCredentialVault(provider => Stores[provider], () => environmentKey);
        Models = new AiModelCatalog();
        _http = new HttpClient(new Handler(this, send));
        Client = new AiClient(
            Routing,
            Credentials,
            Models,
            [new OpenAiResponsesAdapter(_http), new AnthropicMessagesAdapter(_http), new GeminiAdapter(_http)],
            Usage,
            options);
    }

    public AppSettings Settings { get; }

    public AiRouting Routing { get; }

    public Dictionary<AiProviderId, InMemorySecureApiKeyStore> Stores { get; }

    public AiCredentialVault Credentials { get; }

    public AiModelCatalog Models { get; }

    public AiUsageLog Usage { get; } = new();

    public AiClient Client { get; }

    /// <summary>Every request the client sent, in order (URI, headers and body read before answering).</summary>
    public List<SentRequest> Requests { get; } = [];

    public SentRequest LastRequest => Requests[^1];

    /// <summary>OpenAI as the application default with <paramref name="key"/> (null: no key) and <paramref name="model"/>.</summary>
    public static TestAi OpenAi(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string? key = Key,
        string model = Model,
        AppSettings? settings = null,
        AiClientOptions? options = null) =>
        For(AiProviderId.OpenAI, send, key, model, settings, options);

    public static TestAi For(
        AiProviderId provider,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string? key = Key,
        string? model = null,
        AppSettings? settings = null,
        AiClientOptions? options = null,
        string? environmentKey = null)
    {
        settings ??= new AppSettings();
        var info = AiProviderCatalog.Get(provider);
        settings.Ai.DefaultProvider = info.SettingsId;
        settings.Ai.DefaultModel = model ?? info.RecommendedModel;
        settings.Ai.ConfigurationVersion = AiRouting.CurrentVersion;
        return new TestAi(send, settings, new Dictionary<AiProviderId, string?> { [provider] = key }, options, environmentKey);
    }

    /// <summary>A client that fails the test if anything is sent.</summary>
    public static TestAi NoNetwork(string? key = Key, AppSettings? settings = null) =>
        OpenAi((_, _) => throw new Xunit.Sdk.XunitException("No request may be sent."), key, settings: settings);

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    /// <summary>An OpenAI Responses reply whose output text is <paramref name="text"/>.</summary>
    public static string OpenAiText(string text, object? usage = null) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            status = "completed",
            output = new[] { new { type = "message", content = new[] { new { type = "output_text", text } } } },
            usage = usage ?? new { input_tokens = 10, output_tokens = 5 }
        });

    /// <summary>An OpenAI Responses stream (server-sent events) that writes <paramref name="deltas"/> and completes.</summary>
    public static HttpResponseMessage OpenAiStream(params string[] deltas)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var delta in deltas)
        {
            builder.Append("event: response.output_text.delta\n");
            builder.Append("data: ").Append(System.Text.Json.JsonSerializer.Serialize(new { type = "response.output_text.delta", delta })).Append("\n\n");
        }

        builder.Append("event: response.completed\n");
        builder.Append("data: ").Append(System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "response.completed",
            response = new { status = "completed", usage = new { input_tokens = 12, output_tokens = deltas.Length } }
        })).Append("\n\n");
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(builder.ToString(), System.Text.Encoding.UTF8, "text/event-stream")
        };
    }

    public void Dispose()
    {
        Client.Dispose();
        _http.Dispose();
    }

    public sealed record SentRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string Body)
    {
        public System.Text.Json.JsonElement Json() =>
            System.Text.Json.JsonDocument.Parse(Body).RootElement.Clone();
    }

    private sealed class Handler(TestAi owner, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var headers = request.Headers
                .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
            lock (owner.Requests)
            {
                owner.Requests.Add(new SentRequest(request.Method, request.RequestUri!, headers, body));
            }

            return await send(request, cancellationToken);
        }
    }
}
