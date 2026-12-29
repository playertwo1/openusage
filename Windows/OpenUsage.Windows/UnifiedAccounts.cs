namespace OpenUsage.Windows;

/// <summary>One provider's enabled accounts shown as a single aggregated card.</summary>
public sealed record UnifiedAccountGroup(
    ProviderKind Kind,
    IReadOnlyList<Account> Accounts,
    string? Plan,
    IReadOnlyList<Metric> Metrics,
    int ErrorCount,
    int LoadingCount,
    IReadOnlyList<Account>? ErrorAccounts = null,
    IReadOnlyList<Account>? ReauthAccounts = null,
    DateTimeOffset? OldestFetchedAt = null,
    int StaleCount = 0)
{
    public int Count => Accounts.Count;
    public IReadOnlyList<Account> ErroredAccounts => ErrorAccounts ?? [];
    public IReadOnlyList<Account> NeedsReauthAccounts => ReauthAccounts ?? [];
    public int NeedsReauthCount => NeedsReauthAccounts.Count;
}

/// <summary>Pure aggregation of several accounts of one provider (Unify Accounts).</summary>
public static class UnifiedAccounts
{
    public static bool ShouldUnify(DisplayPreferences display, int enabledAccounts)
        => display.UnifyAccounts && enabledAccounts >= 2;

    /// <summary>
    /// Builds the unified group for <paramref name="accounts"/> (enabled accounts of the same provider, in order),
    /// or null when unifying is off or fewer than two accounts are given.
    /// <paramref name="visible"/> filters out metrics the user hid, so they do not leak into the totals.
    /// </summary>
    public static UnifiedAccountGroup? Build(
        IReadOnlyList<Account> accounts,
        Func<Account, AccountStatus?> statusOf,
        DisplayPreferences display,
        Func<Account, Metric, bool>? visible = null,
        DateTimeOffset? now = null,
        TimeSpan? effectiveInterval = null)
    {
        if (!ShouldUnify(display, accounts.Count)) return null;
        var perAccount = new List<IReadOnlyList<Metric>>();
        var plans = new List<string?>();
        var errorAccounts = new List<Account>();
        var reauthAccounts = new List<Account>();
        DateTimeOffset? oldestFetched = null;
        int errors = 0, loading = 0, stale = 0;
        foreach (var account in accounts)
        {
            var status = statusOf(account);
            if (!string.IsNullOrEmpty(status?.Error) || status?.NeedsReauth == true)
            {
                errors++;
                errorAccounts.Add(account);
                if (status.NeedsReauth) reauthAccounts.Add(account);
            }
            else if (status?.Snapshot is null) loading++;
            if (status?.FetchedAt is DateTimeOffset fetched)
            {
                if (oldestFetched is null || fetched < oldestFetched) oldestFetched = fetched;
                if (now is DateTimeOffset current && display.IsStale(fetched, current, effectiveInterval)) stale++;
            }
            if (status?.Snapshot is UsageSnapshot snapshot)
            {
                plans.Add(snapshot.Plan);
                perAccount.Add(snapshot.Metrics.Where(m => visible?.Invoke(account, m) ?? true).ToList());
            }
        }
        return new UnifiedAccountGroup(
            accounts[0].Kind,
            accounts,
            SharedPlan(plans),
            Pool(perAccount),
            errors,
            loading,
            errorAccounts,
            reauthAccounts,
            oldestFetched,
            stale);
    }

    /// <summary>The plan every reporting account shares, or null when they differ or none is known.</summary>
    public static string? SharedPlan(IEnumerable<string?> plans)
    {
        var list = plans.ToList();
        if (list.Count == 0 || list.Any(string.IsNullOrWhiteSpace)) return null;
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? list[0] : null;
    }

    /// <summary>Pools each metric label across the accounts that report it, in first-seen order.</summary>
    public static IReadOnlyList<Metric> Pool(IEnumerable<IReadOnlyList<Metric>> perAccount)
    {
        var order = new List<(string Label, string Unit, bool IsText)>();
        var buckets = new Dictionary<(string, string, bool), List<Metric>>();
        foreach (var metrics in perAccount)
            foreach (var metric in metrics)
            {
                var key = (metric.Label, metric.Unit, metric.Text is not null);
                if (!buckets.TryGetValue(key, out var bucket))
                {
                    buckets[key] = bucket = [];
                    order.Add(key);
                }
                bucket.Add(metric);
            }
        return order.Select(key => PoolOne(buckets[key])).ToList();
    }

    private static Metric PoolOne(List<Metric> readings)
    {
        var first = readings[0];
        var resetsAt = readings.Where(m => m.ResetsAt is not null).Select(m => m.ResetsAt).Min();
        if (first.Text is not null)
        {
            var text = string.Join(" · ", readings.Select(m => m.Text!).Distinct());
            return new Metric(first.Label, 0, null, first.Unit, resetsAt, text);
        }
        if (first.Unit == "percent")
        {
            // An account over its cap counts only up to that cap.
            var average = readings.Average(m => m.Percent ?? 0);
            return new Metric(first.Label, average, null, "percent", resetsAt);
        }
        var capped = readings.Where(m => m.Limit is > 0).ToList();
        if (capped.Count == readings.Count)
        {
            var used = readings.Sum(m => Math.Min(m.Value, m.Limit!.Value));
            return new Metric(first.Label, used, readings.Sum(m => m.Limit!.Value), first.Unit, resetsAt);
        }
        // Mixed capped/uncapped or plain balances: add what each spent, no shared limit.
        var total = readings.Sum(m => m.Limit is > 0 ? Math.Min(m.Value, m.Limit.Value) : m.Value);
        return new Metric(first.Label, total, null, first.Unit, resetsAt);
    }
}
