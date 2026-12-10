// AI spending ledger shared by FloatingTools and Adaptive AI Menu.
// Both repositories carry this file. Keep the two copies identical apart from the namespace
// line: a test in each repository pins the hash of the rest. The file format and the rules are
// documented in docs/ai-spending.md (both repositories).
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloatingTools.App.Services.Ai.Spending;

/// <summary>Where the shared spending files live, and the name of the lock both apps take.</summary>
public static class AiSpendingFiles
{
    /// <summary>Points both apps at another spending folder (tests, a portable setup).</summary>
    public const string RootVariable = "AI_SPENDING_ROOT";

    /// <summary>FloatingTools' test-isolation variable: a test data folder gets its own spending folder too.</summary>
    public const string FloatingToolsDataRootVariable = "FLOATINGTOOLS_DATA_ROOT";

    public const string PolicyFileName = "policy.json";
    public const string LedgerFileName = "ledger.json";

    /// <summary>
    /// <c>AI_SPENDING_ROOT</c> when set; otherwise <c>{FLOATINGTOOLS_DATA_ROOT}\ai-spending</c> when that
    /// is set; otherwise <c>%LOCALAPPDATA%\AiSpending</c>. Both apps resolve it the same way, so a
    /// request is counted once, in one ledger, whichever app makes it.
    /// </summary>
    public static string DefaultRoot()
    {
        var explicitRoot = Environment.GetEnvironmentVariable(RootVariable);
        if (!string.IsNullOrWhiteSpace(explicitRoot)) return Path.GetFullPath(explicitRoot);
        var dataRoot = Environment.GetEnvironmentVariable(FloatingToolsDataRootVariable);
        if (!string.IsNullOrWhiteSpace(dataRoot)) return Path.Combine(Path.GetFullPath(dataRoot), "ai-spending");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiSpending");
    }

    /// <summary>
    /// A small file beside the spending folder, written with its first file, that records that a
    /// spending record existed there. When the folder or both its files are later missing (deleted
    /// or lost), that is damage, not a first use: AI stays stopped until the owner recovers in
    /// Settings, instead of the defaults coming back with AI on. Null for a drive's root folder.
    /// </summary>
    public static string? InUseMarker(string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var parent = Path.GetDirectoryName(full);
        return parent is null ? null : Path.Combine(parent, Path.GetFileName(full) + ".in-use");
    }

    /// <summary>The session-local mutex both apps hold around every read-modify-write of the folder.</summary>
    public static string MutexName(string root)
    {
        var normalized = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        return @"Local\AiSpending-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }
}

/// <summary>Provider names as the ledger writes them.</summary>
public static class AiSpendingProviders
{
    public const string OpenAI = "openai";
    public const string Anthropic = "anthropic";
    public const string Gemini = "gemini";

    /// <summary>An OpenAI-compatible endpoint (AI Menu): its prices are not known.</summary>
    public const string Compatible = "compatible";

    public static readonly IReadOnlyList<string> All = [OpenAI, Anthropic, Gemini, Compatible];
}

/// <summary>Which app made a request.</summary>
public static class AiSpendingApps
{
    public const string FloatingTools = "floatingtools";
    public const string AiMenu = "aimenu";
}

/// <summary>
/// The owner's spending rules, in <c>policy.json</c>. Every limit is finite: there is no
/// "unlimited" value. These defaults apply only on first use, when neither shared file exists
/// yet; both files are then created together. From then on a missing, unreadable or invalid
/// policy blocks every request (fail closed) until the owner saves the limits again, which are
/// saved with external AI stopped, and then chooses Resume. Only the owner changes it, in
/// Settings: neither app's assistant can. Saving limits never changes the stop.
/// </summary>
public sealed record AiSpendingPolicy
{
    public const int CurrentVersion = 1;
    public const decimal MaxDailyLimitUsd = 1_000m;
    public const decimal MaxMonthlyLimitUsd = 10_000m;
    public const decimal MaxRequestLimitUsd = 100m;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>False: the emergency stop. No request goes to any AI provider from either app.</summary>
    public bool ExternalAiEnabled { get; init; } = true;

    /// <summary>
    /// Raised by one each time the emergency stop is pressed, and never lowered by Resume. A
    /// request started under an older value was running when a stop was pressed, even if AI was
    /// resumed before an app looked: each app stops its running requests when it sees the value move.
    /// </summary>
    public long StopGeneration { get; init; }

    public decimal DailyLimitUsd { get; init; } = 1.00m;

    public decimal MonthlyLimitUsd { get; init; } = 10.00m;

    /// <summary>The most one request may reserve (its worst case: estimated input plus its whole output limit).</summary>
    public decimal MaxRequestUsd { get; init; } = 0.50m;

    /// <summary>Requests started in any 60 minutes, both apps together, whatever their outcome.</summary>
    public int MaxRequestsPerHour { get; init; } = 120;

    /// <summary>Requests in flight at once, both apps together.</summary>
    public int MaxConcurrentRequests { get; init; } = 4;

    /// <summary>Percent of the daily or monthly limit at which the owner is told, once per period.</summary>
    public IReadOnlyList<int> WarningPercents { get; init; } = [50, 80, 100];

    /// <summary>Optional monthly limits per provider (<see cref="AiSpendingProviders"/> names).</summary>
    public IReadOnlyDictionary<string, decimal> ProviderMonthlyLimitsUsd { get; init; } = new Dictionary<string, decimal>();

    public static AiSpendingPolicy Default { get; } = new();

    /// <summary>Null when every value is usable; otherwise what is wrong (English, for logs and Settings).</summary>
    public string? Problem()
    {
        if (Version != CurrentVersion) return "unsupported policy version";
        if (StopGeneration < 0) return "stop generation invalid";
        if (DailyLimitUsd is < 0 or > MaxDailyLimitUsd) return "daily limit out of range";
        if (MonthlyLimitUsd is < 0 or > MaxMonthlyLimitUsd) return "monthly limit out of range";
        if (MaxRequestUsd is < 0 or > MaxRequestLimitUsd) return "per-request limit out of range";
        if (MaxRequestsPerHour is < 1 or > 3_600) return "hourly request limit out of range";
        if (MaxConcurrentRequests is < 1 or > 16) return "concurrent request limit out of range";
        if (WarningPercents is null || WarningPercents.Count > 5) return "warning thresholds invalid";
        for (var index = 0; index < WarningPercents.Count; index++)
        {
            if (WarningPercents[index] is < 1 or > 100) return "warning thresholds invalid";
            if (index > 0 && WarningPercents[index] <= WarningPercents[index - 1]) return "warning thresholds invalid";
        }

        if (ProviderMonthlyLimitsUsd is null) return "provider limits invalid";
        foreach (var (provider, limit) in ProviderMonthlyLimitsUsd)
        {
            if (!AiSpendingProviders.All.Contains(provider, StringComparer.Ordinal)) return "unknown provider limit";
            if (limit is < 0 or > MaxMonthlyLimitUsd) return "provider limit out of range";
        }

        return null;
    }
}

/// <summary>One request in the ledger. Never holds a prompt, a reply, content or a credential.</summary>
public sealed record AiSpendingEntry
{
    public string Id { get; init; } = "";
    public string App { get; init; } = "";

    /// <summary>The tool or purpose ("quick_chat", "translation", "assistant"...).</summary>
    public string Tool { get; init; } = "";
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    public DateTimeOffset Started { get; init; }

    /// <summary>The local calendar day the request started (yyyy-MM-dd); the month is its first 7 characters.</summary>
    public string Day { get; init; } = "";

    /// <summary><see cref="AiSpendingStates"/>.</summary>
    public string State { get; init; } = AiSpendingStates.Reserved;
    public DateTimeOffset? Ended { get; init; }
    public decimal ReservedUsd { get; init; }

    /// <summary>The cost from the provider's own token counts (settled entries only).</summary>
    public decimal? CostUsd { get; init; }
    public long EstimatedInputTokens { get; init; }
    public long MaxOutputTokens { get; init; }
    public long? InputTokens { get; init; }
    public long? CachedInputTokens { get; init; }

    /// <summary>Prompt tokens the provider reported as written to its cache (charged at the cache-write price).</summary>
    public long? CacheWriteTokens { get; init; }
    public long? OutputTokens { get; init; }

    /// <summary>
    /// False: the cost could not be computed from the price table (an entry recorded by an older
    /// version, or a completed request whose real prompt was above every listed tier). Such an entry
    /// counts its whole reservation. New requests without a listed price are refused, never reserved.
    /// </summary>
    public bool Priced { get; init; }
    public string PriceSource { get; init; } = "";

    /// <summary>The policy's <see cref="AiSpendingPolicy.StopGeneration"/> when the request was reserved.</summary>
    public long StopGeneration { get; init; }

    /// <summary>What this entry counts against the limits.</summary>
    [JsonIgnore]
    public decimal ChargedUsd => State switch
    {
        AiSpendingStates.Settled => CostUsd ?? ReservedUsd,
        AiSpendingStates.Released => 0m,
        _ => ReservedUsd
    };
}

public static class AiSpendingStates
{
    /// <summary>Sent or about to be sent; counts its whole reservation.</summary>
    public const string Reserved = "reserved";

    /// <summary>Completed with the provider's token counts; counts its computed cost.</summary>
    public const string Settled = "settled";

    /// <summary>
    /// The outcome is not known (cancelled, timed out, interrupted, no usage reported, or the app
    /// stopped while it ran). Never assumed free: counts its whole reservation. When no outcome at
    /// all was recorded, it is also listed in <see cref="AiSpendingLedgerData.Unresolved"/>.
    /// </summary>
    public const string Unknown = "unknown";

    /// <summary>The provider refused it before doing any work; counts nothing.</summary>
    public const string Released = "released";
}

/// <summary>Older days, folded into totals so the ledger stays small and the month stays counted.</summary>
public sealed record AiSpendingDayTotal
{
    public decimal TotalUsd { get; init; }
    public int Requests { get; init; }
    public IReadOnlyDictionary<string, decimal> Providers { get; init; } = new Dictionary<string, decimal>();
}

public sealed record AiSpendingLedgerData
{
    public int Version { get; init; } = 1;
    public IReadOnlyList<AiSpendingEntry> Entries { get; init; } = [];
    public IReadOnlyDictionary<string, AiSpendingDayTotal> DailyTotals { get; init; } = new Dictionary<string, AiSpendingDayTotal>();

    /// <summary>The highest warning given per period ("day:2026-12-06", "month:2026-12").</summary>
    public IReadOnlyDictionary<string, int> Warnings { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// When each request of the last hour started, for the hourly limit. Kept apart from the
    /// request details, so clearing the activity never resets the rate limit.
    /// </summary>
    public IReadOnlyList<DateTimeOffset> RecentStarts { get; init; } = [];

    /// <summary>
    /// The highest stop generation this record has seen (each Stop writes it here as well as in the
    /// rules). Rules with a lower generation are older than the record, for example restored from a
    /// copy: they are inconsistent, and external AI counts as stopped until the owner saves the limits.
    /// </summary>
    public long StopGeneration { get; init; }

    /// <summary>
    /// Requests whose cost is not reliably known: completed ones that could not be priced (the
    /// provider gave no token counts, or the prompt was above every listed price tier), and ones
    /// whose outcome was never recorded (the app ended, or the record could not be written, after
    /// the reservation was made: a reservation left behind). Each counts at a conservative amount
    /// (its whole reservation, or more); while any is listed, no new request is reserved until the
    /// owner acknowledges it in Settings. Acknowledging never removes an amount.
    /// </summary>
    public IReadOnlyList<string> Unresolved { get; init; } = [];
}

/// <summary>
/// The emergency stop as the shared files hold it. <see cref="Stopped"/> also when the rules or the
/// record are missing, damaged or inconsistent with each other: no request may run then, metadata
/// included, and only the owner's recovery followed by Resume turns external AI back on.
/// </summary>
public sealed record AiSpendingStopState(bool ExternalAiEnabled, long StopGeneration, string? Problem)
{
    public bool Stopped => !ExternalAiEnabled || Problem is not null;
}

/// <summary>What a request asks to reserve.</summary>
public sealed record AiSpendingRequest(
    string App,
    string Tool,
    string Provider,
    string Model,
    long EstimatedInputTokens,
    long MaxOutputTokens);

public static class AiSpendingCodes
{
    public const string AiDisabled = "ai_disabled";
    public const string DailyLimit = "daily_limit";
    public const string MonthlyLimit = "monthly_limit";
    public const string RequestLimit = "request_limit";
    public const string ProviderLimit = "provider_limit";
    public const string RateLimit = "rate_limit";
    public const string Concurrency = "concurrency";
    public const string PolicyInvalid = "policy_invalid";
    public const string LedgerUnreadable = "ledger_unreadable";
    public const string LedgerBusy = "ledger_busy";

    /// <summary>The rules are older than the record (restored or replaced): stopped until the owner saves the limits and resumes.</summary>
    public const string RecordsInconsistent = "records_inconsistent";

    /// <summary>A request's cost could not be worked out, or its outcome was never recorded: nothing more is sent until the owner acknowledges it.</summary>
    public const string SpendingUnresolved = "spending_unresolved";

    /// <summary>The model (or a prompt this long) has no listed price: no upper cost bound can be set.</summary>
    public const string PriceUnknown = "price_unknown";

    /// <summary>The price list is older than <see cref="AiPriceTable.StaleAfterDays"/>: no reliable upper cost bound.</summary>
    public const string PriceStale = "price_stale";
}

/// <summary>A warning threshold crossed: told once per day or month.</summary>
public sealed record AiSpendingWarning(string Period, int Percent, decimal ChargedUsd, decimal LimitUsd);

/// <summary>The answer to a reservation. Refused: <see cref="Code"/> says why and nothing may be sent.</summary>
public sealed record AiSpendingDecision(
    bool Allowed,
    string? ReservationId,
    string? Code,
    decimal ReservedUsd,
    decimal LimitUsd,
    AiSpendingWarning? Warning,
    bool Priced)
{
    public static AiSpendingDecision Refused(string code, decimal reserved = 0, decimal limit = 0) =>
        new(false, null, code, reserved, limit, null, true);

    /// <summary>English wording safe to show (no content, no credential).</summary>
    public string Message => Code switch
    {
        null => "Allowed.",
        AiSpendingCodes.AiDisabled => "External AI is turned off (emergency stop). Turn it back on in the AI spending settings.",
        AiSpendingCodes.DailyLimit => $"Today's AI spending limit (${Usd(LimitUsd)}) would be exceeded. Nothing was sent. Raise the limit in the AI spending settings, or wait until tomorrow.",
        AiSpendingCodes.MonthlyLimit => $"This month's AI spending limit (${Usd(LimitUsd)}) would be exceeded. Nothing was sent. Raise the limit in the AI spending settings.",
        AiSpendingCodes.RequestLimit => $"This request could cost up to ${Usd(ReservedUsd)}, more than the ${Usd(LimitUsd)} allowed for one request. Nothing was sent. Shorten it, or raise the limit in the AI spending settings.",
        AiSpendingCodes.ProviderLimit => $"This provider's monthly spending limit (${Usd(LimitUsd)}) would be exceeded. Nothing was sent.",
        AiSpendingCodes.RateLimit => "Too many AI requests in the last hour. Nothing was sent. Try again later.",
        AiSpendingCodes.Concurrency => "Too many AI requests are running at once. Nothing was sent. Try again when one finishes.",
        AiSpendingCodes.PolicyInvalid => "The AI spending rules are missing or could not be read, so no AI request is sent. Save the limits again in the AI spending settings (they are saved with AI stopped), then choose Resume.",
        AiSpendingCodes.LedgerUnreadable => "The AI spending record is missing or could not be read, so no AI request is sent. See the AI spending settings.",
        AiSpendingCodes.LedgerBusy => "The AI spending record is busy. Nothing was sent. Try again.",
        AiSpendingCodes.RecordsInconsistent => "The AI spending rules are older than the spending record (for example restored from a copy), so no AI request is sent. Save the limits again in the AI spending settings (they are saved with AI stopped), then choose Resume.",
        AiSpendingCodes.SpendingUnresolved => "An earlier AI request's cost could not be worked out reliably, or its result could not be saved (for example because the app closed while it ran). It is counted at a cautious amount, and nothing more is sent until you acknowledge it in the AI spending settings.",
        AiSpendingCodes.PriceUnknown => "This model's price, or its price for a prompt this long, isn't in this version's price list, so its cost can't be limited safely. Nothing was sent. Choose a listed model or a shorter request, or update the app.",
        AiSpendingCodes.PriceStale => $"This version's AI price list is more than {AiPriceTable.StaleAfterDays} days old, so costs can't be limited reliably. Nothing was sent. Update the app to use external AI again.",
        _ => "The AI request was not allowed. Nothing was sent."
    };

    private static string Usd(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}

/// <summary>Totals for Settings and the status line. Amounts include reservations and unknown outcomes.</summary>
public sealed record AiSpendingStatus(
    AiSpendingPolicy Policy,
    string? PolicyProblem,
    string? LedgerProblem,
    decimal TodayUsd,
    decimal MonthUsd,
    IReadOnlyDictionary<string, decimal> ProviderMonthUsd,
    int ActiveRequests,
    int RequestsLastHour,
    int UnknownThisMonth,
    int UnpricedThisMonth,
    IReadOnlyList<AiSpendingEntry> Recent)
{
    /// <summary>The rules are older than the record (see <see cref="AiSpendingLedgerData.StopGeneration"/>).</summary>
    public string? Inconsistency { get; init; }

    /// <summary>Requests without a reliable cost awaiting the owner's acknowledgement (see <see cref="AiSpendingLedgerData.Unresolved"/>).</summary>
    public int Unresolved { get; init; }

    /// <summary>
    /// Whether external AI is effectively stopped: by the owner, or because the rules or the record
    /// are missing, damaged, busy or inconsistent. The same test as <see cref="AiSpendingStopState.Stopped"/>.
    /// </summary>
    public bool Stopped => !Policy.ExternalAiEnabled || PolicyProblem is not null || LedgerProblem is not null || Inconsistency is not null;
}

/// <summary>
/// One price: USD per million tokens. <see cref="UncachedInputPerMillion"/> is what a prompt token
/// that was not read from the cache may cost: the plain input price, or more where the provider may
/// write it to its cache at a surcharge without being asked (OpenAI's automatic caching on newer
/// models) and does not report those writes separately. <see cref="CacheWritePerMillion"/> is the
/// price of reported cache writes (Anthropic's cache_creation_input_tokens; neither app asks for them).
/// </summary>
public sealed record AiPriceQuote(decimal InputPerMillion, decimal CachedInputPerMillion, decimal OutputPerMillion, bool Priced, string Source,
    decimal? UncachedInputPerMillionOverride = null, decimal? CacheWritePerMillionOverride = null)
{
    public decimal UncachedInputPerMillion => UncachedInputPerMillionOverride ?? InputPerMillion;

    public decimal CacheWritePerMillion => CacheWritePerMillionOverride ?? UncachedInputPerMillion;

    /// <summary>
    /// The cost from the provider's counts. <paramref name="inputTokens"/> is the whole prompt (cache
    /// reads and writes included); reads are charged at the cached price and writes at the write price.
    /// </summary>
    public decimal Cost(long inputTokens, long cachedInputTokens, long outputTokens, long cacheWriteTokens = 0)
    {
        var input = Math.Max(0, inputTokens);
        var cached = Math.Clamp(cachedInputTokens, 0, input);
        var written = Math.Clamp(cacheWriteTokens, 0, input - cached);
        var output = Math.Max(0, outputTokens);
        var cost = ((input - cached - written) * UncachedInputPerMillion + cached * CachedInputPerMillion
            + written * CacheWritePerMillion + output * OutputPerMillion) / 1_000_000m;
        return RoundUp(cost);
    }

    /// <summary>
    /// The most a request of this size can cost at these prices: every prompt token at the highest
    /// input price that could apply (no cache discount assumed) and every output token (reasoning and
    /// thinking included, which count toward the output limit) at the output price.
    /// </summary>
    public decimal UpperBound(long inputTokens, long outputTokens)
    {
        var input = Math.Max(0, inputTokens);
        var output = Math.Max(0, outputTokens);
        var inputPrice = Math.Max(Math.Max(InputPerMillion, UncachedInputPerMillion), CacheWritePerMillion);
        return RoundUp((input * inputPrice + output * OutputPerMillion) / 1_000_000m);
    }

    // Rounded up to a millionth of a dollar: an estimate never rounds down to free.
    private static decimal RoundUp(decimal cost) => Math.Ceiling(cost * 1_000_000m) / 1_000_000m;
}

/// <summary>
/// Official list prices (standard tier, USD per million tokens) read from each provider's pricing
/// page on <see cref="RetrievedOn"/>. A model or prompt size not listed here has no price: a request
/// for it is refused, because no guessed price is a reliable upper bound. Once the table is older
/// than <see cref="StaleAfterDays"/>, every request is refused until the app is updated.
/// Account-specific discounts, credits, taxes and batch or priority tiers are not modeled, so the
/// ledger is an estimate, not the provider's bill.
/// </summary>
public static class AiPriceTable
{
    public static readonly DateOnly RetrievedOn = new(2026, 12, 6);

    /// <summary>After this many days the table is no longer trusted as an upper bound: requests are refused.</summary>
    public const int StaleAfterDays = 180;

    public const string OpenAiSource = "https://developers.openai.com/api/docs/pricing";
    public const string AnthropicSource = "https://platform.claude.com/docs/en/about-claude/pricing";
    public const string GeminiSource = "https://aistudio.google.com/docs/pricing";

    /// <summary>Unknown model, unknown provider or a prompt above every listed tier: no price, never free.</summary>
    public static AiPriceQuote Unknown { get; } = new(0m, 0m, 0m, false, "price not known");

    /// <summary>
    /// OpenAI GPT-5.6 and later write prompts to the cache automatically (30-minute default, which
    /// neither app changes) at 1.25 times the input price, and the usage does not report those writes
    /// apart: uncached prompt tokens are charged as if all were written.
    /// </summary>
    public const decimal OpenAiAutomaticCacheWrite = 1.25m;

    /// <summary>Anthropic's dearest cache write (1 hour) is twice the input price; writes happen only with cache_control, which neither app sends.</summary>
    public const decimal AnthropicCacheWrite = 2m;

    private sealed record Row(
        string Provider,
        string Model,
        decimal Input,
        decimal Cached,
        decimal Output,
        string Source,
        long MinInputTokens = 0,
        long MaxInputTokens = long.MaxValue,
        DateOnly? From = null,
        DateOnly? Until = null,
        decimal? UncachedInput = null,
        decimal? CacheWrite = null);

    private static readonly Row[] Rows =
    [
        // OpenAI, standard tier, prompts up to 272K tokens (longer prompts: not listed → refused).
        // GPT-5.6 and later: automatic cache writes at 1.25 × input (see OpenAiAutomaticCacheWrite).
        new(AiSpendingProviders.OpenAI, "gpt-6-luna", 0.10m, 0.01m, 0.50m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 0.10m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-6.1-sol", 2.00m, 0.10m, 10.00m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 2.00m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-6-sol", 2.00m, 0.20m, 10.00m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 2.00m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-6.1-terra", 1.00m, 0.05m, 5.00m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 1.00m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-5.6-sol", 5.00m, 0.50m, 30.00m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 5.00m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-5.6-terra", 2.00m, 0.20m, 12.00m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 2.00m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-5.6-luna", 0.20m, 0.02m, 1.20m, OpenAiSource, MaxInputTokens: 272_000, UncachedInput: 0.20m * OpenAiAutomaticCacheWrite),
        new(AiSpendingProviders.OpenAI, "gpt-5.4-nano", 0.20m, 0.02m, 1.25m, OpenAiSource, MaxInputTokens: 272_000),

        // Anthropic (cache reads as listed; reported cache writes at the 1-hour write price).
        new(AiSpendingProviders.Anthropic, "claude-opus-5-5", 4.00m, 0.20m, 20.00m, AnthropicSource, CacheWrite: 4.00m * AnthropicCacheWrite),
        new(AiSpendingProviders.Anthropic, "claude-sonnet-5-5", 2.00m, 0.10m, 10.00m, AnthropicSource, CacheWrite: 2.00m * AnthropicCacheWrite),
        new(AiSpendingProviders.Anthropic, "claude-haiku-5-5", 0.10m, 0.01m, 0.50m, AnthropicSource, MaxInputTokens: 100_000, CacheWrite: 0.10m * AnthropicCacheWrite),
        new(AiSpendingProviders.Anthropic, "claude-haiku-5-5", 0.50m, 0.05m, 2.50m, AnthropicSource, MinInputTokens: 100_001, CacheWrite: 0.50m * AnthropicCacheWrite),

        // Gemini paid tier. Gemini is not used by either app (its privacy terms cannot be verified:
        // see the provider privacy rules); prices are kept for the record only.
        new(AiSpendingProviders.Gemini, "gemini-3.8-flash", 0.75m, 0.075m, 3.75m, GeminiSource, MaxInputTokens: 200_000, Until: new DateOnly(2026, 12, 31)),
        new(AiSpendingProviders.Gemini, "gemini-3.8-flash", 1.50m, 0.15m, 7.50m, GeminiSource, MaxInputTokens: 200_000, From: new DateOnly(2027, 1, 1)),
        new(AiSpendingProviders.Gemini, "gemini-3.6-flash", 0.75m, 0.075m, 3.75m, GeminiSource, MaxInputTokens: 200_000, Until: new DateOnly(2026, 12, 31)),
        new(AiSpendingProviders.Gemini, "gemini-3.6-flash", 1.50m, 0.15m, 7.50m, GeminiSource, MaxInputTokens: 200_000, From: new DateOnly(2027, 1, 1)),
        new(AiSpendingProviders.Gemini, "gemini-3.5-flash-lite", 0.30m, 0.03m, 2.50m, GeminiSource, MaxInputTokens: 200_000),
        new(AiSpendingProviders.Gemini, "gemini-3.1-pro-preview", 2.00m, 0.20m, 12.00m, GeminiSource, MaxInputTokens: 200_000),
        new(AiSpendingProviders.Gemini, "gemini-3.1-pro-preview", 4.00m, 0.40m, 18.00m, GeminiSource, MinInputTokens: 200_001)
    ];

    public static bool IsStale(DateTimeOffset now) =>
        DateOnly.FromDateTime(now.UtcDateTime) > RetrievedOn.AddDays(StaleAfterDays);

    /// <summary>The price of one request: its provider, its model (or a dated snapshot of it), its prompt size and its day.</summary>
    public static AiPriceQuote Quote(string provider, string model, long inputTokens, DateTimeOffset at)
    {
        var id = NormalizeModel(model);
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        foreach (var row in Rows)
        {
            if (!string.Equals(row.Provider, provider, StringComparison.Ordinal)) continue;
            if (!MatchesModel(id, row.Model)) continue;
            if (inputTokens < row.MinInputTokens || inputTokens > row.MaxInputTokens) continue;
            if (row.From is { } from && day < from) continue;
            if (row.Until is { } until && day > until) continue;
            return new AiPriceQuote(row.Input, row.Cached, row.Output, true, row.Source + " (" + RetrievedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")",
                row.UncachedInput, row.CacheWrite);
        }

        return Unknown;
    }

    /// <summary>
    /// The dearest listed price of a model on a day, whatever the prompt size: the basis for a
    /// completed request whose real prompt turned out to be above every listed tier.
    /// </summary>
    public static AiPriceQuote HighestListed(string provider, string model, DateTimeOffset at)
    {
        var id = NormalizeModel(model);
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        var rows = Rows.Where(row => string.Equals(row.Provider, provider, StringComparison.Ordinal) && MatchesModel(id, row.Model)
            && (row.From is not { } from || day >= from) && (row.Until is not { } until || day <= until)).ToList();
        if (rows.Count == 0) return Unknown;
        return new AiPriceQuote(rows.Max(row => row.Input), rows.Max(row => row.Cached), rows.Max(row => row.Output), true,
            rows[0].Source + " (" + RetrievedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")",
            rows.Max(row => row.UncachedInput ?? row.Input), rows.Max(row => row.CacheWrite ?? row.UncachedInput ?? row.Input));
    }

    private static string NormalizeModel(string model)
    {
        var id = (model ?? "").Trim().ToLowerInvariant();
        return id.StartsWith("models/", StringComparison.Ordinal) ? id["models/".Length..] : id;
    }

    // The exact id, or a dated snapshot of it (gpt-6-luna-2026-11-20, claude-opus-5-5-20261101).
    private static bool MatchesModel(string id, string listed)
    {
        if (string.Equals(id, listed, StringComparison.Ordinal)) return true;
        if (!id.StartsWith(listed + "-", StringComparison.Ordinal)) return false;
        var suffix = id[(listed.Length + 1)..];
        return suffix.Length >= 8 && suffix.All(character => char.IsAsciiDigit(character) || character == '-');
    }
}

/// <summary>
/// How a request's size becomes a reservation before anything is sent. Text counts one token per
/// UTF-8 byte: both providers' tokenizers are byte-level, and a token covers at least one byte, so
/// a prompt is not expected to have more tokens than bytes. That is a property of the tokenizers,
/// not a documented billing guarantee; English text is reserved at about four times its real size.
/// </summary>
public static class AiSpendingEstimate
{
    /// <summary>
    /// The longest side, in pixels, of any image these apps send: a larger image is scaled down
    /// before it is sent, and one whose size is not known is not sent at all.
    /// </summary>
    public const int MaxImageSide = 1_568;

    /// <summary>
    /// Tokens reserved per image when the provider or model is not known: above
    /// <see cref="ImageTokens"/> for every provider and model at <see cref="MaxImageSide"/>.
    /// </summary>
    public const long TokensPerImage = 6_000;

    /// <summary>
    /// OpenAI's published patch multipliers (images and vision guide, retrieved 2026-12-09): an
    /// image costs ceil(width/32) x ceil(height/32) patches times the model's multiplier. Models
    /// the guide does not list (gpt-6-luna, gpt-6-sol, gpt-6.1-sol, gpt-6.1-terra) are reserved
    /// at the highest multiplier it lists, 2.46. That is a cautious assumption, not a documented
    /// bound.
    /// </summary>
    private static readonly Dictionary<string, decimal> OpenAiPatchMultipliers = new(StringComparer.Ordinal)
    {
        ["gpt-6-astra"] = 1.2m,
        ["gpt-5.6-sol"] = 1.2m,
        ["gpt-5.6-terra"] = 1.2m,
        ["gpt-5.6-luna"] = 1.2m,
        ["gpt-5.5"] = 1.2m,
        ["gpt-5.4"] = 1.2m,
        ["gpt-5.4-mini"] = 1.2m,
        ["gpt-5.4-nano"] = 1.2m,
        ["gpt-5.2"] = 1.2m,
        ["gpt-5-mini"] = 1.2m,
        ["gpt-5-nano"] = 1.5m,
        ["o4-mini"] = 1.72m,
        ["gpt-4.1-mini"] = 1.62m,
        ["gpt-4.1-nano"] = 2.46m,
    };

    private const decimal HighestListedOpenAiMultiplier = 2.46m;

    /// <summary>
    /// The input tokens reserved for one image of <paramref name="width"/> x <paramref name="height"/>
    /// pixels (sides are clamped to 1..<see cref="MaxImageSide"/>; callers never send a larger one).
    /// OpenAI: patches times the model's multiplier. Anthropic: ceil(width/28) x ceil(height/28),
    /// at or above what its vision guide gives for an image that is not resized. Unknown provider:
    /// <see cref="TokensPerImage"/>. Estimates from published formulas, not a billing guarantee.
    /// </summary>
    public static long ImageTokens(string provider, string model, int width, int height)
    {
        var w = Math.Clamp(width, 1, MaxImageSide);
        var h = Math.Clamp(height, 1, MaxImageSide);
        if (provider == AiSpendingProviders.OpenAI)
        {
            var patches = (long)Math.Ceiling(w / 32m) * (long)Math.Ceiling(h / 32m);
            var multiplier = OpenAiPatchMultipliers.TryGetValue(model, out var listed) ? listed : HighestListedOpenAiMultiplier;
            return (long)Math.Ceiling(patches * multiplier);
        }

        if (provider == AiSpendingProviders.Anthropic)
            return (long)Math.Ceiling(w / 28m) * (long)Math.Ceiling(h / 28m);
        return TokensPerImage;
    }


    /// <summary>Tokens reserved per message for its role and framing.</summary>
    public const long TokensPerMessage = 8;

    /// <summary>Tokens reserved per request for its framing.</summary>
    public const long RequestFraming = 64;

    /// <summary>The input bound: every UTF-8 byte of text, each image, each message's framing.</summary>
    public static long InputTokens(long utf8Bytes, int images = 0, int messages = 1) =>
        Math.Max(0, utf8Bytes) + Math.Max(0, images) * TokensPerImage + Math.Max(0, messages) * TokensPerMessage + RequestFraming;

    /// <summary>The UTF-8 size of a text (0 for null).</summary>
    public static long Utf8Bytes(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);
}

/// <summary>What both apps call around every billable provider request.</summary>
public interface IAiSpendingGuard
{
    /// <summary>The emergency stop as the shared files hold it now; null when they are busy. Checked before any provider traffic, metadata included.</summary>
    AiSpendingStopState? ReadStopState();

    /// <summary>Reserves the worst case before sending. Refused: send nothing.</summary>
    AiSpendingDecision Reserve(AiSpendingRequest request);

    /// <summary>
    /// Completed with the provider's own token counts: the whole prompt (cache reads and writes
    /// included), the part read from the cache, the output (reasoning and thinking included) and the
    /// part reported as written to the cache.
    /// </summary>
    void Settle(string reservationId, long inputTokens, long cachedInputTokens, long outputTokens, long cacheWriteTokens = 0);

    /// <summary>The outcome is not known: the whole reservation stays counted.</summary>
    void MarkUnknown(string reservationId);

    /// <summary>
    /// Completed, but the provider gave no token counts, so the cost cannot be computed: the whole
    /// reservation stays counted and the request is listed as unresolved (no new request until the
    /// owner acknowledges it).
    /// </summary>
    void MarkUnpriced(string reservationId);

    /// <summary>The provider refused the request before doing any work: nothing is counted.</summary>
    void Release(string reservationId);

    AiSpendingStatus ReadStatus(int recent = 50);
}

/// <summary>
/// The shared ledger: <c>policy.json</c> and <c>ledger.json</c> in one folder, read and written
/// under one named mutex with atomic replaces, so FloatingTools and AI Menu count against the same
/// limits without double counting. Fails closed: an unreadable policy or ledger, or a lock that
/// cannot be taken, refuses the request.
///
/// A reservation is itself the durable record that a cost is not known yet: it is on disk before
/// anything is sent, and only a recorded outcome ends it. While its request runs, the app holds a
/// named Windows event for it, which Windows removes when the app ends. A reservation nobody holds
/// has no outcome and never will have one that could be relied on (the app ended, or could not
/// write the outcome): whichever app looks next lists it as unresolved, and nothing more is
/// reserved until the owner acknowledges it. So failing to record an outcome blocks requests; it
/// never frees them.
/// </summary>
public sealed class AiSpendingLedger : IAiSpendingGuard
{
    /// <summary>A completed request above every listed price tier counts at this many times the model's dearest listed price.</summary>
    public const decimal AboveTierFactor = 2m;

    /// <summary>Detailed entries kept; older ones are folded into day totals.</summary>
    public const int MaxEntries = 2_000;
    public static readonly TimeSpan DetailRetention = TimeSpan.FromDays(35);
    public static readonly TimeSpan TotalsRetention = TimeSpan.FromDays(400);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.Strict,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    private readonly IStore _store;
    private readonly TimeProvider _time;

    // The requests this app runs now (each held, see IStore.Hold), and outcomes that could not be
    // written yet: tried again at the next use. The second is only a convenience: the reservation on
    // disk, no longer held, already blocks both apps.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (AiSpendingEntry Entry, IDisposable Hold)> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (AiSpendingEntry? Entry, Func<AiSpendingEntry, AiSpendingEntry> Change)> _unwritten = new(StringComparer.Ordinal);

    private AiSpendingLedger(IStore store, TimeProvider? time)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The shared files in <paramref name="root"/> (normally <see cref="AiSpendingFiles.DefaultRoot"/>).</summary>
    public static AiSpendingLedger Open(string root, TimeProvider? time = null) => new(new FileStore(root), time);

    /// <summary>Tests: <see cref="Open"/> with another wait for the shared lock.</summary>
    public static AiSpendingLedger OpenForTests(string root, TimeProvider? time, TimeSpan lockWait) => new(new FileStore(root, lockWait), time);

    /// <summary>A private in-memory ledger (tests): the same rules, nothing on disk.</summary>
    public static AiSpendingLedger InMemory(AiSpendingPolicy? policy = null, TimeProvider? time = null)
    {
        var ledger = new AiSpendingLedger(new MemoryStore(), time);
        if (policy is not null) ledger.SavePolicy(policy);
        return ledger;
    }

    /// <summary>The folder, for Settings (null in memory).</summary>
    public string? Root => (_store as FileStore)?.Root;

    /// <summary>After a change made through this object (another app's changes are seen by watching the folder).</summary>
    public event EventHandler? Changed;

    private void NotifyChanged()
    {
        if (Changed is not { } changed) return;

        foreach (EventHandler subscriber in changed.GetInvocationList())
        {
            try
            {
                subscriber(this, EventArgs.Empty);
            }
            catch (Exception)
            {
                // Notification follows the ledger transaction. Neither an observer nor its diagnostics
                // may change the outcome or prevent the reservation from reaching its caller.
                try
                {
                    System.Diagnostics.Trace.TraceWarning("An AI spending ledger change observer failed.");
                }
                catch (Exception)
                {
                    // Trace listeners are observers too.
                }
            }
        }
    }

    public AiSpendingDecision Reserve(AiSpendingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        AiSpendingDecision? decision = null;
        IDisposable? hold = null;
        var changed = false;
        try
        {
            changed = Locked(() =>
            {
                InitializeIfNew();
                var (policy, policyProblem) = ReadPolicy();
                if (policyProblem is not null) { decision = AiSpendingDecision.Refused(AiSpendingCodes.PolicyInvalid); return false; }
                if (!policy.ExternalAiEnabled) { decision = AiSpendingDecision.Refused(AiSpendingCodes.AiDisabled); return false; }
                var (data, ledgerProblem) = ReadLedger();
                if (ledgerProblem is not null || data is null) { decision = AiSpendingDecision.Refused(AiSpendingCodes.LedgerUnreadable); return false; }
                if (Inconsistency(policy, data) is not null) { decision = AiSpendingDecision.Refused(AiSpendingCodes.RecordsInconsistent); return false; }

                var now = _time.GetUtcNow();
                // An outcome not written before, and reservations nobody holds any more, come first: they decide whether anything may be sent.
                data = Maintain(WriteUnwritten(data), now);
                if (data.Unresolved.Count > 0) { decision = AiSpendingDecision.Refused(AiSpendingCodes.SpendingUnresolved); WriteLedger(data); return false; }

                var today = DayOf(now);
                var month = today[..7];
                // No reliable upper bound, no request: a stale list or an unlisted price is refused, never guessed.
                if (AiPriceTable.IsStale(now)) { decision = AiSpendingDecision.Refused(AiSpendingCodes.PriceStale); WriteLedger(data); return false; }
                var quote = AiPriceTable.Quote(request.Provider, request.Model, request.EstimatedInputTokens, now);
                if (!quote.Priced) { decision = AiSpendingDecision.Refused(AiSpendingCodes.PriceUnknown); WriteLedger(data); return false; }
                var reserve = quote.UpperBound(request.EstimatedInputTokens, request.MaxOutputTokens);

                var day = ChargedFor(data, entry => entry.Day == today, total => total.Key == today);
                var monthTotal = ChargedFor(data, entry => entry.Day.StartsWith(month, StringComparison.Ordinal), total => total.Key.StartsWith(month, StringComparison.Ordinal));
                var providerTotal = ChargedFor(
                    data,
                    entry => entry.Day.StartsWith(month, StringComparison.Ordinal) && entry.Provider == request.Provider,
                    total => total.Key.StartsWith(month, StringComparison.Ordinal),
                    request.Provider);

                if (reserve > policy.MaxRequestUsd) decision = AiSpendingDecision.Refused(AiSpendingCodes.RequestLimit, reserve, policy.MaxRequestUsd);
                else if (day + reserve > policy.DailyLimitUsd) decision = AiSpendingDecision.Refused(AiSpendingCodes.DailyLimit, reserve, policy.DailyLimitUsd);
                else if (monthTotal + reserve > policy.MonthlyLimitUsd) decision = AiSpendingDecision.Refused(AiSpendingCodes.MonthlyLimit, reserve, policy.MonthlyLimitUsd);
                else if (policy.ProviderMonthlyLimitsUsd.TryGetValue(request.Provider, out var providerLimit) && providerTotal + reserve > providerLimit)
                    decision = AiSpendingDecision.Refused(AiSpendingCodes.ProviderLimit, reserve, providerLimit);
                else if (data.Entries.Count(entry => entry.State == AiSpendingStates.Reserved) >= policy.MaxConcurrentRequests)
                    decision = AiSpendingDecision.Refused(AiSpendingCodes.Concurrency, reserve);
                else if (StartedLastHour(data, now) >= policy.MaxRequestsPerHour)
                    decision = AiSpendingDecision.Refused(AiSpendingCodes.RateLimit, reserve);

                if (decision is not null)
                {
                    WriteLedger(data);
                    return false;
                }

                // A warning reflects what is already counted (mostly settled costs), told once per period.
                var warnings = new Dictionary<string, int>(data.Warnings);
                var warning = Warn(policy, warnings, "month:" + month, "month", monthTotal, policy.MonthlyLimitUsd)
                    ?? Warn(policy, warnings, "day:" + today, "day", day, policy.DailyLimitUsd);
                var entry = new AiSpendingEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    App = Clip(request.App, 32),
                    Tool = Clip(request.Tool, 48),
                    Provider = Clip(request.Provider, 32),
                    Model = Clip(request.Model, 96),
                    Started = now,
                    Day = today,
                    State = AiSpendingStates.Reserved,
                    ReservedUsd = reserve,
                    EstimatedInputTokens = request.EstimatedInputTokens,
                    MaxOutputTokens = request.MaxOutputTokens,
                    Priced = quote.Priced,
                    PriceSource = quote.Source,
                    StopGeneration = policy.StopGeneration
                };
                // Held and on disk before the caller may send anything.
                hold = _store.Hold(entry.Id);
                WriteLedger(data with { Entries = [.. data.Entries, entry], Warnings = warnings, RecentStarts = [.. data.RecentStarts, now] });
                lock (_gate) _running[entry.Id] = (entry, hold);
                hold = null;
                decision = new AiSpendingDecision(true, entry.Id, null, reserve, policy.MaxRequestUsd, warning, quote.Priced);
                return true;
            }, onBusy: () => decision = AiSpendingDecision.Refused(AiSpendingCodes.LedgerBusy));
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            // The record could not be written: nothing is sent.
            decision = decision is { Allowed: false } ? decision : AiSpendingDecision.Refused(AiSpendingCodes.LedgerBusy);
        }
        finally
        {
            hold?.Dispose();
        }

        if (changed) NotifyChanged();
        return decision!;
    }

    public void Settle(string reservationId, long inputTokens, long cachedInputTokens, long outputTokens, long cacheWriteTokens = 0) =>
        Update(reservationId, entry =>
        {
            if (entry.State is AiSpendingStates.Released or AiSpendingStates.Settled) return entry;
            var quote = AiPriceTable.Quote(entry.Provider, entry.Model, inputTokens, entry.Started);
            if (!quote.Priced)
            {
                // The real prompt was above every listed tier: its cost cannot be computed exactly. It
                // stays an unknown outcome and counts the larger of its reservation and these counts at
                // twice the model's dearest listed price (the provider's bill may still differ).
                var dearest = AiPriceTable.HighestListed(entry.Provider, entry.Model, entry.Started);
                var assumed = dearest.Priced ? dearest.UpperBound(inputTokens, outputTokens) * AboveTierFactor : 0m;
                return entry with
                {
                    State = AiSpendingStates.Unknown,
                    ReservedUsd = Math.Max(entry.ReservedUsd, assumed),
                    Ended = _time.GetUtcNow(),
                    InputTokens = inputTokens,
                    CachedInputTokens = cachedInputTokens,
                    CacheWriteTokens = cacheWriteTokens,
                    OutputTokens = outputTokens,
                    Priced = false,
                    PriceSource = quote.Source
                };
            }

            return entry with
            {
                State = AiSpendingStates.Settled,
                Ended = _time.GetUtcNow(),
                CostUsd = quote.Cost(inputTokens, cachedInputTokens, outputTokens, cacheWriteTokens),
                InputTokens = inputTokens,
                CachedInputTokens = cachedInputTokens,
                CacheWriteTokens = cacheWriteTokens,
                OutputTokens = outputTokens,
                Priced = quote.Priced,
                PriceSource = quote.Source
            };
        });

    public void MarkUnknown(string reservationId) =>
        Update(reservationId, entry => entry.State == AiSpendingStates.Reserved
            ? entry with { State = AiSpendingStates.Unknown, Ended = _time.GetUtcNow() }
            : entry);

    public void MarkUnpriced(string reservationId) =>
        Update(reservationId, entry => entry.State == AiSpendingStates.Reserved
            ? entry with { State = AiSpendingStates.Unknown, Ended = _time.GetUtcNow(), Priced = false, PriceSource = "no token counts from the provider" }
            : entry);

    /// <summary>
    /// The owner's acknowledgement in Settings of the requests listed as unresolved: they keep counting
    /// at their conservative amounts (nothing is removed or reset), and new requests may be reserved again.
    /// </summary>
    public void AcknowledgeUnresolved()
    {
        var changed = Locked(() =>
        {
            var (data, problem) = ReadLedger();
            if (problem is not null || data is null) return false;
            data = Maintain(WriteUnwritten(data), _time.GetUtcNow());
            if (data.Unresolved.Count == 0) return false;
            WriteLedger(data with { Unresolved = [] });
            return true;
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (changed) NotifyChanged();
    }

    public void Release(string reservationId) =>
        Update(reservationId, entry => entry.State == AiSpendingStates.Reserved
            ? entry with { State = AiSpendingStates.Released, Ended = _time.GetUtcNow() }
            : entry);

    public AiSpendingStatus ReadStatus(int recent = 50)
    {
        AiSpendingStatus? status = null;
        Locked(() =>
        {
            var (policy, policyProblem) = ReadPolicy();
            var (data, ledgerProblem) = ReadLedger();
            var now = _time.GetUtcNow();
            if (data is null)
            {
                status = new AiSpendingStatus(policy, policyProblem, ledgerProblem, 0, 0, new Dictionary<string, decimal>(), 0, 0, 0, 0, []);
                return false;
            }

            var inconsistency = policyProblem is null ? Inconsistency(policy, data) : null;

            try
            {
                data = WriteUnwritten(data);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                // Still not writable: tried again at the next use.
            }

            data = Maintain(data, now);
            var today = DayOf(now);
            var month = today[..7];
            var providers = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var provider in AiSpendingProviders.All)
            {
                var total = ChargedFor(data, entry => entry.Day.StartsWith(month, StringComparison.Ordinal) && entry.Provider == provider,
                    total => total.Key.StartsWith(month, StringComparison.Ordinal), provider);
                if (total > 0) providers[provider] = total;
            }

            var thisMonth = data.Entries.Where(entry => entry.Day.StartsWith(month, StringComparison.Ordinal)).ToList();
            status = new AiSpendingStatus(
                policy,
                policyProblem,
                ledgerProblem,
                ChargedFor(data, entry => entry.Day == today, total => total.Key == today),
                ChargedFor(data, entry => entry.Day.StartsWith(month, StringComparison.Ordinal), total => total.Key.StartsWith(month, StringComparison.Ordinal)),
                providers,
                data.Entries.Count(entry => entry.State == AiSpendingStates.Reserved),
                StartedLastHour(data, now),
                thisMonth.Count(entry => entry.State == AiSpendingStates.Unknown),
                thisMonth.Count(entry => !entry.Priced && entry.State != AiSpendingStates.Released),
                [.. data.Entries.OrderByDescending(entry => entry.Started).Take(Math.Max(0, recent))])
            {
                Inconsistency = inconsistency,
                Unresolved = data.Unresolved.Count
            };
            return false;
        }, onBusy: () => status = new AiSpendingStatus(AiSpendingPolicy.Default, null, "busy", 0, 0, new Dictionary<string, decimal>(), 0, 0, 0, 0, []));
        return status!;
    }

    /// <summary>
    /// The owner's limits from Settings: only the daily, monthly and per-request amounts change,
    /// read and written under the lock, so a save never undoes a stop pressed meanwhile in either
    /// app. Over rules that are missing or cannot be read, the limits are saved with external AI
    /// stopped (the unreadable file is kept beside them): only Resume turns it back on. Throws when
    /// an amount is invalid; nothing is written then.
    /// </summary>
    public void SaveLimits(decimal dailyLimitUsd, decimal monthlyLimitUsd, decimal maxRequestUsd) =>
        WriteLimits(current => current with { DailyLimitUsd = dailyLimitUsd, MonthlyLimitUsd = monthlyLimitUsd, MaxRequestUsd = maxRequestUsd });

    /// <summary>
    /// Every limit of <paramref name="policy"/> (tests and fixtures; the apps save with
    /// <see cref="SaveLimits"/>). Like it, it never changes the stop, except on first use, when the
    /// files are created with the stop state given here.
    /// </summary>
    public void SavePolicy(AiSpendingPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.Problem() is { } problem) throw new ArgumentException("Invalid spending rules: " + problem, nameof(policy));
        var saved = Locked(() =>
        {
            if (!_store.Exists(AiSpendingFiles.PolicyFileName) && !_store.Exists(AiSpendingFiles.LedgerFileName))
            {
                WritePolicy(policy);
                WriteLedger(new AiSpendingLedgerData());
                return true;
            }

            return ApplyLimits(current => policy with { ExternalAiEnabled = current.ExternalAiEnabled, StopGeneration = current.StopGeneration });
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (saved) NotifyChanged();
    }

    /// <summary>
    /// The emergency stop, pressed in either app: no request is reserved from now on, and the stop
    /// generation moves, so each app stops the requests it is running. Always writes, even over a
    /// missing or unreadable policy (the defaults are written then, stopped, and the unreadable file
    /// is kept beside them). Stopping is not undoing: what a provider already received stays there.
    /// </summary>
    public void Stop()
    {
        var saved = Locked(() =>
        {
            InitializeIfNew();
            var (policy, problem) = ReadPolicy();
            var (data, ledgerProblem) = ReadLedger();
            if (problem is not null)
            {
                KeepUnreadablePolicy();
                policy = AiSpendingPolicy.Default with { StopGeneration = policy.StopGeneration };
            }

            // Above every generation either file has seen, so the rules are never older than the record.
            var generation = Math.Max(policy.StopGeneration, ledgerProblem is null && data is not null ? SeenGeneration(data) : 0) + 1;
            WritePolicy(policy with { ExternalAiEnabled = false, StopGeneration = generation });
            // The record remembers the stop too (a readable one only: a damaged record is left for the owner's recovery).
            if (ledgerProblem is null && data is not null) WriteLedger(data with { StopGeneration = generation });
            return true;
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (saved) NotifyChanged();
    }

    /// <summary>
    /// The owner's Resume (Settings only): the one way external AI is turned back on. Refused while
    /// the rules or the record are missing, damaged or inconsistent: recover them first (recovery
    /// itself never turns external AI back on).
    /// </summary>
    public void Resume()
    {
        var saved = Locked(() =>
        {
            var (policy, problem) = ReadPolicy();
            if (problem is not null) throw new InvalidOperationException("The spending rules are missing or invalid: save the limits first.");
            var (data, ledgerProblem) = ReadLedger();
            if (ledgerProblem is not null || data is null)
                throw new InvalidOperationException("The spending record is missing or damaged: start a new record first.");
            if (Inconsistency(policy, data) is not null)
                throw new InvalidOperationException("The spending rules are older than the record: save the limits first.");
            if (policy.ExternalAiEnabled) return false;
            WritePolicy(policy with { ExternalAiEnabled = true });
            return true;
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (saved) NotifyChanged();
    }

    /// <summary>
    /// The effective stop, as every check uses it (requests, model lists, connection tests, the
    /// watchers, Settings): stopped by the owner, or because the rules or the record are missing,
    /// damaged or inconsistent. Null when the files are busy (callers treat that as stopped).
    /// </summary>
    public AiSpendingStopState? ReadStopState()
    {
        AiSpendingStopState? state = null;
        Locked(() =>
        {
            var (policy, problem) = ReadPolicy();
            var (data, ledgerProblem) = ReadLedger();
            problem ??= ledgerProblem ?? (data is null ? null : Inconsistency(policy, data));
            state = new AiSpendingStopState(policy.ExternalAiEnabled, policy.StopGeneration, problem);
            return false;
        }, onBusy: () => { });
        return state;
    }

    // The highest stop generation the record has seen: its own, and that of every request it holds.
    private static long SeenGeneration(AiSpendingLedgerData data) =>
        data.Entries.Count == 0 ? data.StopGeneration : Math.Max(data.StopGeneration, data.Entries.Max(entry => entry.StopGeneration));

    // Rules older than the record (restored from a copy, or replaced): not trusted, stopped.
    private static string? Inconsistency(AiSpendingPolicy policy, AiSpendingLedgerData data) =>
        policy.StopGeneration < SeenGeneration(data) ? "policy file is older than the ledger" : null;

    private void WriteLimits(Func<AiSpendingPolicy, AiSpendingPolicy> change)
    {
        var saved = Locked(() =>
        {
            InitializeIfNew();
            return ApplyLimits(change);
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (saved) NotifyChanged();
    }

    // Under the lock: the limits changed on the policy as it is now; its stop state is kept. Over
    // rules that are unreadable, or older than the record, the limits are saved stopped, with a
    // generation above everything the record has seen: the owner's Resume comes next.
    private bool ApplyLimits(Func<AiSpendingPolicy, AiSpendingPolicy> change)
    {
        var (current, problem) = ReadPolicy();
        var (data, ledgerProblem) = ReadLedger();
        var seen = ledgerProblem is null && data is not null ? SeenGeneration(data) : 0;
        var basis = problem is null && (data is null || Inconsistency(current, data) is null)
            ? current
            : (problem is null ? current : AiSpendingPolicy.Default) with
            {
                ExternalAiEnabled = false,
                StopGeneration = Math.Max(current.StopGeneration, seen) + 1
            };
        var next = change(basis) with { ExternalAiEnabled = basis.ExternalAiEnabled, StopGeneration = basis.StopGeneration, Version = AiSpendingPolicy.CurrentVersion };
        if (next.Problem() is { } invalid) throw new ArgumentException("Invalid spending limits: " + invalid);
        if (problem is not null) KeepUnreadablePolicy();
        WritePolicy(next);
        return true;
    }

    // An existing policy file that cannot be used is kept beside the new one, never overwritten.
    private void KeepUnreadablePolicy()
    {
        if (_store.Exists(AiSpendingFiles.PolicyFileName)) _store.Keep(AiSpendingFiles.PolicyFileName, _time.GetUtcNow());
    }

    // First use: neither file exists yet, and none ever did here. Both are created together, so
    // from then on a missing file (or folder) is damage that blocks requests (fail closed), never
    // a fresh start with no counts and AI on.
    private void InitializeIfNew()
    {
        if (_store.Exists(AiSpendingFiles.PolicyFileName) || _store.Exists(AiSpendingFiles.LedgerFileName) || _store.WasCreated()) return;
        WritePolicy(AiSpendingPolicy.Default);
        WriteLedger(new AiSpendingLedgerData());
    }

    private void WritePolicy(AiSpendingPolicy policy) =>
        _store.Write(AiSpendingFiles.PolicyFileName, JsonSerializer.Serialize(policy, Json));

    /// <summary>Removes request details; the day totals stay, so clearing never resets a limit.</summary>
    public void ClearHistory()
    {
        var changed = Locked(() =>
        {
            var (data, problem) = ReadLedger();
            if (problem is not null || data is null) return false;
            data = Maintain(data, _time.GetUtcNow());
            var active = data.Entries.Where(entry => entry.State == AiSpendingStates.Reserved).ToList();
            var totals = Fold(data.DailyTotals, data.Entries.Where(entry => entry.State != AiSpendingStates.Reserved));
            WriteLedger(data with { Entries = active, DailyTotals = totals });
            return true;
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (changed) NotifyChanged();
    }

    /// <summary>
    /// Owner recovery when <c>ledger.json</c> is missing or cannot be read: the file is kept beside it
    /// under another name and a new, empty ledger starts. The amounts in the old file can no longer be
    /// counted (Settings says so). Recovery never turns external AI back on: the rules are written
    /// stopped, with a new stop generation, and only the owner's Resume comes after.
    /// </summary>
    public string? StartNewLedgerAfterDamage()
    {
        string? kept = null;
        var changed = Locked(() =>
        {
            var (_, problem) = ReadLedger();
            if (problem is null) return false;
            // A damaged file is kept beside the new one; a missing one leaves nothing to keep ("").
            kept = _store.Exists(AiSpendingFiles.LedgerFileName) ? _store.Keep(AiSpendingFiles.LedgerFileName, _time.GetUtcNow()) : "";
            var (policy, policyProblem) = ReadPolicy();
            var generation = policy.StopGeneration + 1;
            // Readable rules are kept, stopped; unreadable ones stay as they are, for the owner's save of the limits.
            if (policyProblem is null) WritePolicy(policy with { ExternalAiEnabled = false, StopGeneration = generation });
            WriteLedger(new AiSpendingLedgerData { StopGeneration = policyProblem is null ? generation : 0 });
            return true;
        }, onBusy: () => throw new IOException("The AI spending files are busy. Try again."));
        if (changed) NotifyChanged();
        return kept;
    }

    /// <summary>A day key in local time, the same in both apps on one machine.</summary>
    public string DayOf(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void Update(string reservationId, Func<AiSpendingEntry, AiSpendingEntry> change)
    {
        if (string.IsNullOrEmpty(reservationId)) return;
        (AiSpendingEntry Entry, IDisposable Hold) running;
        bool found;
        lock (_gate) found = _running.Remove(reservationId, out running);
        var changed = false;
        var recorded = false;
        try
        {
            changed = Locked(() =>
            {
                var (data, problem) = ReadLedger();
                if (problem is not null || data is null) return false;
                var next = Apply(data, reservationId, found ? running.Entry : null, change);
                if (!ReferenceEquals(next, data)) WriteLedger(Maintain(next, _time.GetUtcNow()));
                recorded = true;
                return !ReferenceEquals(next, data);
            }, onBusy: () => { });
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            // Not recorded: see below.
        }
        finally
        {
            // Not recorded (busy, or not writable): the reservation stays on disk as it was, and no
            // longer held, so both apps list it as unresolved. The outcome is kept to be written later.
            if (!recorded) lock (_gate) _unwritten.TryAdd(reservationId, (found ? running.Entry : null, change));
            if (found) running.Hold.Dispose();
        }

        if (changed || !recorded) NotifyChanged();
    }

    // The record with one request's outcome in it (the same object when nothing changes).
    private static AiSpendingLedgerData Apply(AiSpendingLedgerData data, string id, AiSpendingEntry? reserved, Func<AiSpendingEntry, AiSpendingEntry> change)
    {
        var entries = data.Entries.ToList();
        var index = entries.FindIndex(entry => entry.Id == id);
        var before = index >= 0 ? entries[index] : reserved;
        if (before is null) return data;
        var updated = change(before);
        if (ReferenceEquals(updated, before)) return data;
        // A reservation (always priced) that completed without a reliable price: unresolved until
        // acknowledged, also when a new record was started meanwhile and no longer holds it. One left
        // unresolved only because its outcome was late is resolved by a reliable cost.
        var unresolved = before.Priced && !updated.Priced && !data.Unresolved.Contains(id) ? [.. data.Unresolved, id]
            : updated is { State: AiSpendingStates.Settled, Priced: true } && data.Unresolved.Contains(id) ? data.Unresolved.Where(item => item != id).ToList()
            : data.Unresolved;
        if (index < 0) return ReferenceEquals(unresolved, data.Unresolved) ? data : data with { Unresolved = unresolved };
        entries[index] = updated;
        return data with { Entries = entries, Unresolved = unresolved };
    }

    // Under the lock: outcomes that could not be written before, written now (throws when they still cannot be).
    private AiSpendingLedgerData WriteUnwritten(AiSpendingLedgerData data)
    {
        KeyValuePair<string, (AiSpendingEntry? Entry, Func<AiSpendingEntry, AiSpendingEntry> Change)>[] outcomes;
        lock (_gate) outcomes = [.. _unwritten];
        if (outcomes.Length == 0) return data;
        var next = outcomes.Aggregate(data, (current, outcome) => Apply(current, outcome.Key, outcome.Value.Entry, outcome.Value.Change));
        if (!ReferenceEquals(next, data)) WriteLedger(next);
        lock (_gate) foreach (var outcome in outcomes) _unwritten.Remove(outcome.Key);
        return next;
    }

    private static bool IsStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException;

    private static AiSpendingWarning? Warn(AiSpendingPolicy policy, Dictionary<string, int> given, string key, string period, decimal charged, decimal limit)
    {
        if (limit <= 0) return null;
        var percent = charged * 100m / limit;
        var reached = policy.WarningPercents.Where(threshold => percent >= threshold).DefaultIfEmpty(0).Max();
        if (reached == 0 || (given.TryGetValue(key, out var already) && already >= reached)) return null;
        given[key] = reached;
        return new AiSpendingWarning(period, reached, charged, limit);
    }

    private static int StartedLastHour(AiSpendingLedgerData data, DateTimeOffset now)
    {
        var since = now - TimeSpan.FromHours(1);
        return Math.Max(data.RecentStarts.Count(started => started > since), data.Entries.Count(entry => entry.Started > since));
    }

    private static decimal ChargedFor(
        AiSpendingLedgerData data,
        Func<AiSpendingEntry, bool> entries,
        Func<KeyValuePair<string, AiSpendingDayTotal>, bool> days,
        string? provider = null)
    {
        var total = data.Entries.Where(entries).Sum(entry => entry.ChargedUsd);
        foreach (var day in data.DailyTotals.Where(days))
        {
            total += provider is null
                ? day.Value.TotalUsd
                : day.Value.Providers.TryGetValue(provider, out var amount) ? amount : 0;
        }

        return total;
    }

    // Lists reservations nobody holds (no outcome was recorded) as unknown and unresolved, folds old
    // details into day totals, drops expired totals and warnings.
    private AiSpendingLedgerData Maintain(AiSpendingLedgerData data, DateTimeOffset now)
    {
        var left = data.Entries.Where(entry => entry.State == AiSpendingStates.Reserved && !_store.IsHeld(entry.Id))
            .Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var entries = data.Entries
            .Select(entry => left.Contains(entry.Id) ? entry with { State = AiSpendingStates.Unknown } : entry)
            .OrderBy(entry => entry.Started)
            .ToList();
        var fold = entries
            .Where(entry => entry.State != AiSpendingStates.Reserved && now - entry.Started > DetailRetention)
            .ToList();
        var overflow = entries.Count - fold.Count - MaxEntries;
        if (overflow > 0)
        {
            fold.AddRange(entries.Except(fold).Where(entry => entry.State != AiSpendingStates.Reserved).Take(overflow));
        }

        var totals = Fold(data.DailyTotals, fold);
        var oldestDay = DayOf(now - TotalsRetention);
        var today = DayOf(now);
        return data with
        {
            Entries = entries.Except(fold).ToList(),
            Unresolved = left.Count == 0 ? data.Unresolved : [.. data.Unresolved.Union(left, StringComparer.Ordinal)],
            DailyTotals = totals.Where(total => string.CompareOrdinal(total.Key, oldestDay) >= 0)
                .ToDictionary(total => total.Key, total => total.Value, StringComparer.Ordinal),
            Warnings = data.Warnings.Where(warning => warning.Key == "day:" + today || warning.Key == "month:" + today[..7])
                .ToDictionary(warning => warning.Key, warning => warning.Value, StringComparer.Ordinal),
            RecentStarts = data.RecentStarts.Where(started => started > now - TimeSpan.FromHours(1)).Order().ToList()
        };
    }

    private static Dictionary<string, AiSpendingDayTotal> Fold(IReadOnlyDictionary<string, AiSpendingDayTotal> existing, IEnumerable<AiSpendingEntry> entries)
    {
        var totals = new Dictionary<string, AiSpendingDayTotal>(existing, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var total = totals.TryGetValue(entry.Day, out var found) ? found : new AiSpendingDayTotal();
            var providers = new Dictionary<string, decimal>(total.Providers, StringComparer.Ordinal);
            providers[entry.Provider] = (providers.TryGetValue(entry.Provider, out var amount) ? amount : 0) + entry.ChargedUsd;
            totals[entry.Day] = total with
            {
                TotalUsd = total.TotalUsd + entry.ChargedUsd,
                Requests = total.Requests + 1,
                Providers = providers
            };
        }

        return totals;
    }

    private (AiSpendingPolicy Policy, string? Problem) ReadPolicy()
    {
        string? text;
        try
        {
            text = _store.Read(AiSpendingFiles.PolicyFileName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (AiSpendingPolicy.Default, "policy file could not be read");
        }

        // Missing on first use only: once the ledger exists, or the record ever existed here, a
        // missing policy is damage (stopped).
        if (text is null)
        {
            return _store.Exists(AiSpendingFiles.LedgerFileName) || _store.WasCreated()
                ? (AiSpendingPolicy.Default with { ExternalAiEnabled = false }, "policy file is missing")
                : (AiSpendingPolicy.Default, null);
        }
        try
        {
            var policy = JsonSerializer.Deserialize<AiSpendingPolicy>(text, Json);
            if (policy is null) return (AiSpendingPolicy.Default, "policy file is empty");
            return (policy, policy.Problem());
        }
        catch (JsonException)
        {
            return (AiSpendingPolicy.Default, "policy file is not valid");
        }
    }

    private (AiSpendingLedgerData? Data, string? Problem) ReadLedger()
    {
        string? text;
        try
        {
            text = _store.Read(AiSpendingFiles.LedgerFileName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, "ledger file could not be read");
        }

        // Missing on first use only: once the policy exists, or the record ever existed here, a
        // missing ledger has lost its counts.
        if (text is null)
        {
            return _store.Exists(AiSpendingFiles.PolicyFileName) || _store.WasCreated() ? (null, "ledger file is missing") : (new AiSpendingLedgerData(), null);

        }
        try
        {
            var data = JsonSerializer.Deserialize<AiSpendingLedgerData>(text, Json);
            if (data is null || data.Version != 1 || data.Entries is null || data.DailyTotals is null || data.Warnings is null || data.RecentStarts is null
                || data.Unresolved is null || data.StopGeneration < 0)
            {
                return (null, "ledger file is not valid");
            }

            foreach (var entry in data.Entries)
            {
                if (entry.ReservedUsd < 0 || entry.CostUsd < 0 || entry.Day.Length != 10 || entry.StopGeneration < 0
                    || entry.State is not (AiSpendingStates.Reserved or AiSpendingStates.Settled or AiSpendingStates.Unknown or AiSpendingStates.Released))
                {
                    return (null, "ledger file is not valid");
                }
            }

            return (data, null);
        }
        catch (JsonException)
        {
            return (null, "ledger file is not valid");
        }
    }

    private void WriteLedger(AiSpendingLedgerData data) =>
        _store.Write(AiSpendingFiles.LedgerFileName, JsonSerializer.Serialize(data, Json));

    private static string Clip(string? value, int length)
    {
        var text = (value ?? "").Trim();
        return text.Length <= length ? text : text[..length];
    }

    private bool Locked(Func<bool> action, Action onBusy)
    {
        using var held = _store.Lock();
        if (held is null)
        {
            onBusy();
            return false;
        }

        return action();
    }

    private interface IStore
    {
        /// <summary>Null when the lock could not be taken in time.</summary>
        IDisposable? Lock();

        string? Read(string name);

        bool Exists(string name);

        /// <summary>True once either file has ever been written here (it survives the folder being deleted).</summary>
        bool WasCreated();

        void Write(string name, string text);

        string Keep(string name, DateTimeOffset now);

        /// <summary>Marks a request as running in this process until disposed, or until the process ends in any way.</summary>
        IDisposable Hold(string id);

        /// <summary>Whether some process still holds a request's reservation. Not told for sure: false (it counts as left behind).</summary>
        bool IsHeld(string id);
    }

    private sealed class FileStore(string root, TimeSpan? lockWait = null) : IStore
    {
        private readonly TimeSpan _lockWait = lockWait ?? TimeSpan.FromSeconds(5);

        public string Root { get; } = Path.GetFullPath(root);

        public IDisposable? Lock()
        {
            Directory.CreateDirectory(Root);
            var mutex = new Mutex(false, AiSpendingFiles.MutexName(Root));
            bool held;
            try
            {
                held = mutex.WaitOne(_lockWait);
            }
            catch (AbandonedMutexException)
            {
                // The other holder ended without releasing; every write is an atomic replace, so the files are whole.
                held = true;
            }

            if (held) return new Held(mutex);
            mutex.Dispose();
            return null;
        }

        public string? Read(string name)
        {
            var path = Path.Combine(Root, name);
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }

        public bool Exists(string name) => File.Exists(Path.Combine(Root, name));

        public bool WasCreated() => AiSpendingFiles.InUseMarker(Root) is { } marker && File.Exists(marker);

        public void Write(string name, string text)
        {
            // The marker first, so a crash between the two never leaves files without it.
            if (AiSpendingFiles.InUseMarker(Root) is { } marker && !File.Exists(marker))
            {
                File.WriteAllText(marker,
                    "FloatingTools and Adaptive AI Menu: the AI spending record in the folder beside this file existed. " +
                    "If that folder is missing, external AI stays stopped until you recover in Settings. Delete this file only with that folder.\r\n",
                    new UTF8Encoding(false));
            }

            var path = Path.Combine(Root, name);
            var temporary = Path.Combine(Root, "." + name + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                // Through to the disk before it replaces the file: what a reservation protects must survive a crash.
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(new UTF8Encoding(false).GetBytes(text));
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(temporary); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }

        public string Keep(string name, DateTimeOffset now)
        {
            var path = Path.Combine(Root, name);
            var kept = Path.Combine(Root, Path.GetFileNameWithoutExtension(name) + ".damaged-" + now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".json");
            if (File.Exists(path)) File.Move(path, kept, overwrite: false);
            return kept;
        }

        // Session-local like the lock; Windows removes it with its last handle, also when the process is ended.
        public IDisposable Hold(string id) => new EventWaitHandle(false, EventResetMode.ManualReset, HoldName(id));

        public bool IsHeld(string id)
        {
            try
            {
                if (!OperatingSystem.IsWindows() || !EventWaitHandle.TryOpenExisting(HoldName(id), out var handle)) return false;
                handle.Dispose();
                return true;
            }
            catch (Exception exception) when (IsStorageFailure(exception) || exception is ArgumentException)
            {
                return false;
            }
        }

        private string HoldName(string id) => AiSpendingFiles.MutexName(Root) + "-" + id;

        private sealed class Held(Mutex mutex) : IDisposable
        {
            public void Dispose()
            {
                mutex.ReleaseMutex();
                mutex.Dispose();
            }
        }
    }

    private sealed class MemoryStore : IStore
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

        public IDisposable? Lock()
        {
            _gate.Wait();
            return new Released(_gate);
        }

        public string? Read(string name) => _files.TryGetValue(name, out var text) ? text : null;

        public bool Exists(string name) => _files.ContainsKey(name);

        private bool _created;

        public void Remove(string name) => _files.Remove(name);

        public bool WasCreated() => _created;

        public void Write(string name, string text)
        {
            _files[name] = text;
            _created = true;
        }

        public string Keep(string name, DateTimeOffset now)
        {
            var kept = name + ".damaged";
            if (_files.Remove(name, out var text)) _files[kept] = text;
            return kept;
        }

        private readonly HashSet<string> _held = new(StringComparer.Ordinal);

        public IDisposable Hold(string id)
        {
            lock (_held) _held.Add(id);
            return new Ended(() => { lock (_held) _held.Remove(id); });
        }

        public bool IsHeld(string id)
        {
            lock (_held) return _held.Contains(id);
        }

        private sealed class Ended(Action end) : IDisposable
        {
            public void Dispose() => end();
        }

        /// <summary>Tests: puts raw text in a file (a damaged ledger).</summary>
        internal void Put(string name, string text) => _files[name] = text;

        private sealed class Released(SemaphoreSlim gate) : IDisposable
        {
            public void Dispose() => gate.Release();
        }
    }

    /// <summary>Tests: this app ends now, without recording anything more (as when its process is ended).</summary>
    public void EndProcessForTests()
    {
        lock (_gate)
        {
            foreach (var (_, hold) in _running.Values) hold.Dispose();
            _running.Clear();
            _unwritten.Clear();
        }
    }

    /// <summary>Tests: a reservation in the files as one whose request is running (until disposed).</summary>
    public IDisposable HoldForTests(string reservationId) => _store.Hold(reservationId);

    /// <summary>Tests: writes raw text into one of the in-memory files.</summary>
    public void PutRawForTests(string fileName, string text)
    {
        if (_store is not MemoryStore memory) throw new InvalidOperationException("Only an in-memory ledger accepts raw test files.");
        using (memory.Lock()) memory.Put(fileName, text);
    }

    /// <summary>Tests: the raw text of one of the in-memory files (null when it does not exist).</summary>
    public string? ReadRawForTests(string fileName)
    {
        if (_store is not MemoryStore memory) throw new InvalidOperationException("Only an in-memory ledger gives raw test files.");
        using (memory.Lock()) return memory.Read(fileName);
    }

    /// <summary>Tests: removes one of the in-memory files (a file deleted or lost outside the apps).</summary>

    public void DeleteForTests(string fileName)
    {
        if (_store is not MemoryStore memory) throw new InvalidOperationException("Only an in-memory ledger accepts test changes.");
        using (memory.Lock()) memory.Remove(fileName);
    }
}

/// <summary>
/// Watches the shared folder so a change made by the other app (the emergency stop above all)
/// reaches this one at once, and also reads the stop state on a timer, so a missed or failed
/// folder event only delays the reaction by up to <see cref="PollInterval"/>. Every request still
/// checks the policy under the lock before anything is sent.
/// </summary>
public sealed class AiSpendingWatcher : IDisposable
{
    /// <summary>How often the stop state is read even without a folder event.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly FileSystemWatcher? _watcher;
    private readonly Timer _debounce;
    private readonly Timer? _poll;
    private readonly Func<AiSpendingStopState?>? _readStopState;
    private readonly Lock _gate = new();
    private long? _generation;
    private bool _stopped;

    /// <param name="readStopState">The ledger's <see cref="AiSpendingLedger.ReadStopState"/>; null: no <see cref="StopRequested"/>.</param>
    public AiSpendingWatcher(string root, Func<AiSpendingStopState?>? readStopState = null, TimeSpan? pollInterval = null)
    {
        _readStopState = readStopState;
        if (readStopState?.Invoke() is { } initial)
        {
            _generation = initial.StopGeneration;
            _stopped = initial.Stopped;
        }

        _debounce = new Timer(_ =>
        {
            CheckStop();
            Changed?.Invoke(this, EventArgs.Empty);
        });
        if (readStopState is not null)
        {
            var interval = pollInterval ?? PollInterval;
            _poll = new Timer(_ => CheckStop(), null, interval, interval);
        }

        try
        {
            Directory.CreateDirectory(root);
            _watcher = new FileSystemWatcher(root, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false
            };
            _watcher.Changed += (_, _) => Poke();
            _watcher.Created += (_, _) => Poke();
            _watcher.Renamed += (_, _) => Poke();
            _watcher.Deleted += (_, _) => Poke();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _watcher = null;
        }
    }

    /// <summary>Raised on a thread-pool thread, at most every 150 ms.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised on a thread-pool thread when external AI becomes stopped (or its rules unreadable),
    /// or when the stop generation moved since the last look (a stop and a quick Resume): the app
    /// stops every request it is running. Not raised again while it simply stays stopped.
    /// </summary>
    public event EventHandler? StopRequested;

    public void Dispose()
    {
        _poll?.Dispose();
        _watcher?.Dispose();
        _debounce.Dispose();
    }

    /// <summary>Reads the stop state now (also run by the folder events and the timer).</summary>
    public void CheckStop()
    {
        if (_readStopState?.Invoke() is not { } state) return;
        bool raise;
        lock (_gate)
        {
            raise = state.Stopped && !_stopped || _generation is { } seen && seen != state.StopGeneration;
            _generation = state.StopGeneration;
            _stopped = state.Stopped;
        }

        if (raise) StopRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Poke() => _debounce.Change(150, Timeout.Infinite);
}
