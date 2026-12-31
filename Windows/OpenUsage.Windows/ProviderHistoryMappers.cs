using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class ProviderHistoryMappers
{
    private readonly record struct RawRow(
        DateOnly DateUtc,
        string? Model,
        double? SpendUsd,
        long? Requests,
        long? PromptTokens,
        long? CompletionTokens,
        long? ReasoningTokens,
        long? TotalTokens);

    private static JsonNode? F(JsonNode? node, string key) => (node as JsonObject)?[key];

    private static JsonObject RequireObject(JsonNode node) => node as JsonObject ?? throw Json.Invalid();

    private static double? NonNegativeDouble(JsonNode? node)
        => node.Number() is double n && n >= 0 ? n : null;

    private static long? NonNegativeLong(JsonNode? node)
    {
        if (node.Number() is not double n || n < 0 || n > long.MaxValue) return null;
        return (long)Math.Round(n, MidpointRounding.AwayFromZero);
    }

    private static DateOnly? ParseUtcDate(JsonNode? node)
    {
        if (node is null) return null;
        if (node.Number() is double epoch)
        {
            var seconds = Math.Abs(epoch) >= 1e10 ? epoch / 1000d : epoch;
            try
            {
                var dto = DateTimeOffset.FromUnixTimeSeconds(checked((long)seconds));
                return DateOnly.FromDateTime(dto.UtcDateTime);
            }
            catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
            {
                return null;
            }
        }
        var text = node.Text()?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return exact;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return DateOnly.FromDateTime(parsed.UtcDateTime);
        return null;
    }

    private static JsonArray RequireArrayField(JsonObject root, params string[] candidateKeys)
    {
        foreach (var key in candidateKeys)
        {
            if (root.TryGetPropertyValue(key, out var candidate))
            {
                if (candidate is JsonArray array) return array;
                throw Json.Invalid();
            }
        }
        throw Json.Invalid();
    }

    public static ProviderHistorySnapshot OpenRouter(JsonNode body, DateTimeOffset fetchedAt)
    {
        var root = RequireObject(body);
        var entries = RequireArrayField(root, "data");
        var rows = new List<RawRow>(entries.Count);
        var hadMalformed = false;

        foreach (var entry in entries)
        {
            if (entry is not JsonObject obj)
            {
                hadMalformed = true;
                continue;
            }
            var date = ParseUtcDate(F(obj, "date"));
            if (date is null)
            {
                hadMalformed = true;
                continue;
            }
            var model = F(obj, "model").Text()?.Trim();
            if (string.IsNullOrEmpty(model)) model = F(obj, "model_permaslug").Text()?.Trim();
            var spend = NonNegativeDouble(F(obj, "usage"));
            var requests = NonNegativeLong(F(obj, "requests"));
            var prompt = NonNegativeLong(F(obj, "prompt_tokens"));
            var completion = NonNegativeLong(F(obj, "completion_tokens"));
            var reasoning = NonNegativeLong(F(obj, "reasoning_tokens"));
            var totalTokens = SumTokens(null, prompt, completion, reasoning);
            rows.Add(new RawRow(date.Value, model, spend, requests, prompt, completion, reasoning, totalTokens));
        }

        return Aggregate(ProviderKind.OpenRouter, rows, fetchedAt, hadMalformed);
    }

    public static ProviderHistorySnapshot Codex(JsonNode body, DateTimeOffset fetchedAt)
    {
        var root = RequireObject(body);
        var entries = RequireArrayField(root, "daily_usage", "data", "days", "items");
        var rows = new List<RawRow>(entries.Count);
        var hadMalformed = false;

        foreach (var entry in entries)
        {
            if (entry is not JsonObject obj)
            {
                hadMalformed = true;
                continue;
            }
            var date = ParseUtcDate(F(obj, "date") ?? F(obj, "day") ?? F(obj, "timestamp"));
            if (date is null)
            {
                hadMalformed = true;
                continue;
            }

            if (F(obj, "models") is JsonArray models && models.Count > 0)
            {
                foreach (var item in models)
                {
                    if (item is not JsonObject m)
                    {
                        hadMalformed = true;
                        continue;
                    }
                    rows.Add(ParseGenericRow(date.Value, m));
                }
                continue;
            }

            if (F(obj, "by_model") is JsonObject byModel && byModel.Count > 0)
            {
                foreach (var pair in byModel)
                {
                    if (pair.Value is not JsonObject m)
                    {
                        hadMalformed = true;
                        continue;
                    }
                    rows.Add(ParseGenericRow(date.Value, m, pair.Key));
                }
                continue;
            }

            rows.Add(ParseGenericRow(date.Value, obj));
        }

        return Aggregate(ProviderKind.Codex, rows, fetchedAt, hadMalformed);
    }

    public static ProviderHistorySnapshot Cursor(JsonNode body, DateTimeOffset fetchedAt)
    {
        var root = RequireObject(body);
        var entries = RequireArrayField(root, "usageEventsDisplay", "usageEvents", "events", "data");
        var rows = new List<RawRow>(entries.Count);
        var hadMalformed = false;

        foreach (var entry in entries)
        {
            if (entry is not JsonObject obj)
            {
                hadMalformed = true;
                continue;
            }
            var date = ParseUtcDate(F(obj, "timestamp") ?? F(obj, "date") ?? F(obj, "createdAt"));
            if (date is null)
            {
                hadMalformed = true;
                continue;
            }

            var model = F(obj, "model").Text()?.Trim();
            var tokenUsage = F(obj, "tokenUsage");
            var cents = NonNegativeDouble(F(tokenUsage, "totalCents")) ?? NonNegativeDouble(F(obj, "totalCents"));
            double? spend = cents is double c ? c / 100d : NonNegativeDouble(F(obj, "costUsd")) ?? NonNegativeDouble(F(obj, "spendUsd"));

            var inputTokens = NonNegativeLong(F(tokenUsage, "inputTokens")) ?? NonNegativeLong(F(obj, "inputTokens"));
            var outputTokens = NonNegativeLong(F(tokenUsage, "outputTokens")) ?? NonNegativeLong(F(obj, "outputTokens"));
            var cacheWrite = NonNegativeLong(F(tokenUsage, "cacheWriteTokens"));
            var cacheRead = NonNegativeLong(F(tokenUsage, "cacheReadTokens"));
            var promptTokens = CombineOptional(inputTokens, cacheWrite, cacheRead);
            var explicitTotal = NonNegativeLong(F(tokenUsage, "totalTokens")) ?? NonNegativeLong(F(obj, "totalTokens"));
            var totalTokens = SumTokens(explicitTotal, promptTokens, outputTokens, null);

            // Each usage event represents one provider-reported request unless requests count is explicitly provided.
            var requests = NonNegativeLong(F(obj, "requests")) ?? NonNegativeLong(F(obj, "requestCount")) ?? 1L;
            rows.Add(new RawRow(date.Value, model, spend, requests, promptTokens, outputTokens, null, totalTokens));
        }

        return Aggregate(ProviderKind.Cursor, rows, fetchedAt, hadMalformed);
    }

    public static ProviderHistorySnapshot Ollama(JsonNode body, DateTimeOffset fetchedAt)
    {
        var root = RequireObject(body);
        var entries = RequireArrayField(root, "data", "days", "history", "events");
        var rows = new List<RawRow>(entries.Count);
        var hadMalformed = false;

        foreach (var entry in entries)
        {
            if (entry is not JsonObject obj)
            {
                hadMalformed = true;
                continue;
            }
            var date = ParseUtcDate(F(obj, "date") ?? F(obj, "timestamp") ?? F(obj, "day"));
            if (date is null)
            {
                hadMalformed = true;
                continue;
            }
            rows.Add(ParseGenericRow(date.Value, obj));
        }

        return Aggregate(ProviderKind.Ollama, rows, fetchedAt, hadMalformed);
    }

    private static RawRow ParseGenericRow(DateOnly date, JsonObject obj, string? fallbackModel = null)
    {
        var model = F(obj, "model").Text()?.Trim();
        if (string.IsNullOrEmpty(model)) model = fallbackModel?.Trim();
        var spend = NonNegativeDouble(F(obj, "usage_usd"))
            ?? NonNegativeDouble(F(obj, "cost_usd"))
            ?? NonNegativeDouble(F(obj, "spend_usd"))
            ?? NonNegativeDouble(F(obj, "usage"));
        var requests = NonNegativeLong(F(obj, "requests"))
            ?? NonNegativeLong(F(obj, "request_count"));
        var prompt = NonNegativeLong(F(obj, "prompt_tokens"))
            ?? NonNegativeLong(F(obj, "input_tokens"));
        var completion = NonNegativeLong(F(obj, "completion_tokens"))
            ?? NonNegativeLong(F(obj, "output_tokens"));
        var reasoning = NonNegativeLong(F(obj, "reasoning_tokens"));
        var explicitTotal = NonNegativeLong(F(obj, "total_tokens"))
            ?? NonNegativeLong(F(obj, "tokens"));
        var total = SumTokens(explicitTotal, prompt, completion, reasoning);
        return new RawRow(date, string.IsNullOrEmpty(model) ? null : model, spend, requests, prompt, completion, reasoning, total);
    }

    private static long? CombineOptional(params long?[] values)
    {
        long sum = 0;
        var hasAny = false;
        foreach (var value in values)
        {
            if (value is long v)
            {
                sum += v;
                hasAny = true;
            }
        }
        return hasAny ? sum : null;
    }

    private static long? SumTokens(long? explicitTotal, long? prompt, long? completion, long? reasoning)
        => explicitTotal ?? CombineOptional(prompt, completion, reasoning);

    private static ProviderHistorySnapshot Aggregate(
        ProviderKind provider,
        List<RawRow> rows,
        DateTimeOffset fetchedAt,
        bool hadMalformed)
    {
        if (rows.Count == 0)
        {
            return new ProviderHistorySnapshot(
                provider,
                null,
                null,
                HistoryPrimaryMetric.SpendUsd,
                [],
                [],
                null,
                null,
                null,
                hadMalformed,
                fetchedAt);
        }

        var isPartial = hadMalformed;
        var days = new List<HistoryDay>();
        foreach (var group in rows.GroupBy(r => r.DateUtc).OrderBy(g => g.Key))
        {
            var list = group.ToList();
            var (spend, spendPartial) = SumDoubles(list.Select(r => r.SpendUsd));
            var (requests, reqPartial) = SumLongs(list.Select(r => r.Requests));
            var (prompt, promptPartial) = SumLongs(list.Select(r => r.PromptTokens));
            var (completion, completionPartial) = SumLongs(list.Select(r => r.CompletionTokens));
            var (reasoning, reasoningPartial) = SumLongs(list.Select(r => r.ReasoningTokens));
            var (totalTokens, tokensPartial) = SumLongs(list.Select(r => r.TotalTokens));
            var dayPartial = spendPartial || reqPartial || promptPartial || completionPartial || reasoningPartial || tokensPartial;
            if (dayPartial) isPartial = true;
            days.Add(new HistoryDay(group.Key, spend, requests, prompt, completion, reasoning, totalTokens, dayPartial));
        }

        var models = new List<HistoryModelBreakdown>();
        foreach (var group in rows.Where(r => !string.IsNullOrEmpty(r.Model)).GroupBy(r => r.Model!, StringComparer.Ordinal))
        {
            var list = group.ToList();
            var (spend, spendPartial) = SumDoubles(list.Select(r => r.SpendUsd));
            var (requests, reqPartial) = SumLongs(list.Select(r => r.Requests));
            var (totalTokens, tokensPartial) = SumLongs(list.Select(r => r.TotalTokens));
            var modelPartial = spendPartial || reqPartial || tokensPartial;
            if (modelPartial) isPartial = true;
            models.Add(new HistoryModelBreakdown(group.Key, spend, requests, totalTokens, modelPartial));
        }

        models.Sort(static (a, b) =>
        {
            var bySpend = Nullable.Compare(b.SpendUsd, a.SpendUsd);
            if (bySpend != 0) return bySpend;
            var byTokens = Nullable.Compare(b.TotalTokens, a.TotalTokens);
            if (byTokens != 0) return byTokens;
            var byRequests = Nullable.Compare(b.Requests, a.Requests);
            if (byRequests != 0) return byRequests;
            return StringComparer.Ordinal.Compare(a.Model, b.Model);
        });

        var (totalSpend, totalSpendPartial) = SumDoubles(rows.Select(r => r.SpendUsd));
        var (totalRequests, totalReqPartial) = SumLongs(rows.Select(r => r.Requests));
        var (totalTokensSum, totalTokensPartial) = SumLongs(rows.Select(r => r.TotalTokens));
        if (totalSpendPartial || totalReqPartial || totalTokensPartial)
            isPartial = true;

        var primaryMetric = totalSpend.HasValue
            ? HistoryPrimaryMetric.SpendUsd
            : totalTokensSum.HasValue
                ? HistoryPrimaryMetric.Tokens
                : HistoryPrimaryMetric.Requests;

        return new ProviderHistorySnapshot(
            provider,
            days[0].DateUtc,
            days[^1].DateUtc,
            primaryMetric,
            days,
            models,
            totalSpend,
            totalRequests,
            totalTokensSum,
            isPartial,
            fetchedAt);
    }

    private static (double? Sum, bool Partial) SumDoubles(IEnumerable<double?> values)
    {
        double sum = 0;
        var present = 0;
        var missing = 0;
        foreach (var value in values)
        {
            if (value is double v)
            {
                sum += v;
                present++;
            }
            else
            {
                missing++;
            }
        }
        return (present > 0 ? sum : null, present > 0 && missing > 0);
    }

    private static (long? Sum, bool Partial) SumLongs(IEnumerable<long?> values)
    {
        long sum = 0;
        var present = 0;
        var missing = 0;
        foreach (var value in values)
        {
            if (value is long v)
            {
                sum += v;
                present++;
            }
            else
            {
                missing++;
            }
        }
        return (present > 0 ? sum : null, present > 0 && missing > 0);
    }

    internal static string FormatCompactNumber(long value, CultureInfo culture)
    {
        if (value >= 1_000_000_000) return (value / 1_000_000_000d).ToString("0.#", culture) + "B";
        if (value >= 1_000_000) return (value / 1_000_000d).ToString("0.#", culture) + "M";
        if (value >= 1_000) return (value / 1_000d).ToString("0.#", culture) + "K";
        return value.ToString("N0", culture);
    }
}
