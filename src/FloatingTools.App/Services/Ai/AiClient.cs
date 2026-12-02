using System.Diagnostics;
using System.Net.Http;
using System.Runtime.CompilerServices;
using FloatingTools.App.Services.Ai.Providers;

namespace FloatingTools.App.Services.Ai;

/// <summary>The result of an explicit connection test (a free metadata request, never a generation).</summary>
public sealed record AiConnectionTestResult(bool Succeeded, string Message, AiErrorKind? Error = null);

/// <summary>
/// The one way every tool talks to an AI provider. A request goes to exactly the provider and
/// model its route names: there is no fallback to another provider or model.
/// </summary>
public interface IAiClient
{
    AiModelCatalog Models { get; }

    IAiCredentialVault Credentials { get; }

    AiUsageLog Usage { get; }

    /// <summary>Where a purpose's requests go right now (Settings are read on every call).</summary>
    AiRoute Resolve(AiPurpose purpose);

    /// <summary>Whether the route can be used: its provider has a key. Null when ready; otherwise what to tell the user.</summary>
    AiProviderException? CheckReady(AiRoute route);

    /// <exception cref="AiProviderException">No usable reply (message safe to show).</exception>
    Task<AiResult> CompleteAsync(AiRoute route, AiRequest request, CancellationToken cancellationToken);

    /// <summary>Text deltas, then one Completed event. A failure after some text keeps that text with the caller.</summary>
    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiRoute route, AiRequest request, CancellationToken cancellationToken);

    /// <summary>Refreshes a provider's model list from its API (explicit user action only).</summary>
    Task<IReadOnlyList<AiModelInfo>> RefreshModelsAsync(AiProviderId provider, CancellationToken cancellationToken);

    /// <summary>Checks the key and that it can use the model (explicit user action only; nothing billable).</summary>
    Task<AiConnectionTestResult> TestConnectionAsync(AiProviderId provider, string model, CancellationToken cancellationToken);
}

public sealed record AiClientOptions
{
    /// <summary>A non-streamed request's limit (Translation, word hover, Notes AI).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A stream fails when nothing at all arrives for this long (the whole reply may take longer).</summary>
    public TimeSpan StreamIdleTimeout { get; init; } = TimeSpan.FromSeconds(90);

    public TimeSpan ConnectionTestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Requests one provider may have open at once; more wait their turn.</summary>
    public int MaxConcurrentRequestsPerProvider { get; init; } = 4;

    /// <summary>The longest server-suggested wait an automatic retry honors; a longer wait is reported instead.</summary>
    public TimeSpan MaxAutomaticRetryDelay { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// Routing, credentials, capability checks, time limits, concurrency, a single bounded retry
/// and usage accounting around the provider adapters.
/// <para>
/// Retry rule: a non-streamed request is retried at most once, and only when the provider
/// rejected it before doing any work (a connection that never opened, 429/503/529 with a short
/// Retry-After). Nothing that could have produced a billable reply is ever sent twice, and a
/// streamed reply is never retried (the user retries it).
/// </para>
/// </summary>
public sealed class AiClient : IAiClient, IDisposable
{
    private readonly IAiRouteSource _routes;
    private readonly Dictionary<AiProviderId, IAiProviderAdapter> _adapters;
    private readonly Dictionary<AiProviderId, SemaphoreSlim> _gates;
    private readonly AiClientOptions _options;
    private readonly TimeProvider _time;
    private readonly HttpClient? _ownedHttpClient;
    private readonly CancellationTokenSource _shutdown = new();

    public AiClient(
        IAiRouteSource routes,
        IAiCredentialVault credentials,
        AiModelCatalog models,
        IEnumerable<IAiProviderAdapter> adapters,
        AiUsageLog? usage = null,
        AiClientOptions? options = null,
        TimeProvider? timeProvider = null)
        : this(routes, credentials, models, adapters, usage, options, timeProvider, ownedHttpClient: null)
    {
    }

    private AiClient(
        IAiRouteSource routes,
        IAiCredentialVault credentials,
        AiModelCatalog models,
        IEnumerable<IAiProviderAdapter> adapters,
        AiUsageLog? usage,
        AiClientOptions? options,
        TimeProvider? timeProvider,
        HttpClient? ownedHttpClient)
    {
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        Credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        Models = models ?? throw new ArgumentNullException(nameof(models));
        _adapters = (adapters ?? throw new ArgumentNullException(nameof(adapters))).ToDictionary(adapter => adapter.Provider);
        Usage = usage ?? new AiUsageLog();
        _options = options ?? new AiClientOptions();
        _time = timeProvider ?? TimeProvider.System;
        _ownedHttpClient = ownedHttpClient;
        _gates = _adapters.Keys.ToDictionary(
            provider => provider,
            _ => new SemaphoreSlim(_options.MaxConcurrentRequestsPerProvider, _options.MaxConcurrentRequestsPerProvider));
    }

    /// <summary>
    /// The application's client: one HttpClient (pooled connections, recycled every few minutes
    /// so DNS changes apply) shared by every provider; time limits are per request, not on the client.
    /// </summary>
    public static AiClient Create(IAiRouteSource routes, IAiCredentialVault credentials, AiModelCatalog models, AiUsageLog? usage = null)
    {
        var httpClient = new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        return new AiClient(
            routes,
            credentials,
            models,
            [new OpenAiResponsesAdapter(httpClient), new AnthropicMessagesAdapter(httpClient), new GeminiAdapter(httpClient)],
            usage,
            options: null,
            timeProvider: null,
            ownedHttpClient: httpClient);
    }

    public AiModelCatalog Models { get; }

    public IAiCredentialVault Credentials { get; }

    public AiUsageLog Usage { get; }

    public AiRoute Resolve(AiPurpose purpose) => _routes.Resolve(purpose);

    public AiProviderException? CheckReady(AiRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (!_adapters.ContainsKey(route.Provider) || !Credentials.GetStatus(route.Provider).IsAvailable)
        {
            return AiHttp.Error(AiErrorKind.NotConfigured, route.Provider);
        }

        return null;
    }

    public async Task<AiResult> CompleteAsync(AiRoute route, AiRequest request, CancellationToken cancellationToken)
    {
        var (adapter, key) = Prepare(route, request);
        var gate = _gates[route.Provider];
        var started = _time.GetTimestamp();
        var startedAt = _time.GetUtcNow();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                using var limit = new CancellationTokenSource(_options.RequestTimeout, _time);
                using var requestToken = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, limit.Token);
                try
                {
                    var result = await adapter.CompleteAsync(route.Model, request, key, requestToken.Token).ConfigureAwait(false);
                    Record(route, startedAt, started, AiRequestOutcome.Completed, result.Usage, null);
                    return result;
                }
                catch (OperationCanceledException exception) when (!linked.IsCancellationRequested && limit.IsCancellationRequested)
                {
                    Record(route, startedAt, started, AiRequestOutcome.Failed, AiUsage.None, AiErrorKind.Timeout);
                    throw AiHttp.Error(AiErrorKind.Timeout, route.Provider, exception);
                }
                catch (AiProviderException exception) when (attempt == 0 && RetryDelay(exception) is { } delay)
                {
                    Debug.WriteLine($"FloatingTools AI retry: provider={route.Provider}; kind={exception.Kind}");
                    await Task.Delay(delay, _time, linked.Token).ConfigureAwait(false);
                }
                catch (AiProviderException exception)
                {
                    Record(route, startedAt, started, AiRequestOutcome.Failed, AiUsage.None, exception.Kind);
                    throw;
                }
                catch (OperationCanceledException)
                {
                    Record(route, startedAt, started, AiRequestOutcome.Cancelled, AiUsage.None, null);
                    throw;
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(
        AiRoute route,
        AiRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var (adapter, key) = Prepare(route, request);
        var gate = _gates[route.Provider];
        var started = _time.GetTimestamp();
        var startedAt = _time.GetUtcNow();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        using var idle = new CancellationTokenSource(Timeout.InfiniteTimeSpan, _time);
        using var requestToken = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, idle.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        var outcome = AiRequestOutcome.Cancelled;
        AiUsage usage = AiUsage.None;
        AiErrorKind? error = null;
        try
        {
            idle.CancelAfter(_options.StreamIdleTimeout);
            await using var events = adapter.StreamAsync(route.Model, request, key, requestToken.Token).GetAsyncEnumerator(requestToken.Token);
            while (true)
            {
                AiStreamEvent current;
                try
                {
                    if (!await events.MoveNextAsync().ConfigureAwait(false)) break;
                    current = events.Current;
                }
                catch (OperationCanceledException exception) when (!linked.IsCancellationRequested && idle.IsCancellationRequested)
                {
                    error = AiErrorKind.Timeout;
                    outcome = AiRequestOutcome.Failed;
                    throw AiHttp.Error(AiErrorKind.Timeout, route.Provider, exception);
                }
                catch (AiProviderException exception)
                {
                    error = exception.Kind;
                    outcome = AiRequestOutcome.Failed;
                    throw;
                }

                idle.CancelAfter(_options.StreamIdleTimeout);
                if (current.Kind == AiStreamEventKind.Completed)
                {
                    usage = current.Usage ?? AiUsage.None;
                    outcome = AiRequestOutcome.Completed;
                }

                yield return current;
                if (current.Kind == AiStreamEventKind.Completed) yield break;
            }

            error = AiErrorKind.StreamInterrupted;
            outcome = AiRequestOutcome.Failed;
            throw AiHttp.Error(AiErrorKind.StreamInterrupted, route.Provider);
        }
        finally
        {
            gate.Release();
            Record(route, startedAt, started, outcome, usage, error);
        }
    }

    public async Task<IReadOnlyList<AiModelInfo>> RefreshModelsAsync(AiProviderId provider, CancellationToken cancellationToken)
    {
        var adapter = Adapter(provider);
        var key = Credentials.GetKey(provider) ?? throw AiHttp.Error(AiErrorKind.NotConfigured, provider);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        limit.CancelAfter(_options.ConnectionTestTimeout);
        try
        {
            var models = await adapter.ListModelsAsync(key, limit.Token).ConfigureAwait(false);
            Models.SetListed(provider, models, _time.GetUtcNow());
            return Models.ModelsFor(provider);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            throw AiHttp.Error(AiErrorKind.Timeout, provider, exception);
        }
    }

    public async Task<AiConnectionTestResult> TestConnectionAsync(AiProviderId provider, string model, CancellationToken cancellationToken)
    {
        var name = AiProviderCatalog.Get(provider).DisplayName;
        if (!AiModelCatalog.IsValidModelId(model))
        {
            return new(false, "Enter a valid model identifier.", AiErrorKind.InvalidRequest);
        }

        var key = Credentials.GetKey(provider);
        if (key is null) return new(false, AiErrorMessages.MissingKey(provider), AiErrorKind.NotConfigured);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        limit.CancelAfter(_options.ConnectionTestTimeout);
        try
        {
            await Adapter(provider).VerifyModelAsync(AiModelCatalog.NormalizeModelId(provider, model), key, limit.Token).ConfigureAwait(false);
            return new(true, $"Connected to {name}. The key can use {model}.");
        }
        catch (AiProviderException exception)
        {
            return new(false, exception.Message, exception.Kind);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(false, "The connection test timed out.", AiErrorKind.Timeout);
        }
    }

    public void Dispose()
    {
        if (_shutdown.IsCancellationRequested) return;
        // In-flight requests end as cancelled; nothing waits for a provider at exit.
        _shutdown.Cancel();
        _ownedHttpClient?.Dispose();
    }

    private (IAiProviderAdapter Adapter, string Key) Prepare(AiRoute route, AiRequest request)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_shutdown.IsCancellationRequested, this);
        var adapter = Adapter(route.Provider);
        if (!AiModelCatalog.IsValidModelId(route.Model)) throw AiHttp.Error(AiErrorKind.ModelUnavailable, route.Provider);
        if (request.Prompt is null && request.Messages.Count == 0) throw new ArgumentException("A request needs a prompt or messages.", nameof(request));
        // An image is only ever sent to a model known to accept images.
        if (request.HasImages && !Models.CapabilitiesOf(route.Provider, route.Model).SupportsImages)
        {
            throw AiHttp.Error(AiErrorKind.UnsupportedInput, route.Provider);
        }

        var key = Credentials.GetKey(route.Provider) ?? throw AiHttp.Error(AiErrorKind.NotConfigured, route.Provider);
        return (adapter, key);
    }

    private IAiProviderAdapter Adapter(AiProviderId provider) =>
        _adapters.TryGetValue(provider, out var adapter)
            ? adapter
            : throw AiHttp.Error(AiErrorKind.NotConfigured, provider);

    private TimeSpan? RetryDelay(AiProviderException exception)
    {
        if (!exception.IsRejectedBeforeProcessing) return null;
        if (exception.Kind is AiErrorKind.Network) return TimeSpan.FromMilliseconds(500);
        if (exception.Kind is AiErrorKind.RateLimited or AiErrorKind.ProviderUnavailable
            && exception.RetryAfter is { } wait
            && wait <= _options.MaxAutomaticRetryDelay)
        {
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private void Record(AiRoute route, DateTimeOffset startedAt, long started, AiRequestOutcome outcome, AiUsage usage, AiErrorKind? error) =>
        Usage.Add(new AiUsageRecord(startedAt, route.Purpose, route.Provider, route.Model, _time.GetElapsedTime(started), outcome, usage, error));
}
