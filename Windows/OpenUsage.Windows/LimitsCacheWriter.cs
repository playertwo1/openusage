using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenUsage.Windows;

public sealed class LimitsCacheWriter
{
    public const string SchemaVersion = "openusage.limits.v1";
    public const string FileName = "limits-cache.json";
    private static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Lock gate = new();
    private readonly Lock scheduleGate = new();
    private readonly string path;
    private bool writePending;
    private bool workerRunning;
    private Task activeBackgroundTask = Task.CompletedTask;
    private Func<(IReadOnlyList<Account> Accounts, IReadOnlyDictionary<Guid, AccountStatus> Statuses, DisplayPreferences Display, IReadOnlySet<Guid>? Disabled)>? pendingSnapshotProvider;
    private Func<TimeSpan?>? pendingEffectiveRefreshIntervalProvider;
    private CancellationToken pendingCancellationToken;
    private Action<Exception>? pendingErrorHandler;

    public string CachePath => path;

    public LimitsCacheWriter(string? directory = null)
    {
        path = Path.Combine(directory ?? AccountStore.DataDirectory, FileName);
    }

    public static string AccountId(Account account) => AccountId(account.Kind, account.Id);

    public static string AccountId(ProviderKind kind, Guid id)
        => $"{kind.ToString().ToLowerInvariant()}@{id.ToString("N")[..8]}";

    public static string FormatTimestamp(DateTimeOffset value)
        => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public byte[] Serialize(
        IReadOnlyList<Account> accounts,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DisplayPreferences display,
        DateTimeOffset generatedAt,
        IReadOnlySet<Guid>? disabled = null,
        TimeSpan? effectiveRefreshInterval = null)
    {
        var ttl = effectiveRefreshInterval ?? display.PrimaryRefreshInterval() ?? DefaultRefreshInterval;
        var providers = new Dictionary<string, WireProvider>(StringComparer.Ordinal);

        foreach (var account in accounts)
        {
            if (disabled?.Contains(account.Id) == true) continue;
            if (!statuses.TryGetValue(account.Id, out var status)
                || status.Snapshot is not { } snapshot
                || status.FetchedAt is not { } fetchedAt)
            {
                continue;
            }

            var expiresAt = fetchedAt + ttl;
            var resources = MapResources(account.Kind, snapshot.Metrics);
            providers[AccountId(account)] = new WireProvider(
                DisplayName: account.Kind.Name(),
                Plan: string.IsNullOrWhiteSpace(snapshot.Plan) ? null : snapshot.Plan,
                FetchedAt: FormatTimestamp(fetchedAt),
                ExpiresAt: FormatTimestamp(expiresAt),
                Stale: generatedAt >= expiresAt,
                Resources: resources);
        }

        var envelope = new WireEnvelope(
            Schema: SchemaVersion,
            GeneratedAt: FormatTimestamp(generatedAt),
            Providers: providers,
            Errors: []);

        return JsonSerializer.SerializeToUtf8Bytes(envelope, SerializerOptions);
    }

    public void Write(
        IReadOnlyList<Account> accounts,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DisplayPreferences display,
        DateTimeOffset? now = null,
        IReadOnlySet<Guid>? disabled = null,
        TimeSpan? effectiveRefreshInterval = null)
    {
        var payload = Serialize(accounts, statuses, display, now ?? DateTimeOffset.UtcNow, disabled, effectiveRefreshInterval);
        lock (gate)
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(payload);
                    file.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public void ScheduleWrite(
        Func<(IReadOnlyList<Account> Accounts, IReadOnlyDictionary<Guid, AccountStatus> Statuses, DisplayPreferences Display, IReadOnlySet<Guid>? Disabled)> snapshotProvider,
        CancellationToken cancellationToken = default,
        Action<Exception>? onError = null,
        Func<TimeSpan?>? effectiveRefreshIntervalProvider = null)
    {
        if (cancellationToken.IsCancellationRequested) return;
        lock (scheduleGate)
        {
            pendingSnapshotProvider = snapshotProvider;
            pendingEffectiveRefreshIntervalProvider = effectiveRefreshIntervalProvider;
            pendingCancellationToken = cancellationToken;
            pendingErrorHandler = onError;
            writePending = true;
            if (workerRunning) return;
            workerRunning = true;
            activeBackgroundTask = Task.Run(DrainScheduledWrites);
        }
    }

    internal Task WaitForIdleAsync()
    {
        lock (scheduleGate)
            return activeBackgroundTask;
    }

    private void DrainScheduledWrites()
    {
        while (true)
        {
            Func<(IReadOnlyList<Account> Accounts, IReadOnlyDictionary<Guid, AccountStatus> Statuses, DisplayPreferences Display, IReadOnlySet<Guid>? Disabled)>? provider;
            Func<TimeSpan?>? effectiveIntervalProvider;
            CancellationToken ct;
            Action<Exception>? onError;
            lock (scheduleGate)
            {
                if (!writePending)
                {
                    workerRunning = false;
                    return;
                }
                writePending = false;
                provider = pendingSnapshotProvider;
                effectiveIntervalProvider = pendingEffectiveRefreshIntervalProvider;
                ct = pendingCancellationToken;
                onError = pendingErrorHandler;
            }

            if (ct.IsCancellationRequested || provider is null)
            {
                lock (scheduleGate)
                {
                    if (!writePending)
                    {
                        workerRunning = false;
                        return;
                    }
                }
                continue;
            }

            try
            {
                var (accounts, statuses, display, disabled) = provider();
                if (!ct.IsCancellationRequested)
                    Write(accounts, statuses, display, disabled: disabled, effectiveRefreshInterval: effectiveIntervalProvider?.Invoke());
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested) { }
            catch (Exception error)
            {
                onError?.Invoke(error);
            }
        }
    }

    internal static Dictionary<string, WireResource> MapResources(ProviderKind kind, IReadOnlyList<Metric> metrics)
    {
        var resources = new Dictionary<string, WireResource>(StringComparer.Ordinal);
        foreach (var metric in metrics)
        {
            if (!double.IsFinite(metric.Value)) continue;
            if (metric.Limit is double lim && !double.IsFinite(lim)) continue;

            var mapped = MapMetric(kind, metric);
            if (mapped is { } entry)
                resources[entry.Key] = entry.Resource;
        }
        return resources;
    }

    private static (string Key, WireResource Resource)? MapMetric(ProviderKind kind, Metric metric) => kind switch
    {
        ProviderKind.Claude => metric.Label switch
        {
            "Session" => ("session", BoundedConsumption(metric, "percent", 100, windowSeconds: 18000)),
            "Weekly" => ("weekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Sonnet" => ("sonnet", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Fable" => ("fable", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Extra Usage" => ("extraUsage", ConsumptionOrBounded(metric, "usd")),
            "Limit Resets" => ("rateLimitResets", Balance(metric, "resets")),
            _ => null
        },
        ProviderKind.Codex => metric.Label switch
        {
            "Session" => ("session", BoundedConsumption(metric, "percent", 100, windowSeconds: 18000)),
            "Weekly" => ("weekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Spark" => ("spark", BoundedConsumption(metric, "percent", 100, windowSeconds: 18000)),
            "Spark Weekly" => ("sparkWeekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Extra Usage" => ("credits", Balance(metric, "credits")),
            "Limit Resets" => ("rateLimitResets", Balance(metric, "resets")),
            _ => null
        },
        ProviderKind.Cursor => metric.Label switch
        {
            "Total Usage" => ("totalUsage", BoundedConsumption(metric, ResolveUnit(metric, "percent"), metric.Limit ?? 100)),
            "Cursor Models" => ("autoUsage", BoundedConsumption(metric, "percent", 100)),
            "Other Models" => ("apiUsage", BoundedConsumption(metric, "percent", 100)),
            "Extra Usage" => ("onDemand", ConsumptionOrBounded(metric, "usd")),
            "Grok Bot" => ("grokBot", BoundedConsumption(metric, "percent", 100)),
            "Requests" => ("requests", BoundedConsumption(metric, "requests", metric.Limit ?? 500)),
            "Credits" => ("credits", Balance(metric, "usd")),
            _ => null
        },
        ProviderKind.Amp => metric.Label switch
        {
            "Agent Usage" => ("agent", ConsumptionOrBounded(metric, "usd")),
            "Orb Hours" => ("orbHours", ConsumptionOrBounded(metric, "hours")),
            "Amp Free" => ("free", BoundedConsumption(metric, "percent", 100, windowSeconds: 86400)),
            "Individual Credits" => ("credits", Balance(metric, "usd")),
            _ => null
        },
        ProviderKind.Capy => metric.Label switch
        {
            "Credits" => MapCapyResource("credits", metric, "usd"),
            "Reviews" => MapCapyResource("reviews", metric, "credits"),
            "Minutes" => MapCapyResource("minutes", metric, "minutes"),
            _ => null
        },
        ProviderKind.Antigravity => metric.Label switch
        {
            "Gemini 5h" => ("geminiSession", BoundedConsumption(metric, "percent", 100, windowSeconds: 18000)),
            "Gemini" => ("geminiWeekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Argon" => ("argonWeekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Claude 5h" => ("nonGeminiSession", BoundedConsumption(metric, "percent", 100, windowSeconds: 18000)),
            "Claude Weekly" => ("nonGeminiWeekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            _ => null
        },
        ProviderKind.Copilot => metric.Label switch
        {
            "Credits" => ("premiumCredits", CopilotPremiumCredits(metric)),
            "Extra Usage" => ("extraUsage", UnboundedConsumption(metric, "count")),
            "Chat" => ("chat", BoundedConsumption(metric, "percent", 100)),
            "Completions" => ("completions", BoundedConsumption(metric, "percent", 100)),
            _ => null
        },
        ProviderKind.Grok => metric.Label switch
        {
            "Weekly" => ("weekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            _ => null
        },
        ProviderKind.Ollama => metric.Label switch
        {
            "Session" => ("session", BoundedConsumption(metric, "percent", 100)),
            "Weekly" => ("weekly", BoundedConsumption(metric, "percent", 100)),
            "Monthly" => ("monthly", BoundedConsumption(metric, ResolveUnit(metric, "percent"), metric.Limit ?? 100)),
            "Extra Usage" => ("purchasedCredits", Balance(metric, "usd")),
            _ => null
        },
        ProviderKind.OpenCode => metric.Label switch
        {
            "Session" => ("session", BoundedConsumption(metric, "percent", 100, windowSeconds: 18000)),
            "Weekly" => ("weekly", BoundedConsumption(metric, "percent", 100, windowSeconds: 604800)),
            "Monthly" => ("monthly", BoundedConsumption(metric, "percent", 100)),
            _ => null
        },
        ProviderKind.OpenRouter => metric.Label switch
        {
            "Balance" => ("balance", Balance(metric, "usd")),
            _ => null
        },
        ProviderKind.Zai => metric.Label switch
        {
            "Session" => ("session", BoundedConsumption(metric, "percent", 100)),
            "Weekly" => ("weekly", BoundedConsumption(metric, "percent", 100)),
            "Web Searches" => ("webSearches", BoundedConsumption(metric, "searches", metric.Limit ?? 0)),
            _ => null
        },
        _ => null
    };

    private static WireResource CopilotPremiumCredits(Metric metric)
    {
        var unit = ResolveUnit(metric, "credits");
        if (unit == "percent" || metric.Limit is > 0)
            return BoundedConsumption(metric, unit, metric.Limit ?? 100);
        return UnboundedConsumption(metric, unit);
    }

    private static WireResource ConsumptionOrBounded(Metric metric, string defaultUnit)
    {
        var unit = ResolveUnit(metric, defaultUnit);
        return metric.Limit is > 0
            ? BoundedConsumption(metric, unit, metric.Limit.Value)
            : UnboundedConsumption(metric, unit);
    }

    private static (string Key, WireResource Resource)? MapCapyResource(string key, Metric metric, string defaultUnit)
    {
        var unit = ResolveUnit(metric, defaultUnit);
        if (metric.Limit is > 0)
            return (key, BoundedConsumption(metric, unit, metric.Limit.Value));
        if (string.Equals(metric.Text?.Trim(), "Unlimited", StringComparison.OrdinalIgnoreCase))
            return null;
        return (key, Balance(metric, unit));
    }

    private static WireResource BoundedConsumption(Metric metric, string unit, double rawLimit, double? windowSeconds = null)
    {
        var limit = Math.Max(0, rawLimit);
        var used = Math.Max(0, metric.Value);
        var remaining = Math.Max(0, limit - used);
        double? utilization = limit > 0 ? used / limit : null;
        return new WireResource(
            Kind: "consumption",
            Unit: unit,
            Used: used,
            Available: null,
            Limit: limit,
            Remaining: remaining,
            Utilization: utilization,
            ResetsAt: metric.ResetsAt is { } reset ? FormatTimestamp(reset) : null,
            WindowSeconds: windowSeconds);
    }

    private static WireResource UnboundedConsumption(Metric metric, string unit)
        => new(
            Kind: "consumption",
            Unit: unit,
            Used: Math.Max(0, metric.Value),
            Available: null,
            Limit: null,
            Remaining: null,
            Utilization: null,
            ResetsAt: metric.ResetsAt is { } reset ? FormatTimestamp(reset) : null,
            WindowSeconds: null);

    private static WireResource Balance(Metric metric, string unit)
        => new(
            Kind: "balance",
            Unit: unit,
            Used: null,
            Available: Math.Max(0, metric.Value),
            Limit: null,
            Remaining: null,
            Utilization: null,
            ResetsAt: null,
            WindowSeconds: null);

    private static string ResolveUnit(Metric metric, string fallback)
        => string.IsNullOrWhiteSpace(metric.Unit) ? fallback : metric.Unit.Trim();

    internal sealed record WireEnvelope(
        [property: JsonPropertyName("schema")] string Schema,
        [property: JsonPropertyName("generatedAt")] string GeneratedAt,
        [property: JsonPropertyName("providers")] Dictionary<string, WireProvider> Providers,
        [property: JsonPropertyName("errors")] string[] Errors);

    internal sealed record WireProvider(
        [property: JsonPropertyName("displayName")] string DisplayName,
        [property: JsonPropertyName("plan")] string? Plan,
        [property: JsonPropertyName("fetchedAt")] string FetchedAt,
        [property: JsonPropertyName("expiresAt")] string ExpiresAt,
        [property: JsonPropertyName("stale")] bool Stale,
        [property: JsonPropertyName("resources")] Dictionary<string, WireResource> Resources);

    internal sealed record WireResource(
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("unit")] string Unit,
        [property: JsonPropertyName("used")] double? Used,
        [property: JsonPropertyName("available")] double? Available,
        [property: JsonPropertyName("limit")] double? Limit,
        [property: JsonPropertyName("remaining")] double? Remaining,
        [property: JsonPropertyName("utilization")] double? Utilization,
        [property: JsonPropertyName("resetsAt")] string? ResetsAt,
        [property: JsonPropertyName("windowSeconds")] double? WindowSeconds);
}
