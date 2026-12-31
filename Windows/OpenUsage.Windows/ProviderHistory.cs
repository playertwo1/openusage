using System.Collections.Concurrent;

namespace OpenUsage.Windows;

public enum HistoryPrimaryMetric
{
    SpendUsd,
    Tokens,
    Requests
}

public sealed record HistoryDay(
    DateOnly DateUtc,
    double? SpendUsd,
    long? Requests,
    long? PromptTokens,
    long? CompletionTokens,
    long? ReasoningTokens,
    long? TotalTokens,
    bool HasPartialData = false);

public sealed record HistoryModelBreakdown(
    string Model,
    double? SpendUsd,
    long? Requests,
    long? TotalTokens,
    bool HasPartialData = false);

public sealed record ProviderHistorySnapshot(
    ProviderKind Provider,
    DateOnly? RangeStartUtc,
    DateOnly? RangeEndUtc,
    HistoryPrimaryMetric PrimaryMetric,
    IReadOnlyList<HistoryDay> Days,
    IReadOnlyList<HistoryModelBreakdown> Models,
    double? TotalSpendUsd,
    long? TotalRequests,
    long? TotalTokens,
    bool IsPartial,
    DateTimeOffset FetchedAtUtc);

public enum HistoryLoadState
{
    Idle,
    Loading,
    Loaded,
    Empty,
    Unsupported,
    AuthRequired,
    RateLimited,
    Error
}

public sealed record HistoryViewState(
    HistoryLoadState State,
    ProviderHistorySnapshot? Snapshot = null,
    string? Message = null,
    DateTimeOffset? RetryAfter = null,
    bool FromCache = false);

public sealed class ProviderHistoryService(Api api, Func<DateTimeOffset>? clock = null, TimeSpan? cacheTtl = null)
{
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(15);
    internal const string OpenRouterActivityUrl = "https://openrouter.ai/api/v1/activity";
    internal const string CodexHistoryUrl = "https://chatgpt.com/backend-api/wham/usage/daily-token-usage-breakdown";
    internal const string CursorHistoryUrl = "https://cursor.com/api/dashboard/get-filtered-usage-events";
    internal const string OllamaHistoryUrl = "https://ollama.com/api/usage";

    private readonly TimeSpan ttl = cacheTtl ?? DefaultCacheTtl;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, ProviderHistorySnapshot Snapshot)> cache = new();

    private DateTimeOffset Now() => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    internal int CacheCount => cache.Count;

    public static bool SupportsHistory(ProviderKind kind)
        => kind is ProviderKind.OpenRouter or ProviderKind.Codex or ProviderKind.Cursor or ProviderKind.Ollama;

    public ProviderHistorySnapshot? GetCached(Guid accountId)
    {
        var now = Now();
        if (cache.TryGetValue(accountId, out var entry) && now - entry.At < ttl)
            return entry.Snapshot;
        return null;
    }

    public void ForgetAccount(Guid accountId) => cache.TryRemove(accountId, out _);

    public async Task<(ProviderHistorySnapshot Snapshot, bool FromCache)> FetchAsync(
        Account account,
        bool force = false,
        CancellationToken ct = default)
    {
        if (!SupportsHistory(account.Kind))
            throw ProviderException.Localized("Error.Usage.UnsupportedProvider");
        if (string.IsNullOrWhiteSpace(account.Credential.AccessToken))
            throw ProviderException.Localized("Error.Usage.SignInAgain", requiresReauth: true);

        var now = Now();
        if (!force && cache.TryGetValue(account.Id, out var cached) && now - cached.At < ttl)
            return (cached.Snapshot, true);

        var snapshot = account.Kind switch
        {
            ProviderKind.OpenRouter => await FetchOpenRouterAsync(account.Credential, now, ct),
            ProviderKind.Codex => await FetchCodexAsync(account.Credential, now, ct),
            ProviderKind.Cursor => await FetchCursorAsync(account.Credential, now, ct),
            ProviderKind.Ollama => await FetchOllamaAsync(account.Credential, now, ct),
            _ => throw ProviderException.Localized("Error.Usage.UnsupportedProvider")
        };

        var storedAt = Now();
        PruneExpired(storedAt);
        cache[account.Id] = (storedAt, snapshot);
        return (snapshot, false);
    }

    private async Task<ProviderHistorySnapshot> FetchOpenRouterAsync(Credential credential, DateTimeOffset now, CancellationToken ct)
    {
        var body = await api.GetAsync(OpenRouterActivityUrl, credential.AccessToken, ct: ct);
        return ProviderHistoryMappers.OpenRouter(body, now);
    }

    private async Task<ProviderHistorySnapshot> FetchCodexAsync(Credential credential, DateTimeOffset now, CancellationToken ct)
    {
        Dictionary<string, string>? headers = null;
        if (credential.Extras?.GetValueOrDefault("chatgpt_account_id") is { Length: > 0 } id)
            headers = new() { ["ChatGPT-Account-Id"] = id };
        var body = await api.GetAsync(CodexHistoryUrl, credential.AccessToken, headers, ct);
        return ProviderHistoryMappers.Codex(body, now);
    }

    private async Task<ProviderHistorySnapshot> FetchCursorAsync(Credential credential, DateTimeOffset now, CancellationToken ct)
    {
        var session = UsageService.CursorSession(credential.AccessToken);
        if (session is null)
            throw ProviderException.Localized("Error.Usage.SignInAgain", requiresReauth: true);
        var headers = new Dictionary<string, string>
        {
            ["Cookie"] = "WorkosCursorSessionToken=" + session.Value.Session
        };
        var payload = new
        {
            startDate = now.AddDays(-30).ToUnixTimeMilliseconds(),
            endDate = now.ToUnixTimeMilliseconds(),
            page = 1,
            pageSize = 100
        };
        var body = await api.SendAsync(HttpMethod.Post, CursorHistoryUrl, body: payload, headers: headers, ct: ct);
        return ProviderHistoryMappers.Cursor(body, now);
    }

    private async Task<ProviderHistorySnapshot> FetchOllamaAsync(Credential credential, DateTimeOffset now, CancellationToken ct)
    {
        var body = await api.GetAsync(OllamaHistoryUrl, credential.AccessToken, ct: ct);
        return ProviderHistoryMappers.Ollama(body, now);
    }

    private void PruneExpired(DateTimeOffset now)
    {
        foreach (var pair in cache)
        {
            if (now - pair.Value.At >= ttl)
                cache.TryRemove(pair);
        }
    }
}
