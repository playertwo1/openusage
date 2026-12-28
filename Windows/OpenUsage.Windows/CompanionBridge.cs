using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenUsage.Windows;

public sealed class CompanionSettings
{
    public const int DefaultPort = 18736;
    public bool Enabled { get; set; }
    public bool BluetoothEnabled { get; set; }
    public bool LanEnabled { get; set; } = true;
    public string HostId { get; set; } = "";
    public int Port { get; set; } = DefaultPort;
    public HashSet<Guid> SharedAccounts { get; set; } = [];
    public Dictionary<Guid, string> AccountIds { get; set; } = [];
    /// <summary>Opaque ID of the last shared account removed per provider, reused when that provider is added again (re-login).</summary>
    public Dictionary<ProviderKind, string> RetiredAccountIds { get; set; } = [];
    public List<CompanionDevice> PairedDevices { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Port is >= 1024 and <= 65535
        && HostId is not null
        && SharedAccounts is not null && AccountIds is not null && RetiredAccountIds is not null && PairedDevices is not null
        && PairedDevices.All(d => !string.IsNullOrWhiteSpace(d.Id) && !string.IsNullOrWhiteSpace(d.TokenHash));

    public string EnsureHostId()
    {
        if (string.IsNullOrWhiteSpace(HostId))
            HostId = "host-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        return HostId;
    }
}

public sealed record CompanionDevice(
    string Id,
    string TokenHash,
    DateTimeOffset PairedAt,
    string Channel = "https",
    string? Label = null);

/// <summary>
/// Projects the in-memory AccountStatus dictionary into the strict allowlisted SnapshotV1 contract
/// without exposing local account labels, credentials, plans, or provider response payloads.
/// </summary>
public static partial class CompanionSnapshotProjector
{
    public static readonly TimeSpan DefaultStaleAge = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan TimedStaleGraceBuffer = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Computes the companion freshness TTL for the configured refresh interval.
    /// Returns null for Manual mode (age-based expiration disabled), or at least
    /// <see cref="DefaultStaleAge"/> and the refresh interval plus a 5-minute grace buffer
    /// for timed intervals.
    /// </summary>
    public static TimeSpan? CompanionStaleAge(RefreshInterval interval, TimeSpan? effectiveInterval = null)
    {
        if (interval == RefreshInterval.Manual) return null;
        var primary = interval == RefreshInterval.Adaptive
            ? (effectiveInterval ?? AdaptiveRefreshPolicy.MaxInterval)
            : DisplayPreferences.PrimaryRefreshInterval(interval);
        if (primary is not { } resolved) return DefaultStaleAge;
        var withBuffer = resolved + TimedStaleGraceBuffer;
        return withBuffer > DefaultStaleAge ? withBuffer : DefaultStaleAge;
    }

    public static string BuildJson(AppState state, IReadOnlyDictionary<Guid, AccountStatus> statuses, DateTimeOffset now, TimeSpan? effectiveRefreshInterval = null)
    {
        var refreshInterval = state.Display.RefreshInterval;
        var staleAge = CompanionStaleAge(refreshInterval, effectiveRefreshInterval);
        var accounts = new JsonArray();
        var providerCounts = new Dictionary<ProviderKind, int>();

        foreach (var account in state.Accounts)
        {
            if (state.Disabled.Contains(account.Id)) continue;
            if (!state.Companion.SharedAccounts.Contains(account.Id)) continue;
            if (!state.Companion.AccountIds.TryGetValue(account.Id, out var opaqueId) || string.IsNullOrWhiteSpace(opaqueId))
                continue;

            var ordinal = providerCounts.GetValueOrDefault(account.Kind) + 1;
            providerCounts[account.Kind] = ordinal;

            var status = statuses.GetValueOrDefault(account.Id);
            var snapshot = status?.Snapshot;
            var fetchedAt = status?.FetchedAt;
            var limits = new JsonArray();
            var seenMetrics = new HashSet<string>(StringComparer.Ordinal);

            if (snapshot is not null)
            {
                foreach (var metric in Ordered(state, account, snapshot))
                {
                    if (state.Hidden.Contains(AccountStore.MetricKey(account.Id, metric.Label))) continue;
                    if (metric.Text is not null || metric.Percent is not double percent) continue;

                    var metricId = MetricId(account.Kind, metric.Label);
                    if (!seenMetrics.Add(metricId)) continue;

                    var isAgeStale = fetchedAt is { } observed && staleAge is { } ttl && now - observed > ttl;
                    var effectiveStatus = fetchedAt is null
                        ? "unavailable"
                        : status?.Error is not null || isAgeStale
                            ? "stale"
                            : "current";

                    var windowId = metric.ResetsAt is DateTimeOffset reset
                        ? $"{metricId}:{RoundTo5MinutesUtc(reset):yyyyMMddTHHmm}Z"
                        : null;

                    limits.Add(new JsonObject
                    {
                        ["metricId"] = metricId,
                        ["kind"] = MetricKind(account.Kind, metric.Label),
                        ["label"] = metric.Label,
                        ["usedPercent"] = effectiveStatus == "unavailable" ? null : Math.Round(Math.Clamp(percent, 0, 100), 2),
                        ["observedAt"] = effectiveStatus == "unavailable" ? null : fetchedAt!.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
                        ["resetsAt"] = metric.ResetsAt?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
                        ["windowId"] = windowId,
                        ["status"] = effectiveStatus
                    });
                }
            }

            accounts.Add(new JsonObject
            {
                ["accountId"] = opaqueId,
                ["provider"] = account.Kind.ToString().ToLowerInvariant(),
                ["label"] = $"Conta {ordinal}",
                ["limits"] = limits
            });
        }

        var root = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["generatedAt"] = now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture)
        };
        if (refreshInterval == RefreshInterval.Manual)
            root["staleTtlSeconds"] = null;
        else if (staleAge is { } customTtl && customTtl != DefaultStaleAge)
            root["staleTtlSeconds"] = (int)customTtl.TotalSeconds;
        root["accounts"] = accounts;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static IEnumerable<Metric> Ordered(AppState state, Account account, UsageSnapshot snapshot)
    {
        var saved = state.MetricOrder.GetValueOrDefault(account.Id) ?? [];
        return snapshot.Metrics.OrderBy(m => { var index = saved.IndexOf(m.Label); return index < 0 ? int.MaxValue : index; });
    }

    public static string MetricId(ProviderKind kind, string label)
    {
        if (kind == ProviderKind.Antigravity)
        {
            return label switch
            {
                "Gemini 5h" => "gemini-5h",
                "Gemini" => "gemini-weekly",
                "Argon" => "argon",
                "Claude 5h" => "3p-5h",
                "Claude Weekly" => "3p-weekly",
                _ => Slug(label)
            };
        }
        return label switch
        {
            "Session" => "session",
            "Weekly" => "weekly",
            "Sonnet" => "sonnet",
            _ => Slug(label)
        };
    }

    private static string MetricKind(ProviderKind kind, string label)
    {
        if (kind == ProviderKind.Antigravity) return "group";
        if (label == "Session") return "session";
        if (label == "Weekly") return "weekly";
        return "other";
    }

    private static string Slug(string label)
    {
        var raw = InvalidIdChars().Replace(label.Trim().ToLowerInvariant(), "-").Trim('-');
        return string.IsNullOrEmpty(raw) ? "metric" : raw[..Math.Min(100, raw.Length)];
    }

    private static DateTimeOffset RoundTo5MinutesUtc(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        var minutes = (long)Math.Round(utc.ToUnixTimeSeconds() / 300.0, MidpointRounding.AwayFromZero) * 5;
        return DateTimeOffset.UnixEpoch.AddMinutes(minutes);
    }

    [GeneratedRegex("[^a-z0-9_:-]+")]
    private static partial Regex InvalidIdChars();
}

/// <summary>
/// Loopback-only HTTP/1.1 bridge for the Android companion. Disabled by default; pairing requires
/// an explicit one-time code, constant-time token verification, and shuts down immediately when off.
/// </summary>
public sealed class CompanionBridgeServer : IDisposable
{
    private const int MaxRequestBytes = 16 * 1024;

    private readonly AccountStore store;
    private readonly CompanionPairingSession pairing;
    private readonly CompanionSnapshotGate snapshotGate;
    private readonly object gate = new();

    private TcpListener? listener;
    private CancellationTokenSource? serverCts;
    private int boundPort;

    public CompanionBridgeServer(
        AccountStore store,
        Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan?>? effectiveRefreshInterval = null)
    {
        this.store = store;
        var resolvedClock = clock ?? (() => DateTimeOffset.UtcNow);
        pairing = new CompanionPairingSession(
            this.store,
            resolvedClock,
            "https",
            c => c.Enabled,
            "Companion Disabled.");
        snapshotGate = new CompanionSnapshotGate(this.store, statusProvider, resolvedClock, effectiveRefreshInterval);
    }

    public int ListeningPort { get { lock (gate) return boundPort; } }
    public bool IsListening { get { lock (gate) return listener is not null; } }

    public void MarkInitialPassDone() => snapshotGate.MarkInitialPassDone();

    public (string Code, DateTimeOffset ExpiresAt) StartPairing() => pairing.StartPairing();

    public void Sync(bool allowPortFallback = false)
    {
        var enabled = store.State.Companion.Enabled;
        var desiredPort = store.State.Companion.Port;
        lock (gate)
        {
            if (!enabled)
            {
                StopCore();
                return;
            }
            if (listener is not null && boundPort == desiredPort) return;
            StopCore();
            StartCore(desiredPort, allowPortFallback);
        }
    }

    public void Stop()
    {
        lock (gate) StopCore();
    }

    private void StartCore(int desiredPort, bool allowPortFallback)
    {
        var tcp = new TcpListener(IPAddress.Loopback, desiredPort);
        try
        {
            tcp.Start();
        }
        catch (SocketException ex) when (allowPortFallback && desiredPort != 0)
        {
            AppLog.Error("CompanionBridgeStartFallback", ex);
            tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
        }
        catch (SocketException ex)
        {
            AppLog.Error("CompanionBridgeStart", ex);
            throw;
        }
        boundPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
        listener = tcp;
        serverCts = new CancellationTokenSource();
        var ct = serverCts.Token;
        _ = Task.Run(() => CompanionServerHelpers.RunAcceptLoopAsync(tcp, HandleClientAsync, ct), ct);
    }

    private void StopCore()
    {
        try { serverCts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        serverCts?.Dispose();
        serverCts = null;
        listener = null;
        boundPort = 0;
        pairing.Reset();
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var stream = client.GetStream();
                var raw = await ReadHttpRequestAsync(stream, timeout.Token);
                if (raw is null) { await WriteResponseAsync(stream, 400, """{"error":"bad_request"}""", timeout.Token); return; }

                var (method, path, headers, body) = raw.Value;
                if (path == "/companion/v1/pair")
                {
                    if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseAsync(stream, 405, """{"error":"method_not_allowed"}""", timeout.Token);
                        return;
                    }
                    var (statusCode, json) = HandlePair(body);
                    await WriteResponseAsync(stream, statusCode, json, timeout.Token);
                    return;
                }

                if (path == "/companion/v1/snapshot")
                {
                    if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteResponseAsync(stream, 405, """{"error":"method_not_allowed"}""", timeout.Token);
                        return;
                    }
                    var (statusCode, json) = HandleSnapshot(headers);
                    await WriteResponseAsync(stream, statusCode, json, timeout.Token);
                    return;
                }

                await WriteResponseAsync(stream, 404, """{"error":"not_found"}""", timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or SocketException) { }
            catch (Exception ex) { AppLog.Error("CompanionBridgeRequest", ex); }
        }
    }

    private (int Status, string Json) HandlePair(string body)
    {
        if (!store.State.Companion.Enabled) return (404, """{"error":"disabled"}""");
        string? code;
        string? label = null;
        try
        {
            var node = JsonNode.Parse(body);
            var obj = node as JsonObject;
            code = obj?["code"].Text()?.Trim();
            var rawLabel = obj?["label"].Text()?.Trim();
            if (!string.IsNullOrEmpty(rawLabel) && !rawLabel.Any(char.IsControl))
                label = rawLabel.Length <= 48 ? rawLabel : rawLabel[..48];
        }
        catch (JsonException) { return (400, """{"error":"invalid_json"}"""); }

        if (string.IsNullOrEmpty(code)) return (400, """{"error":"missing_code"}""");

        CompanionPairingResult result;
        try
        {
            result = pairing.CompletePairing(code, label);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            AppLog.Error("CompanionBridgePair", ex);
            return (500, """{"error":"storage_error"}""");
        }
        if (!result.Succeeded)
        {
            return result.Failure switch
            {
                CompanionPairingFailure.TooManyAttempts => (429, """{"error":"too_many_attempts"}"""),
                CompanionPairingFailure.CodeExpired => (401, """{"error":"code_expired"}"""),
                _ => (401, """{"error":"invalid_code"}"""),
            };
        }
        return (200, JsonSerializer.Serialize(new { token = result.Token, deviceId = result.DeviceId, hostId = result.HostId }));
    }

    private (int Status, string Json) HandleSnapshot(Dictionary<string, string> headers)
    {
        if (!store.State.Companion.Enabled) return (404, """{"error":"disabled"}""");
        if (!headers.TryGetValue("authorization", out var auth)
            || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return (401, """{"error":"unauthorized"}""");

        var token = auth["Bearer ".Length..].Trim();
        if (!IsAuthorizedToken(store.State.Companion.PairedDevices, token))
            return (401, """{"error":"unauthorized"}""");

        if (!snapshotGate.TryBuildJson(out var json))
            return (503, """{"error":"initializing"}""");

        return (200, json);
    }

    internal static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static bool IsAuthorizedToken(IReadOnlyList<CompanionDevice> devices, string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var candidateHash = Encoding.UTF8.GetBytes(HashToken(token));
        var authorized = false;
        foreach (var device in devices)
        {
            var stored = Encoding.UTF8.GetBytes(device.TokenHash);
            if (stored.Length == candidateHash.Length && CryptographicOperations.FixedTimeEquals(stored, candidateHash))
                authorized = true;
        }
        return authorized;
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Headers, string Body)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequestBytes];
        var total = 0;
        var headerEnd = -1;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0) break;
            total += read;
            headerEnd = FindHeaderEnd(buffer, total);
            if (headerEnd >= 0) break;
        }
        if (headerEnd < 0) return null;

        var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;
        var requestLine = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2) return null;

        var method = requestLine[0];
        var target = requestLine[1];
        var queryIndex = target.IndexOf('?');
        var path = queryIndex >= 0 ? target[..queryIndex] : target;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim().ToLowerInvariant()] = lines[i][(colon + 1)..].Trim();
        }

        var contentLength = 0;
        if (headers.TryGetValue("content-length", out var lenText))
        {
            if (!int.TryParse(lenText, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength)
                || contentLength < 0 || headerEnd + 4 + contentLength > MaxRequestBytes)
                return null;
        }

        var bodyStart = headerEnd + 4;
        var have = total - bodyStart;
        while (have < contentLength)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, MaxRequestBytes - total), ct);
            if (read == 0) return null;
            total += read;
            have = total - bodyStart;
        }
        var body = contentLength > 0 ? Encoding.UTF8.GetString(buffer, bodyStart, contentLength) : "";
        return (method, path, headers, body);
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (var i = 0; i <= length - 4; i++)
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        return -1;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string json, CancellationToken ct)
    {
        var reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            405 => "Method Not Allowed",
            429 => "Too Many Requests",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Error"
        };
        var bodyBytes = Encoding.UTF8.GetBytes(json);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(head, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose() => Stop();
}
