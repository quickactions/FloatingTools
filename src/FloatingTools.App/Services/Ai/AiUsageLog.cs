namespace FloatingTools.App.Services.Ai;

public enum AiRequestOutcome
{
    Completed,
    Failed,
    Cancelled
}

/// <summary>
/// One request's accounting: who answered, how long it took and the token counts the provider
/// reported. Never the request, the reply or the key.
/// </summary>
public sealed record AiUsageRecord(
    DateTimeOffset StartedAt,
    AiPurpose Purpose,
    AiProviderId Provider,
    string Model,
    TimeSpan Duration,
    AiRequestOutcome Outcome,
    AiUsage Usage,
    AiErrorKind? Error = null);

/// <summary>Session totals for one provider and model.</summary>
public sealed record AiUsageTotal(
    AiProviderId Provider,
    string Model,
    int Requests,
    long InputTokens,
    long OutputTokens,
    long CachedInputTokens,
    int RequestsWithoutUsage);

/// <summary>
/// The current session's AI requests, in memory only and bounded. Costs are not estimated:
/// prices differ by account and change over time, so only the providers' own token counts
/// are shown.
/// </summary>
public sealed class AiUsageLog
{
    public const int Capacity = 200;

    private readonly Lock _gate = new();
    private readonly LinkedList<AiUsageRecord> _records = new();
    private readonly Dictionary<(AiProviderId, string), AiUsageTotal> _totals = [];

    public event EventHandler? Changed;

    public void Add(AiUsageRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            _records.AddFirst(record);
            if (_records.Count > Capacity) _records.RemoveLast();
            if (record.Outcome == AiRequestOutcome.Completed)
            {
                var key = (record.Provider, record.Model);
                var total = _totals.TryGetValue(key, out var existing)
                    ? existing
                    : new AiUsageTotal(record.Provider, record.Model, 0, 0, 0, 0, 0);
                var hasUsage = record.Usage.InputTokens is not null || record.Usage.OutputTokens is not null;
                _totals[key] = total with
                {
                    Requests = total.Requests + 1,
                    InputTokens = total.InputTokens + (record.Usage.InputTokens ?? 0),
                    OutputTokens = total.OutputTokens + (record.Usage.OutputTokens ?? 0),
                    CachedInputTokens = total.CachedInputTokens + (record.Usage.CachedInputTokens ?? 0),
                    RequestsWithoutUsage = total.RequestsWithoutUsage + (hasUsage ? 0 : 1)
                };
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The most recent requests, newest first.</summary>
    public IReadOnlyList<AiUsageRecord> Recent(int count = Capacity)
    {
        lock (_gate) return [.. _records.Take(Math.Max(0, count))];
    }

    public IReadOnlyList<AiUsageTotal> Totals()
    {
        lock (_gate)
        {
            return [.. _totals.Values.OrderBy(total => total.Provider).ThenBy(total => total.Model, StringComparer.Ordinal)];
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _records.Clear();
            _totals.Clear();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
