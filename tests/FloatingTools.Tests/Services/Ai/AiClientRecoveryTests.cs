using System.Net;
using System.Net.Http;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// Codex closure review, FloatingTools side: a damaged record stops metadata requests as well as
/// billable ones; the emergency stop ends a model list or connection test already waiting on the
/// provider; a completed request that cannot be priced blocks new requests until acknowledged;
/// images are reserved by their bounded size and the model. Fake providers only; synthetic key.
/// </summary>
public sealed class AiClientRecoveryTests
{
    private const string CanaryKey = "sk-canary-0000-FLOATINGTOOLS-RECOVERY-TEST";
    private static readonly AiRequest Hello = new() { Prompt = "Hello" };

    [Fact]
    public async Task ADamagedRecord_StopsModelLists_ConnectionTests_AndRequests_BeforeAnythingIsSent()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, "{\"data\":[]}")), key: CanaryKey);
        ai.Spending.PutRawForTests(AiSpendingFiles.LedgerFileName, "{ not json");

        var test = await ai.Client.TestConnectionAsync(AiProviderId.OpenAI, "gpt-5.6-luna", CancellationToken.None);
        var refresh = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.RefreshModelsAsync(AiProviderId.OpenAI, CancellationToken.None));
        var request = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));

        Assert.Equal(AiErrorKind.AiDisabled, test.Error);
        Assert.Equal(AiErrorKind.AiDisabled, refresh.Kind);
        Assert.Contains("spending record needs recovery", refresh.Message, StringComparison.Ordinal);
        Assert.Equal(AiErrorKind.SpendingLimit, request.Kind); // refused at the reservation: the record is unreadable
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task RecoveringTheRecord_LeavesExternalAiStopped_UntilTheOwnersResume()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))), key: CanaryKey);
        ai.Spending.PutRawForTests(AiSpendingFiles.LedgerFileName, "{ not json");
        ai.Spending.StartNewLedgerAfterDamage();

        var stopped = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None));
        var test = await ai.Client.TestConnectionAsync(AiProviderId.OpenAI, "gpt-5.6-luna", CancellationToken.None);

        Assert.Equal(AiErrorKind.AiDisabled, stopped.Kind);
        Assert.Equal(AiErrorKind.AiDisabled, test.Error);
        Assert.Empty(ai.Requests);

        ai.Spending.Resume();
        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);
        Assert.Single(ai.Requests);
    }

    [Fact]
    public async Task TheEmergencyStop_EndsAModelListAlreadyWaitingOnTheProvider()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ai = TestAi.OpenAi(async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token); // the provider never answers on its own
            throw new InvalidOperationException("not reached");
        }, key: CanaryKey);

        var refresh = ai.Client.RefreshModelsAsync(AiProviderId.OpenAI, CancellationToken.None);
        await entered.Task;
        ai.Client.StopAll();

        var failure = await Assert.ThrowsAsync<AiProviderException>(() => refresh);
        Assert.Equal(AiErrorKind.AiDisabled, failure.Kind);
        Assert.Equal(AiClient.StoppedWhileRunning, failure.Message);
        Assert.Single(ai.Requests); // it had been sent; the stop does not recall it
    }

    [Fact]
    public async Task TheEmergencyStop_EndsAConnectionTestAlreadyWaitingOnTheProvider()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ai = TestAi.OpenAi(async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("not reached");
        }, key: CanaryKey);

        var test = ai.Client.TestConnectionAsync(AiProviderId.OpenAI, "gpt-5.6-luna", CancellationToken.None);
        await entered.Task;
        ai.Client.StopAll();

        var result = await test;
        Assert.False(result.Succeeded);
        Assert.Equal(AiErrorKind.AiDisabled, result.Error);
        Assert.Equal(AiClient.StoppedWhileRunning, result.Message);
    }

    [Fact]
    public async Task ACompletedReplyWithoutTokenCounts_IsUnresolved_AndNothingMoreIsSent_UntilTheOwnerAcknowledges()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
            "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Hi\"}]}]}")), key: CanaryKey);
        var route = ai.Client.Resolve(AiPurpose.Translation);

        await ai.Client.CompleteAsync(route, Hello, CancellationToken.None);
        var entry = Assert.Single(ai.Spending.ReadStatus().Recent);
        Assert.False(entry.Priced);
        Assert.Equal(1, ai.Spending.ReadStatus().Unresolved);

        var refused = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.CompleteAsync(route, Hello, CancellationToken.None));
        Assert.Contains("acknowledge", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(ai.Requests);

        ai.Spending.AcknowledgeUnresolved();
        await ai.Client.CompleteAsync(route, Hello, CancellationToken.None);
        Assert.Equal(2, ai.Requests.Count);
        Assert.Equal(entry.ReservedUsd, ai.Spending.ReadStatus().Recent.Single(item => item.Id == entry.Id).ChargedUsd);
    }

    // ------------------------------------------------------------------ images

    [Fact]
    public async Task AnImageOfUnknownSize_IsNotSent_OrReserved()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))), key: CanaryKey, model: "gpt-5.6-luna");
        var request = new AiRequest { Messages = [new AiMessage(AiRole.User, [new AiImagePart("image/png", "AAAA")])] };

        var failure = await Assert.ThrowsAsync<AiProviderException>(
            () => ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), request, CancellationToken.None));

        Assert.Equal(AiErrorKind.UnsupportedInput, failure.Kind);
        Assert.Contains("size could not be confirmed", failure.Message, StringComparison.Ordinal);
        Assert.Empty(ai.Requests);
        Assert.Empty(ai.Spending.ReadStatus().Recent);
    }

    [Fact]
    public async Task ABoundedImage_IsReservedByTheModelsPublishedImageFormula()
    {
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi"))), key: CanaryKey, model: "gpt-5.6-luna");
        var image = new AiImagePart("image/png", Convert.ToBase64String(TestImages.Png(4, 3, 1)), 1_568, 1_568);
        var request = new AiRequest { Messages = [new AiMessage(AiRole.User, [image])] };
        var textOnly = AiClient.EstimateInputTokens(new AiRequest { Messages = [new AiMessage(AiRole.User, [])] }, AiSpendingProviders.OpenAI, "gpt-5.6-luna");

        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), request, CancellationToken.None);

        var entry = Assert.Single(ai.Spending.ReadStatus().Recent);
        Assert.Equal(textOnly + 2_882, entry.EstimatedInputTokens); // 49 x 49 patches x 1.2, rounded up
    }

    [Theory]
    [InlineData("openai", "gpt-5.6-luna", 1_568, 1_568, 2_882)]   // documented multiplier 1.2
    [InlineData("openai", "gpt-5.4-nano", 1_568, 1_568, 2_882)]
    [InlineData("openai", "gpt-6-luna", 1_568, 1_568, 5_907)]     // not in the guide: the highest listed multiplier, 2.46
    [InlineData("openai", "gpt-6-luna", 64, 32, 5)]               // 2 x 1 patches x 2.46
    [InlineData("anthropic", "claude-sonnet-5-5", 1_568, 1_568, 3_136)]
    [InlineData("anthropic", "claude-haiku-5-5", 100, 30, 8)]     // 4 x 2
    [InlineData("unknown", "anything", 10, 10, AiSpendingEstimate.TokensPerImage)]
    [InlineData("openai", "gpt-6-luna", 99_999, 99_999, 5_907)]   // never above the size these apps send
    public void ImageTokens_FollowEachProvidersPublishedFormula(string provider, string model, int width, int height, long expected) =>
        Assert.Equal(expected, AiSpendingEstimate.ImageTokens(provider, model, width, height));

    [Fact]
    public void TheLargestImageTheAppsSend_IsWithinTheGenericPerImageReservation()
    {
        foreach (var (provider, model) in new[] { ("openai", "gpt-6-luna"), ("openai", "gpt-4.1-nano"), ("anthropic", "claude-opus-5-5") })
        {
            var tokens = AiSpendingEstimate.ImageTokens(provider, model, AiSpendingEstimate.MaxImageSide, AiSpendingEstimate.MaxImageSide);
            Assert.True(tokens <= AiSpendingEstimate.TokensPerImage, $"{model}: {tokens}");
        }
    }
}
