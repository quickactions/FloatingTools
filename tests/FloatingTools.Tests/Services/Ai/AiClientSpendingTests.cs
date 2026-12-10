using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// The spending guard and the privacy rule at FloatingTools' one provider chokepoint: what is
/// reserved, settled, released or kept as unknown for each outcome, that a refusal sends nothing,
/// the emergency stop, the output bound, and that a key never reaches a record. Synthetic keys only.
/// </summary>
public sealed class AiClientSpendingTests
{
    private const string CanaryKey = "sk-canary-0000-FLOATINGTOOLS-SPENDING-TEST";
    private static readonly AiRequest Hello = new() { Prompt = "Hello" };

    [Fact]
    public async Task ARefusedReservation_SendsNothing_AndNamesTheLimit()
    {
        using var ai = TestAi.NoNetwork(key: CanaryKey);
        ai.Spending.SavePolicy(TestAi.GenerousPolicy with { DailyLimitUsd = 0m });

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.SpendingLimit, failure.Kind);
        Assert.Contains("Nothing was sent", failure.Message, StringComparison.Ordinal);
        Assert.Empty(ai.Requests);
        Assert.Empty(ai.Spending.ReadStatus().Recent);
    }

    [Fact]
    public async Task TheEmergencyStop_SendsNothing()
    {
        using var ai = TestAi.NoNetwork(key: CanaryKey);
        ai.Spending.Stop();

        var failure = await Assert.ThrowsAsync<AiProviderException>(async () =>
        {
            await foreach (var _ in ai.Client.StreamAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None))
            {
            }
        });

        Assert.Equal(AiErrorKind.AiDisabled, failure.Kind);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task ACompletedRequest_IsSettledFromTheProvidersOwnCounts()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            TestAi.OpenAiText("Hi", new { input_tokens = 1_000, output_tokens = 200, input_tokens_details = new { cached_tokens = 400 } }))));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        var entry = Assert.Single(ai.Spending.ReadStatus().Recent);
        Assert.Equal(AiSpendingStates.Settled, entry.State);
        Assert.Equal(AiSpendingApps.FloatingTools, entry.App);
        Assert.Equal("translation", entry.Tool);
        Assert.Equal(TestAi.Model, entry.Model);
        Assert.Equal(1_000, entry.InputTokens);
        Assert.Equal(400, entry.CachedInputTokens);
        Assert.Equal(200, entry.OutputTokens);
        Assert.Equal(AiPriceTable.Quote(AiSpendingProviders.OpenAI, TestAi.Model, 1_000, entry.Started).Cost(1_000, 400, 200), entry.CostUsd);
        Assert.True(entry.Priced);
    }

    [Fact]
    public async Task ACompletedRequestWithoutUsage_StaysCountedInFull()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Hi\"}]}]}")));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        var entry = Assert.Single(ai.Spending.ReadStatus().Recent);
        Assert.Equal(AiSpendingStates.Unknown, entry.State);
        Assert.Equal(entry.ReservedUsd, ai.Spending.ReadStatus().TodayUsd);
    }

    [Fact]
    public async Task ARetry_IsReservedAgain_AndTheRefusedFirstAttemptCostsNothing()
    {
        var calls = 0;
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(++calls == 1
            ? RetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.Zero)
            : TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        var entries = ai.Spending.ReadStatus().Recent;
        Assert.Equal(2, entries.Count);
        Assert.Equal([AiSpendingStates.Released, AiSpendingStates.Settled], entries.OrderBy(entry => entry.Started).ThenBy(entry => entry.State == AiSpendingStates.Settled).Select(entry => entry.State));
    }

    [Fact]
    public async Task ARetryRefusedByTheBudget_IsNotSent()
    {
        var calls = 0;
        using var ai = TestAi.OpenAi((_, _) =>
        {
            calls++;
            return Task.FromResult(RetryAfter(HttpStatusCode.TooManyRequests, TimeSpan.Zero));
        });
        ai.Spending.SavePolicy(TestAi.GenerousPolicy with { MaxRequestsPerHour = 1 });

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.SpendingLimit, failure.Kind);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AnErrorStatus_IsReleased_ButALostConnectionOrTimeoutIsNot()
    {
        using var refused = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"invalid_prompt\"}}")));
        await Assert.ThrowsAsync<AiProviderException>(() => refused.Client.CompleteAsync(refused.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));
        Assert.Equal(AiSpendingStates.Released, Assert.Single(refused.Spending.ReadStatus().Recent).State);

        using var lost = TestAi.OpenAi((_, _) => throw new HttpRequestException(HttpRequestError.ResponseEnded, "ended"));
        await Assert.ThrowsAsync<AiProviderException>(() => lost.Client.CompleteAsync(lost.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));
        Assert.Equal(AiSpendingStates.Unknown, Assert.Single(lost.Spending.ReadStatus().Recent).State);

        using var slow = TestAi.OpenAi(
            async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            },
            options: new AiClientOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });
        await Assert.ThrowsAsync<AiProviderException>(() => slow.Client.CompleteAsync(slow.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));
        Assert.Equal(AiSpendingStates.Unknown, Assert.Single(slow.Spending.ReadStatus().Recent).State);
    }

    [Fact]
    public async Task TheCallersCancellation_IsNeverAssumedFree()
    {
        var sent = new TaskCompletionSource();
        using var ai = TestAi.OpenAi(async (_, token) =>
        {
            sent.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        using var cancel = new CancellationTokenSource();
        var pending = ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, cancel.Token);
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(AiSpendingStates.Unknown, Assert.Single(ai.Spending.ReadStatus().Recent).State);
    }

    [Fact]
    public async Task StopAll_StopsARunningStream_AndKeepsItCounted()
    {
        var sent = new TaskCompletionSource();
        using var ai = TestAi.OpenAi((_, _) =>
        {
            sent.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) });
        });

        var reading = Task.Run(async () =>
        {
            await foreach (var _ in ai.Client.StreamAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None))
            {
            }
        });
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ai.Client.StopAll();

        var failure = await Assert.ThrowsAsync<AiProviderException>(() => reading.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(AiErrorKind.AiDisabled, failure.Kind);
        Assert.Contains("may already have processed", failure.Message, StringComparison.Ordinal);
        Assert.Equal(AiSpendingStates.Unknown, Assert.Single(ai.Spending.ReadStatus().Recent).State);
    }

    [Fact]
    public async Task ARequestWithoutAnOutputLimit_IsSentWithOne_AndReservedForIt()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None);

        Assert.Equal(AiClient.DefaultMaxOutputTokens, ai.LastRequest.Json().GetProperty("max_output_tokens").GetInt32());
        Assert.Equal(AiClient.DefaultMaxOutputTokens, Assert.Single(ai.Spending.ReadStatus().Recent).MaxOutputTokens);
    }

    [Fact]
    public void TheReservation_CoversTheThinkingAllowanceTheAdaptersAdd()
    {
        var request = new AiRequest { Prompt = "x", MaxOutputTokens = 100 };

        Assert.Equal(100, AiClient.OutputTokenBound(AiProviderId.OpenAI, request));
        Assert.Equal(100 + FloatingTools.App.Services.Ai.Providers.AnthropicMessagesAdapter.ThinkingAllowance, AiClient.OutputTokenBound(AiProviderId.Anthropic, request));
        Assert.Equal(100 + FloatingTools.App.Services.Ai.Providers.GeminiAdapter.ThinkingAllowance, AiClient.OutputTokenBound(AiProviderId.Gemini, request));
        Assert.Equal(FloatingTools.App.Services.Ai.Providers.AnthropicMessagesAdapter.DefaultMaxTokens, AiClient.OutputTokenBound(AiProviderId.Anthropic, new AiRequest { Prompt = "x" }));
    }

    [Fact]
    public void TheInputEstimate_CountsInstructionsHistoryImagesAndSchema()
    {
        var plain = AiClient.EstimateInputTokens(new AiRequest { Prompt = new string('a', 4_000) });
        var richer = AiClient.EstimateInputTokens(new AiRequest
        {
            SystemInstructions = new string('b', 2_000),
            Messages = [AiMessage.UserText(new string('a', 4_000)), new AiMessage(AiRole.User, [new AiImagePart("image/png", "AAAA")])]
        });

        Assert.True(plain >= 2_000, $"A 4,000-character prompt was estimated at {plain} tokens.");
        Assert.True(richer >= plain + 1_000 + AiSpendingEstimate.TokensPerImage);
    }

    [Fact]
    public async Task Gemini_IsNeverUsed_EvenWithAnOldOwnerConfirmation_AndNothingElseAnswers()
    {
        using var ai = TestAi.For(AiProviderId.Gemini, (_, _) => throw new Xunit.Sdk.XunitException("No request may be sent."), key: CanaryKey,
            geminiAdapterTests: false);
        // A confirmation saved by an earlier version is not verification of Google's paid-project terms.
        ai.Settings.Ai.Privacy.GeminiPaidTierConfirmed = true;
        var route = ai.Client.Resolve(AiPurpose.Translation);

        var ready = ai.Client.CheckReady(route);
        var failure = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.CompleteAsync(route, Hello, CancellationToken.None));

        Assert.Equal(AiProviderId.Gemini, route.Provider);
        Assert.Equal(AiErrorKind.PrivacyBlocked, ready!.Kind);
        Assert.Equal(AiErrorKind.PrivacyBlocked, failure.Kind);
        Assert.Equal(AiProviderId.Gemini, failure.Provider);
        Assert.Empty(ai.Requests);
        Assert.Empty(ai.Spending.ReadStatus().Recent);
        Assert.DoesNotContain(CanaryKey, failure.Message, StringComparison.Ordinal);
        Assert.False(AiProviderPrivacy.InfoFor(AiProviderId.Gemini).Used);
    }

    [Fact]
    public void ThePrivacyInfo_KeepsTrainingRetentionMonitoringCachingAccountAndEligibilityApart_AndClaimsNoZeroRetention()
    {
        foreach (var info in AiProviderPrivacy.Info)
        {
            Assert.StartsWith("Training:", info.Training);
            Assert.StartsWith("Retention:", info.Retention);
            Assert.StartsWith("Abuse monitoring:", info.AbuseMonitoring);
            Assert.StartsWith("Caching:", info.Caching);
            Assert.StartsWith("Your account:", info.AccountConfiguration);
            Assert.StartsWith("Eligibility:", info.Eligibility);
            Assert.StartsWith("https://", info.Source);
            var all = string.Join(" ", info.Training, info.Retention, info.AbuseMonitoring, info.Caching, info.AccountConfiguration, info.WhatFloatingToolsSets);
            Assert.DoesNotContain("zero retention", all.Replace("not zero data retention", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("not zero data retention", AiProviderPrivacy.InfoFor(AiProviderId.OpenAI).Retention, StringComparison.Ordinal);
        Assert.Equal([AiProviderId.OpenAI, AiProviderId.Anthropic], AiProviderPrivacy.Info.Where(info => info.Used).Select(info => info.Provider));
    }

    [Fact]
    public void Production_NeverAllowsGeminiForAdapterTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FloatingTools.sln"))) root = root.Parent;
        var sources = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains("GeminiAllowedForAdapterTests", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path));
        Assert.Equal(["AiProviderPrivacy.cs"], sources);
    }

    /// <summary>The shared ledger is production's only spending guard; tests' unpriced routing guard never ships.</summary>
    [Fact]
    public void Production_HasOneSpendingGuard_TheSharedLedger()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FloatingTools.sln"))) root = root.Parent;
        var implementations = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(path), @"\b(class|record|struct)\s+\w+[^{;=()]*:[^{;=()]*\bIAiSpendingGuard\b"))
            .Select(Path.GetFileName);
        Assert.Equal(["AiSpendingLedger.cs"], implementations);
    }

    /// <summary>
    /// The app wires the emergency stop as the two-process test (CrossProcessEmergencyStopRole) does: the

    /// shared-folder watcher stops running requests when either app turns external AI off.
    /// </summary>
    [Fact]
    public void TheApp_StopsRunningRequests_WhenEitherAppPressesStop()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FloatingTools.sln"))) root = root.Parent;
        var app = File.ReadAllText(Path.Combine(root!.FullName, "src", "FloatingTools.App", "App.xaml.cs"));
        // The watcher reads the stop (and its generation) itself, by file events and by a 1-second poll.
        Assert.Contains("_aiSpendingWatcher = new AiSpendingWatcher(aiSpending.Root!, aiSpending.ReadStopState);", app, StringComparison.Ordinal);
        Assert.Contains("_aiSpendingWatcher.StopRequested += (_, _) => aiClient.StopAll();", app, StringComparison.Ordinal);
        Assert.Contains("_aiClient = AiClient.Create(aiRouting, aiCredentials, aiModels, aiSpending, aiPrivacy);", app, StringComparison.Ordinal);
    }

    /// <summary>
    /// Codex review H4: only the owner's Resume in Settings turns external AI back on, and the app
    /// never writes whole rules (SavePolicy, which tests use) where a stop could be overwritten.
    /// </summary>
    [Fact]
    public void OnlyTheOwnersSettingsResume_TurnsExternalAiBackOn()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FloatingTools.sln"))) root = root.Parent;
        var sources = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                           && !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToDictionary(path => Path.GetRelativePath(root.FullName, path).Replace('\\', '/'), File.ReadAllText);
        const string settings = "src/FloatingTools.App/ViewModels/AiSpendingSettingsViewModel.cs";

        var resumers = sources.Where(source => source.Value.Contains("_ledger.Resume", StringComparison.Ordinal) || source.Value.Contains("ledger.Resume()", StringComparison.Ordinal))
            .Select(source => source.Key).ToArray();
        Assert.Equal([settings], resumers);
        Assert.Contains("[RelayCommand]\n    private void Resume() => Run(_ledger.Resume,", sources[settings].ReplaceLineEndings("\n"), StringComparison.Ordinal);
        // Acknowledging unresolved costs, too, is only the owner's Settings command (Codex closure review).
        Assert.Equal([settings], sources.Where(source => source.Value.Contains(".AcknowledgeUnresolved", StringComparison.Ordinal)).Select(source => source.Key).ToArray());
        // SavePolicy only inside the ledger itself (InMemory, for tests).
        var savers = sources.Where(source => source.Value.Contains(".SavePolicy(", StringComparison.Ordinal)).Select(source => source.Key).ToArray();
        Assert.Equal(["src/FloatingTools.App/Services/Ai/Spending/AiSpendingLedger.cs"], savers);
        // The Controller has no spending operation at all.
        Assert.All(sources.Where(source => Path.GetFileName(source.Key).StartsWith("Controller", StringComparison.Ordinal)),
            source => Assert.DoesNotContain("AiSpending", source.Value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpenAiRequests_AreNeverStored_ByTheProvider()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))));

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);

        Assert.False(ai.LastRequest.Json().GetProperty("store").GetBoolean());
    }

    [Fact]
    public async Task TheKey_NeverReachesTheLedger_TheUsageLog_OrAnError()
    {
        var root = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", "spending-" + Guid.NewGuid().ToString("N"));
        try
        {
            var calls = 0;
            using var ai = TestAi.OpenAi((_, _) => ++calls switch
            {
                1 => Task.FromResult(TestAi.Json(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"Incorrect API key provided: " + CanaryKey + "\",\"code\":\"invalid_api_key\"}}")),
                2 => throw new HttpRequestException(HttpRequestError.ResponseEnded, "ended " + CanaryKey),
                _ => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi")))
            }, key: CanaryKey);
            var ledger = AiSpendingLedger.Open(root);
            ledger.SavePolicy(TestAi.GenerousPolicy);
            var client = new AiClient(ai.Routing, ai.Credentials, ai.Models,
                [new FloatingTools.App.Services.Ai.Providers.OpenAiResponsesAdapter(ai.HttpForTests)], ledger, new AiProviderPrivacy(ai.Settings.Ai), ai.Usage);
            var messages = new List<string>();
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    await client.CompleteAsync(client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);
                }
                catch (AiProviderException exception)
                {
                    messages.Add(exception.Message);
                }
            }

            Assert.Equal(2, messages.Count);
            Assert.All(messages, message => Assert.DoesNotContain(CanaryKey, message, StringComparison.Ordinal));
            Assert.All(ai.Usage.Recent(), record => Assert.DoesNotContain(CanaryKey, record.ToString(), StringComparison.Ordinal));
            foreach (var file in Directory.GetFiles(root))
            {
                Assert.DoesNotContain(CanaryKey, File.ReadAllText(file), StringComparison.Ordinal);
                Assert.DoesNotContain("Hello", File.ReadAllText(file), StringComparison.Ordinal);
            }

            Assert.Equal(3, ledger.ReadStatus().Recent.Count);
        }
        finally
        {
            AiSpendingLedgerTests.DeleteSpendingRoot(root);
        }
    }

    private static HttpResponseMessage RetryAfter(HttpStatusCode status, TimeSpan wait)
    {
        var response = TestAi.Json(status, "{}");
        response.Headers.RetryAfter = new RetryConditionHeaderValue(wait);
        return response;
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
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
