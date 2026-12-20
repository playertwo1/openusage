using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class ProviderStatusChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("ProviderStatus: " + message);
    }

    public static void Run(string directory)
    {
        RunParserChecks();
        RunCorePollingChecksAsync(Path.Combine(directory, "provider-status-core")).GetAwaiter().GetResult();
        RunFeedSizeCapChecksAsync(Path.Combine(directory, "provider-status-size")).GetAwaiter().GetResult();
        RunStorePollingChecksAsync(Path.Combine(directory, "provider-status-store")).GetAwaiter().GetResult();
    }

    internal static void RunParserChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-18T12:00:00Z");

        // 1. Supported provider metadata and HTTPS-only URLs.
        foreach (var supported in new[] { ProviderKind.Claude, ProviderKind.Codex, ProviderKind.Cursor, ProviderKind.Copilot, ProviderKind.Antigravity })
        {
            var feed = supported.StatusFeed();
            Check(feed is not null, $"{supported} must define a public status feed");
            Check(ProviderStatusParser.IsValidHttpsUrl(feed!.FeedUrl), $"{supported} feed URL must be HTTPS");
            Check(ProviderStatusParser.IsValidHttpsUrl(feed.PageUrl), $"{supported} page URL must be HTTPS");
        }
        foreach (var unsupported in new[] { ProviderKind.Grok, ProviderKind.Ollama, ProviderKind.OpenCode, ProviderKind.OpenRouter, ProviderKind.Zai })
        {
            Check(unsupported.StatusFeed() is null, $"{unsupported} must not define a status feed");
        }
        Check(ProviderKind.Claude.StatusFeed()!.Kind == ProviderStatusFeedKind.Statuspage, "Claude must use Statuspage");
        Check(ProviderKind.Codex.StatusFeed()!.Kind == ProviderStatusFeedKind.Statuspage, "ChatGPT must use Statuspage");
        Check(ProviderKind.Cursor.StatusFeed()!.Kind == ProviderStatusFeedKind.Statuspage, "Cursor must use Statuspage");
        Check(ProviderKind.Copilot.StatusFeed()!.Kind == ProviderStatusFeedKind.Statuspage, "Copilot must use Statuspage");
        Check(ProviderKind.Antigravity.StatusFeed()!.Kind == ProviderStatusFeedKind.GoogleWorkspace, "Antigravity must use Google Workspace");

        // 2. Statuspage.io parsing across operational, degraded, partial outage, major outage, maintenance, and malformed payloads.
        var claudeFeed = ProviderKind.Claude.StatusFeed()!;
        var operational = ProviderStatusParser.Parse(ProviderKind.Claude, claudeFeed,
            JsonNode.Parse("""{"page":{"updated_at":"2026-12-18T11:55:00Z"},"status":{"indicator":"none","description":"All Systems Operational"}}""")!, now);
        Check(operational.Level == ProviderHealthLevel.Operational && operational.IsOperational && operational.Summary is null && operational.StatusPageUrl == claudeFeed.PageUrl,
            "Statuspage 'none' must parse as Operational with no banner summary");

        var degraded = ProviderStatusParser.Parse(ProviderKind.Claude, claudeFeed,
            JsonNode.Parse("""{"page":{"updated_at":"2026-12-18T11:58:00Z"},"status":{"indicator":"minor","description":"Elevated API error rates"}}""")!, now);
        Check(degraded.Level == ProviderHealthLevel.Degraded && !degraded.IsOperational && degraded.Summary == "Elevated API error rates" && degraded.UpdatedAt == DateTimeOffset.Parse("2026-12-18T11:58:00Z"),
            "Statuspage 'minor' must parse as Degraded with summary and timestamp");

        var partial = ProviderStatusParser.Parse(ProviderKind.Codex, ProviderKind.Codex.StatusFeed()!,
            JsonNode.Parse("""{"page":{"updated_at":"2026-12-18T11:50:00Z"},"status":{"indicator":"major","description":"Partial System Outage"}}""")!, now);
        Check(partial.Level == ProviderHealthLevel.PartialOutage && partial.Summary == "Partial System Outage",
            "Statuspage 'major' must parse as PartialOutage");

        var major = ProviderStatusParser.Parse(ProviderKind.Cursor, ProviderKind.Cursor.StatusFeed()!,
            JsonNode.Parse("""{"page":{"updated_at":"2026-12-18T11:45:00Z"},"status":{"indicator":"critical","description":"Major Service Outage"}}""")!, now);
        Check(major.Level == ProviderHealthLevel.MajorOutage && major.Summary == "Major Service Outage",
            "Statuspage 'critical' must parse as MajorOutage");

        var maintenance = ProviderStatusParser.Parse(ProviderKind.Copilot, ProviderKind.Copilot.StatusFeed()!,
            JsonNode.Parse("""{"page":{"updated_at":"2026-12-18T11:40:00Z"},"status":{"indicator":"maintenance","description":"Scheduled maintenance in progress"}}""")!, now);
        Check(maintenance.Level == ProviderHealthLevel.Maintenance && maintenance.Summary == "Scheduled maintenance in progress",
            "Statuspage 'maintenance' must parse as Maintenance");

        foreach (var badStatuspage in new[]
        {
            """[]""",
            """{}""",
            """{"status":{}}""",
            """{"status":{"indicator":"unknown_level","description":"Weird"}}"""
        })
        {
            var threw = false;
            try { _ = ProviderStatusParser.Parse(ProviderKind.Claude, claudeFeed, JsonNode.Parse(badStatuspage)!, now); }
            catch (ProviderException) { threw = true; }
            Check(threw, $"Malformed Statuspage payload must throw ProviderException: {badStatuspage}");
        }

        // 3. Google Workspace incidents.json parsing across operational, resolved, unrelated product, disruption, outage, maintenance, and malformed payloads.
        var wsFeed = ProviderKind.Antigravity.StatusFeed()!;
        var wsEmpty = ProviderStatusParser.Parse(ProviderKind.Antigravity, wsFeed, JsonNode.Parse("[]")!, now);
        Check(wsEmpty.IsOperational && wsEmpty.Summary is null, "Empty Workspace incidents array must be Operational");

        var wsResolvedAndUnrelated = ProviderStatusParser.Parse(ProviderKind.Antigravity, wsFeed, JsonNode.Parse("""
            [
              {
                "external_desc": "Resolved Gemini issue",
                "begin": "2026-12-18T08:00:00Z",
                "end": "2026-12-18T09:00:00Z",
                "status_impact": "SERVICE_OUTAGE",
                "severity": "high",
                "affected_products": [{"id": "npdyhgECgv6tB66MxXyo", "title": "Gemini"}]
              },
              {
                "external_desc": "Active Gmail issue",
                "begin": "2026-12-18T10:00:00Z",
                "end": null,
                "status_impact": "SERVICE_OUTAGE",
                "severity": "high",
                "affected_products": [{"id": "other-product-id", "title": "Gmail"}]
              }
            ]
            """)!, now);
        Check(wsResolvedAndUnrelated.IsOperational, "Resolved or unrelated Workspace incidents must report Operational");

        var wsDegraded = ProviderStatusParser.Parse(ProviderKind.Antigravity, wsFeed, JsonNode.Parse("""
            [
              {
                "external_desc": "Minor latency in Gemini responses",
                "begin": "2026-12-18T10:00:00Z",
                "modified": "2026-12-18T10:15:00Z",
                "end": null,
                "status_impact": "SERVICE_INFORMATION",
                "severity": "low",
                "affected_products": [{"id": "npdyhgECgv6tB66MxXyo", "title": "Gemini"}]
              }
            ]
            """)!, now);
        Check(wsDegraded.Level == ProviderHealthLevel.Degraded && wsDegraded.Summary == "Minor latency in Gemini responses",
            "Workspace SERVICE_INFORMATION/low must parse as Degraded");

        var wsPrecedence = ProviderStatusParser.Parse(ProviderKind.Antigravity, wsFeed, JsonNode.Parse("""
            [
              {
                "external_desc": "Partial disruption",
                "begin": "2026-12-18T10:00:00Z",
                "end": null,
                "status_impact": "SERVICE_DISRUPTION",
                "severity": "medium",
                "affected_products": [{"id": "npdyhgECgv6tB66MxXyo", "title": "Gemini"}]
              },
              {
                "external_desc": "Full Gemini outage\nSecond detail line",
                "begin": "2026-12-18T10:30:00Z",
                "end": null,
                "status_impact": "SERVICE_OUTAGE",
                "severity": "high",
                "currently_affected_products": [{"id": "npdyhgECgv6tB66MxXyo", "title": "Gemini"}],
                "most_recent_update": {
                  "status": "SERVICE_OUTAGE",
                  "text": "Investigating full outage.",
                  "when": "2026-12-18T11:45:00Z"
                }
              }
            ]
            """)!, now);
        Check(wsPrecedence.Level == ProviderHealthLevel.MajorOutage
            && wsPrecedence.Summary == "Full Gemini outage"
            && wsPrecedence.UpdatedAt == DateTimeOffset.Parse("2026-12-18T11:45:00Z"),
            "Workspace parser must select highest severity active incident and trim to first line");

        var wsMalformed = false;
        try { _ = ProviderStatusParser.Parse(ProviderKind.Antigravity, wsFeed, JsonNode.Parse("""{"not":"an array"}""")!, now); }
        catch (ProviderException) { wsMalformed = true; }
        Check(wsMalformed, "Non-array Google Workspace payload must throw ProviderException");

        // 4. Non-HTTPS page URL must be rejected.
        var httpRejected = false;
        try
        {
            _ = ProviderStatusParser.Parse(ProviderKind.Claude,
                new ProviderStatusFeed(ProviderStatusFeedKind.Statuspage, "https://status.claude.com/api/v2/status.json", "http://status.claude.com"),
                JsonNode.Parse("""{"status":{"indicator":"minor","description":"Degraded"}}""")!, now);
        }
        catch (ProviderException) { httpRejected = true; }
        Check(httpRejected, "Non-HTTPS status page URL must be rejected");
    }

    internal static async Task RunCorePollingChecksAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var previousLogDir = AppLog.LogDirectoryOverride;
        AppLog.LogDirectoryOverride = directory;
        try
        {
            var requestedUrls = new ConcurrentBag<string>();
            var sawAuthHeader = false;
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                if (req.Headers.Authorization is not null) sawAuthHeader = true;
                var url = req.RequestUri!.AbsoluteUri;
                requestedUrls.Add(url);

                if (url.Contains("status.claude.com"))
                    return Ok("""{"page":{"updated_at":"2026-12-18T11:59:00Z"},"status":{"indicator":"major","description":"Elevated errors on Claude API"}}""");
                if (url.Contains("status.openai.com"))
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct); // triggers timeout
                    return Ok("""{"status":{"indicator":"none"}}""");
                }
                if (url.Contains("appsstatus/dashboard/incidents.json"))
                    return Ok("not valid json {{{");
                return Ok("""{"status":{"indicator":"none","description":"All Systems Operational"}}""");
            }));

            var configured = new List<ProviderKind>
            {
                ProviderKind.Claude,
                ProviderKind.Claude, // duplicate provider must only be polled once
                ProviderKind.Codex,
                ProviderKind.Antigravity,
                ProviderKind.Ollama, // unsupported - must not be polled
                ProviderKind.OpenRouter // unsupported - must not be polled
            };
            var enabled = true;
            var providerStatuses = new ConcurrentDictionary<ProviderKind, ProviderStatusSnapshot>();
            var renderCount = 0;

            var service = new ProviderStatusService(
                () => configured,
                () => enabled,
                api,
                providerStatuses,
                CancellationToken.None,
                () => Interlocked.Increment(ref renderCount),
                clock: () => DateTimeOffset.Parse("2026-12-18T12:00:00Z"),
                requestTimeout: TimeSpan.FromMilliseconds(120));

            await service.PollAsync();

            Check(!sawAuthHeader, "Status polling must never send Authorization headers");
            Check(requestedUrls.Count == 3, $"Must poll only the 3 unique configured supported providers (got {requestedUrls.Count})");
            Check(requestedUrls.Any(u => u.Contains("status.claude.com")), "Claude feed must be polled");
            Check(requestedUrls.Any(u => u.Contains("status.openai.com")), "ChatGPT feed must be polled");
            Check(requestedUrls.Any(u => u.Contains("appsstatus/dashboard/incidents.json")), "Antigravity feed must be polled");
            Check(!requestedUrls.Any(u => u.Contains("cursor") || u.Contains("githubstatus")), "Unconfigured providers must not be polled");

            Check(providerStatuses.TryGetValue(ProviderKind.Claude, out var claudeStatus)
                && claudeStatus.Level == ProviderHealthLevel.PartialOutage
                && claudeStatus.Summary == "Elevated errors on Claude API",
                "Working provider feed must still update even when other feeds fail or time out");
            Check(!providerStatuses.ContainsKey(ProviderKind.Codex), "Timed-out feed must not create a false status banner");
            Check(!providerStatuses.ContainsKey(ProviderKind.Antigravity), "Malformed feed must not create a false status banner");
            Check(renderCount == 1, "Successful status update must request a render");

            var logPath = Path.Combine(directory, "errors.log");
            Check(File.Exists(logPath), "Failed/timed-out status feeds must log via AppLog.Error");
            var logText = File.ReadAllText(logPath);
            Check(logText.Contains("ProviderStatus.Codex", StringComparison.Ordinal) && logText.Contains("ProviderStatus.Antigravity", StringComparison.Ordinal),
                "Error log must record classified ProviderStatus failures");

            // Disabling the preference must make 0 requests and clear existing statuses.
            requestedUrls.Clear();
            enabled = false;
            await service.PollAsync();
            Check(requestedUrls.IsEmpty, "Disabled status checks must make zero HTTP requests");
            Check(providerStatuses.IsEmpty, "Disabled status checks must clear cached provider statuses");
            Check(renderCount == 2, "Clearing statuses when disabled must trigger a render");
        }
        finally
        {
            AppLog.LogDirectoryOverride = previousLogDir;
        }
    }

    private static async Task RunStorePollingChecksAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var store = new AccountStore(directory);
        var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Work", new Credential("tok-claude"));
        var ollama = new Account(Guid.NewGuid(), ProviderKind.Ollama, "Ollama Local", new Credential("tok-ollama"));
        store.Add(claude);
        store.Add(ollama);

        Check(store.State.Display.CheckProviderStatus, "CheckProviderStatus must default to true");

        var requests = new ConcurrentBag<string>();
        using var api = new Api(new AsyncHandler((req, _) =>
        {
            requests.Add(req.RequestUri!.AbsoluteUri);
            if (req.RequestUri.AbsoluteUri.Contains("status.claude.com"))
                return Task.FromResult(Ok("""{"status":{"indicator":"minor","description":"Degraded performance"}}"""));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }));

        var accountStatuses = new ConcurrentDictionary<Guid, AccountStatus>
        {
            [claude.Id] = new()
            {
                Snapshot = new UsageSnapshot("Max", [new Metric("Session", 25)]),
                FetchedAt = DateTimeOffset.UtcNow
            }
        };
        var providerStatuses = new ConcurrentDictionary<ProviderKind, ProviderStatusSnapshot>();
        var service = new ProviderStatusService(store, api, providerStatuses, CancellationToken.None, () => { });

        await service.PollAsync();
        Check(requests.Count == 1 && requests.Single().Contains("status.claude.com"),
            "Store-backed polling must fetch only configured providers with status feeds");
        Check(providerStatuses[ProviderKind.Claude].Level == ProviderHealthLevel.Degraded,
            "Store-backed polling must record parsed provider status");
        Check(accountStatuses[claude.Id].Error is null && !accountStatuses[claude.Id].NeedsReauth && accountStatuses[claude.Id].Snapshot?.Metrics[0].Value == 25,
            "Provider status polling must never mutate AccountStatus or quota snapshots");

        // Persist CheckProviderStatus = false across AccountStore reload.
        store.Edit(s => s.Display.CheckProviderStatus = false);
        Check(!new AccountStore(directory).State.Display.CheckProviderStatus, "CheckProviderStatus=false must persist across restarts");
        requests.Clear();
        await service.PollAsync();
        Check(requests.IsEmpty && providerStatuses.IsEmpty, "Store-backed polling must respect CheckProviderStatus=false");
    }

    internal static async Task RunFeedSizeCapChecksAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var previousLogDir = AppLog.LogDirectoryOverride;
        AppLog.LogDirectoryOverride = directory;
        try
        {
            const string statusJson = """{"status":{"indicator":"none","description":"All Systems Operational"}}""";
            var limit = ProviderStatusService.MaxFeedBytes;
            string Pad(int bytes) => statusJson + new string(' ', bytes - Encoding.UTF8.GetByteCount(statusJson));
            var overLength = Pad(limit + 1);
            var overStream = Pad(limit + 1);
            var exact = Pad(limit);

            using var api = new Api(new AsyncHandler((req, ct) =>
            {
                var url = req.RequestUri!.AbsoluteUri;
                // Content-Length is known and above 1 MiB: rejected before reading.
                if (url.Contains("status.claude.com"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(overLength, Encoding.UTF8, "application/json") });
                // No Content-Length, streamed body above 1 MiB: rejected while streaming.
                if (url.Contains("status.openai.com"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(overStream))) });
                // Exactly 1 MiB is still accepted.
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(exact))) });
            }));

            var statuses = new ConcurrentDictionary<ProviderKind, ProviderStatusSnapshot>();
            var service = new ProviderStatusService(
                () => new[] { ProviderKind.Claude, ProviderKind.Codex, ProviderKind.Cursor },
                () => true,
                api,
                statuses,
                CancellationToken.None,
                () => { },
                clock: () => DateTimeOffset.Parse("2026-12-18T12:00:00Z"),
                requestTimeout: TimeSpan.FromSeconds(10));

            await service.PollAsync();

            Check(!statuses.ContainsKey(ProviderKind.Claude), "Oversized status feed with Content-Length must be rejected and leave no banner");
            Check(!statuses.ContainsKey(ProviderKind.Codex), "Oversized streamed status feed must be rejected and leave no banner");
            Check(statuses.ContainsKey(ProviderKind.Cursor), "Status feed of exactly 1 MiB must still be accepted");
        }
        finally
        {
            AppLog.LogDirectoryOverride = previousLogDir;
        }
    }

    private static HttpResponseMessage Ok(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
