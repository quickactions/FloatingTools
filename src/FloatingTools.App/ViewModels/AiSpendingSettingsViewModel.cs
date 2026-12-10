using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.App.ViewModels;

/// <summary>One recent AI request, as the spending record keeps it: never its content.</summary>
public sealed record AiSpendingActivityRow(string When, string App, string Provider, string Model, string Outcome, string Amount);

/// <summary>One provider's published data handling, as shown in Settings.</summary>
public sealed record AiProviderPrivacyRow(string Provider, string Status, IReadOnlyList<string> Details, string Source, string CheckedOn);

/// <summary>
/// Settings → AI spending &amp; privacy: the spending limits FloatingTools and AI Menu share, what has been
/// counted, the emergency stop, recent AI activity (metadata only), the providers' published data
/// handling and the Gemini paid-project confirmation. Only the owner changes these, here or in AI
/// Menu's Settings; no assistant, model or request can.
/// </summary>
public sealed partial class AiSpendingSettingsViewModel : ObservableObject
{
    public const int RecentRows = 20;

    private readonly AiSpendingLedger _ledger;
    private readonly IAiClient _client;
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _store;
    private readonly TimeProvider _time;
    private AiSpendingStatus _status;

    [ObservableProperty]
    private string _dailyLimitText = "";

    [ObservableProperty]
    private string _monthlyLimitText = "";

    [ObservableProperty]
    private string _requestLimitText = "";

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _confirmationMessage;

    [ObservableProperty]
    private string? _warningText;

    public AiSpendingSettingsViewModel(AiSpendingLedger ledger, IAiClient client, AppSettings settings, IAppSettingsStore store, TimeProvider? time = null)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? TimeProvider.System;
        _status = _ledger.ReadStatus(RecentRows);
        ShowLimits(_status.Policy);
        ProviderRows = [.. AiProviderPrivacy.Info.Select(info => new AiProviderPrivacyRow(
            ProviderName(info.Provider), info.Status,
            [info.Training, info.Retention, info.AbuseMonitoring, info.Caching, info.AccountConfiguration, info.Eligibility, info.WhatFloatingToolsSets],
            info.Source, info.CheckedOn))];
    }

    public IReadOnlyList<AiProviderPrivacyRow> ProviderRows { get; }

    public IReadOnlyList<AiSpendingActivityRow> Activity { get; private set; } = [];

    /// <summary>Effectively stopped: by the owner, or because the record needs recovery (the same test every request uses).</summary>
    public bool IsStopped => _status.Stopped;

    /// <summary>The owner's Stop is offered while their own switch is on (also over a damaged record).</summary>
    public bool IsRunning => _status.Policy.ExternalAiEnabled && _status.PolicyProblem is null;

    /// <summary>Resume is offered only once the owner stopped and both files are readable and consistent (recovery never resumes by itself).</summary>
    public bool CanResume => !_status.Policy.ExternalAiEnabled && _status.PolicyProblem is null && _status.LedgerProblem is null
        && _status.Inconsistency is null;

    public bool HasDamagedLedger => _status.LedgerProblem is { } problem && problem != "busy";

    /// <summary>Requests whose cost could not be worked out or recorded reliably, awaiting the owner's acknowledgement.</summary>
    public bool HasUnresolved => _status.Unresolved > 0 && _status.LedgerProblem is null;

    public string UnresolvedText => _status.Unresolved == 1
        ? "1 AI request has no reliable cost (the provider gave no token counts, the prompt was longer than any listed price, or its result could not be saved, for example because the app closed while it ran). It is counted at a cautious amount; your provider's bill may differ. No new AI request is sent until you acknowledge this."
        : $"{_status.Unresolved} AI requests have no reliable cost (the provider gave no token counts, the prompt was longer than any listed price, or their result could not be saved, for example because the app closed while they ran). They are counted at cautious amounts; your provider's bill may differ. No new AI request is sent until you acknowledge this.";

    public bool HasActivity => Activity.Count > 0;

    public string StatusText
    {
        get
        {
            if (_status.PolicyProblem is not null)
                return "The spending rules could not be read, so no AI request is sent. Save the limits below to fix them (they are saved with AI stopped), then choose Resume.";
            if (_status.LedgerProblem == "busy") return "The AI spending record is busy. It is shown again in a moment.";
            if (_status.LedgerProblem is not null)
                return "The AI spending record is missing or could not be read, so no AI request is sent, not even model lists or connection tests. Start a new record below (a damaged file is kept). AI then stays stopped until you choose Resume.";
            if (_status.Inconsistency is not null)
                return "The spending rules are older than the spending record (for example restored from a copy), so no AI request is sent. Save the limits below (they are saved with AI stopped), then choose Resume.";
            var policy = _status.Policy;
            var text = IsStopped
                ? "External AI is stopped in FloatingTools and AI Menu. Nothing is sent until you resume it."
                : $"Today {Usd(_status.TodayUsd)} of {Usd(policy.DailyLimitUsd)}. This month {Usd(_status.MonthUsd)} of {Usd(policy.MonthlyLimitUsd)}. " +
                  $"{_status.RequestsLastHour} request{(_status.RequestsLastHour == 1 ? "" : "s")} in the last hour.";
            if (_status.ActiveRequests > 0) text += $" {_status.ActiveRequests} running now.";
            return text;
        }
    }

    /// <summary>What the counted amounts include, so an estimate is never mistaken for a bill.</summary>
    public string AccuracyText
    {
        get
        {
            var text = "Amounts are FloatingTools' and AI Menu's estimates from token counts and published prices, not your provider's bill. " +
                       "A request whose result is unknown counts at its full reserved amount.";
            if (_status.UnknownThisMonth > 0) text += $" This month: {_status.UnknownThisMonth} with an unknown result.";
            if (_status.UnpricedThisMonth > 0) text += $" {_status.UnpricedThisMonth} could not be priced (a longer prompt than any listed price, or recorded by an older version) and count at their full reserved amount; your provider's bill may be higher.";
            text += " A model without a listed price is not used, because its cost cannot be limited.";
            if (AiPriceTable.IsStale(_time.GetUtcNow()))
                text += $" The price list is from {AiPriceTable.RetrievedOn:yyyy-MM-dd}, more than {AiPriceTable.StaleAfterDays} days ago, so no external AI request is sent until the app is updated.";

            return text;
        }
    }

    /// <summary>Reads the shared record again (after a change here, in AI Menu or by a request).</summary>
    public void Refresh()
    {
        _status = _ledger.ReadStatus(RecentRows);
        var local = TimeZoneInfo.Local;
        Activity = [.. _status.Recent.Select(entry => new AiSpendingActivityRow(
            TimeZoneInfo.ConvertTime(entry.Started, local).ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
            entry.App == AiSpendingApps.AiMenu ? "AI Menu" : "FloatingTools",
            entry.Provider,
            entry.Model,
            Outcome(entry.State),
            entry.State == AiSpendingStates.Released ? "—" : Usd(entry.ChargedUsd)))];
        OnPropertyChanged(nameof(Activity));
        OnPropertyChanged(nameof(HasActivity));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AccuracyText));
        OnPropertyChanged(nameof(IsStopped));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(HasDamagedLedger));
        OnPropertyChanged(nameof(HasUnresolved));
        OnPropertyChanged(nameof(UnresolvedText));
    }

    /// <summary>A spending warning from a request (50, 80 or 100 percent of a limit).</summary>
    public void ShowWarning(AiSpendingWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        var period = warning.Period == "day" ? "today's" : "this month's";
        WarningText = $"{warning.Percent}% of {period} AI spending limit is used ({Usd(warning.ChargedUsd)} of {Usd(warning.LimitUsd)}).";
        Refresh();
    }

    [RelayCommand]
    private void SaveLimits()
    {
        if (!TryParse(DailyLimitText, out var daily) || !TryParse(MonthlyLimitText, out var monthly) || !TryParse(RequestLimitText, out var request))
        {
            ErrorMessage = "Enter each limit as an amount in US dollars, for example 1.50.";
            return;
        }

        // Checked here for the message; the ledger checks again and changes only these three
        // amounts, under its lock, so a save never undoes a stop pressed meanwhile in either app.
        var policy = AiSpendingPolicy.Default with { DailyLimitUsd = daily, MonthlyLimitUsd = monthly, MaxRequestUsd = request };
        if (policy.Problem() is { } problem)
        {
            ErrorMessage = Plain(problem);
            return;
        }

        var before = _ledger.ReadStatus(0);
        var wasUnreadable = before.PolicyProblem is not null || before.Inconsistency is not null;
        Run(() => _ledger.SaveLimits(daily, monthly, request), wasUnreadable
            ? "Limits saved. External AI stays stopped until you choose Resume."
            : "Limits saved. They apply to FloatingTools and AI Menu.");
        ShowLimits(_ledger.ReadStatus(0).Policy);
    }

    /// <summary>The emergency stop: running requests in this app stop now, AI Menu's as soon as it sees the change.</summary>
    [RelayCommand]
    private void StopAll()
    {
        _client.StopAll();
        Run(_ledger.Stop, "External AI is stopped in FloatingTools and AI Menu.");
    }

    [RelayCommand]
    private void Resume() => Run(_ledger.Resume, "External AI is on again, within your limits.");

    /// <summary>The owner's acknowledgement of unresolved costs: they keep counting; new requests may be sent again.</summary>
    [RelayCommand]
    private void AcknowledgeUnresolved() => Run(_ledger.AcknowledgeUnresolved,
        "Acknowledged. Those requests still count at their cautious amounts; new AI requests may be sent again.");

    /// <summary>Removes request details; the amounts already counted stay, so no limit is reset.</summary>
    [RelayCommand]
    private void ClearActivity() => Run(_ledger.ClearHistory, "Activity cleared. Amounts already counted still apply to the limits.");

    [RelayCommand]
    private void StartNewRecord()
    {
        string? kept = null;
        Run(() => kept = _ledger.StartNewLedgerAfterDamage(), null);
        if (ErrorMessage is null)
            ConfirmationMessage = kept switch
            {
                null => "The record was readable, so nothing changed.",
                "" => "A new record was started. The previous one was missing, so the amounts it held can't be counted: today's and this month's totals start again from zero. External AI stays stopped until you choose Resume.",
                _ => "A new record was started. The damaged file was kept beside it (" + Path.GetFileName(kept) + "), but the amounts it held can't be counted: today's and this month's totals start again from zero. External AI stays stopped until you choose Resume.",
            };
    }

    private void Run(Action action, string? done)
    {
        try
        {
            action();
            ErrorMessage = null;
            ConfirmationMessage = done;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            ErrorMessage = exception is InvalidOperationException
                ? "Recover the spending record first: save valid limits, or start a new record."
                : "The AI spending files could not be changed. Nothing changed. Try again.";
            ConfirmationMessage = null;
        }

        Refresh();
    }

    private void ShowLimits(AiSpendingPolicy policy)
    {
        DailyLimitText = Amount(policy.DailyLimitUsd);
        MonthlyLimitText = Amount(policy.MonthlyLimitUsd);
        RequestLimitText = Amount(policy.MaxRequestUsd);
    }

    private static bool TryParse(string? text, out decimal amount)
    {
        var trimmed = (text ?? "").Trim().TrimStart('$').Trim();
        return decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out amount)
               || decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.CurrentCulture, out amount);
    }

    private static string Plain(string problem) =>
        $"Those limits can't be used: {problem}. A day's limit can be up to ${AiSpendingPolicy.MaxDailyLimitUsd:0}, a month's up to ${AiSpendingPolicy.MaxMonthlyLimitUsd:0} and one request's up to ${AiSpendingPolicy.MaxRequestLimitUsd:0}. A limit of 0 blocks every request.";

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Usd(decimal value) => "$" + value.ToString(value is > 0 and < 0.01m ? "0.0000" : "0.00", CultureInfo.InvariantCulture);

    private static string Outcome(string state) => state switch
    {
        AiSpendingStates.Settled => "done",
        AiSpendingStates.Released => "not charged",
        AiSpendingStates.Unknown => "result unknown",
        AiSpendingStates.Reserved => "running",
        _ => state
    };

    private static string ProviderName(AiProviderId provider) => provider switch
    {
        AiProviderId.OpenAI => "OpenAI",
        AiProviderId.Anthropic => "Anthropic",
        AiProviderId.Gemini => "Google Gemini",
        _ => provider.ToString()
    };
}
