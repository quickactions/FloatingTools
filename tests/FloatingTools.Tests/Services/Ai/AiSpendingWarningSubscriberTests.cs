using System.IO;
using System.Net;
using System.Net.Http;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// A spending-warning subscriber that throws after the request was reserved and before anything was
/// sent: the reservation ends as released, with the Windows handle that marks it as running, and
/// nothing is left to block this app or the other one. The production client on the real shared
/// ledger in a temporary folder. Synthetic amounts; nothing is sent anywhere.
/// </summary>
public sealed class AiSpendingWarningSubscriberTests : IDisposable
{
    private static readonly AiRequest Hello = new() { Prompt = "Hello", MaxOutputTokens = 100 };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ai-spending-warning-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public AiSpendingWarningSubscriberTests() => Directory.CreateDirectory(_root);

    public void Dispose() => AiSpendingLedgerTests.DeleteSpendingRoot(_root);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AThrowingSubscriber_LeavesNoReservationAndNoHandle_AndTheNextRequestWorks(bool stream)
    {
        var ledger = NearAWarning();
        using var ai = Answering(ledger);
        string? reserved = null;
        var held = false;
        ai.Client.SpendingWarning += (_, _) =>
        {
            reserved = Assert.Single(ledger.ReadStatus().Recent, entry => entry.State == AiSpendingStates.Reserved).Id;
            held = IsHeld(reserved);
            throw new SubscriberFailure();
        };

        await Assert.ThrowsAsync<SubscriberFailure>(() => SendAsync(ai, stream));

        Assert.Empty(ai.Requests); // nothing was sent
        Assert.True(held); // it really was reserved and held when the subscriber threw
        Assert.False(IsHeld(reserved!));
        var other = AiSpendingLedger.Open(_root, _time); // the other app
        var status = other.ReadStatus();
        Assert.Equal(AiSpendingStates.Released, status.Recent.Single(entry => entry.Id == reserved).State);
        Assert.Equal(0, status.ActiveRequests);
        Assert.Equal(0, status.Unresolved);
        Assert.Equal(1, status.UnknownThisMonth); // only the earlier one, still counted in full
        Assert.Equal(status.Recent.Single(entry => entry.Id != reserved).ReservedUsd, status.TodayUsd);
        Assert.Equal(2, status.RequestsLastHour); // an attempt stays counted, as any released one

        // One request at a time is allowed here, so a stranded reservation would refuse this.
        await SendAsync(ai, stream: false);
        Assert.Single(ai.Requests);
        Assert.Equal(AiSpendingStates.Settled, Newest(other).State);
    }

    [Fact]
    public async Task ASubscriberThatStopsAi_AndThrows_LeavesAiStopped_AndNothingReserved()
    {
        var ledger = NearAWarning();
        using var ai = Answering(ledger);
        ai.Client.SpendingWarning += (_, _) =>
        {
            ai.Client.StopAll();
            ledger.Stop();
            throw new SubscriberFailure();
        };

        await Assert.ThrowsAsync<SubscriberFailure>(() => SendAsync(ai, stream: false));

        Assert.Equal(0, ledger.ReadStatus().ActiveRequests);
        Assert.True(ledger.ReadStopState()!.Stopped);
        Assert.Equal(AiErrorKind.AiDisabled, (await Assert.ThrowsAsync<AiProviderException>(() => SendAsync(ai, stream: false))).Kind);
        Assert.Empty(ai.Requests);
    }

    [Fact]
    public async Task ASubscriberThatDoesNotThrow_ChangesNothing_ALostConnectionIsStillCounted()
    {
        var ledger = NearAWarning();
        using var ai = TestAi.OpenAi((_, _) => throw new HttpRequestException(HttpRequestError.ResponseEnded, "ended"), spending: ledger);
        var warnings = 0;
        ai.Client.SpendingWarning += (_, _) => warnings++;

        await Assert.ThrowsAsync<AiProviderException>(() => SendAsync(ai, stream: false));

        Assert.Equal(1, warnings);
        Assert.Equal(AiSpendingStates.Unknown, Newest(ledger).State);
        Assert.Equal(2, ledger.ReadStatus().UnknownThisMonth);
    }

    /// <summary>A ledger whose next request gives a warning, and which allows one request at a time.</summary>
    [Fact]
    public void AThrowingLedgerObserver_DoesNotInterruptReservationOrSettlement()
    {
        var ledger = NearAWarning();
        var other = AiSpendingLedger.Open(_root, _time);
        var notifications = 0;
        ledger.Changed += (_, _) => throw new SubscriberFailure();
        ledger.Changed += (_, _) => notifications++;

        var request = new AiSpendingRequest(AiSpendingApps.FloatingTools, "test", AiSpendingProviders.OpenAI, "gpt-6-luna", 10, 10);
        var decision = ledger.Reserve(request);
        Assert.True(decision.Allowed);
        var id = Assert.IsType<string>(decision.ReservationId);
        Assert.True(IsHeld(id));
        Assert.Equal(1, other.ReadStatus().ActiveRequests);

        ledger.Settle(id, 10, 0, 10);

        Assert.Equal(2, notifications);
        Assert.False(IsHeld(id));
        var status = other.ReadStatus();
        Assert.Equal(AiSpendingStates.Settled, status.Recent.Single(entry => entry.Id == id).State);
        Assert.Equal(0, status.ActiveRequests);
        Assert.Equal(0, status.Unresolved);

        var next = other.Reserve(request);
        Assert.True(next.Allowed);
        other.Release(next.ReservationId!);
    }

    private AiSpendingLedger NearAWarning()
    {
        var ledger = AiSpendingLedger.Open(_root, _time);
        ledger.SavePolicy(TestAi.GenerousPolicy with { MaxConcurrentRequests = 1 });
        var earlier = ledger.Reserve(new AiSpendingRequest(AiSpendingApps.AiMenu, "test", AiSpendingProviders.OpenAI, TestAi.Model, 10_000, 10_000));
        Assert.True(earlier.Allowed);
        ledger.MarkUnknown(earlier.ReservationId!);
        ledger.SavePolicy(TestAi.GenerousPolicy with { MaxConcurrentRequests = 1, DailyLimitUsd = earlier.ReservedUsd * 20, WarningPercents = [5] });
        return ledger;
    }

    private static TestAi Answering(AiSpendingLedger ledger) => TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(HttpStatusCode.OK,
        TestAi.OpenAiText("Hi", new { input_tokens = 10, output_tokens = 2 }))), spending: ledger);

    private static async Task SendAsync(TestAi ai, bool stream)
    {
        if (!stream)
        {
            await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.Translation), Hello, CancellationToken.None);
            return;
        }

        await foreach (var _ in ai.Client.StreamAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None))
        {
        }
    }

    private static AiSpendingEntry Newest(AiSpendingLedger ledger) =>
        Assert.Single(ledger.ReadStatus().Recent, entry => entry.App == AiSpendingApps.FloatingTools && entry.State != AiSpendingStates.Released);

    // The named Windows event an app holds for each request it is running.
    private bool IsHeld(string id)
    {
        if (!EventWaitHandle.TryOpenExisting(AiSpendingFiles.MutexName(_root) + "-" + id, out var handle)) return false;
        handle.Dispose();
        return true;
    }

    private sealed class SubscriberFailure : Exception;
}
