using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenUsage.QuotaRouter;

/// <summary>One limit of the bridge's SnapshotV1 contract (CompanionSnapshotProjector).</summary>
public sealed record Limit(string MetricId, double? UsedPercent, DateTimeOffset? ObservedAt, DateTimeOffset? ResetsAt, string Status);

public sealed record SnapshotAccount(string AccountId, string Provider, IReadOnlyList<Limit> Limits);

public sealed record Snapshot(int SchemaVersion, IReadOnlyList<SnapshotAccount> Accounts)
{
    public const int SupportedSchemaVersion = 1;

    /// <summary>Parses SnapshotV1. Throws <see cref="RouterException"/> on any shape it does not understand.</summary>
    public static Snapshot Parse(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json) as JsonObject ?? throw new RouterException("snapshot_invalid", "Snapshot da ponte não é um objeto JSON."); }
        catch (System.Text.Json.JsonException) { throw new RouterException("snapshot_invalid", "Snapshot da ponte não é JSON válido."); }

        var version = root["schemaVersion"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? root["schemaVersion"]!.GetValue<int>() : -1;
        if (version != SupportedSchemaVersion)
            throw new RouterException("snapshot_unsupported", $"schemaVersion {version} não suportado (esperado {SupportedSchemaVersion}).");

        var accounts = new List<SnapshotAccount>();
        foreach (var node in root["accounts"] as JsonArray ?? [])
        {
            if (node is not JsonObject a) continue;
            var id = Str(a["accountId"]);
            var provider = Str(a["provider"]);
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(provider)) continue;
            var limits = new List<Limit>();
            foreach (var ln in a["limits"] as JsonArray ?? [])
            {
                if (ln is not JsonObject l) continue;
                var metricId = Str(l["metricId"]);
                if (string.IsNullOrWhiteSpace(metricId)) continue;
                double? used = l["usedPercent"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? l["usedPercent"]!.GetValue<double>() : null;
                limits.Add(new Limit(metricId, used, Date(l["observedAt"]), Date(l["resetsAt"]), Str(l["status"]) ?? "unknown"));
            }
            accounts.Add(new SnapshotAccount(id, provider.ToLowerInvariant(), limits));
        }
        return new Snapshot(version, accounts);
    }

    private static string? Str(JsonNode? n) => n?.GetValueKind() == System.Text.Json.JsonValueKind.String ? n.GetValue<string>() : null;

    private static DateTimeOffset? Date(JsonNode? n) =>
        Str(n) is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
}

public sealed class RouterException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
