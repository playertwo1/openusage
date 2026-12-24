using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.Cli;

public sealed record LimitsReadResult(string Json, JsonObject Envelope, bool HasSnapshots, bool IsCorrupt = false);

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
        "grok", "ollama", "opencode", "openrouter", "zai", "amp", "capy"
    };

    public static string DefaultCachePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenUsage.Windows",
            FileName);

    public static bool IsValidFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return false;
        if (KnownKinds.Contains(filter))
            return true;

        var at = filter.IndexOf('@');
        if (at <= 0 || at != filter.LastIndexOf('@') || at == filter.Length - 1)
            return false;

        var kind = filter[..at];
        var accountSuffix = filter[(at + 1)..];
        if (!KnownKinds.Contains(kind))
            return false;

        foreach (var ch in accountSuffix)
        {
            if (char.IsWhiteSpace(ch))
                return false;
        }
        return true;
    }

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true
    };

    public static LimitsReadResult Read(string? cachePath = null, string? providerFilter = null, DateTimeOffset? now = null, bool pretty = false)
    {
        var path = cachePath ?? DefaultCachePath;
        var generatedAt = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var filter = providerFilter?.Trim().ToLowerInvariant();

        JsonObject? cachedProviders = null;
        var isCorrupt = false;
        if (File.Exists(path))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var parsed = JsonNode.Parse(stream);
                if (parsed is JsonObject root && root["providers"] is JsonObject providersObj)
                {
                    cachedProviders = providersObj;
                }
                else
                {
                    isCorrupt = true;
                }
            }
            catch (JsonException)
            {
                isCorrupt = true;
            }
        }

        if (isCorrupt)
        {
            if (filter is not null && !IsValidFilter(filter))
                throw new UnknownProviderException(filter);

            var corruptEnvelope = CreateEnvelope(generatedAt, new JsonObject());
            return new LimitsReadResult(SerializeEnvelope(corruptEnvelope, pretty), corruptEnvelope, HasSnapshots: false, IsCorrupt: true);
        }

        var hasAnyCachedProviders = false;
        var filteredProviders = new JsonObject();
        if (cachedProviders is not null)
        {
            foreach (var kv in cachedProviders)
            {
                if (kv.Value is not JsonObject providerObj) continue;
                hasAnyCachedProviders = true;
                if (filter is not null && !MatchesFilter(kv.Key, filter)) continue;

                var clone = (JsonObject)providerObj.DeepClone();
                var expiresAtRaw = clone["expiresAt"] is JsonValue expiresAtVal && expiresAtVal.TryGetValue<string>(out var parsedExpiresAt)
                    ? parsedExpiresAt
                    : null;
                clone["stale"] = ComputeStale(expiresAtRaw, generatedAt);
                filteredProviders[kv.Key] = clone;
            }
        }

        if (filter is not null && filteredProviders.Count == 0)
        {
            var allowed = hasAnyCachedProviders ? KnownKinds.Contains(filter) : IsValidFilter(filter);
            if (!allowed)
                throw new UnknownProviderException(filter);
        }

        var envelope = CreateEnvelope(generatedAt, filteredProviders);
        return new LimitsReadResult(SerializeEnvelope(envelope, pretty), envelope, filteredProviders.Count > 0);
    }

    internal static JsonObject CreateEnvelope(DateTimeOffset generatedAt, JsonObject providers)
        => new()
        {
            ["schema"] = SchemaVersion,
            ["generatedAt"] = FormatTimestamp(generatedAt),
            ["providers"] = providers,
            ["errors"] = new JsonArray()
        };

    internal static string BuildEnvelope(DateTimeOffset generatedAt, JsonObject providers, bool pretty = false)
        => SerializeEnvelope(CreateEnvelope(generatedAt, providers), pretty);

    internal static string SerializeEnvelope(JsonObject envelope, bool pretty = false)
        => pretty ? envelope.ToJsonString(PrettyJsonOptions) : envelope.ToJsonString();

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
