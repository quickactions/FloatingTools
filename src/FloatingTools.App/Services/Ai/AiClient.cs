using System.Diagnostics;
using System.Net.Http;
using System.Runtime.CompilerServices;
using FloatingTools.App.Services.Ai.Providers;
using FloatingTools.App.Services.Ai.Spending;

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

    /// <summary>The shared spending ledger every billable request reserves in before it is sent.</summary>
    IAiSpendingGuard Spending { get; }

    /// <summary>
    /// Stops every running request (the emergency stop). Stopping is not undoing: a provider may
    /// already have processed, and billed, part of a stopped request.
    /// </summary>
    void StopAll();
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
/// <para>
/// Spending rule: before each attempt is sent, its worst case (estimated input plus its whole
/// output limit) is reserved in the shared ledger; a refusal sends nothing. Afterwards the entry is
/// settled from the provider's own token counts, released when the provider refused it before
/// doing any work, or kept in full as "unknown" (cancelled, timed out, interrupted, no usage).
/// </para>
/// </summary>
public sealed class AiClient : IAiClient, IDisposable
{
    /// <summary>The output limit of a request that does not set one (Quick Chat): never unbounded.</summary>
    public const int DefaultMaxOutputTokens = 12_000;

    private readonly IAiRouteSource _routes;
    private readonly Dictionary<AiProviderId, IAiProviderAdapter> _adapters;
    private readonly Dictionary<AiProviderId, SemaphoreSlim> _gates;
    private readonly AiClientOptions _options;
    private readonly TimeProvider _time;
    private readonly HttpClient? _ownedHttpClient;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly AiProviderPrivacy _privacy;
    private readonly Lock _stopGate = new();
    private CancellationTokenSource _stop = new();

    public AiClient(
        IAiRouteSource routes,
        IAiCredentialVault credentials,
        AiModelCatalog models,
        IEnumerable<IAiProviderAdapter> adapters,
        IAiSpendingGuard spending,
        AiProviderPrivacy privacy,
        AiUsageLog? usage = null,
        AiClientOptions? options = null,
        TimeProvider? timeProvider = null)
        : this(routes, credentials, models, adapters, spending, privacy, usage, options, timeProvider, ownedHttpClient: null)
    {
    }

    private AiClient(
        IAiRouteSource routes,
        IAiCredentialVault credentials,
        AiModelCatalog models,
        IEnumerable<IAiProviderAdapter> adapters,
        IAiSpendingGuard spending,
        AiProviderPrivacy privacy,
        AiUsageLog? usage,
        AiClientOptions? options,
        TimeProvider? timeProvider,
        HttpClient? ownedHttpClient)
    {
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        Credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        Models = models ?? throw new ArgumentNullException(nameof(models));
        Spending = spending ?? throw new ArgumentNullException(nameof(spending));
        _privacy = privacy ?? throw new ArgumentNullException(nameof(privacy));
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
    public static AiClient Create(
        IAiRouteSource routes,
        IAiCredentialVault credentials,
        AiModelCatalog models,
        IAiSpendingGuard spending,
        AiProviderPrivacy privacy,
        AiUsageLog? usage = null)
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
            spending,
            privacy,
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
        if (!_adapters.ContainsKey(route.Provider)) return AiHttp.Error(AiErrorKind.NotConfigured, route.Provider);
        if (!Credentials.GetStatus(route.Provider).IsAvailable) return AiHttp.Error(AiErrorKind.NotConfigured, route.Provider);
        if (_privacy.Check(route.Provider) is { } blocked) return blocked;
        return null;
    }

    public IAiSpendingGuard Spending { get; }

    public void StopAll()
    {
        CancellationTokenSource stopped;
        lock (_stopGate)
        {
            stopped = _stop;
            _stop = new CancellationTokenSource();
        }

        // Not disposed: a request may still be linking to its token.
        stopped.Cancel();
    }

    public async Task<AiResult> CompleteAsync(AiRoute route, AiRequest request, CancellationToken cancellationToken)
    {
        var (adapter, key) = Prepare(route, request);
        request = Bounded(route.Provider, request);
        var gate = _gates[route.Provider];
        var started = _time.GetTimestamp();
        var startedAt = _time.GetUtcNow();
        var stop = StopToken();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token, stop);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                // Every attempt reserves on its own: a retry is a second request and is counted as one.
                var reservation = Reserve(route, request);
                using var limit = new CancellationTokenSource(_options.RequestTimeout, _time);
                using var requestToken = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, limit.Token);
                try
                {
                    var result = await adapter.CompleteAsync(route.Model, request, key, requestToken.Token).ConfigureAwait(false);
                    Settle(reservation, result.Usage);
                    Record(route, startedAt, started, AiRequestOutcome.Completed, result.Usage, null);
                    return result;
                }
                catch (OperationCanceledException exception) when (!linked.IsCancellationRequested && limit.IsCancellationRequested)
                {
                    Spending.MarkUnknown(reservation);
                    Record(route, startedAt, started, AiRequestOutcome.Failed, AiUsage.None, AiErrorKind.Timeout);
                    throw AiHttp.Error(AiErrorKind.Timeout, route.Provider, exception);
                }
                catch (OperationCanceledException exception) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
                {
                    Spending.MarkUnknown(reservation);
                    Record(route, startedAt, started, AiRequestOutcome.Cancelled, AiUsage.None, AiErrorKind.AiDisabled);
                    throw Stopped(route.Provider, exception);
                }
                catch (AiProviderException exception) when (attempt == 0 && RetryDelay(exception) is { } delay)
                {
                    Spending.Release(reservation);
                    Debug.WriteLine($"FloatingTools AI retry: provider={route.Provider}; kind={exception.Kind}");
                    await Task.Delay(delay, _time, linked.Token).ConfigureAwait(false);
                }
                catch (AiProviderException exception)
                {
                    Finish(reservation, exception, anyOutput: false);
                    Record(route, startedAt, started, AiRequestOutcome.Failed, AiUsage.None, exception.Kind);
                    throw;
                }
                catch (OperationCanceledException)
                {
                    Spending.MarkUnknown(reservation);
                    Record(route, startedAt, started, AiRequestOutcome.Cancelled, AiUsage.None, null);
                    throw;
                }
                catch
                {
                    Spending.MarkUnknown(reservation);
                    throw;
                }
            }
        }
        catch (OperationCanceledException exception) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            // Stopped while waiting for a turn or for a retry: nothing more was sent.
            throw Stopped(route.Provider, exception);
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
        request = Bounded(route.Provider, request);
        var gate = _gates[route.Provider];
        var started = _time.GetTimestamp();
        var startedAt = _time.GetUtcNow();
        var stop = StopToken();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token, stop);
        using var idle = new CancellationTokenSource(Timeout.InfiniteTimeSpan, _time);
        using var requestToken = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, idle.Token);
        try
        {
            await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            throw Stopped(route.Provider, exception);
        }

        string reservation;
        try
        {
            reservation = Reserve(route, request);
        }
        catch
        {
            gate.Release();
            throw;
        }

        var outcome = AiRequestOutcome.Cancelled;
        AiUsage usage = AiUsage.None;
        AiErrorKind? error = null;
        AiProviderException? failure = null;
        var anyOutput = false;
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
                catch (OperationCanceledException exception) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
                {
                    error = AiErrorKind.AiDisabled;
                    throw Stopped(route.Provider, exception);
                }
                catch (AiProviderException exception)
                {
                    error = exception.Kind;
                    failure = exception;
                    outcome = AiRequestOutcome.Failed;
                    throw;
                }

                idle.CancelAfter(_options.StreamIdleTimeout);
                if (current.Kind == AiStreamEventKind.Completed)
                {
                    usage = current.Usage ?? AiUsage.None;
                    outcome = AiRequestOutcome.Completed;
                }
                else
                {
                    anyOutput = true;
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
            if (outcome == AiRequestOutcome.Completed) Settle(reservation, usage);
            else if (failure is not null) Finish(reservation, failure, anyOutput);
            else Spending.MarkUnknown(reservation);
            Record(route, startedAt, started, outcome, usage, error);
        }
    }

    public async Task<IReadOnlyList<AiModelInfo>> RefreshModelsAsync(AiProviderId provider, CancellationToken cancellationToken)
    {
        var adapter = Adapter(provider);
        if (MetadataBlocked(provider) is { } blocked) throw blocked;
        var key = Credentials.GetKey(provider) ?? throw AiHttp.Error(AiErrorKind.NotConfigured, provider);
        // The emergency stop also ends a model list already running (what was sent is not recalled).
        var stop = StopToken();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token, stop);
        limit.CancelAfter(_options.ConnectionTestTimeout);
        try
        {
            var models = await adapter.ListModelsAsync(key, limit.Token).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            Models.SetListed(provider, models, _time.GetUtcNow());
            return Models.ModelsFor(provider);
        }
        catch (OperationCanceledException exception) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new AiProviderException(AiErrorKind.AiDisabled, provider, StoppedWhileRunning, exception);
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

        if (MetadataBlocked(provider) is { } blocked) return new(false, blocked.Message, blocked.Kind);
        var key = Credentials.GetKey(provider);
        if (key is null) return new(false, AiErrorMessages.MissingKey(provider), AiErrorKind.NotConfigured);
        // The emergency stop also ends a connection test already running (what was sent is not recalled).
        var stop = StopToken();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token, stop);
        limit.CancelAfter(_options.ConnectionTestTimeout);
        try
        {
            await Adapter(provider).VerifyModelAsync(AiModelCatalog.NormalizeModelId(provider, model), key, limit.Token).ConfigureAwait(false);
            if (stop.IsCancellationRequested) return new(false, StoppedWhileRunning, AiErrorKind.AiDisabled);
            return new(true, $"Connected to {name}. The key can use {model}.");
        }
        catch (AiProviderException exception)
        {
            return new(false, exception.Message, exception.Kind);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new(false, StoppedWhileRunning, AiErrorKind.AiDisabled);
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

    /// <summary>
    /// Model lists and connection tests are free, but still contact the provider with the key: the
    /// privacy rule and the emergency stop apply to them too, before the key is read. While the
    /// shared files are busy nothing is sent either.
    /// </summary>
    private AiProviderException? MetadataBlocked(AiProviderId provider)
    {
        if (_privacy.Check(provider) is { } blocked) return blocked;
        return Spending.ReadStopState() is { Stopped: false }
            ? null
            : new AiProviderException(AiErrorKind.AiDisabled, provider,
                "External AI is stopped (the emergency stop, or the spending record needs recovery), so FloatingTools doesn't contact AI providers, not even to list models. See the AI spending settings.");
    }

    internal const string StoppedWhileRunning =
        "External AI was stopped while this ran, so it was cancelled. Anything already sent to the provider stays there; stopping does not recall it.";


    private (IAiProviderAdapter Adapter, string Key) Prepare(AiRoute route, AiRequest request)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_shutdown.IsCancellationRequested, this);
        var adapter = Adapter(route.Provider);
        // The privacy rule comes before the key is even read, and never moves the request elsewhere.
        if (_privacy.Check(route.Provider) is { } blocked) throw blocked;
        if (!AiModelCatalog.IsValidModelId(route.Model)) throw AiHttp.Error(AiErrorKind.ModelUnavailable, route.Provider);
        if (request.Prompt is null && request.Messages.Count == 0) throw new ArgumentException("A request needs a prompt or messages.", nameof(request));
        // An image is only ever sent to a model known to accept images.
        if (request.HasImages && !Models.CapabilitiesOf(route.Provider, route.Model).SupportsImages)
        {
            throw AiHttp.Error(AiErrorKind.UnsupportedInput, route.Provider);
        }

        // An image of unknown or unbounded size is not sent: its cost could not be reserved in advance.
        if (request.EffectiveMessages.Any(message => message.Parts.Any(part => part is AiImagePart { HasBoundedSize: false })))
        {
            throw new AiProviderException(AiErrorKind.UnsupportedInput, route.Provider,
                "An image's size could not be confirmed, so its cost can't be limited in advance. Nothing was sent.");
        }

        var key = Credentials.GetKey(route.Provider) ?? throw AiHttp.Error(AiErrorKind.NotConfigured, route.Provider);
        return (adapter, key);
    }

    /// <summary>The ledger's provider name.</summary>
    public static string SpendingProvider(AiProviderId provider) => provider switch
    {
        AiProviderId.OpenAI => AiSpendingProviders.OpenAI,
        AiProviderId.Anthropic => AiSpendingProviders.Anthropic,
        AiProviderId.Gemini => AiSpendingProviders.Gemini,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    /// <summary>The ledger's tool name for a purpose.</summary>
    public static string SpendingTool(AiPurpose purpose) => purpose switch
    {
        AiPurpose.QuickChat => "quick_chat",
        AiPurpose.Translation => "translation",
        AiPurpose.Hover => "word_hover",
        AiPurpose.NotesEditing => "notes_editing",
        AiPurpose.NotesFormula => "notes_formula",
        AiPurpose.NotesOther => "notes_other",
        _ => "other"
    };

    /// <summary>
    /// The most output tokens a request can be billed for: its limit, plus the thinking allowance
    /// the Anthropic and Gemini adapters add on top of it.
    /// </summary>
    public static long OutputTokenBound(AiProviderId provider, AiRequest request)
    {
        if (provider == AiProviderId.Anthropic && request.MaxOutputTokens is null) return AnthropicMessagesAdapter.DefaultMaxTokens;
        var limit = request.MaxOutputTokens ?? DefaultMaxOutputTokens;
        return provider switch
        {
            AiProviderId.Anthropic => limit + AnthropicMessagesAdapter.ThinkingAllowance,
            AiProviderId.Gemini => limit + GeminiAdapter.ThinkingAllowance,
            _ => limit
        };
    }

    /// <summary>A deliberately high input estimate: every UTF-8 byte of the instructions, text parts and schema, each image and message.</summary>
    /// <summary>The input bound when the provider and model are not known: each image at <see cref="AiSpendingEstimate.TokensPerImage"/>.</summary>
    public static long EstimateInputTokens(AiRequest request) => EstimateInputTokens(request, "", "");

    /// <summary>
    /// The input bound for <paramref name="model"/>: text at a token per UTF-8 byte, each image by the
    /// provider's published formula for its (bounded) size, and each message's framing.
    /// </summary>
    public static long EstimateInputTokens(AiRequest request, string spendingProvider, string model)
    {
        var bytes = AiSpendingEstimate.Utf8Bytes(request.SystemInstructions);
        var imageTokens = 0L;
        var messages = 1;
        foreach (var message in request.EffectiveMessages)
        {
            messages++;
            foreach (var part in message.Parts)
            {
                if (part is AiTextPart text) bytes += AiSpendingEstimate.Utf8Bytes(text.Text);
                else if (part is AiImagePart image)
                    imageTokens += image.HasBoundedSize
                        ? AiSpendingEstimate.ImageTokens(spendingProvider, model, image.PixelWidth, image.PixelHeight)
                        : AiSpendingEstimate.TokensPerImage;
            }
        }

        if (request.StructuredOutput is { } structured) bytes += AiSpendingEstimate.Utf8Bytes(structured.Schema.ToJsonString());
        return AiSpendingEstimate.InputTokens(bytes, 0, messages) + imageTokens;
    }

    // A request without an output limit gets one: no request is unbounded. (Anthropic always
    // sends a max_tokens of its own, 16,000 when the request sets none, so it is left as it is.)
    private static AiRequest Bounded(AiProviderId provider, AiRequest request) =>
        request.MaxOutputTokens is null && provider != AiProviderId.Anthropic
            ? request with { MaxOutputTokens = DefaultMaxOutputTokens }
            : request;

    private string Reserve(AiRoute route, AiRequest request)
    {
        var decision = Spending.Reserve(new AiSpendingRequest(
            AiSpendingApps.FloatingTools,
            SpendingTool(route.Purpose),
            SpendingProvider(route.Provider),
            route.Model,
            EstimateInputTokens(request, SpendingProvider(route.Provider), route.Model),

            OutputTokenBound(route.Provider, request)));
        if (decision.Allowed && decision.ReservationId is { } id)
        {
            try
            {
                if (decision.Warning is { } warning) SpendingWarning?.Invoke(this, warning);
            }
            catch
            {
                // Nothing was sent, and the caller never gets this reservation: it ends here.
                Spending.Release(id);
                throw;
            }

            return id;
        }

        var kind = decision.Code == AiSpendingCodes.AiDisabled ? AiErrorKind.AiDisabled : AiErrorKind.SpendingLimit;
        throw new AiProviderException(kind, route.Provider, decision.Message) { SpendingCode = decision.Code };
    }

    /// <summary>A warning threshold was crossed (raised on the requesting thread; once per day or month).</summary>
    public event EventHandler<AiSpendingWarning>? SpendingWarning;

    private void Settle(string reservation, AiUsage usage)
    {
        if (usage.InputTokens is { } input && usage.OutputTokens is { } output)
        {
            Spending.Settle(reservation, input, usage.CachedInputTokens ?? 0, output, usage.CacheWriteTokens ?? 0);
        }
        else
        {
            // Completed without the provider's counts: the whole reservation stays counted, and the
            // request is unresolved (nothing more is sent until the owner acknowledges it).
            Spending.MarkUnpriced(reservation);
        }

    }

    // Nothing was billed only when the provider answered with an error status before producing
    // output, or refused the request before processing it; anything else may have been billed.
    private void Finish(string reservation, AiProviderException failure, bool anyOutput)
    {
        var refusedBeforeWork = !anyOutput
            && (failure.IsRejectedBeforeProcessing || failure.StatusCode is { } status && (int)status >= 400);
        if (refusedBeforeWork) Spending.Release(reservation);
        else Spending.MarkUnknown(reservation);
    }

    private CancellationToken StopToken()
    {
        lock (_stopGate) return _stop.Token;
    }

    private static AiProviderException Stopped(AiProviderId provider, Exception inner) =>
        new(AiErrorKind.AiDisabled, provider, "Stopped: external AI was turned off. The provider may already have processed part of the request.", inner);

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
