using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// The shared spending ledger on its own: the fixture both apps must reproduce, limits, outcomes,
/// persistence across restarts, two processes' worth of concurrent reservations, damaged files
/// and the emergency stop. Synthetic data only; nothing is sent anywhere.
/// </summary>
public sealed class AiSpendingLedgerTests
{
    /// <summary>The same hash is pinned in Adaptive AI Menu (tests/AiMenu.Tests/Core/Spending).</summary>
    public const string FixtureHash = "B84FDE416C892FFF8D5D2CFFF2AAA9D168A709173E73890CD211936BC6CADAB3";

    /// <summary>The ledger source, minus its namespace line, must be identical in both repositories.</summary>
    public const string SourceHash = "7A0360C9EFBC84A7904CB4B63AD07C8E410A466C8C83E29524F4E2D1B4797112";

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Fixture_IsTheCopySharedWithAdaptiveAiMenu()
    {
        var text = File.ReadAllText(FixturePath()).ReplaceLineEndings("\n");
        Assert.Equal(FixtureHash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void LedgerSource_IsTheCopySharedWithAdaptiveAiMenu()
    {
        var path = Path.Combine(RepositoryRoot(), "src", "FloatingTools.App", "Services", "Ai", "Spending", "AiSpendingLedger.cs");
        var lines = File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n')
            .Where(line => !line.StartsWith("namespace ", StringComparison.Ordinal));
        var text = string.Join("\n", lines);
        Assert.Equal(SourceHash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void Fixture_Status_IsReproduced()
    {
        var fixture = Fixture();
        var ledger = FixtureLedger(fixture);

        var status = ledger.ReadStatus();
        var expect = fixture["expect_status"]!;

        Assert.Null(status.PolicyProblem);
        Assert.Null(status.LedgerProblem);
        Assert.Equal((decimal)expect["today_usd"]!, status.TodayUsd);
        Assert.Equal((decimal)expect["month_usd"]!, status.MonthUsd);
        foreach (var (provider, amount) in expect["provider_month_usd"]!.AsObject())
        {
            Assert.Equal((decimal)amount!, status.ProviderMonthUsd[provider]);
        }

        Assert.Equal(expect["provider_month_usd"]!.AsObject().Count, status.ProviderMonthUsd.Count);
        Assert.Equal((int)expect["active_requests"]!, status.ActiveRequests);
        Assert.Equal((int)expect["requests_last_hour"]!, status.RequestsLastHour);
        Assert.Equal((int)expect["unknown_this_month"]!, status.UnknownThisMonth);
        Assert.Equal((int)expect["unpriced_this_month"]!, status.UnpricedThisMonth);
    }

    [Fact]
    public void Fixture_AReservationNobodyHolds_IsUnresolved()
    {
        var fixture = Fixture();
        var expect = fixture["expect_not_running"]!;
        var ledger = FixtureLedger(fixture, running: false);

        var status = ledger.ReadStatus();

        Assert.Equal((decimal)expect["today_usd"]!, status.TodayUsd);
        Assert.Equal((int)expect["active_requests"]!, status.ActiveRequests);
        Assert.Equal((int)expect["unknown_this_month"]!, status.UnknownThisMonth);
        Assert.Equal((int)expect["unresolved"]!, status.Unresolved);
        Assert.Equal((string)expect["code"]!, Reserve(ledger).Code);
    }

    [Fact]
    public void Fixture_Quotes_AndEstimates_AreReproduced()
    {
        var fixture = Fixture();
        foreach (var quote in fixture["quotes"]!.AsArray())
        {
            var price = AiPriceTable.Quote((string)quote!["provider"]!, (string)quote["model"]!, (long)quote["input"]!, DateTimeOffset.Parse((string)quote["at"]!));
            Assert.Equal((bool)quote["priced"]!, price.Priced);
            if (!price.Priced)
            {
                Assert.Null(quote["cost_usd"]);
                continue;
            }

            Assert.Equal((decimal)quote["cost_usd"]!, price.Cost((long)quote["input"]!, (long)quote["cached"]!, (long)quote["output"]!, (long?)quote["cache_write"] ?? 0));
            Assert.Equal((decimal)quote["upper_bound_usd"]!, price.UpperBound((long)quote["input"]!, (long)quote["output"]!));
            // The reservation bound is never below the cost of any cache split of the same request.
            Assert.True(price.UpperBound((long)quote["input"]!, (long)quote["output"]!) >= price.Cost((long)quote["input"]!, (long)quote["cached"]!, (long)quote["output"]!, (long?)quote["cache_write"] ?? 0));

        }

        foreach (var estimate in fixture["estimates"]!.AsArray())
        {
            Assert.Equal((long)estimate!["tokens"]!, AiSpendingEstimate.InputTokens((long)estimate["utf8_bytes"]!, (int)estimate["images"]!, (int)estimate["messages"]!));
        }
    }

    [Fact]
    public void Fixture_Reservations_AreReproduced()
    {
        var fixture = Fixture();
        foreach (var expected in fixture["reservations"]!.AsArray())
        {
            var ledger = FixtureLedger(fixture);
            var decision = ledger.Reserve(new AiSpendingRequest(
                AiSpendingApps.FloatingTools,
                "test",
                (string)expected!["provider"]!,
                (string)expected["model"]!,
                (long)expected["estimated_input_tokens"]!,
                (long)expected["max_output_tokens"]!));

            Assert.Equal((bool)expected["allowed"]!, decision.Allowed);
            if (decision.Allowed)
            {
                Assert.Equal((decimal)expected["reserved_usd"]!, decision.ReservedUsd);
                Assert.NotNull(decision.ReservationId);
            }
            else
            {
                Assert.Equal((string)expected["code"]!, decision.Code);
                Assert.Null(decision.ReservationId);
            }

            var warning = (string?)expected["warning"];
            Assert.Equal(warning, decision.Warning is { } given ? given.Period + ":" + given.Percent : null);
        }
    }

    [Fact]
    public void Defaults_AreFinite_Conservative_AndValid()
    {
        var policy = AiSpendingPolicy.Default;

        Assert.Null(policy.Problem());
        Assert.True(policy.ExternalAiEnabled);
        Assert.Equal(1.00m, policy.DailyLimitUsd);
        Assert.Equal(10.00m, policy.MonthlyLimitUsd);
        Assert.Equal(0.50m, policy.MaxRequestUsd);
        Assert.Equal(4, policy.MaxConcurrentRequests);
        Assert.Equal([50, 80, 100], policy.WarningPercents);
    }

    [Theory]
    [InlineData(-1, 10, 0.5, 120, 4)]
    [InlineData(1_000_000, 10, 0.5, 120, 4)]
    [InlineData(1, 1_000_000, 0.5, 120, 4)]
    [InlineData(1, 10, 1_000, 120, 4)]
    [InlineData(1, 10, 0.5, 0, 4)]
    [InlineData(1, 10, 0.5, 120, 0)]
    [InlineData(1, 10, 0.5, 120, 100)]
    public void OutOfRangeRules_AreRejected_SoThereIsNoUnlimitedSetting(double daily, double monthly, double request, int hourly, int concurrent)
    {
        var policy = new AiSpendingPolicy
        {
            DailyLimitUsd = (decimal)daily,
            MonthlyLimitUsd = (decimal)monthly,
            MaxRequestUsd = (decimal)request,
            MaxRequestsPerHour = hourly,
            MaxConcurrentRequests = concurrent
        };

        Assert.NotNull(policy.Problem());
        var ledger = AiSpendingLedger.InMemory();
        Assert.Throws<ArgumentException>(() => ledger.SavePolicy(policy));
        Assert.Equal(AiSpendingPolicy.Default.DailyLimitUsd, ledger.ReadStatus().Policy.DailyLimitUsd);
    }

    [Fact]
    public void UnknownProviderLimits_AndUnorderedWarnings_AreRejected()
    {
        Assert.NotNull((AiSpendingPolicy.Default with { ProviderMonthlyLimitsUsd = new Dictionary<string, decimal> { ["somewhere"] = 1 } }).Problem());
        Assert.NotNull((AiSpendingPolicy.Default with { WarningPercents = [80, 50] }).Problem());
        Assert.NotNull((AiSpendingPolicy.Default with { WarningPercents = [0] }).Problem());
        Assert.NotNull((AiSpendingPolicy.Default with { Version = 2 }).Problem());
    }

    [Fact]
    public void Outcomes_CountAsDocumented_UnknownIsNeverFree()
    {
        var time = new ManualTime(Now);
        var ledger = AiSpendingLedger.InMemory(time: time);
        var settled = Reserve(ledger);
        var unknown = Reserve(ledger);
        var released = Reserve(ledger);
        var reserved = ledger.ReadStatus().TodayUsd;

        ledger.Settle(settled.ReservationId!, 1_000, 0, 100);
        ledger.MarkUnknown(unknown.ReservationId!);
        ledger.Release(released.ReservationId!);
        var status = ledger.ReadStatus();

        var luna = AiPriceTable.Quote(AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, Now).Cost(1_000, 0, 100);
        Assert.Equal(3 * settled.ReservedUsd, reserved);
        Assert.Equal(luna + unknown.ReservedUsd, status.TodayUsd);
        Assert.Equal(0, status.ActiveRequests);
        Assert.Equal(3, status.RequestsLastHour);
        Assert.Equal(1, status.UnknownThisMonth);
    }

    [Fact]
    public void ALateSettle_ReplacesUnknown_ButAReleaseNeverFreesUnknown()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var late = Reserve(ledger);
        var stays = Reserve(ledger);
        ledger.MarkUnknown(late.ReservationId!);
        ledger.MarkUnknown(stays.ReservationId!);

        ledger.Settle(late.ReservationId!, 100, 0, 10);
        ledger.Release(stays.ReservationId!);

        var entries = ledger.ReadStatus().Recent;
        Assert.Equal(AiSpendingStates.Settled, entries.Single(entry => entry.Id == late.ReservationId).State);
        Assert.Equal(AiSpendingStates.Unknown, entries.Single(entry => entry.Id == stays.ReservationId).State);
    }

    [Fact]
    public void AReservationLeftByAStoppedApp_BecomesUnknown_AndStillCounts_AndBlocksUntilAcknowledged()
    {
        var time = new ManualTime(Now);
        var ledger = AiSpendingLedger.InMemory(time: time);
        var orphan = Reserve(ledger);

        ledger.EndProcessForTests();
        var status = ledger.ReadStatus();

        Assert.Equal(0, status.ActiveRequests);
        Assert.Equal(orphan.ReservedUsd, status.TodayUsd);
        Assert.Equal(AiSpendingStates.Unknown, ledger.ReadStatus().Recent.Single().State);
        Assert.Equal(AiSpendingCodes.SpendingUnresolved, Reserve(ledger).Code);
    }

    [Fact]
    public void Limits_RefuseBeforeAnythingIsCounted()
    {
        var policy = AiSpendingPolicy.Default with { DailyLimitUsd = 0.01m, MaxRequestsPerHour = 2, MaxConcurrentRequests = 1 };
        var time = new ManualTime(Now);
        var ledger = AiSpendingLedger.InMemory(policy, time);

        var first = Reserve(ledger);
        var concurrent = Reserve(ledger);
        ledger.Settle(first.ReservationId!, 10, 0, 10);
        var second = Reserve(ledger);
        ledger.Release(second.ReservationId!);
        var third = Reserve(ledger);

        Assert.True(first.Allowed);
        Assert.Equal(AiSpendingCodes.Concurrency, concurrent.Code);
        Assert.True(second.Allowed);
        Assert.Equal(AiSpendingCodes.RateLimit, third.Code);
        Assert.Equal(2, ledger.ReadStatus().RequestsLastHour);

        time.Now = Now + TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1);
        var huge = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 10_000, 30_000));
        Assert.Equal(AiSpendingCodes.DailyLimit, huge.Code);
    }

    [Fact]
    public void MonthlyLimit_CountsEarlierDays_AndFoldedTotals()
    {
        var policy = AiSpendingPolicy.Default with { DailyLimitUsd = 1m, MonthlyLimitUsd = 1m };
        var time = new ManualTime(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var ledger = AiSpendingLedger.InMemory(policy, time);
        for (var index = 0; index < 2; index++)
        {
            var decision = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-sol", 10_000, 40_000));
            ledger.Settle(decision.ReservationId!, 10_000, 0, 30_000);
        }

        ledger.ClearHistory();
        time.Now = Now;
        var refused = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-sol", 10_000, 46_000));

        Assert.Equal(AiSpendingCodes.MonthlyLimit, refused.Code);
        Assert.Empty(ledger.ReadStatus().Recent);
        // Each settled at 10,000 uncached prompt tokens (charged at the automatic cache-write price) and 30,000 output tokens.
        Assert.Equal(0.65m, ledger.ReadStatus().MonthUsd);

    }

    [Fact]
    public void Warnings_AreGivenOncePerPeriod()
    {
        var policy = AiSpendingPolicy.Default with { DailyLimitUsd = 0.10m, MaxRequestUsd = 0.10m };
        var ledger = AiSpendingLedger.InMemory(policy, new ManualTime(Now));
        var warnings = new List<string>();
        for (var index = 0; index < 20; index++)
        {
            var decision = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 10_000, 10_000));
            if (!decision.Allowed) break;
            if (decision.Warning is { } warning) warnings.Add(warning.Period + ":" + warning.Percent);
            ledger.Settle(decision.ReservationId!, 10_000, 0, 10_000);
        }

        Assert.Equal(["day:50", "day:80"], warnings);
    }

    [Fact]
    public void EmergencyStop_RefusesEverything_AndOnlyTheOwnerTurnsItBackOn()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));

        ledger.Stop();
        var refused = Reserve(ledger);
        ledger.Resume();
        var allowed = Reserve(ledger);

        Assert.Equal(AiSpendingCodes.AiDisabled, refused.Code);
        Assert.Contains("emergency stop", refused.Message, StringComparison.Ordinal);
        Assert.True(allowed.Allowed);
    }

    /// <summary>Codex review H4: saving limits changes only the three amounts, never the stop.</summary>
    [Fact]
    public void SavingLimits_NeverChangesTheStop_InEitherDirection()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        ledger.Stop();
        var stopped = ledger.ReadStopState()!;

        ledger.SaveLimits(3.00m, 30.00m, 0.75m);
        Assert.Equal(stopped, ledger.ReadStopState());
        Assert.Equal(3.00m, ledger.ReadStatus(0).Policy.DailyLimitUsd);
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        // The test-only SavePolicy too: a policy saying "enabled" does not resume.
        ledger.SavePolicy(AiSpendingPolicy.Default with { ExternalAiEnabled = true, StopGeneration = 0 });
        Assert.Equal(stopped, ledger.ReadStopState());

        ledger.Resume();
        ledger.SaveLimits(2.00m, 20.00m, 0.50m);
        Assert.True(ledger.ReadStopState()!.ExternalAiEnabled);
        Assert.Throws<ArgumentException>(() => ledger.SaveLimits(-1m, 20m, 0.5m));
        Assert.Equal(2.00m, ledger.ReadStatus(0).Policy.DailyLimitUsd);
    }

    /// <summary>Every Stop moves the generation, so an app that missed the stopped state still sees that a stop happened.</summary>
    [Fact]
    public void EachStop_MovesTheStopGeneration_ResumeDoesNot()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var start = ledger.ReadStopState()!.StopGeneration;

        ledger.Stop();
        ledger.Resume();
        ledger.Stop();
        ledger.Stop();
        ledger.Resume();

        var state = ledger.ReadStopState()!;
        Assert.True(state.ExternalAiEnabled);
        Assert.Equal(start + 3, state.StopGeneration);
        Assert.False(state.Stopped);
    }

    [Fact]
    public void AMissingPolicy_BesideAnExistingLedger_IsStopped_NotDefaults()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        Assert.True(Reserve(ledger).Allowed); // first use: both files are created
        ledger.DeleteForTests(AiSpendingFiles.PolicyFileName);

        Assert.Equal(AiSpendingCodes.PolicyInvalid, Reserve(ledger).Code);
        Assert.True(ledger.ReadStopState()!.Stopped);
        Assert.Throws<InvalidOperationException>(() => ledger.Resume());

        // Saving the limits over it keeps AI stopped; only Resume turns it on.
        ledger.SaveLimits(1.00m, 10.00m, 0.50m);
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        ledger.Resume();
        Assert.True(Reserve(ledger).Allowed);
    }

    [Fact]
    public void AMissingLedger_BesideAnExistingPolicy_IsUnreadable_NotEmpty()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        Assert.True(Reserve(ledger).Allowed);
        ledger.DeleteForTests(AiSpendingFiles.LedgerFileName);

        Assert.Equal(AiSpendingCodes.LedgerUnreadable, Reserve(ledger).Code);
        Assert.True(ledger.ReadStopState()!.Stopped); // a missing record stops metadata and the watchers too
        Assert.Equal("", ledger.StartNewLedgerAfterDamage()); // nothing to keep aside
        // Codex closure review H4: recovery never turns external AI back on; only the owner's Resume does.
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        Assert.True(ledger.ReadStopState()!.Stopped);
        ledger.Resume();
        Assert.True(Reserve(ledger).Allowed);
    }

    /// <summary>Codex review: both files gone (the folder deleted or lost) is damage, not a first use: AI stays stopped.</summary>
    [Fact]
    public void BothFilesMissing_AfterTheRecordExisted_StaysStopped_UntilTheOwnerRecovers()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        Assert.True(Reserve(ledger).Allowed);
        ledger.DeleteForTests(AiSpendingFiles.PolicyFileName);
        ledger.DeleteForTests(AiSpendingFiles.LedgerFileName);

        Assert.Equal(AiSpendingCodes.PolicyInvalid, Reserve(ledger).Code);
        Assert.Equal(AiSpendingCodes.PolicyInvalid, Reserve(ledger).Code); // not re-created as a first use
        Assert.True(ledger.ReadStopState()!.Stopped);
        Assert.Throws<InvalidOperationException>(() => ledger.Resume());

        // The owner's recovery: save the limits (stopped), start a new record, then Resume. Resume is
        // refused while either file is still missing (Codex closure review H4).
        ledger.SaveLimits(1.00m, 10.00m, 0.50m);
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        Assert.Throws<InvalidOperationException>(() => ledger.Resume());
        Assert.Equal("", ledger.StartNewLedgerAfterDamage());
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        Assert.True(ledger.ReadStatus().Stopped);
        ledger.Resume();
        Assert.True(Reserve(ledger).Allowed);
        Assert.Null(ledger.ReadStatus().PolicyProblem);
        Assert.False(ledger.ReadStatus().Stopped);
    }

    [Fact]
    public void ADeletedSpendingFolder_IsNotAFirstUse_TheMarkerBesideItKeepsAiStopped()
    {
        var parent = Path.Combine(Path.GetTempPath(), "ft-spending-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "AiSpending");
        try
        {
            var time = new ManualTime(Now);
            var ledger = AiSpendingLedger.Open(root, time);
            Assert.True(Reserve(ledger).Allowed);
            ledger.Stop();
            var marker = AiSpendingFiles.InUseMarker(root)!;
            Assert.Equal(Path.Combine(parent, "AiSpending.in-use"), marker);
            Assert.True(File.Exists(marker));
            Assert.DoesNotContain("{", File.ReadAllText(marker), StringComparison.Ordinal);

            Directory.Delete(root, recursive: true);
            var reopened = AiSpendingLedger.Open(root, time);

            Assert.Equal(AiSpendingCodes.PolicyInvalid, Reserve(reopened).Code);
            Assert.True(reopened.ReadStopState()!.Stopped);
            Assert.False(File.Exists(Path.Combine(root, AiSpendingFiles.PolicyFileName)));

            // A folder that never held a record is a first use.
            var fresh = Path.Combine(parent, "Other");
            Assert.True(Reserve(AiSpendingLedger.Open(fresh, time)).Allowed);
        }
        finally
        {
            if (Directory.Exists(parent)) Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void ClearingHistory_NeverResetsTheHourlyRequestCount()

    {
        var ledger = AiSpendingLedger.InMemory(AiSpendingPolicy.Default with { MaxRequestsPerHour = 2, DailyLimitUsd = 100m, MonthlyLimitUsd = 100m },
            new ManualTime(Now));
        ledger.Release(Reserve(ledger).ReservationId!);
        ledger.Release(Reserve(ledger).ReservationId!);

        ledger.ClearHistory();

        Assert.Empty(ledger.ReadStatus().Recent);
        Assert.Equal(AiSpendingCodes.RateLimit, Reserve(ledger).Code);
        Assert.Equal(2, ledger.ReadStatus().RequestsLastHour);
    }

    [Fact]
    public void TheWatcher_RaisesStopRequested_ForAStop_ForAMissedStop_AndForUnreadableRules()
    {
        var states = new Queue<AiSpendingStopState?>([
            new(true, 0, null),     // at start: running
            new(true, 0, null),     // nothing changed
            new(false, 1, null),    // stopped
            new(false, 1, null),    // still stopped: not raised again
            new(true, 1, null),     // resumed
            new(true, 2, null),     // stopped and resumed between two looks: the generation moved
            null,                   // files busy: no decision
            new(true, 2, "policy file is missing"), // unreadable rules count as stopped
        ]);
        var root = Path.Combine(Path.GetTempPath(), "ft-watcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var watcher = new AiSpendingWatcher(root, () => states.Dequeue(), TimeSpan.FromHours(1));
            var raised = new List<int>();
            var look = 1;
            watcher.StopRequested += (_, _) => raised.Add(look);
            for (; look < 8; look++) watcher.CheckStop();

            Assert.Equal([2, 5, 7], raised);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ADamagedPolicy_RefusesEverything_ButTheStopCanStillBeWritten()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        ledger.PutRawForTests(AiSpendingFiles.PolicyFileName, "{ \"version\": 1, \"daily_limit_usd\": \"lots\" }");

        Assert.Equal(AiSpendingCodes.PolicyInvalid, Reserve(ledger).Code);
        Assert.NotNull(ledger.ReadStatus().PolicyProblem);
        Assert.Throws<InvalidOperationException>(() => ledger.Resume());

        ledger.Stop();
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
    }

    [Fact]
    public void ADamagedLedger_RefusesEverything_UntilTheOwnerStartsANewOne_KeepingTheOldFile()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        ledger.SavePolicy(AiSpendingPolicy.Default);
        ledger.PutRawForTests(AiSpendingFiles.LedgerFileName, "{ not json");

        Assert.Equal(AiSpendingCodes.LedgerUnreadable, Reserve(ledger).Code);
        Assert.NotNull(ledger.ReadStatus().LedgerProblem);

        var kept = ledger.StartNewLedgerAfterDamage();

        Assert.NotNull(kept);
        // Recovered, but still stopped until the owner's Resume (Codex closure review H4).
        Assert.Equal(AiSpendingCodes.AiDisabled, Reserve(ledger).Code);
        Assert.True(ledger.ReadStopState()!.Stopped);
        ledger.Resume();
        Assert.True(Reserve(ledger).Allowed);
    }


    [Fact]
    public void NegativeAmountsOrUnknownStates_MakeTheLedgerUnreadable_NotFree()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        ledger.SavePolicy(AiSpendingPolicy.Default);
        ledger.PutRawForTests(AiSpendingFiles.LedgerFileName,
            "{\"version\":1,\"entries\":[{\"id\":\"x\",\"day\":\"2026-12-06\",\"state\":\"free\",\"reserved_usd\":5}],\"daily_totals\":{},\"warnings\":{}}");
        Assert.Equal(AiSpendingCodes.LedgerUnreadable, Reserve(ledger).Code);

        ledger.PutRawForTests(AiSpendingFiles.LedgerFileName,
            "{\"version\":1,\"entries\":[{\"id\":\"x\",\"day\":\"2026-12-06\",\"state\":\"settled\",\"reserved_usd\":1,\"cost_usd\":-5}],\"daily_totals\":{},\"warnings\":{}}");
        Assert.Equal(AiSpendingCodes.LedgerUnreadable, Reserve(ledger).Code);
    }

    [Fact]
    public void Files_PersistAcrossRestarts_AndHoldNoContentOrCredentials()
    {
        var root = TemporaryRoot();
        try
        {
            var time = new ManualTime(Now);
            var first = AiSpendingLedger.Open(root, time);
            first.SavePolicy(AiSpendingPolicy.Default with { DailyLimitUsd = 2m });
            var decision = first.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, 1_000));
            first.Settle(decision.ReservationId!, 900, 0, 800);
            var orphan = first.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, 1_000));

            // "Restart": a new instance (as after the app was closed while a request ran).
            first.EndProcessForTests();
            var second = AiSpendingLedger.Open(root, time);
            var status = second.ReadStatus();

            Assert.Equal(2m, status.Policy.DailyLimitUsd);
            Assert.Equal(2, status.Recent.Count);
            Assert.Equal(AiSpendingStates.Unknown, status.Recent.Single(entry => entry.Id == orphan.ReservationId).State);
            Assert.True(status.TodayUsd >= orphan.ReservedUsd);
            foreach (var file in Directory.GetFiles(root))
            {
                var text = File.ReadAllText(file);
                Assert.DoesNotContain("sk-", text, StringComparison.Ordinal);
                Assert.DoesNotContain("prompt", text, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            DeleteSpendingRoot(root);
        }
    }

    [Fact]
    public async Task TwoAppsReservingAtOnce_NeverOvershootTheDailyLimit()
    {
        var root = TemporaryRoot();
        try
        {
            var policy = AiSpendingPolicy.Default with { DailyLimitUsd = 0.05m, MaxRequestsPerHour = 3_600, MaxConcurrentRequests = 16 };
            AiSpendingLedger.Open(root).SavePolicy(policy);
            // Two separate instances on one folder, as FloatingTools and AI Menu are.
            var apps = new[] { AiSpendingLedger.Open(root), AiSpendingLedger.Open(root) };
            var allowed = 0;
            await Task.WhenAll(Enumerable.Range(0, 40).Select(index => Task.Run(() =>
            {
                var decision = apps[index % 2].Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 10_000, 10_000));
                if (decision.Allowed) Interlocked.Increment(ref allowed);
            })));

            var status = apps[0].ReadStatus(100);
            var each = AiPriceTable.Quote(AiSpendingProviders.OpenAI, "gpt-6-luna", 10_000, DateTimeOffset.UtcNow).Cost(10_000, 0, 10_000);
            Assert.True(status.TodayUsd <= policy.DailyLimitUsd, $"Charged {status.TodayUsd}");
            Assert.Equal((int)(policy.DailyLimitUsd / each), allowed);
            Assert.Equal(allowed, status.Recent.Count);
        }
        finally
        {
            DeleteSpendingRoot(root);
        }
    }

    [Fact]
    public void BothApps_ResolveTheSameFolder_AndAnIsolatedTestRootGetsItsOwn()
    {
        var previousExplicit = Environment.GetEnvironmentVariable(AiSpendingFiles.RootVariable);
        var previousData = Environment.GetEnvironmentVariable(AiSpendingFiles.FloatingToolsDataRootVariable);
        try
        {
            Environment.SetEnvironmentVariable(AiSpendingFiles.RootVariable, null);
            Environment.SetEnvironmentVariable(AiSpendingFiles.FloatingToolsDataRootVariable, @"C:\temp\ft-test");
            Assert.Equal(@"C:\temp\ft-test\ai-spending", AiSpendingFiles.DefaultRoot());

            Environment.SetEnvironmentVariable(AiSpendingFiles.RootVariable, @"C:\temp\spend");
            Assert.Equal(@"C:\temp\spend", AiSpendingFiles.DefaultRoot());
            Assert.Equal(AiSpendingFiles.MutexName(@"C:\Temp\Spend\"), AiSpendingFiles.MutexName(@"c:\temp\spend"));
            Assert.StartsWith(@"Local\AiSpending-", AiSpendingFiles.MutexName(@"c:\temp\spend"), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AiSpendingFiles.RootVariable, previousExplicit);
            Environment.SetEnvironmentVariable(AiSpendingFiles.FloatingToolsDataRootVariable, previousData);
        }
    }

    [Theory]
    [InlineData(AiSpendingProviders.OpenAI, "gpt-7-preview", 1_000)]          // an unlisted model
    [InlineData(AiSpendingProviders.OpenAI, "gpt-6-luna", 272_001)]           // a prompt above every listed tier
    [InlineData(AiSpendingProviders.Compatible, "local-model", 1_000)]        // an endpoint with no price list
    [InlineData("unknown-provider", "gpt-6-luna", 1_000)]                     // a provider the table does not know
    public void AnUnknownPrice_IsRefused_NeverGuessed_AndNothingIsCounted(string provider, string model, long input)
    {
        var ledger = AiSpendingLedger.InMemory(AiSpendingPolicy.Default with { MaxRequestUsd = 10m, DailyLimitUsd = 100m, MonthlyLimitUsd = 100m },
            new ManualTime(Now));

        var decision = ledger.Reserve(Request(provider, model, input, 1_000));

        Assert.False(decision.Allowed);
        Assert.Equal(AiSpendingCodes.PriceUnknown, decision.Code);
        Assert.Null(decision.ReservationId);
        Assert.Contains("Nothing was sent", decision.Message, StringComparison.Ordinal);
        Assert.Empty(ledger.ReadStatus().Recent);
        Assert.Equal(0m, ledger.ReadStatus().TodayUsd);
    }

    [Fact]
    public void AStalePriceList_RefusesEveryRequest_ButAnEarlierRequestStillSettles()
    {
        var lastGoodDay = AiPriceTable.RetrievedOn.AddDays(AiPriceTable.StaleAfterDays);
        var time = new ManualTime(new DateTimeOffset(lastGoodDay.ToDateTime(new TimeOnly(23, 55)), TimeSpan.Zero));
        var ledger = AiSpendingLedger.InMemory(time: time);
        var running = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, 1_000));
        Assert.True(running.Allowed);

        time.Now = time.Now.AddMinutes(6);

        var refused = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, 1_000));

        Assert.Equal(AiSpendingCodes.PriceStale, refused.Code);
        Assert.Contains("Update the app", refused.Message, StringComparison.Ordinal);
        ledger.Settle(running.ReservationId!, 1_000, 0, 100);
        Assert.Contains(ledger.ReadStatus().Recent, entry => entry.Id == running.ReservationId && entry.State == AiSpendingStates.Settled);
    }

    [Fact]
    public void ACompletedRequestAboveEveryListedTier_IsCountedAboveItsReservation_AtTwiceTheDearestListedPrice_AsUnknown()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var decision = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 10_000, 1_000));

        ledger.Settle(decision.ReservationId!, 300_000, 0, 1_000);

        var entry = Assert.Single(ledger.ReadStatus().Recent);
        Assert.Equal(AiSpendingStates.Unknown, entry.State);
        Assert.False(entry.Priced);
        Assert.Null(entry.CostUsd);
        Assert.Equal(300_000, entry.InputTokens);
        // Not kept at the small reservation: 300,000 prompt tokens at twice the dearest listed rate.
        var dearest = AiPriceTable.HighestListed(AiSpendingProviders.OpenAI, "gpt-6-luna", Now)!;
        Assert.Equal(dearest.UpperBound(300_000, 1_000) * 2, ledger.ReadStatus().TodayUsd);
        Assert.True(ledger.ReadStatus().TodayUsd > decision.ReservedUsd);
        Assert.Equal(1, ledger.ReadStatus().UnpricedThisMonth);
    }

    [Fact]
    public void CacheReadsWritesAndReasoning_AreChargedAtTheirOwnPrices_AndTheReservationCoversThem()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        // Anthropic: 10,000 prompt tokens, 2,000 read from the cache, 4,000 written to it; 1,000 output (thinking included).
        var anthropic = ledger.Reserve(Request(AiSpendingProviders.Anthropic, "claude-sonnet-5-5", 10_000, 1_000));
        ledger.Settle(anthropic.ReservationId!, 10_000, 2_000, 1_000, cacheWriteTokens: 4_000);
        // OpenAI GPT-6: uncached prompt tokens at the automatic cache-write price; output includes reasoning.
        var openAi = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-sol", 10_000, 1_000));
        ledger.Settle(openAi.ReservationId!, 10_000, 4_000, 1_000);

        var entries = ledger.ReadStatus().Recent.ToDictionary(entry => entry.Id);
        // (4,000 × $2 + 2,000 × $0.10 + 4,000 × $4 + 1,000 × $10) / 1M
        Assert.Equal(0.0342m, entries[anthropic.ReservationId!].CostUsd);
        Assert.Equal(4_000, entries[anthropic.ReservationId!].CacheWriteTokens);
        // (6,000 × $2.50 + 4,000 × $0.20 + 1,000 × $10) / 1M
        Assert.Equal(0.0258m, entries[openAi.ReservationId!].CostUsd);
        Assert.True(anthropic.ReservedUsd >= entries[anthropic.ReservationId!].CostUsd);
        Assert.True(openAi.ReservedUsd >= entries[openAi.ReservationId!].CostUsd);
        // The worst case: every prompt token written to the cache.
        Assert.Equal(0.05m, anthropic.ReservedUsd);
    }

    [Fact]
    public void TheDayAndTheMonth_RollOver_WithoutLosingWhatIsStillInPeriod()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 31, 23, 50, 0, TimeSpan.Zero));
        var ledger = AiSpendingLedger.InMemory(AiSpendingPolicy.Default with { DailyLimitUsd = 1m, MonthlyLimitUsd = 10m }, time);
        var late = ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-sol", 10_000, 40_000));
        ledger.MarkUnknown(late.ReservationId!);
        Assert.Equal(late.ReservedUsd, ledger.ReadStatus().TodayUsd);

        time.Now = new DateTimeOffset(2027, 1, 1, 0, 10, 0, TimeSpan.Zero);

        Assert.Equal(0m, ledger.ReadStatus().TodayUsd);
        Assert.Equal(0m, ledger.ReadStatus().MonthUsd);
        Assert.True(ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-sol", 10_000, 40_000)).Allowed);
        time.Now = new DateTimeOffset(2027, 1, 2, 0, 10, 0, TimeSpan.Zero);
        Assert.Equal(0m, ledger.ReadStatus().TodayUsd);
        Assert.Equal(late.ReservedUsd, ledger.ReadStatus().MonthUsd);
    }

    [Fact]
    public void ClearingHistory_NeverResetsALimit()
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(Now));
        var decision = Reserve(ledger);
        ledger.MarkUnknown(decision.ReservationId!);
        var before = ledger.ReadStatus();

        ledger.ClearHistory();
        var after = ledger.ReadStatus();

        Assert.Empty(after.Recent);
        Assert.Equal(before.TodayUsd, after.TodayUsd);
        Assert.Equal(before.MonthUsd, after.MonthUsd);
    }

    [Fact]
    public void Retention_FoldsOldDetailsIntoTotals_WithoutLosingTheMonth()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
        var ledger = AiSpendingLedger.InMemory(AiSpendingPolicy.Default with { MonthlyLimitUsd = 100m }, time);
        var october = Reserve(ledger);
        ledger.Settle(october.ReservationId!, 1_000, 0, 1_000);

        time.Now = new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
        var status = ledger.ReadStatus();

        Assert.Empty(status.Recent);
        Assert.Equal(0m, status.MonthUsd);
    }

    internal static AiSpendingDecision Reserve(AiSpendingLedger ledger) =>
        ledger.Reserve(Request(AiSpendingProviders.OpenAI, "gpt-6-luna", 1_000, 1_000));

    internal static AiSpendingRequest Request(string provider, string model, long input, long output) =>
        new(AiSpendingApps.FloatingTools, "test", provider, model, input, output);

    private static AiSpendingLedger FixtureLedger(JsonNode fixture, bool running = true)
    {
        var ledger = AiSpendingLedger.InMemory(time: new ManualTime(DateTimeOffset.Parse((string)fixture["now"]!)));
        ledger.PutRawForTests(AiSpendingFiles.PolicyFileName, fixture["policy"]!.ToJsonString());
        ledger.PutRawForTests(AiSpendingFiles.LedgerFileName, fixture["ledger"]!.ToJsonString());
        if (running) foreach (var id in fixture["running"]!.AsArray()) ledger.HoldForTests((string)id!);
        return ledger;
    }

    private static JsonNode Fixture() => JsonNode.Parse(File.ReadAllText(FixturePath()))!;

    private static string FixturePath() =>
        Path.Combine(AppContext.BaseDirectory, "Services", "Ai", "Fixtures", "ai-spending-v1.json");

    /// <summary>A test's spending folder and the in-use marker written beside it.</summary>
    internal static void DeleteSpendingRoot(string root)
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        if (AiSpendingFiles.InUseMarker(root) is { } marker) File.Delete(marker);
    }

    private static string TemporaryRoot()

    {
        var root = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", "spending-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

/// <summary>A clock the test moves by hand; local time is UTC so day keys are predictable.</summary>
internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
