using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public enum UsageHistoryStatus
{
    Supported,
    Unsupported,
    Empty
}

public sealed record UsageHistoryDay(
    DateOnly Date,
    double? SpendUsd,
    long? Requests,
    long? InputTokens,
    long? OutputTokens,
    long? TotalTokens);

public sealed record UsageHistoryModelBreakdown(
    string Model,
    double? SpendUsd,
    long? Requests,
    long? Tokens);

public sealed record ProviderUsageHistory(
    ProviderKind Kind,
    UsageHistoryStatus Status,
    DateOnly? RangeStartUtc,
    DateOnly? RangeEndUtc,
    double? TotalSpendUsd,
    long? TotalRequests,
    long? TotalTokens,
    IReadOnlyList<UsageHistoryDay> Days,
    IReadOnlyList<UsageHistoryModelBreakdown> Models,
    bool IsPartial = false)
{
    public static ProviderUsageHistory Unsupported(ProviderKind kind) =>
        new(kind, UsageHistoryStatus.Unsupported, null, null, null, null, null, [], []);

    public static ProviderUsageHistory Empty(ProviderKind kind) =>
        new(kind, UsageHistoryStatus.Empty, null, null, null, null, null, [], []);
}

/// <summary>
/// Fetches provider-reported usage history strictly on demand with bounded in-memory per-account TTL caching.
/// Never reads local logs or estimates dollar spend from token counts.
/// </summary>
public sealed class UsageHistoryService
{
    private readonly Api api;
    private readonly Func<DateTimeOffset> clock;
    private readonly TimeSpan cacheTtl;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset FetchedAt, ProviderUsageHistory Data)> cache = new();

    public UsageHistoryService(Api api, Func<DateTimeOffset>? clock = null, TimeSpan? cacheTtl = null)
    {
        this.api = api;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.cacheTtl = cacheTtl ?? TimeSpan.FromMinutes(5);
    }

    internal int CacheCount => cache.Count;

    public static bool SupportsHistory(ProviderKind kind) =>
        kind is ProviderKind.OpenRouter or ProviderKind.Codex or ProviderKind.Cursor or ProviderKind.Ollama;

    public void ForgetAccount(Guid accountId) => cache.TryRemove(accountId, out _);

    public async Task<ProviderUsageHistory> FetchAsync(Account account, bool force = false, CancellationToken ct = default)
    {
        if (!SupportsHistory(account.Kind))
            return ProviderUsageHistory.Unsupported(account.Kind);

        var now = clock();
        if (!force && cache.TryGetValue(account.Id, out var entry) && now - entry.FetchedAt < cacheTtl)
            return entry.Data;

        var fetched = account.Kind switch
        {
            ProviderKind.OpenRouter => await FetchOpenRouterAsync(account.Credential, ct).ConfigureAwait(false),
            ProviderKind.Codex => await FetchCodexAsync(account.Credential, ct).ConfigureAwait(false),
            ProviderKind.Cursor => await FetchCursorAsync(account.Credential, ct).ConfigureAwait(false),
            ProviderKind.Ollama => await FetchOllamaAsync(account.Credential, ct).ConfigureAwait(false),
            _ => ProviderUsageHistory.Unsupported(account.Kind)
        };

        cache[account.Id] = (clock(), fetched);
        return fetched;
    }

    private async Task<ProviderUsageHistory> FetchOpenRouterAsync(Credential credential, CancellationToken ct)
    {
        var body = await api.GetAsync("https://openrouter.ai/api/v1/activity", credential.AccessToken, ct: ct).ConfigureAwait(false);
        return MapOpenRouterHistory(body);
    }

    private async Task<ProviderUsageHistory> FetchCodexAsync(Credential credential, CancellationToken ct)
    {
        Dictionary<string, string>? headers = null;
        if (credential.Extras?.GetValueOrDefault("chatgpt_account_id") is { Length: > 0 } id)
            headers = new() { ["ChatGPT-Account-Id"] = id };
        var body = await api.GetAsync(
            "https://chatgpt.com/backend-api/wham/usage/daily-token-usage-breakdown",
            credential.AccessToken,
            headers,
            ct).ConfigureAwait(false);
        return MapCodexHistory(body);
    }

    private async Task<ProviderUsageHistory> FetchCursorAsync(Credential credential, CancellationToken ct)
    {
        var session = UsageService.CursorSession(credential.AccessToken);
        if (session is not { } validSession)
            throw ProviderException.Localized("Error.Provider.Unauthorized", 401);

        var endMs = clock().ToUnixTimeMilliseconds();
        var startMs = clock().AddDays(-30).ToUnixTimeMilliseconds();
        var headers = new Dictionary<string, string>
        {
            ["Cookie"] = "WorkosCursorSessionToken=" + validSession.Session
        };
        var body = await api.SendAsync(
            HttpMethod.Post,
            "https://cursor.com/api/dashboard/get-filtered-usage-events",
            token: null,
            body: new { startDate = startMs.ToString(CultureInfo.InvariantCulture), endDate = endMs.ToString(CultureInfo.InvariantCulture), page = 1, pageSize = 200 },
            headers: headers,
            ct: ct).ConfigureAwait(false);
        return MapCursorHistory(body);
    }

    private async Task<ProviderUsageHistory> FetchOllamaAsync(Credential credential, CancellationToken ct)
    {
        try
        {
            var body = await api.GetAsync("https://ollama.com/api/usage/history", credential.AccessToken, ct: ct).ConfigureAwait(false);
            return MapOllamaHistory(body);
        }
        catch (ProviderException ex) when (ex.StatusCode is 404 or 405 or 501)
        {
            return ProviderUsageHistory.Unsupported(ProviderKind.Ollama);
        }
    }

    public static ProviderUsageHistory MapOpenRouterHistory(JsonNode body)
    {
        if (body is not JsonObject obj || obj["data"] is not JsonArray rows)
            throw Json.Invalid();
        if (rows.Count == 0)
            return ProviderUsageHistory.Empty(ProviderKind.OpenRouter);

        var dayBuckets = new Dictionary<DateOnly, MutableDay>();
        var modelBuckets = new Dictionary<string, MutableModel>(StringComparer.Ordinal);
        var isPartial = false;

        foreach (var node in rows)
        {
            if (node is not JsonObject row) { isPartial = true; continue; }
            if (!TryParseUtcDate(row["date"] ?? row["day"], out var date)) { isPartial = true; continue; }

            var spend = row["usage"].Number();
            var requests = AsLong(row["requests"]);
            var promptTokens = AsLong(row["prompt_tokens"]);
            var completionTokens = AsLong(row["completion_tokens"]);
            var reasoningTokens = AsLong(row["reasoning_tokens"]);
            long? totalTokens = null;
            if (promptTokens.HasValue || completionTokens.HasValue || reasoningTokens.HasValue)
                totalTokens = (promptTokens ?? 0) + (completionTokens ?? 0) + (reasoningTokens ?? 0);

            if (!spend.HasValue || !requests.HasValue || !totalTokens.HasValue)
                isPartial = true;

            AccumulateDay(dayBuckets, date, spend, requests, promptTokens, completionTokens, totalTokens);

            var model = row["model"].Text() ?? row["model_permaslug"].Text();
            if (!string.IsNullOrWhiteSpace(model))
                AccumulateModel(modelBuckets, model.Trim(), spend, requests, totalTokens);
        }

        return BuildResult(ProviderKind.OpenRouter, dayBuckets, modelBuckets, isPartial);
    }

    public static ProviderUsageHistory MapCodexHistory(JsonNode body)
    {
        if (body is not JsonObject obj)
            throw Json.Invalid();
        var rows = (obj["data"] ?? obj["days"] ?? obj["daily_usage"] ?? obj["daily_breakdown"] ?? obj["breakdown"]) as JsonArray;
        if (rows is null)
            throw Json.Invalid();
        if (rows.Count == 0)
            return ProviderUsageHistory.Empty(ProviderKind.Codex);

        var dayBuckets = new Dictionary<DateOnly, MutableDay>();
        var modelBuckets = new Dictionary<string, MutableModel>(StringComparer.Ordinal);
        var isPartial = false;

        foreach (var node in rows)
        {
            if (node is not JsonObject row) { isPartial = true; continue; }
            if (!TryParseUtcDate(row["date"] ?? row["day"] ?? row["timestamp"], out var date)) { isPartial = true; continue; }

            var spend = row["spend_usd"].Number() ?? row["cost_usd"].Number();
            var requests = AsLong(row["requests"] ?? row["request_count"]);
            var input = AsLong(row["input_tokens"] ?? row["prompt_tokens"]);
            var output = AsLong(row["output_tokens"] ?? row["completion_tokens"]);
            var total = AsLong(row["total_tokens"])
                ?? (input.HasValue || output.HasValue ? (input ?? 0) + (output ?? 0) : null);

            if (!total.HasValue || !requests.HasValue || !spend.HasValue)
                isPartial = true;

            AccumulateDay(dayBuckets, date, spend, requests, input, output, total);

            var model = row["model"].Text();
            if (!string.IsNullOrWhiteSpace(model))
                AccumulateModel(modelBuckets, model.Trim(), spend, requests, total);

            if (row["models"] is JsonArray nestedModels)
            {
                foreach (var modelNode in nestedModels)
                {
                    if (modelNode is not JsonObject mObj) continue;
                    var mName = mObj["model"].Text() ?? mObj["name"].Text();
                    if (string.IsNullOrWhiteSpace(mName)) continue;
                    var mSpend = mObj["spend_usd"].Number() ?? mObj["cost_usd"].Number();
                    var mReq = AsLong(mObj["requests"] ?? mObj["request_count"]);
                    var mTok = AsLong(mObj["total_tokens"] ?? mObj["tokens"]);
                    AccumulateModel(modelBuckets, mName.Trim(), mSpend, mReq, mTok);
                }
            }
        }

        return BuildResult(ProviderKind.Codex, dayBuckets, modelBuckets, isPartial);
    }

    public static ProviderUsageHistory MapCursorHistory(JsonNode body)
    {
        if (body is not JsonObject obj)
            throw Json.Invalid();
        var rows = (obj["usageEventsDisplay"] ?? obj["usageEvents"] ?? obj["events"] ?? obj["data"]) as JsonArray;
        if (rows is null)
            throw Json.Invalid();
        if (rows.Count == 0)
            return ProviderUsageHistory.Empty(ProviderKind.Cursor);

        var dayBuckets = new Dictionary<DateOnly, MutableDay>();
        var modelBuckets = new Dictionary<string, MutableModel>(StringComparer.Ordinal);
        var isPartial = false;

        foreach (var node in rows)
        {
            if (node is not JsonObject row) { isPartial = true; continue; }
            if (!TryParseUtcDate(row["timestamp"] ?? row["date"] ?? row["createdAt"], out var date)) { isPartial = true; continue; }

            var tokenUsage = row["tokenUsage"] as JsonObject;
            var input = AsLong(tokenUsage?["inputTokens"] ?? row["inputTokens"]);
            var output = AsLong(tokenUsage?["outputTokens"] ?? row["outputTokens"]);
            var totalTokens = AsLong(tokenUsage?["totalTokens"] ?? row["totalTokens"])
                ?? (input.HasValue || output.HasValue ? (input ?? 0) + (output ?? 0) : null);

            double? spend = row["costUsd"].Number() ?? row["usageUsd"].Number();
            if (!spend.HasValue && (tokenUsage?["totalCents"].Number() ?? row["totalCents"].Number() ?? row["costCents"].Number()) is double cents)
                spend = cents / 100d;

            var requests = AsLong(row["requests"] ?? row["requestCount"]) ?? 1L;
            if (!totalTokens.HasValue && !spend.HasValue)
                isPartial = true;

            AccumulateDay(dayBuckets, date, spend, requests, input, output, totalTokens);

            var model = row["model"].Text();
            if (!string.IsNullOrWhiteSpace(model))
                AccumulateModel(modelBuckets, model.Trim(), spend, requests, totalTokens);
        }

        return BuildResult(ProviderKind.Cursor, dayBuckets, modelBuckets, isPartial);
    }

    public static ProviderUsageHistory MapOllamaHistory(JsonNode body)
    {
        if (body is not JsonObject obj)
            throw Json.Invalid();
        var rows = (obj["data"] ?? obj["days"] ?? obj["history"]) as JsonArray;
        if (rows is null)
            throw Json.Invalid();
        if (rows.Count == 0)
            return ProviderUsageHistory.Empty(ProviderKind.Ollama);

        var dayBuckets = new Dictionary<DateOnly, MutableDay>();
        var modelBuckets = new Dictionary<string, MutableModel>(StringComparer.Ordinal);
        var isPartial = false;

        foreach (var node in rows)
        {
            if (node is not JsonObject row) { isPartial = true; continue; }
            if (!TryParseUtcDate(row["date"] ?? row["day"] ?? row["timestamp"], out var date)) { isPartial = true; continue; }

            var spend = row["spend_usd"].Number() ?? row["cost_usd"].Number() ?? row["usage"].Number();
            var requests = AsLong(row["requests"] ?? row["request_count"]);
            var input = AsLong(row["input_tokens"] ?? row["prompt_tokens"]);
            var output = AsLong(row["output_tokens"] ?? row["completion_tokens"]);
            var total = AsLong(row["total_tokens"] ?? row["tokens"])
                ?? (input.HasValue || output.HasValue ? (input ?? 0) + (output ?? 0) : null);

            if (!spend.HasValue && !requests.HasValue && !total.HasValue)
                isPartial = true;

            AccumulateDay(dayBuckets, date, spend, requests, input, output, total);

            var model = row["model"].Text();
            if (!string.IsNullOrWhiteSpace(model))
                AccumulateModel(modelBuckets, model.Trim(), spend, requests, total);
        }

        return BuildResult(ProviderKind.Ollama, dayBuckets, modelBuckets, isPartial);
    }

    private static ProviderUsageHistory BuildResult(
        ProviderKind kind,
        Dictionary<DateOnly, MutableDay> dayBuckets,
        Dictionary<string, MutableModel> modelBuckets,
        bool isPartial)
    {
        if (dayBuckets.Count == 0)
            return ProviderUsageHistory.Empty(kind);

        var orderedDays = dayBuckets
            .OrderBy(kv => kv.Key)
            .TakeLast(30)
            .Select(kv => new UsageHistoryDay(
                kv.Key,
                kv.Value.SpendUsd,
                kv.Value.Requests,
                kv.Value.InputTokens,
                kv.Value.OutputTokens,
                kv.Value.TotalTokens))
            .ToArray();

        double? totalSpend = null;
        long? totalRequests = null;
        long? totalTokens = null;
        foreach (var day in orderedDays)
        {
            if (day.SpendUsd is double s) totalSpend = (totalSpend ?? 0d) + s;
            if (day.Requests is long r) totalRequests = (totalRequests ?? 0L) + r;
            if (day.TotalTokens is long t) totalTokens = (totalTokens ?? 0L) + t;
        }

        var orderedModels = modelBuckets
            .Select(kv => new UsageHistoryModelBreakdown(kv.Key, kv.Value.SpendUsd, kv.Value.Requests, kv.Value.Tokens))
            .OrderByDescending(m => m.SpendUsd ?? -1d)
            .ThenByDescending(m => m.Tokens ?? -1L)
            .ThenByDescending(m => m.Requests ?? -1L)
            .ThenBy(m => m.Model, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ProviderUsageHistory(
            kind,
            UsageHistoryStatus.Supported,
            orderedDays[0].Date,
            orderedDays[^1].Date,
            totalSpend,
            totalRequests,
            totalTokens,
            orderedDays,
            orderedModels,
            isPartial);
    }

    private static void AccumulateDay(
        Dictionary<DateOnly, MutableDay> buckets,
        DateOnly date,
        double? spend,
        long? requests,
        long? inputTokens,
        long? outputTokens,
        long? totalTokens)
    {
        if (!buckets.TryGetValue(date, out var bucket))
            buckets[date] = bucket = new MutableDay();
        if (spend is double s) bucket.SpendUsd = (bucket.SpendUsd ?? 0d) + s;
        if (requests is long r) bucket.Requests = (bucket.Requests ?? 0L) + r;
        if (inputTokens is long i) bucket.InputTokens = (bucket.InputTokens ?? 0L) + i;
        if (outputTokens is long o) bucket.OutputTokens = (bucket.OutputTokens ?? 0L) + o;
        if (totalTokens is long t) bucket.TotalTokens = (bucket.TotalTokens ?? 0L) + t;
    }

    private static void AccumulateModel(
        Dictionary<string, MutableModel> buckets,
        string model,
        double? spend,
        long? requests,
        long? tokens)
    {
        if (!buckets.TryGetValue(model, out var bucket))
            buckets[model] = bucket = new MutableModel();
        if (spend is double s) bucket.SpendUsd = (bucket.SpendUsd ?? 0d) + s;
        if (requests is long r) bucket.Requests = (bucket.Requests ?? 0L) + r;
        if (tokens is long t) bucket.Tokens = (bucket.Tokens ?? 0L) + t;
    }

    private static long? AsLong(JsonNode? node)
    {
        var num = node.Number();
        if (num is not double value || value < 0 || value > long.MaxValue) return null;
        return (long)Math.Round(value);
    }

    private static bool TryParseUtcDate(JsonNode? node, out DateOnly date)
    {
        date = default;
        if (node is null) return false;
        if (node.Text() is { Length: > 0 } text)
        {
            if (DateOnly.TryParseExact(text.Length >= 10 ? text[..10] : text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                return true;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericText))
                return TryFromUnix(numericText, out date);
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                date = DateOnly.FromDateTime(parsed.UtcDateTime);
                return true;
            }
            return false;
        }
        if (node.Number() is double num)
            return TryFromUnix((long)num, out date);
        return false;
    }

    private static bool TryFromUnix(long raw, out DateOnly date)
    {
        date = default;
        try
        {
            var dto = raw > 10_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(raw)
                : DateTimeOffset.FromUnixTimeSeconds(raw);
            date = DateOnly.FromDateTime(dto.UtcDateTime);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private sealed class MutableDay
    {
        public double? SpendUsd;
        public long? Requests;
        public long? InputTokens;
        public long? OutputTokens;
        public long? TotalTokens;
    }

    private sealed class MutableModel
    {
        public double? SpendUsd;
        public long? Requests;
        public long? Tokens;
    }
}
