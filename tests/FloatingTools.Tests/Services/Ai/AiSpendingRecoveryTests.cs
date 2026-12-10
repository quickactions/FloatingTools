using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// Codex closure review H4 and the spending-uncertainty finding, on the shared ledger (the same
/// source as Adaptive AI Menu's, which runs the same tests). A missing, damaged or inconsistent
/// record is an effective stop for every check; recovery never resumes external AI by itself; a
/// completed request that cannot be priced reliably blocks new requests until the owner
/// acknowledges it. Two ledger instances on one folder stand for the two apps, a new instance for
/// a restart. Synthetic amounts only.
/// </summary>
public sealed class AiSpendingRecoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static AiSpendingDecision Reserve(AiSpendingLedger ledger) => AiSpendingLedgerTests.Reserve(ledger);

    // ------------------------------------------------------------------ the effective stop

    [Fact]
    public void ADamagedRecord_IsAnEffectiveStop_ForTheStopState_TheStatus_AndRequests()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        Assert.True(Reserve(ledger).Allowed);
        Assert.False(ledger.ReadStopState()!.Stopped);

        ledger.PutRawForTests(AiSpendingFiles.LedgerFileName, "{ not json");

        var state = ledger.ReadStopState()!;
        Assert.True(state.Stopped); // model lists, connection tests and the watchers read this
        Assert.True(state.ExternalAiEnabled); // the owner did not press Stop: the damage alone stops it
        Assert.True(ledger.ReadStatus().Stopped);
        Assert.Equal(AiSpendingCodes.LedgerUnreadable, Reserve(ledger).Code);
        Assert.Throws<InvalidOperationException>(ledger.Resume);
    }

    [Fact]
    public void TheWatcher_StopsRunningRequests_WhenTheRecordIsDamaged()
    {
        var root = TemporaryRoot();
        try
        {
            var ledger = AiSpendingLedger.Open(root, new ManualTime(Now));
            Assert.True(Reserve(ledger).Allowed);
            using var watcher = new AiSpendingWatcher(root, ledger.ReadStopState, TimeSpan.FromHours(1));
            var raised = 0;
            watcher.StopRequested += (_, _) => raised++;

            watcher.CheckStop();
            Assert.Equal(0, raised);
            File.WriteAllText(Path.Combine(root, AiSpendingFiles.LedgerFileName), "{ not json");
            watcher.CheckStop();

            Assert.Equal(1, raised);
        }
        finally
        {
            AiSpendingLedgerTests.DeleteSpendingRoot(root);
        }
    }

    [Fact]
    public void RulesRestoredFromAnOlderCopy_AreInconsistent_AndStopped_UntilTheOwnerSavesAndResumes()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        Assert.True(Reserve(ledger).Allowed);
        var before = ReadRaw(ledger, AiSpendingFiles.PolicyFileName);

        ledger.Stop();
        // The rules from before the stop come back (a restored backup or a copied file): they say "on".
        ledger.PutRawForTests(AiSpendingFiles.PolicyFileName, before);

        Assert.Equal(AiSpendingCodes.RecordsInconsistent, Reserve(ledger).Code);
        var state = ledger.ReadStopState()!;
        Assert.True(state.ExternalAiEnabled);
        Assert.True(state.Stopped);
        Assert.NotNull(ledger.ReadStatus().Inconsistency);
        Assert.Throws<InvalidOperationException>(ledger.Resume);

        // The owner's recovery: save the limits (saved stopped, above every generation seen), then Resume.
        ledger.SaveLimits(1.00m, 10.00m, 0.50m);
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        Assert.Null(ledger.ReadStatus().Inconsistency);
        ledger.Resume();
        Assert.True(Reserve(ledger).Allowed);
    }

    [Fact]
    public void ARestoredOlderPolicy_IsCaughtEvenWithoutAStopPressedSince_FromTheRequestsTheRecordHolds()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        Assert.True(Reserve(ledger).Allowed); // creates both files (first use)
        var original = ReadRaw(ledger, AiSpendingFiles.PolicyFileName);

        ledger.Stop();
        ledger.Resume();
        Assert.True(Reserve(ledger).Allowed); // this request carries the newer generation

        ledger.PutRawForTests(AiSpendingFiles.PolicyFileName, original);

        Assert.Equal(AiSpendingCodes.RecordsInconsistent, Reserve(ledger).Code);
        Assert.True(ledger.ReadStopState()!.Stopped);
    }

    // ------------------------------------------------------------------ recovery, restart, two apps

    [Fact]
    public void RecoveryInOneApp_LeavesBothStopped_AcrossARestart_UntilTheOwnersResume()
    {
        var root = TemporaryRoot();
        try
        {
            var time = new ManualTime(Now);
            var floatingTools = AiSpendingLedger.Open(root, time);
            var aiMenu = AiSpendingLedger.Open(root, time);
            Assert.True(Reserve(floatingTools).Allowed);
            File.WriteAllText(Path.Combine(root, AiSpendingFiles.LedgerFileName), "{ damaged");
            Assert.True(aiMenu.ReadStopState()!.Stopped);

            var kept = floatingTools.StartNewLedgerAfterDamage();

            Assert.False(string.IsNullOrEmpty(kept));
            Assert.True(File.Exists(kept)); // the damaged file is kept
            // Both apps, and a restarted one, see external AI stopped; nothing reserves.
            var restarted = AiSpendingLedger.Open(root, time);
            foreach (var app in new[] { floatingTools, aiMenu, restarted })
            {
                Assert.True(app.ReadStopState()!.Stopped);
                Assert.False(app.ReadStopState()!.ExternalAiEnabled);
                Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(app).Code);
            }

            // The previous amounts could not be recovered: the new record starts at zero, and says so in Settings.
            Assert.Equal(0m, restarted.ReadStatus().TodayUsd);

            restarted.Resume();
            Assert.True(Reserve(aiMenu).Allowed);
            Assert.False(floatingTools.ReadStopState()!.Stopped);
        }
        finally
        {
            AiSpendingLedgerTests.DeleteSpendingRoot(root);
        }
    }

    [Fact]
    public void AMissingRecord_AfterARestart_IsStillAStop_NotAFirstUse()
    {
        var root = TemporaryRoot();
        try
        {
            var time = new ManualTime(Now);
            Assert.True(Reserve(AiSpendingLedger.Open(root, time)).Allowed);
            File.Delete(Path.Combine(root, AiSpendingFiles.LedgerFileName));

            var restarted = AiSpendingLedger.Open(root, time);

            Assert.True(restarted.ReadStopState()!.Stopped);
            Assert.Equal(AiSpendingCodes.LedgerUnreadable, Reserve(restarted).Code);
            Assert.Equal("", restarted.StartNewLedgerAfterDamage());
            Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(restarted).Code);
        }
        finally
        {
            AiSpendingLedgerTests.DeleteSpendingRoot(root);
        }
    }

    // ------------------------------------------------------------------ unresolved spending

    [Fact]
    public void ACompletedRequestWithoutTokenCounts_IsUnresolved_BlocksNewRequests_UntilAcknowledged_AndKeepsItsAmount()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var decision = Reserve(ledger);
        ledger.MarkUnpriced(decision.ReservationId!);

        var status = ledger.ReadStatus();
        Assert.Equal(1, status.Unresolved);
        Assert.Equal(decision.ReservedUsd, status.TodayUsd); // counted at its whole reservation
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(ledger).Code);
        Assert.False(ledger.ReadStopState()!.Stopped); // not a stop: model lists and Settings still work

        ledger.AcknowledgeUnresolved();

        Assert.Equal(0, ledger.ReadStatus().Unresolved);
        Assert.Equal(decision.ReservedUsd, ledger.ReadStatus().TodayUsd); // acknowledging removes no amount
        Assert.True(Reserve(ledger).Allowed);
    }

    [Fact]
    public void APromptAboveEveryListedTier_IsUnresolved_AndCountedAboveItsReservation()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var decision = Reserve(ledger);

        ledger.Settle(decision.ReservationId!, 400_000, 0, 1_000); // above OpenAI's 272K listed tier

        var status = ledger.ReadStatus();
        Assert.Equal(1, status.Unresolved);
        Assert.True(status.TodayUsd > decision.ReservedUsd);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(ledger).Code);
    }

    [Fact]
    public void AnInterruptedOrCancelledRequest_IsCountedInFull_ButNotUnresolved()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var decision = Reserve(ledger);

        ledger.MarkUnknown(decision.ReservationId!);

        Assert.Equal(0, ledger.ReadStatus().Unresolved);
        Assert.Equal(decision.ReservedUsd, ledger.ReadStatus().TodayUsd);
        Assert.True(Reserve(ledger).Allowed);
    }

    [Fact]
    public void UnresolvedSpending_IsSharedByBothApps_AndSurvivesARestart()
    {
        var root = TemporaryRoot();
        try
        {
            var time = new ManualTime(Now);
            var aiMenu = AiSpendingLedger.Open(root, time);
            var decision = Reserve(aiMenu);
            aiMenu.MarkUnpriced(decision.ReservationId!);

            var floatingTools = AiSpendingLedger.Open(root, time);
            Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(floatingTools).Code);
            floatingTools.AcknowledgeUnresolved();
            Assert.True(Reserve(AiSpendingLedger.Open(root, time)).Allowed);
        }
        finally
        {
            AiSpendingLedgerTests.DeleteSpendingRoot(root);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static string ReadRaw(AiSpendingLedger ledger, string fileName) =>
        ledger.ReadRawForTests(fileName) ?? throw new InvalidOperationException(fileName + " does not exist.");

    private static string TemporaryRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", "spending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
