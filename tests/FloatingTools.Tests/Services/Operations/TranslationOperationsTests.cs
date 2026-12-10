using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.Tests.Services.Operations;

/// <summary>Records every request; answers with <see cref="Answer"/> or waits on <see cref="Gate"/>.</summary>
internal sealed class RequestRecordingTranslationService : ITranslationService
{
    private readonly object _gate = new();

    public List<TranslationRequest> Requests { get; } = [];

    public Func<TranslationRequest, TranslationResult> Answer { get; set; } =
        request => new TranslationResult($"[{request.TargetLanguage}] {request.Text}", request.SourceLanguage, targetLanguage: request.TargetLanguage);

    public TaskCompletionSource? Gate { get; set; }

    public Exception? Failure { get; set; }

    public int CallCount { get { lock (_gate) return Requests.Count; } }

    public List<CancellationToken> Tokens { get; } = [];

    /// <summary>Answers even when the request was cancelled meanwhile (a provider that had already worked).</summary>
    public bool IgnoreCancellation { get; set; }

    public Func<Task>? BeforeAnswering { get; set; }

    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Requests.Add(request);
            Tokens.Add(cancellationToken);
        }

        if (Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
        if (BeforeAnswering is { } before) await before();
        if (!IgnoreCancellation) cancellationToken.ThrowIfCancellationRequested();
        if (Failure is { } failure) throw failure;
        return Answer(request);
    }

    public Task<TranslationResult> TranslateAsync(string text, string? sourceLanguage, string targetLanguage, CancellationToken cancellationToken) =>
        TranslateAsync(new TranslationRequest(text, sourceLanguage, targetLanguage), cancellationToken);

    public Task<string?> TranslateAlternativeAsync(string sourceText, string sourceLanguage, string targetLanguage,
        string primaryTranslation, IReadOnlyList<string> existingAlternatives, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}

public sealed class TranslationOperationsTests
{
    private static (TranslationOperations Operations, RequestRecordingTranslationService Service, LanguagePreferencesService Languages)
        Create(LanguageSettings? languages = null)
    {
        var service = new RequestRecordingTranslationService();
        var preferences = new LanguagePreferencesService(new AppSettings { Languages = languages });
        return (new TranslationOperations(service, preferences), service, preferences);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n ")]
    public void Validate_RefusesEmptyText(string? text)
    {
        Assert.Equal(TranslationOperations.EmptyTextMessage, TranslationOperations.Validate(text, TranslationInputOrigin.Typed));
        Assert.Equal(TranslationOperations.EmptyTextMessage, TranslationOperations.Validate(text, TranslationInputOrigin.Captured));
    }

    [Fact]
    public void Validate_TypedAndCapturedTextShareTheLimit_WithTheirOwnMessages()
    {
        var fortyWords = string.Join(' ', Enumerable.Repeat("word", 40));
        var typedTooMany = string.Join(' ', Enumerable.Repeat("w", TranslationInputLimits.MaximumWordCount + 1));
        var tooManyWords = string.Join(' ', Enumerable.Repeat("w", TranslationOperations.CapturedTextMaximumWordCount + 1));
        var tooLong = new string('a', TranslationOperations.CapturedTextMaximumLength + 1);

        Assert.Null(TranslationOperations.Validate(fortyWords, TranslationInputOrigin.Typed));
        Assert.Equal(TranslationInputLimits.MaximumWordCountMessage, TranslationOperations.Validate(typedTooMany, TranslationInputOrigin.Typed));
        Assert.Equal(TranslationInputLimits.MaximumWordCountMessage, TranslationOperations.Validate(tooLong, TranslationInputOrigin.Typed));
        Assert.Null(TranslationOperations.Validate(fortyWords, TranslationInputOrigin.Captured));
        Assert.Equal(TranslationOperations.CapturedTextTooLongMessage, TranslationOperations.Validate(tooManyWords, TranslationInputOrigin.Captured));
        Assert.Equal(TranslationOperations.CapturedTextTooLongMessage, TranslationOperations.Validate(tooLong, TranslationInputOrigin.Captured));
    }

    [Fact]
    public async Task InvalidInput_NeverReachesTheProvider()
    {
        var (operations, service, _) = Create();

        var empty = await operations.TranslateTextAsync(" ");
        var unsupported = await operations.TranslateTextAsync("hello", targetLanguage: "xx");

        Assert.Equal(OperationStatus.InvalidInput, empty.Status);
        Assert.Equal(OperationStatus.InvalidInput, unsupported.Status);
        Assert.Equal(0, service.CallCount);
    }

    [Fact]
    public async Task Text_IsRoutedWithTheUsersLanguages()
    {
        var (operations, service, _) = Create(new LanguageSettings { Primary = "ru", Secondary = "en" });

        var result = await operations.TranslateTextAsync("Hello there");

        Assert.True(result.Succeeded);
        var request = Assert.Single(service.Requests);
        Assert.Equal(("Hello there", "en", "ru"), (request.Text, request.SourceLanguage, request.TargetLanguage));
        Assert.Null(request.Context);
        Assert.Equal("ru", result.Value!.TargetLanguage);
        Assert.Equal("[ru] Hello there", result.Value.Result.MainTranslation);
    }

    [Fact]
    public async Task AnExplicitTargetOverridesTheSettingForOneRequest()
    {
        var (operations, service, languages) = Create();

        await operations.TranslateTextAsync("שלום", targetLanguage: "FR");

        Assert.Equal("fr", Assert.Single(service.Requests).TargetLanguage);
        Assert.Null(languages.Current.TranslationTarget); // the setting itself is untouched
    }

    [Fact]
    public async Task LanguageChanges_ApplyToTheNextRequest()
    {
        var (operations, service, languages) = Create();
        await operations.TranslateTextAsync("Hello");

        Assert.True(languages.TryUpdate(current => current with { Primary = "de", Secondary = "en" }));
        await operations.TranslateTextAsync("Hello");

        Assert.Equal(["he", "de"], service.Requests.Select(request => request.TargetLanguage));
    }

    [Fact]
    public async Task Word_IsSentWithItsContext()
    {
        var (operations, service, _) = Create();

        var result = await operations.TranslateWordAsync("apply", "I will apply for the job.");

        Assert.True(result.Succeeded);
        var request = Assert.Single(service.Requests);
        Assert.Equal(("apply", "en", "he", "I will apply for the job."),
            (request.Text, request.SourceLanguage, request.TargetLanguage, request.Context));
    }

    [Fact]
    public async Task Word_WithoutContext_IsRefused()
    {
        var (operations, service, _) = Create();

        Assert.Equal(OperationStatus.InvalidInput, (await operations.TranslateWordAsync("apply", " ")).Status);
        Assert.Equal(0, service.CallCount);
    }

    public static TheoryData<Exception, OperationStatus, string?> Failures => new()
    {
        { new TranslationProviderNotConfiguredException(), OperationStatus.NotConfigured, "not_configured" },
        { new TranslationServiceException(TranslationFailureKind.QuotaExceeded, "Rate limited."), OperationStatus.Failed, "QuotaExceeded" },
        { new TranslationServiceException(TranslationFailureKind.Timeout, "Timed out."), OperationStatus.Failed, "Timeout" },
        { new InvalidOperationException("secret detail"), OperationStatus.Failed, null }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Failures_BecomeStructuredResults(Exception failure, OperationStatus status, string? code)
    {
        var (operations, service, _) = Create();
        service.Failure = failure;

        var result = await operations.TranslateTextAsync("Hello");

        Assert.Equal(status, result.Status);
        Assert.Equal(code, result.FailureCode);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.DoesNotContain("secret detail", result.Message); // unexpected exceptions are not shown raw
    }

    [Fact]
    public async Task Cancellation_IsAResultNotAnException()
    {
        var (operations, service, _) = Create();
        service.Gate = new TaskCompletionSource();
        using var cancellation = new CancellationTokenSource();

        var pending = operations.TranslateTextAsync("Hello", cancellationToken: cancellation.Token);
        cancellation.Cancel();
        var result = await pending;

        Assert.Equal(OperationStatus.Cancelled, result.Status);
    }
}

public sealed class InFlightRequestsTests
{
    [Fact]
    public async Task IdenticalRequests_ShareOneCall()
    {
        var requests = new InFlightRequests<string, int>();
        var gate = new TaskCompletionSource<int>();
        var starts = 0;

        Task<int> Start(CancellationToken token) { Interlocked.Increment(ref starts); return gate.Task; }

        var first = requests.RunAsync("k", Start, CancellationToken.None);
        var second = requests.RunAsync("k", Start, CancellationToken.None);
        await Task.Yield();
        gate.SetResult(7);

        var results = await Task.WhenAll(first, second);
        Assert.Equal([7, 7], results);
        Assert.Equal(1, starts);
        Assert.Equal(0, requests.Count);
    }

    [Fact]
    public async Task OneWaiterCancelling_DoesNotCancelTheOthers()
    {
        var requests = new InFlightRequests<string, int>();
        var gate = new TaskCompletionSource<int>();
        CancellationToken shared = default;
        using var cancellation = new CancellationTokenSource();

        Task<int> Start(CancellationToken token) { shared = token; return gate.Task.WaitAsync(token); }

        var leaving = requests.RunAsync("k", Start, cancellation.Token);
        var staying = requests.RunAsync("k", Start, CancellationToken.None);
        await WaitUntil(() => shared != default);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        Assert.False(shared.IsCancellationRequested);
        gate.SetResult(3);
        Assert.Equal(3, await staying);
    }

    [Fact]
    public async Task TheLastWaiterCancelling_CancelsTheRequest_AndTheNextOneStartsAfresh()
    {
        var requests = new InFlightRequests<string, int>();
        CancellationToken shared = default;
        var starts = 0;
        using var cancellation = new CancellationTokenSource();

        Task<int> Start(CancellationToken token)
        {
            Interlocked.Increment(ref starts);
            shared = token;
            return Task.Delay(Timeout.Infinite, token).ContinueWith(_ => 1, TaskScheduler.Default);
        }

        var only = requests.RunAsync("k", Start, cancellation.Token);
        await WaitUntil(() => shared != default);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => only);
        Assert.True(shared.IsCancellationRequested);
        Assert.Equal(0, requests.Count);

        var next = requests.RunAsync("k", _ => Task.FromResult(2), CancellationToken.None);
        Assert.Equal(2, await next);
    }

    [Fact]
    public async Task AFailedRequestIsNotKept()
    {
        var requests = new InFlightRequests<string, int>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => requests.RunAsync("k", _ => Task.FromException<int>(new InvalidOperationException()), CancellationToken.None));

        Assert.Equal(0, requests.Count);
        Assert.Equal(5, await requests.RunAsync("k", _ => Task.FromResult(5), CancellationToken.None));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting.");
            await Task.Delay(5);
        }
    }
}

public sealed class BoundedLruCacheTests
{
    [Fact]
    public void KeepsAtMostItsCapacity_DroppingTheLeastRecentlyUsed()
    {
        var cache = new BoundedLruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("b", 2);
        Assert.True(cache.TryGetValue("a", out _)); // a is now the most recent

        cache.Set("c", 3);

        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGetValue("a", out var a));
        Assert.Equal(1, a);
        Assert.False(cache.TryGetValue("b", out _));
        Assert.True(cache.TryGetValue("c", out _));
    }

    [Fact]
    public void Set_ReplacesAnExistingValueWithoutGrowing()
    {
        var cache = new BoundedLruCache<string, int>(2);
        cache.Set("a", 1);
        cache.Set("a", 9);

        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetValue("a", out var value));
        Assert.Equal(9, value);

        cache.Clear();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void ConcurrentUse_StaysWithinCapacity()
    {
        var cache = new BoundedLruCache<int, int>(32);

        Parallel.For(0, 10_000, index =>
        {
            cache.Set(index % 100, index);
            cache.TryGetValue((index * 7) % 100, out _);
        });

        Assert.InRange(cache.Count, 1, 32);
    }

    [Fact]
    public void ZeroCapacity_IsRefused()
        => Assert.ThrowsAny<ArgumentException>(() => new BoundedLruCache<int, int>(0));
}

public sealed class WordHoverTranslationServiceTests
{
    private const string Text = "I am going to apply for a new job next week.";

    private static (WordHoverTranslationService Hover, RequestRecordingTranslationService Service) Create()
    {
        var service = new RequestRecordingTranslationService();
        var languages = new LanguagePreferencesService(new AppSettings());
        return (new WordHoverTranslationService(new TranslationOperations(service, languages)), service);
    }

    [Fact]
    public async Task AWordIsAskedForOnce_ThenServedFromTheCache()
    {
        var (hover, service) = Create();
        var start = Text.IndexOf("apply", StringComparison.Ordinal);

        Assert.Null(hover.TryGetCached("apply", Text, start));
        var first = await hover.TranslateAsync("apply", Text, start, CancellationToken.None);
        var second = await hover.TranslateAsync("Apply", Text, start, CancellationToken.None);

        Assert.True(first.HasMeaning);
        Assert.Equal(first, second);
        Assert.Equal(1, service.CallCount);
        Assert.Equal(1, hover.ProviderRequestCount);
        Assert.NotNull(hover.TryGetCached("apply", Text, start));
    }

    [Fact]
    public async Task ConcurrentRequestsForOneWord_JoinOneProviderCall()
    {
        var (hover, service) = Create();
        service.Gate = new TaskCompletionSource();
        var start = Text.IndexOf("job", StringComparison.Ordinal);

        var requests = Enumerable.Range(0, 5)
            .Select(_ => hover.TranslateAsync("job", Text, start, CancellationToken.None))
            .ToArray();
        await Task.Delay(50);
        service.Gate.SetResult();
        var results = await Task.WhenAll(requests);

        Assert.Equal(1, service.CallCount);
        Assert.All(results, result => Assert.True(result.HasMeaning));
    }

    [Fact]
    public async Task LeavingTheWord_CancelsTheProviderCall()
    {
        var (hover, service) = Create();
        service.Gate = new TaskCompletionSource();
        using var leave = new CancellationTokenSource();

        var pending = hover.TranslateAsync("week", Text, Text.IndexOf("week", StringComparison.Ordinal), leave.Token);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (service.CallCount == 0 && DateTime.UtcNow < deadline) await Task.Delay(5);
        leave.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.True(Assert.Single(service.Tokens).IsCancellationRequested);
        Assert.Equal(0, hover.CachedCount);
    }

    [Fact]
    public async Task Failures_AreShownButNotCached()
    {
        var (hover, service) = Create();
        service.Failure = new TranslationServiceException(TranslationFailureKind.NetworkUnavailable, "You are offline.");

        var failed = await hover.TranslateAsync("apply", Text, 14, CancellationToken.None);
        service.Failure = null;
        var retried = await hover.TranslateAsync("apply", Text, 14, CancellationToken.None);

        Assert.False(failed.HasMeaning);
        Assert.Equal("You are offline.", failed.Message);
        Assert.True(retried.HasMeaning);
        Assert.Equal(2, service.CallCount);
    }

    [Fact]
    public async Task AnEmptyAnswer_SaysNoMeaningFound()
    {
        var (hover, service) = Create();
        service.Answer = _ => new TranslationResult(string.Empty, correctionStatus: TranslationCorrectionStatus.Ambiguous);

        var result = await hover.TranslateAsync("apply", Text, 14, CancellationToken.None);

        Assert.False(result.HasMeaning);
        Assert.Equal("No meaning found.", result.Message);
    }

    [Fact]
    public void Context_IsTheSentenceAroundTheWord_NotTheWholeText()
    {
        var filler = string.Concat(Enumerable.Repeat("Some earlier sentence here. ", 20));
        var text = filler + "The court will apply the rule today. " + filler;
        var start = text.IndexOf("apply", StringComparison.Ordinal);

        var context = WordHoverTranslationService.ContextAround(text, start, "apply".Length);

        Assert.Equal("The court will apply the rule today.", context);
        Assert.Equal(Text, WordHoverTranslationService.ContextAround(Text, 14, 5)); // short text: all of it
    }
}
