using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.Cli;

public sealed record LimitsReadResult(string Json, bool HasSnapshots);

public sealed class UnknownProviderException(string providerId)
    : Exception($"Unknown provider: {providerId}")
{
    public string ProviderId { get; } = providerId;
}

public static class LimitsReader
{
    public const string SchemaVersion = "openusage.limits.v1";
    public const string FileName = "limits-cache.json";

    public static readonly HashSet<string> KnownKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude", "codex", "cursor", "antigravity", "copilot",
        "grok", "ollama", "opencode", "openrouter", "zai"
    };

    public static string DefaultCachePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenUsage.Windows",
            FileName);

    public static LimitsReadResult Read(string? cachePath = null, string? providerFilter = null, DateTimeOffset? now = null)
    {
        var path = cachePath ?? DefaultCachePath;
        var generatedAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var filter = providerFilter?.Trim().ToLowerInvariant();

        JsonObject? cachedProviders = null;
        if (File.Exists(path))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var root = JsonNode.Parse(stream) as JsonObject;
            cachedProviders = root?["providers"] as JsonObject;
        }

        var filteredProviders = new JsonObject();
        if (cachedProviders is not null)
        {
            foreach (var kv in cachedProviders)
            {
                if (kv.Value is not JsonObject providerObj) continue;
                if (filter is not null && !MatchesFilter(kv.Key, filter)) continue;

                var clone = (JsonObject)providerObj.DeepClone();
                clone["stale"] = ComputeStale(clone["expiresAt"]?.GetValue<string>(), generatedAt);
                filteredProviders[kv.Key] = clone;
            }
        }

        if (filter is not null && filteredProviders.Count == 0 && !KnownKinds.Contains(filter))
            throw new UnknownProviderException(filter);

        var envelope = new JsonObject
        {
            ["schema"] = SchemaVersion,
            ["generatedAt"] = FormatTimestamp(generatedAt),
            ["providers"] = filteredProviders,
            ["errors"] = new JsonArray()
        };

        return new LimitsReadResult(envelope.ToJsonString(), filteredProviders.Count > 0);
    }

    private static bool MatchesFilter(string accountId, string filter)
    {
        if (string.Equals(accountId, filter, StringComparison.OrdinalIgnoreCase))
            return true;
        var at = accountId.IndexOf('@');
        if (at > 0 && string.Equals(accountId[..at], filter, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static bool ComputeStale(string? expiresAtRaw, DateTimeOffset generatedAt)
    {
        if (string.IsNullOrWhiteSpace(expiresAtRaw))
            return true;
        if (!DateTimeOffset.TryParse(expiresAtRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiresAt))
            return true;
        return generatedAt >= expiresAt;
    }

    public static string FormatTimestamp(DateTimeOffset value)
        => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
