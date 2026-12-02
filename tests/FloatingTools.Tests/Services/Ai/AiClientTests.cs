using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// The shared client around the adapters: readiness, the bounded retry rule, time limits,
/// per-provider concurrency, cancellation and usage accounting. No request leaves the process.
/// </summary>
public sealed class AiClientTests
{
    private static readonly AiRequest Hello = new() { Prompt = "Hello" };

    [Fact]
    public async Task WithoutAKey_NothingIsSent_AndTheMessageNamesTheProvider()
    {
        using var ai = TestAi.NoNetwork(key: null);
        var route = ai.Client.Resolve(AiPurpose.Translation);

        var ready = ai.Client.CheckReady(route);
        var failure = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.CompleteAsync(route, Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.NotConfigured, ready!.Kind);
        Assert.Equal("OpenAI API key is missing. Add it in Settings.", failure.Message);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task AMissingKey_IsNeverAnsweredByAnotherProvider()
    {
        // OpenAI has a key, Anthropic is chosen for Quick Chat and has none.
        using var ai = TestAi.NoNetwork();
        ai.Settings.Ai.QuickChat.Provider = "Anthropic";

        var route = ai.Client.Resolve(AiPurpose.QuickChat);
        var failure = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.CompleteAsync(route, Hello, CancellationToken.None));

        Assert.Equal(AiProviderId.Anthropic, route.Provider);
        Assert.Equal(AiErrorKind.NotConfigured, failure.Kind);
        Assert.Equal(AiProviderId.Anthropic, failure.Provider);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task AnImage_IsNeverSentToAModelNotKnownToAcceptImages()
    {
        using var ai = TestAi.NoNetwork();
        var request = new AiRequest { Messages = [new AiMessage(AiRole.User, [new AiImagePart("image/png", "AAAA")])] };

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(new AiRoute(AiPurpose.QuickChat, AiProviderId.OpenAI, "my-custom-model"), request, CancellationToken.None));

        Assert.Equal(AiErrorKind.UnsupportedInput, failure.Kind);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task ARateLimitWithAShortRetryAfter_IsRetriedOnce()
    {
        var calls = 0;
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(++calls == 1
            ? RetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.Zero)
            : TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        var result = await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        Assert.Equal("Hi", result.Text);
        Assert.Equal(2, ai.Requests.Count);
        Assert.Equal(AiRequestOutcome.Completed, Assert.Single(ai.Usage.Recent()).Outcome);
    }

    [Fact]
    public async Task ARepeatedRateLimit_IsRetriedAtMostOnce()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(RetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.Zero)));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.RateLimited, failure.Kind);
        Assert.Equal(2, ai.Requests.Count);
    }

    [Fact]
    public async Task ALongRetryAfter_IsNotWaitedFor()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(RetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(30))));

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.RateLimited, failure.Kind);
        Assert.Single(ai.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task AFailureThatMayHaveBeenProcessed_IsNeverRetried(HttpStatusCode status)
    {
        // A 500 or a gateway timeout can follow work the provider already billed.
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(RetryAfter(status, TimeSpan.Zero)));

        await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Single(ai.Requests);
    }

    [Fact]
    public async Task AConnectionThatNeverOpened_IsRetriedOnce()
    {
        var calls = 0;
        using var ai = TestAi.OpenAi((_, _) => ++calls == 1
            ? throw new HttpRequestException(HttpRequestError.ConnectionError, "refused")
            : Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        var result = await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        Assert.Equal("Hi", result.Text);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AConnectionLostMidResponse_IsNotRetried()
    {
        var calls = 0;
        using var ai = TestAi.OpenAi((_, _) =>
        {
            calls++;
            throw new HttpRequestException(HttpRequestError.ResponseEnded, "ended");
        });

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.Network, failure.Kind);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AStreamIsNeverRetried()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(RetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.Zero)));

        var failure = await Assert.ThrowsAsync<AiProviderException>(async () =>
        {
            await foreach (var _ in ai.Client.StreamAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None))
            {
            }
        });

        Assert.Equal(AiErrorKind.RateLimited, failure.Kind);
        Assert.Single(ai.Requests);
    }

    [Fact]
    public async Task ARequestOverItsTimeLimit_IsATimeout()
    {
        using var ai = TestAi.OpenAi(
            async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            },
            options: new AiClientOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.Timeout, failure.Kind);
        Assert.Equal(AiErrorKind.Timeout, Assert.Single(ai.Usage.Recent()).Error);
    }

    [Fact]
    public async Task AStreamThatGoesQuiet_IsATimeout()
    {
        using var ai = TestAi.OpenAi(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) }),
            options: new AiClientOptions { StreamIdleTimeout = TimeSpan.FromMilliseconds(150) });

        var failure = await Assert.ThrowsAsync<AiProviderException>(async () =>
        {
            await foreach (var _ in ai.Client.StreamAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None))
            {
            }
        });

        Assert.Equal(AiErrorKind.Timeout, failure.Kind);
    }

    [Fact]
    public async Task TheCallersCancellation_StaysACancellation_AndIsRecordedAsSuch()
    {
        var sent = new TaskCompletionSource();
        using var ai = TestAi.OpenAi(async (_, token) =>
        {
            sent.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        using var cancellation = new CancellationTokenSource();

        var pending = ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, cancellation.Token);
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(AiRequestOutcome.Cancelled, Assert.Single(ai.Usage.Recent()).Outcome);
    }

    [Fact]
    public async Task RequestsToOneProvider_AreLimited_AndTheRestWait()
    {
        var active = 0;
        var peak = 0;
        var release = new TaskCompletionSource();
        using var ai = TestAi.OpenAi(
            async (_, token) =>
            {
                var now = Interlocked.Increment(ref active);
                InterlockedMax(ref peak, now);
                await release.Task.WaitAsync(token);
                Interlocked.Decrement(ref active);
                return TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("ok"));
            },
            options: new AiClientOptions { MaxConcurrentRequestsPerProvider = 2 });

        var requests = Enumerable.Range(0, 6)
            .Select(index => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), new AiRequest { Prompt = $"#{index}" }, CancellationToken.None))
            .ToArray();
        await WaitUntil(() => Volatile.Read(ref active) == 2);
        await Task.Delay(50);
        Assert.Equal(2, Volatile.Read(ref active));
        release.SetResult();
        await Task.WhenAll(requests);

        Assert.Equal(2, peak);
        Assert.Equal(6, ai.Requests.Count);
    }

    [Fact]
    public async Task Disposing_CancelsWhatIsInFlight_AndRefusesNewRequests()
    {
        var sent = new TaskCompletionSource();
        var ai = TestAi.OpenAi(async (_, token) =>
        {
            sent.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        var pending = ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));

        ai.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));
    }

    [Fact]
    public async Task Usage_RecordsTokenCountsPerProviderAndModel_NeverTheText()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            TestAi.OpenAiText("secret answer", new { input_tokens = 100, output_tokens = 40, input_tokens_details = new { cached_tokens = 60 } }))));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), new AiRequest { Prompt = "secret question" }, CancellationToken.None);
        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), new AiRequest { Prompt = "another" }, CancellationToken.None);

        var record = ai.Usage.Recent()[0];
        Assert.Equal((AiPurpose.QuickChat, AiProviderId.OpenAI, TestAi.Model), (record.Purpose, record.Provider, record.Model));
        Assert.DoesNotContain("secret", record.ToString(), StringComparison.Ordinal);
        var total = Assert.Single(ai.Usage.Totals());
        Assert.Equal((2, 200L, 80L, 120L), (total.Requests, total.InputTokens, total.OutputTokens, total.CachedInputTokens));
    }

    [Fact]
    public async Task Usage_IsBounded()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("ok"))));

        for (var index = 0; index < AiUsageLog.Capacity + 15; index++)
        {
            await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Hover), Hello, CancellationToken.None);
        }

        Assert.Equal(AiUsageLog.Capacity, ai.Usage.Recent().Count);
        Assert.Equal(AiUsageLog.Capacity + 15, Assert.Single(ai.Usage.Totals()).Requests);
    }

    [Fact]
    public async Task ASettingsChange_AppliesToTheNextRequest()
    {
        using var ai = TestAi.For(AiProviderId.OpenAI, (_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("ok"))));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);
        ai.Settings.Ai.DefaultModel = "gpt-5.6-sol";
        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        Assert.Equal(["gpt-5.6-luna", "gpt-5.6-sol"], ai.Requests.Select(request => request.Json().GetProperty("model").GetString()));
    }

    private static HttpResponseMessage RetryAfter(HttpStatusCode status, TimeSpan wait)
    {
        var response = TestAi.Json(status, "{}");
        response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        return response;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException();
            await Task.Delay(5);
        }
    }

    /// <summary>A response body that never sends anything until cancelled.</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
