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
public sealed partial class AiProviderPrivacyRow : ObservableObject
{
    private readonly AiProviderPrivacyInfo? _info;

    public AiProviderPrivacyRow(string provider, string status, IReadOnlyList<string> details, string source, string checkedOn)
    {
        Provider = provider;
        _status = status;
        _details = details;
        Source = source;
        CheckedOn = checkedOn;
        _checkedText = SettingsStrings.English.CheckedOn(checkedOn);
        _detailsName = SettingsStrings.English.ProviderTermsName(provider);
    }

    internal AiProviderPrivacyRow(AiProviderPrivacyInfo info, string provider)
        : this(provider, info.Status,
            [info.Training, info.Retention, info.AbuseMonitoring, info.Caching, info.AccountConfiguration, info.Eligibility, info.WhatFloatingToolsSets],
            info.Source, info.CheckedOn)
    {
        _info = info;
        Id = info.Provider;
    }

    public string Provider { get; }

    /// <summary>Which provider (Settings search and links find its row by it).</summary>
    public AiProviderId? Id { get; init; }

    /// <summary>Used or not, and why not.</summary>
    [ObservableProperty]
    private string _status;

    [ObservableProperty]
    private IReadOnlyList<string> _details;

    public string Source { get; }

    public string CheckedOn { get; }

    [ObservableProperty]
    private string _checkedText;

    [ObservableProperty]
    private string _detailsName;

    internal void UseText(SettingsStrings text)
    {
        CheckedText = text.CheckedOn(CheckedOn);
        DetailsName = text.ProviderTermsName(Provider);
        if (_info is null) return;
        Status = text.ProviderPrivacyStatus(_info);
        Details = text.ProviderPrivacyDetails(_info);
    }
}

/// <summary>
/// Settings → AI spending &amp; privacy: the spending limits FloatingTools and AI Menu share, what has been
/// counted, the emergency stop, recent AI activity (metadata only), the providers' published data
/// handling and the Gemini paid-project confirmation. Only the owner changes these, here or in AI
/// Menu's Settings; no assistant, model or request can.
/// </summary>
public sealed partial class AiSpendingSettingsViewModel : ObservableObject, ISettingsText
{
    public const int RecentRows = 20;

    private readonly AiSpendingLedger _ledger;
    private readonly IAiClient _client;
    private readonly AppSettings _settings;
    private readonly IAppSettingsStore _store;
    private readonly TimeProvider _time;
    private AiSpendingStatus _status;
    private SettingsStrings _text = SettingsStrings.English;
    private Func<SettingsStrings, string?>? _confirmation;
    private Func<SettingsStrings, string?>? _error;
    private AiSpendingWarning? _warning;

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

    /// <summary>The last message came from Save limits, so it is shown under that button rather than at the top.</summary>
    [ObservableProperty]
    private bool _isLimitsFeedback;

    private (string Daily, string Monthly, string Request) _shownLimits = ("", "", "");

    public AiSpendingSettingsViewModel(AiSpendingLedger ledger, IAiClient client, AppSettings settings, IAppSettingsStore store, TimeProvider? time = null)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _time = time ?? TimeProvider.System;
        _status = _ledger.ReadStatus(RecentRows);
        ShowLimits(_status.Policy);
        ProviderRows = [.. AiProviderPrivacy.Info.Select(info => new AiProviderPrivacyRow(info, ProviderName(info.Provider)))];
    }

    /// <summary>Shows everything here in a language; the limits being typed are kept as they are.</summary>
    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        foreach (var row in ProviderRows) row.UseText(_text);
        ConfirmationMessage = _confirmation?.Invoke(_text);
        ErrorMessage = _error?.Invoke(_text);
        WarningText = _warning is null ? null : WarningFor(_warning);
        Refresh();
    }

    // Messages are kept as words to say, so a language change says them again in the new language.
    private void Say(Func<SettingsStrings, string?>? confirmation, Func<SettingsStrings, string?>? error)
    {
        _confirmation = confirmation;
        _error = error;
        ConfirmationMessage = confirmation?.Invoke(_text);
        ErrorMessage = error?.Invoke(_text);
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

    public string UnresolvedText => _text.SpendingUnresolved(_status.Unresolved);

    public bool HasActivity => Activity.Count > 0;

    public string StatusText
    {
        get
        {
            if (_status.PolicyProblem is not null) return _text.PolicyUnreadable;
            if (_status.LedgerProblem == "busy") return _text.LedgerBusy;
            if (_status.LedgerProblem is not null) return _text.LedgerUnreadable;
            if (_status.Inconsistency is not null) return _text.RecordsInconsistent;
            var policy = _status.Policy;
            var text = IsStopped
                ? _text.AiStoppedStatus
                : _text.SpendingStatus(Usd(_status.TodayUsd), Usd(policy.DailyLimitUsd), Usd(_status.MonthUsd), Usd(policy.MonthlyLimitUsd), _status.RequestsLastHour);
            if (_status.ActiveRequests > 0) text += _text.RunningNow(_status.ActiveRequests);
            return text;
        }
    }

    /// <summary>What the counted amounts include, so an estimate is never mistaken for a bill.</summary>
    public string AccuracyText
    {
        get
        {
            var text = _text.AccuracyIntro;
            if (_status.UnknownThisMonth > 0) text += _text.UnknownThisMonth(_status.UnknownThisMonth);
            if (_status.UnpricedThisMonth > 0) text += _text.UnpricedThisMonth(_status.UnpricedThisMonth);
            text += _text.UnlistedModels;
            if (PriceListWarning is { } stale) text += " " + stale;

            return text;
        }
    }

    /// <summary>
    /// The price list is too old, so no external AI request is sent: always shown, never only
    /// inside the collapsed explanation of the amounts.
    /// </summary>
    public string? PriceListWarning => AiPriceTable.IsStale(_time.GetUtcNow())
        ? _text.PriceListStale(AiPriceTable.RetrievedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), AiPriceTable.StaleAfterDays)
        : null;

    /// <summary>A limit box differs from the saved limit. Save stays available: an unreadable policy is fixed by saving the limits shown.</summary>
    public bool HasUnsavedLimits => (DailyLimitText.Trim(), MonthlyLimitText.Trim(), RequestLimitText.Trim()) != _shownLimits;

    partial void OnDailyLimitTextChanged(string value) => OnPropertyChanged(nameof(HasUnsavedLimits));

    partial void OnMonthlyLimitTextChanged(string value) => OnPropertyChanged(nameof(HasUnsavedLimits));

    partial void OnRequestLimitTextChanged(string value) => OnPropertyChanged(nameof(HasUnsavedLimits));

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
            _text.Outcome(entry.State),
            entry.State == AiSpendingStates.Released ? "—" : Usd(entry.ChargedUsd)))];
        OnPropertyChanged(nameof(Activity));
        OnPropertyChanged(nameof(HasActivity));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AccuracyText));
        OnPropertyChanged(nameof(PriceListWarning));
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
        _warning = warning;
        WarningText = WarningFor(warning);
        Refresh();
    }

    private string WarningFor(AiSpendingWarning warning) =>
        _text.SpendingWarning(warning.Period == "day", warning.Percent, Usd(warning.ChargedUsd), Usd(warning.LimitUsd));

    [RelayCommand]
    private void SaveLimits()
    {
        IsLimitsFeedback = true;
        if (!TryParse(DailyLimitText, out var daily) || !TryParse(MonthlyLimitText, out var monthly) || !TryParse(RequestLimitText, out var request))
        {
            Say(null, text => text.EnterLimits);
            return;
        }

        // Checked here for the message; the ledger checks again and changes only these three
        // amounts, under its lock, so a save never undoes a stop pressed meanwhile in either app.
        var policy = AiSpendingPolicy.Default with { DailyLimitUsd = daily, MonthlyLimitUsd = monthly, MaxRequestUsd = request };
        if (policy.Problem() is { } problem)
        {
            Say(null, text => text.LimitsNotUsable(problem, AiSpendingPolicy.MaxDailyLimitUsd, AiSpendingPolicy.MaxMonthlyLimitUsd, AiSpendingPolicy.MaxRequestLimitUsd));
            return;
        }

        var before = _ledger.ReadStatus(0);
        var wasUnreadable = before.PolicyProblem is not null || before.Inconsistency is not null;
        Run(() => _ledger.SaveLimits(daily, monthly, request), wasUnreadable
            ? text => text.LimitsSavedStopped
            : text => text.LimitsSaved, limits: true);
        ShowLimits(_ledger.ReadStatus(0).Policy);
    }

    /// <summary>The emergency stop: running requests in this app stop now, AI Menu's as soon as it sees the change.</summary>
    [RelayCommand]
    private void StopAll()
    {
        _client.StopAll();
        Run(_ledger.Stop, text => text.AiStopped);
    }

    [RelayCommand]
    private void Resume() => Run(_ledger.Resume, text => text.AiResumed);

    /// <summary>The owner's acknowledgement of unresolved costs: they keep counting; new requests may be sent again.</summary>
    [RelayCommand]
    private void AcknowledgeUnresolved() => Run(_ledger.AcknowledgeUnresolved, text => text.Acknowledged);

    /// <summary>Removes request details; the amounts already counted stay, so no limit is reset.</summary>
    [RelayCommand]
    private void ClearActivity() => Run(_ledger.ClearHistory, text => text.ActivityCleared);

    [RelayCommand]
    private void StartNewRecord()
    {
        string? kept = null;
        Run(() => kept = _ledger.StartNewLedgerAfterDamage(), null);
        if (ErrorMessage is null)
        {
            var file = kept is { Length: > 0 } ? Path.GetFileName(kept) : kept;
            Say(file switch
            {
                null => text => text.RecordWasReadable,
                "" => text => text.NewRecordMissing,
                _ => text => text.NewRecordKept(file),
            }, null);
        }
    }

    /// <summary>Runs an owner action; its outcome is shown under Save limits (limits) or under the state actions.</summary>
    private void Run(Action action, Func<SettingsStrings, string?>? done, bool limits = false)
    {
        IsLimitsFeedback = limits;
        try
        {
            action();
            Say(done, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Say(null, exception is InvalidOperationException
                ? text => text.RecoverFirst
                : text => text.SpendingFilesUnchanged);
        }

        Refresh();
    }

    private void ShowLimits(AiSpendingPolicy policy)
    {
        DailyLimitText = Amount(policy.DailyLimitUsd);
        MonthlyLimitText = Amount(policy.MonthlyLimitUsd);
        RequestLimitText = Amount(policy.MaxRequestUsd);
        _shownLimits = (DailyLimitText, MonthlyLimitText, RequestLimitText);
        OnPropertyChanged(nameof(HasUnsavedLimits));
    }

    private static bool TryParse(string? text, out decimal amount)
    {
        var trimmed = (text ?? "").Trim().TrimStart('$').Trim();
        return decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out amount)
               || decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.CurrentCulture, out amount);
    }

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Usd(decimal value) => "$" + value.ToString(value is > 0 and < 0.01m ? "0.0000" : "0.00", CultureInfo.InvariantCulture);

    private static string ProviderName(AiProviderId provider) => provider switch
    {
        AiProviderId.OpenAI => "OpenAI",
        AiProviderId.Anthropic => "Anthropic",
        AiProviderId.Gemini => "Google Gemini",
        _ => provider.ToString()
    };
}
