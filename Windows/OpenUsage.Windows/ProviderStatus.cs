using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public enum ProviderHealthLevel
{
    Operational = 0,
    Maintenance = 1,
    Degraded = 2,
    PartialOutage = 3,
    MajorOutage = 4
}

public sealed record ProviderStatusSnapshot(
    ProviderKind Kind,
    ProviderHealthLevel Level,
    string? Summary,
    DateTimeOffset? UpdatedAt,
    string StatusPageUrl,
    DateTimeOffset CheckedAt)
{
    public bool IsOperational => Level == ProviderHealthLevel.Operational;
}

public static class ProviderStatusParser
{
    private const int MaxSummaryLength = 180;

    public static ProviderStatusSnapshot Parse(ProviderKind kind, ProviderStatusFeed feed, JsonNode node, DateTimeOffset checkedAt)
    {
        if (!IsValidHttpsUrl(feed.PageUrl))
            throw new ProviderException("Provider Status Page Must Use HTTPS.");
        return feed.Kind switch
        {
            ProviderStatusFeedKind.Statuspage => ParseStatuspage(kind, feed, node, checkedAt),
            ProviderStatusFeedKind.GoogleWorkspace => ParseGoogleWorkspace(kind, feed, node, checkedAt),
            _ => throw new ProviderException("Unsupported Provider Status Feed.")
        };
    }

    public static bool IsValidHttpsUrl(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static ProviderStatusSnapshot ParseStatuspage(ProviderKind kind, ProviderStatusFeed feed, JsonNode node, DateTimeOffset checkedAt)
    {
        if (node is not JsonObject root || root["status"] is not JsonObject status)
            throw new ProviderException("Malformed Statuspage Payload.");

        var indicator = status["indicator"].Text()?.Trim();
        var level = indicator?.ToLowerInvariant() switch
        {
            "none" => ProviderHealthLevel.Operational,
            "minor" => ProviderHealthLevel.Degraded,
            "major" => ProviderHealthLevel.PartialOutage,
            "critical" => ProviderHealthLevel.MajorOutage,
            "maintenance" => ProviderHealthLevel.Maintenance,
            _ => throw new ProviderException("Unrecognized Statuspage Indicator.")
        };

        var summary = CleanSummary(status["description"].Text());
        var updatedAt = (root["page"] as JsonObject)?["updated_at"].Date();
        return new ProviderStatusSnapshot(
            kind,
            level,
            level == ProviderHealthLevel.Operational ? null : summary,
            updatedAt,
            feed.PageUrl,
            checkedAt);
    }

    private static ProviderStatusSnapshot ParseGoogleWorkspace(ProviderKind kind, ProviderStatusFeed feed, JsonNode node, DateTimeOffset checkedAt)
    {
        if (node is not JsonArray incidents)
            throw new ProviderException("Malformed Google Workspace Incidents Payload.");

        ProviderHealthLevel bestLevel = ProviderHealthLevel.Operational;
        string? bestSummary = null;
        DateTimeOffset? bestUpdatedAt = null;

        foreach (var entry in incidents)
        {
            if (entry is not JsonObject incident) continue;
            if (!IsActiveWorkspaceIncident(incident)) continue;
            if (!MatchesWorkspaceProduct(incident, feed.ProductId)) continue;

            var level = MapWorkspaceSeverity(incident);
            if (level == ProviderHealthLevel.Operational) continue;

            var update = incident["most_recent_update"] as JsonObject;
            var updatedAt = update?["when"].Date() ?? incident["modified"].Date() ?? incident["begin"].Date();
            var summary = CleanSummary(incident["external_desc"].Text())
                ?? CleanSummary(update?["text"].Text());

            var isHigherSeverity = level > bestLevel;
            var isNewerSameSeverity = level == bestLevel
                && updatedAt is not null
                && (bestUpdatedAt is null || updatedAt > bestUpdatedAt);
            if (isHigherSeverity || isNewerSameSeverity)
            {
                bestLevel = level;
                bestSummary = summary;
                bestUpdatedAt = updatedAt;
            }
        }

        return new ProviderStatusSnapshot(
            kind,
            bestLevel,
            bestLevel == ProviderHealthLevel.Operational ? null : bestSummary,
            bestUpdatedAt,
            feed.PageUrl,
            checkedAt);
    }

    private static bool IsActiveWorkspaceIncident(JsonObject incident)
    {
        var end = incident["end"];
        if (end is null) return true;
        return string.IsNullOrWhiteSpace(end.Text());
    }

    private static bool MatchesWorkspaceProduct(JsonObject incident, string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId)) return true;
        return ContainsProduct(incident["currently_affected_products"] as JsonArray, productId)
            || ContainsProduct(incident["affected_products"] as JsonArray, productId);
    }

    private static bool ContainsProduct(JsonArray? products, string productId)
    {
        if (products is null) return false;
        foreach (var item in products)
        {
            if (item is JsonObject obj && string.Equals(obj["id"].Text(), productId, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static ProviderHealthLevel MapWorkspaceSeverity(JsonObject incident)
    {
        var update = incident["most_recent_update"] as JsonObject;
        var status = (update?["status"].Text() ?? incident["status_impact"].Text())?.Trim().ToUpperInvariant();
        var severity = incident["severity"].Text()?.Trim().ToLowerInvariant();

        if (status == "AVAILABLE") return ProviderHealthLevel.Operational;
        if (status == "MAINTENANCE") return ProviderHealthLevel.Maintenance;
        if (status == "SERVICE_OUTAGE" || severity == "high") return ProviderHealthLevel.MajorOutage;
        if (status == "SERVICE_DISRUPTION" || severity == "medium") return ProviderHealthLevel.PartialOutage;
        if (status == "SERVICE_INFORMATION" || severity == "low") return ProviderHealthLevel.Degraded;
        return ProviderHealthLevel.Degraded;
    }

    private static string? CleanSummary(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var firstLine = raw
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(firstLine)) return null;
        var normalized = string.Join(' ', firstLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length <= MaxSummaryLength) return normalized;
        return normalized[..(MaxSummaryLength - 1)].TrimEnd() + "…";
    }
}
