using System.IO;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// The shared ledger (the same source, and the same tests, in FloatingTools and Adaptive AI Menu):
/// a request whose outcome could not be recorded never silently frees further billable requests.
/// The reservation written before anything is sent is the durable record; once no running app holds
/// it, both apps list it as unresolved until the owner acknowledges it. Real files in a temporary
/// folder; the faults are real too: another thread owns the shared lock, or the record cannot be
/// replaced. Two ledger instances stand for the two apps. Synthetic amounts; nothing is sent.
/// </summary>
public sealed class AiSpendingUnrecordedOutcomeTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ai-spending-unrecorded-" + Guid.NewGuid().ToString("N"));
    private readonly Clock _time = new(Start);

    public static TheoryData<string> Faults => new() { "busy", "unwritable" };

    public AiSpendingUnrecordedOutcomeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        if (AiSpendingFiles.InUseMarker(_root) is { } marker) File.Delete(marker);
    }

    // ------------------------------------------------------------------ an outcome that could not be written

    [Theory]
    [MemberData(nameof(Faults))]
    public void AnUnpricedCompletion_ThatCouldNotBeRecorded_BlocksBothApps_AcrossARestart_UntilAcknowledged(string fault)
    {
        var one = Open();
        var other = Open();
        var sent = Reserve(one);
        Assert.True(sent.Allowed);

        using (Fault(fault)) one.MarkUnpriced(sent.ReservationId!);

        // The other app looks first: it knows only what is on disk.
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(other).Code);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(one).Code);
        one.EndProcessForTests();
        other.EndProcessForTests();
        var restarted = Open();
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(restarted).Code);
        Assert.Equal(1, restarted.ReadStatus().Unresolved);
        Assert.Equal(sent.ReservedUsd, restarted.ReadStatus().TodayUsd); // counted in full, once

        restarted.AcknowledgeUnresolved();

        Assert.Equal(sent.ReservedUsd, restarted.ReadStatus().TodayUsd);
        Assert.True(Reserve(Open()).Allowed);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void AnUnpricedCompletion_ThatCouldNotBeRecorded_BlocksTheAppItHappenedIn(string fault)
    {
        var app = Open();
        var sent = Reserve(app);

        using (Fault(fault))
        {
            app.MarkUnpriced(sent.ReservationId!);
            Assert.False(Reserve(app).Allowed); // still not writable: refused too
        }

        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(app).Code);
        var entry = Assert.Single(app.ReadStatus().Recent);
        Assert.False(entry.Priced); // the outcome that could not be written before is written now
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void TheAppEndsAfterFailingToRecord_TheReservationItselfStillBlocks(string fault)
    {
        var app = Open();
        var sent = Reserve(app);
        using (Fault(fault)) app.MarkUnpriced(sent.ReservationId!);
        app.EndProcessForTests(); // nothing of it stays in memory

        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(Open()).Code);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(Open()).Code);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void APricedSettlement_ThatCouldNotBeRecorded_IsRecordedAtTheNextUse_WithItsRealCost(string fault)
    {
        var app = Open();
        var sent = Reserve(app);
        using (Fault(fault)) app.Settle(sent.ReservationId!, 100, 0, 10);

        Assert.True(Reserve(app).Allowed);
        var settled = app.ReadStatus().Recent.Single(entry => entry.Id == sent.ReservationId);
        Assert.Equal(AiSpendingStates.Settled, settled.State);
        Assert.True(settled.CostUsd < sent.ReservedUsd);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void APricedSettlement_SeenAsUnresolvedByTheOtherAppFirst_ResolvesOnceItsCostIsRecorded(string fault)
    {
        var one = Open();
        var other = Open();
        var sent = Reserve(one);
        using (Fault(fault)) one.Settle(sent.ReservationId!, 100, 0, 10);

        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(other).Code);
        Assert.Equal(0, one.ReadStatus().Unresolved); // the app that knows the cost writes it

        Assert.True(Reserve(other).Allowed);
        Assert.Equal(AiSpendingStates.Settled, other.ReadStatus().Recent.Single(entry => entry.Id == sent.ReservationId).State);
    }

    // ------------------------------------------------------------------ an app that ends

    [Fact]
    public void AnAppThatEndsWhileItsRequestRuns_LeavesItUnresolved_CountedInFull()
    {
        var ended = Open();
        var sent = Reserve(ended);
        ended.EndProcessForTests();

        var other = Open();
        Assert.Equal(1, other.ReadStatus().Unresolved);
        Assert.Equal(0, other.ReadStatus().ActiveRequests);
        Assert.Equal(sent.ReservedUsd, other.ReadStatus().TodayUsd);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(other).Code);
        other.AcknowledgeUnresolved();
        Assert.True(Reserve(Open()).Allowed);
    }

    [Fact]
    public void RunningRequestsOfBothApps_AreNotUnresolved_HoweverLongTheyTake()
    {
        var one = Open();
        var other = Open();
        var first = Reserve(one);
        var second = Reserve(other);
        _time.Now = Start.AddMinutes(45);

        Assert.True(Reserve(other).Allowed);
        Assert.Equal(3, one.ReadStatus().ActiveRequests);
        Assert.Equal(0, one.ReadStatus().Unresolved);

        // However late, a completion without counts is still recorded as unresolved.
        other.MarkUnpriced(second.ReservationId!);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(one).Code);
        one.Settle(first.ReservationId!, 100, 0, 10); // a running one still settles
        Assert.Equal(1, one.ReadStatus().Unresolved);
    }

    // ------------------------------------------------------------------ no safe state

    [Theory]
    [MemberData(nameof(Faults))]
    public void AReservationThatCannotBeWritten_IsRefused_AndLeavesNothing(string fault)
    {
        var app = Open();
        app.Settle(Reserve(app).ReservationId!, 100, 0, 10); // both files exist
        var before = app.ReadStatus();

        using (Fault(fault))
        {
            var refused = Reserve(app);
            Assert.False(refused.Allowed);
            Assert.Null(refused.ReservationId);
            Assert.Contains("Nothing was sent", refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before.TodayUsd, app.ReadStatus().TodayUsd);
        Assert.Equal(0, app.ReadStatus().Unresolved);
        Assert.True(Reserve(app).Allowed);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void AReservationLeftBehind_IsRefusedEvenWhileItCannotBeListed(string fault)
    {
        var ended = Open();
        Reserve(ended);
        ended.EndProcessForTests();

        using (Fault(fault)) Assert.False(Reserve(Open()).Allowed);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(Open()).Code);
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void AnAcknowledgementThatCannotBeWritten_SaysSo_AndChangesNothing(string fault)
    {
        var app = Open();
        app.MarkUnpriced(Reserve(app).ReservationId!);

        using (Fault(fault)) Assert.ThrowsAny<Exception>(app.AcknowledgeUnresolved);

        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(app).Code);
    }

    [Fact]
    public void ANewRecordStartedWhileARequestRuns_StillBlocks_WhenThatRequestTurnsOutUnpriced()
    {
        var app = Open();
        var sent = Reserve(app);
        File.WriteAllText(Path.Combine(_root, AiSpendingFiles.LedgerFileName), "{ damaged");
        app.MarkUnpriced(sent.ReservationId!); // nowhere to record it
        app.StartNewLedgerAfterDamage();
        app.Resume();

        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(app).Code);
    }

    // ------------------------------------------------------------------ what acknowledging does not do

    [Fact]
    public void Acknowledging_ResetsNoCounter_AndNeverOverridesTheStop()
    {
        var app = Open();
        var sent = Reserve(app);
        app.MarkUnpriced(sent.ReservationId!);
        app.Stop();
        var before = app.ReadStatus();
        var stop = app.ReadStopState()!;

        app.AcknowledgeUnresolved();

        var after = app.ReadStatus();
        Assert.Equal(0, after.Unresolved);
        Assert.Equal(before.TodayUsd, after.TodayUsd);
        Assert.Equal(before.MonthUsd, after.MonthUsd);
        Assert.Equal(before.RequestsLastHour, after.RequestsLastHour);
        Assert.Equal(stop, app.ReadStopState());
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(app).Code);
    }

    [Fact]
    public void ClearingTheActivity_NeverClearsAnUnresolvedRequest()
    {
        var ended = Open();
        Reserve(ended);
        ended.EndProcessForTests();
        var app = Open();

        app.ClearHistory();

        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(app).Code);
    }

    // ------------------------------------------------------------------ helpers

    private AiSpendingLedger Open() => AiSpendingLedger.OpenForTests(_root, _time, TimeSpan.FromMilliseconds(50));

    private static AiSpendingDecision Reserve(AiSpendingLedger ledger) =>
        ledger.Reserve(new AiSpendingRequest(AiSpendingApps.FloatingTools, "test", AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, 1_000));

    private IDisposable Fault(string fault) => fault == "busy"
        ? new OwnedLock(AiSpendingFiles.MutexName(_root))
        // Readable by everyone, replaceable by no one, while this is open.
        : new FileStream(Path.Combine(_root, AiSpendingFiles.LedgerFileName), FileMode.Open, FileAccess.Read, FileShare.Read);

    /// <summary>The shared lock, owned by another thread until disposed.</summary>
    private sealed class OwnedLock : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;

        public OwnedLock(string name)
        {
            using var owned = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                using var mutex = new Mutex(false, name);
                mutex.WaitOne();
                owned.Set();
                _release.Wait();
                mutex.ReleaseMutex();
            });
            _thread.Start();
            owned.Wait();
        }

        public void Dispose()
        {
            _release.Set();
            _thread.Join();
            _release.Dispose();
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
