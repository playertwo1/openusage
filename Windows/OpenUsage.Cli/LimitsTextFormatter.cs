using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Cli;

public static class LimitsTextFormatter
{
    public static string Format(JsonObject envelope)
    {
        if (envelope["providers"] is not JsonObject providers || providers.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        var isFirstProvider = true;

        foreach (var (accountId, node) in providers)
        {
            if (node is not JsonObject provider)
                continue;

            if (!isFirstProvider)
                sb.AppendLine();
            isFirstProvider = false;

            AppendProviderHeader(sb, accountId, provider);

            if (provider["resources"] is not JsonObject resources || resources.Count == 0)
            {
                sb.AppendLine("  (no resources)");
                continue;
            }

            var maxKeyLength = 0;
            foreach (var (key, value) in resources)
            {
                if (value is JsonObject && key.Length > maxKeyLength)
                    maxKeyLength = key.Length;
            }

            foreach (var (key, value) in resources)
            {
                if (value is not JsonObject resource)
                    continue;

                sb.Append("  ");
                sb.Append(key.PadRight(maxKeyLength));
                sb.Append("  ");
                sb.Append(FormatResource(resource));
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static void AppendProviderHeader(StringBuilder sb, string accountId, JsonObject provider)
    {
        var displayName = TryGetString(provider, "displayName");
        var plan = TryGetString(provider, "plan");
        var isStale = TryGetBool(provider, "stale");

        if (displayName is not null && !string.Equals(displayName, accountId, StringComparison.OrdinalIgnoreCase))
            sb.Append($"{displayName} ({accountId})");
        else
            sb.Append(accountId);

        if (plan is not null)
            sb.Append($" - {plan}");

        if (isStale)
            sb.Append(" [stale]");

        sb.AppendLine();
    }

    private static string FormatResource(JsonObject resource)
    {
        var kind = TryGetString(resource, "kind");
        var unit = TryGetString(resource, "unit") ?? string.Empty;
        var resetsAt = TryGetString(resource, "resetsAt");

        var summary = kind switch
        {
            "consumption" => FormatConsumption(resource, unit),
            "balance" => FormatBalance(resource, unit),
            _ => FormatUnknown(kind, unit)
        };

        if (resetsAt is not null)
            return $"{summary}  resets {resetsAt}";

        return summary;
    }

    private static string FormatConsumption(JsonObject resource, string unit)
    {
        if (!TryGetDouble(resource, "used", out var used))
            return FormatUnknown("consumption", unit);

        var hasLimit = TryGetDouble(resource, "limit", out var limit);
        var hasRemaining = TryGetDouble(resource, "remaining", out var remaining);

        if (string.Equals(unit, "percent", StringComparison.OrdinalIgnoreCase))
        {
            var baseText = hasLimit && Math.Abs(limit - 100) > 1e-9
                ? $"{FormatNumber(used)} / {FormatNumber(limit)}% used"
                : $"{FormatNumber(used)}% used";

            return hasRemaining
                ? $"{baseText} ({FormatNumber(remaining)}% remaining)"
                : baseText;
        }

        if (string.Equals(unit, "usd", StringComparison.OrdinalIgnoreCase))
        {
            var baseText = hasLimit
                ? $"{FormatUsd(used)} / {FormatUsd(limit)} used"
                : $"{FormatUsd(used)} used";

            return hasRemaining
                ? $"{baseText} ({FormatUsd(remaining)} remaining)"
                : baseText;
        }

        var unitSuffix = string.IsNullOrEmpty(unit) ? string.Empty : $" {unit}";
        var genericBase = hasLimit
            ? $"{FormatNumber(used)} / {FormatNumber(limit)}{unitSuffix} used"
            : $"{FormatNumber(used)}{unitSuffix} used";

        return hasRemaining
            ? $"{genericBase} ({FormatNumber(remaining)} remaining)"
            : genericBase;
    }

    private static string FormatBalance(JsonObject resource, string unit)
    {
        if (!TryGetDouble(resource, "available", out var available))
            return FormatUnknown("balance", unit);

        if (string.Equals(unit, "usd", StringComparison.OrdinalIgnoreCase))
            return $"{FormatUsd(available)} available";

        if (string.Equals(unit, "percent", StringComparison.OrdinalIgnoreCase))
            return $"{FormatNumber(available)}% available";

        var unitSuffix = string.IsNullOrEmpty(unit) ? string.Empty : $" {unit}";
        return $"{FormatNumber(available)}{unitSuffix} available";
    }

    private static string FormatUnknown(string? kind, string unit)
    {
        if (kind is not null && !string.IsNullOrEmpty(unit))
            return $"{kind} ({unit})";
        return kind ?? (string.IsNullOrEmpty(unit) ? "-" : unit);
    }

    private static string FormatNumber(double value)
        => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string FormatUsd(double value)
        => "$" + value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string? TryGetString(JsonObject obj, string key)
    {
        if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            return text.Trim();
        return null;
    }

    private static bool TryGetBool(JsonObject obj, string key)
        => obj[key] is JsonValue value && value.TryGetValue<bool>(out var result) && result;

    private static bool TryGetDouble(JsonObject obj, string key, out double result)
    {
        if (obj[key] is JsonValue value && value.TryGetValue<double>(out var parsed) && double.IsFinite(parsed))
        {
            result = parsed;
            return true;
        }

        result = 0;
        return false;
    }
}
