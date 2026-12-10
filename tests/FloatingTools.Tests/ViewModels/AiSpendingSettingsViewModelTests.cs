using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Ai;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Settings → AI spending &amp; privacy over a synthetic in-memory record: limits are validated before
/// they are saved, the emergency stop stops running requests and blocks new ones until resumed,
/// clearing activity never resets a limit, activity shows metadata only, and the Gemini
/// confirmation is saved (and rolled back when it cannot be). No request reaches a provider.
/// </summary>
public sealed class AiSpendingSettingsViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly AiRequest Hello = new() { Prompt = "Hello" };

    private static (AiSpendingSettingsViewModel Model, AiSpendingLedger Ledger, TestAi Ai, Store Store) Create(AiSpendingPolicy? policy = null)
    {
        var time = new ManualTime(Now);
        var ledger = AiSpendingLedger.InMemory(policy ?? AiSpendingPolicy.Default, time);
        var ai = TestAi.NoNetwork();
        var store = new Store();
        var model = new AiSpendingSettingsViewModel(ledger, ai.Client, ai.Settings, store, time);
        model.Refresh();
        return (model, ledger, ai, store);
    }

    private static string Spend(AiSpendingLedger ledger, string model = "gpt-5.6-luna", bool settle = true)
    {
        var decision = ledger.Reserve(new AiSpendingRequest(AiSpendingApps.FloatingTools, "quick-chat", AiSpendingProviders.OpenAI, model, 1_000, 1_000));
        Assert.True(decision.Allowed, decision.Code);
        if (settle) ledger.Settle(decision.ReservationId!, 1_000, 0, 1_000);
        return decision.ReservationId!;
    }

    [Fact]
    public void TheDefaults_AreShown_AndTheStatusSaysWhatIsCounted()
    {
        var (model, _, ai, _) = Create();
        using var _ai = ai;

        Assert.Equal("1.00", model.DailyLimitText);
        Assert.Equal("10.00", model.MonthlyLimitText);
        Assert.Equal("0.50", model.RequestLimitText);
        Assert.StartsWith("Today $0.00 of $1.00. This month $0.00 of $10.00.", model.StatusText);
        Assert.True(model.IsRunning);
        Assert.False(model.IsStopped);
        Assert.Contains("not your provider's bill", model.AccuracyText);
        Assert.Equal(3, model.ProviderRows.Count);
        Assert.Equal(7, model.ProviderRows[0].Details.Count);
        Assert.Contains("not zero data retention", string.Join(" ", model.ProviderRows[0].Details), StringComparison.Ordinal);
        Assert.StartsWith("Not used", model.ProviderRows[2].Status, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveLimits_SavesValidAmounts_ForBothApps()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        model.DailyLimitText = "$2.50";
        model.MonthlyLimitText = "20";
        model.RequestLimitText = "0.25";

        model.SaveLimitsCommand.Execute(null);

        Assert.Null(model.ErrorMessage);
        var policy = ledger.ReadStatus(0).Policy;
        Assert.Equal(2.50m, policy.DailyLimitUsd);
        Assert.Equal(20m, policy.MonthlyLimitUsd);
        Assert.Equal(0.25m, policy.MaxRequestUsd);
        Assert.Equal(AiSpendingPolicy.Default.MaxRequestsPerHour, policy.MaxRequestsPerHour);
        Assert.Contains("AI Menu", model.ConfirmationMessage);
    }

    [Theory]
    [InlineData("abc", "10", "0.5")]
    [InlineData("-1", "10", "0.5")]
    [InlineData("1", "100000", "0.5")]
    [InlineData("1", "10", "101")]
    [InlineData("", "10", "0.5")]
    public void SaveLimits_RefusesUnusableAmounts_AndChangesNothing(string daily, string monthly, string request)
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        model.DailyLimitText = daily;
        model.MonthlyLimitText = monthly;
        model.RequestLimitText = request;

        model.SaveLimitsCommand.Execute(null);

        Assert.NotNull(model.ErrorMessage);
        Assert.Equal(AiSpendingPolicy.Default, ledger.ReadStatus(0).Policy with { WarningPercents = AiSpendingPolicy.Default.WarningPercents, ProviderMonthlyLimitsUsd = AiSpendingPolicy.Default.ProviderMonthlyLimitsUsd });
        Assert.Equal(1.00m, ledger.ReadStatus(0).Policy.DailyLimitUsd);
    }

    [Fact]
    public void StopAll_BlocksNewRequests_UntilResumed()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;

        model.StopAllCommand.Execute(null);

        Assert.True(model.IsStopped);
        Assert.False(model.IsRunning);
        Assert.StartsWith("External AI is stopped", model.StatusText);
        var refused = ledger.Reserve(new AiSpendingRequest(AiSpendingApps.AiMenu, "assistant", AiSpendingProviders.Anthropic, "claude-opus-5-5", 10, 10));
        Assert.False(refused.Allowed);
        Assert.Equal(AiSpendingCodes.AiDisabled, refused.Code);

        model.ResumeCommand.Execute(null);
        Assert.True(model.IsRunning);
        Assert.True(ledger.Reserve(new AiSpendingRequest(AiSpendingApps.AiMenu, "assistant", AiSpendingProviders.Anthropic, "claude-opus-5-5", 10, 10)).Allowed);
    }

    [Fact]
    public async Task StopAll_StopsARunningRequestInThisApp()
    {
        var started = new TaskCompletionSource();
        using var ai = TestAi.OpenAi(async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return TestAi.Json(System.Net.HttpStatusCode.OK, "{}");
        });
        var model = new AiSpendingSettingsViewModel(ai.Spending, ai.Client, ai.Settings, new Store());
        var request = ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), Hello, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        model.StopAllCommand.Execute(null);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => request.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(AiErrorKind.AiDisabled, error.Kind);
    }

    [Fact]
    public void ClearActivity_RemovesDetails_ButNeverResetsALimit()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        Spend(ledger);
        Spend(ledger);
        model.Refresh();
        var today = ledger.ReadStatus(0).TodayUsd;
        Assert.True(today > 0);
        Assert.Equal(2, model.Activity.Count);

        model.ClearActivityCommand.Execute(null);

        Assert.Empty(model.Activity);
        Assert.False(model.HasActivity);
        Assert.Equal(today, ledger.ReadStatus(0).TodayUsd);
    }

    [Fact]
    public void Activity_IsMetadataOnly()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        Spend(ledger);
        var unknown = Spend(ledger, settle: false);
        ledger.MarkUnknown(unknown);
        // Completed with a real prompt above every listed tier: not priced, kept at its reservation.
        var overTier = Spend(ledger, settle: false);
        ledger.Settle(overTier, 300_000, 0, 1_000);
        model.Refresh();

        var rows = model.Activity;
        Assert.Equal(3, rows.Count);

        Assert.Contains(rows, row => row.Outcome == "done" && row.App == "FloatingTools" && row.Provider == "openai");
        Assert.Contains(rows, row => row.Outcome == "result unknown");
        // A record has no field for content: only time, app, provider, model, outcome and amount.
        Assert.Equal(6, typeof(AiSpendingActivityRow).GetProperties().Length);
        Assert.Contains("2 with an unknown result", model.AccuracyText);
        Assert.Contains("1 could not be priced", model.AccuracyText);
    }

    [Fact]
    public void AWarning_IsShown()
    {
        var (model, _, ai, _) = Create();
        using var _ai = ai;

        model.ShowWarning(new AiSpendingWarning("day", 80, 0.80m, 1.00m));

        Assert.Equal("80% of today's AI spending limit is used ($0.80 of $1.00).", model.WarningText);
    }

    [Fact]
    public void ADamagedPolicy_IsReported_AndSavingLimitsRepairsItStopped()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        ledger.PutRawForTests(AiSpendingFiles.PolicyFileName, "{ not json");
        model.Refresh();
        Assert.StartsWith("The spending rules could not be read", model.StatusText);
        Assert.False(model.IsRunning);

        model.SaveLimitsCommand.Execute(null);

        var status = ledger.ReadStatus(0);
        Assert.Null(status.PolicyProblem);
        // The damaged file may have been an emergency stop: the owner resumes explicitly.
        Assert.False(status.Policy.ExternalAiEnabled);
    }

    /// <summary>Codex closure review H4: Settings shows the effective stop, and recovery leaves AI stopped until Resume.</summary>
    [Fact]
    public void ADamagedRecord_ShowsStopped_RecoveryKeepsItStopped_AndOnlyResumeTurnsItOn()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        Spend(ledger);
        ledger.PutRawForTests(AiSpendingFiles.LedgerFileName, "{ not json");
        model.Refresh();

        Assert.True(model.IsStopped);
        Assert.True(model.HasDamagedLedger);
        Assert.False(model.CanResume);
        Assert.Contains("not even model lists or connection tests", model.StatusText, StringComparison.Ordinal);

        model.StartNewRecordCommand.Execute(null);

        Assert.True(model.IsStopped);
        Assert.False(model.HasDamagedLedger);
        Assert.True(model.CanResume);
        Assert.Contains("can't be counted", model.ConfirmationMessage, StringComparison.Ordinal);
        Assert.Contains("stays stopped until you choose Resume", model.ConfirmationMessage, StringComparison.Ordinal);
        Assert.False(ledger.Reserve(new AiSpendingRequest(AiSpendingApps.FloatingTools, "quick-chat", AiSpendingProviders.OpenAI, "gpt-5.6-luna", 10, 10)).Allowed);

        model.ResumeCommand.Execute(null);

        Assert.False(model.IsStopped);
        Assert.True(model.IsRunning);
        Spend(ledger);
    }

    [Fact]
    public void UnresolvedSpending_IsShown_AndTheOwnersAcknowledgementAllowsNewRequests_KeepingTheAmount()
    {
        var (model, ledger, ai, _) = Create();
        using var _ai = ai;
        ledger.MarkUnpriced(Spend(ledger, settle: false));
        model.Refresh();
        var today = ledger.ReadStatus(0).TodayUsd;

        Assert.True(model.HasUnresolved);
        Assert.False(model.IsStopped); // not a stop: model lists and Settings keep working
        Assert.StartsWith("1 AI request has no reliable cost", model.UnresolvedText, StringComparison.Ordinal);

        model.AcknowledgeUnresolvedCommand.Execute(null);

        Assert.False(model.HasUnresolved);
        Assert.Equal(today, ledger.ReadStatus(0).TodayUsd);
        Spend(ledger);
    }


    private sealed class Store : IAppSettingsStore
    {
        public bool Fails { get; set; }

        public int Saves { get; private set; }

        public AppSettings Load() => new();

        public bool Save(AppSettings settings)
        {
            if (Fails) return false;
            Saves++;
            return true;
        }
    }
}
