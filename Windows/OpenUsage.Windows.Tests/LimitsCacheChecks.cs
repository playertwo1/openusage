using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class LimitsCacheChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("LimitsCache: " + message);
    }

    public static void Run(string directory)
    {
        var cacheDir = Path.Combine(directory, "limits-cache");
        Directory.CreateDirectory(cacheDir);
        var writer = new LimitsCacheWriter(cacheDir);

        var fetchedAt = DateTimeOffset.Parse("2026-07-13T01:39:30.000Z");
        var generatedAt = DateTimeOffset.Parse("2026-07-13T01:40:00.000Z");
        var resetAt = DateTimeOffset.Parse("2026-07-13T06:00:00.000Z");

        var claude = new Account(Guid.Parse("11111111-2222-3333-4444-555555555555"), ProviderKind.Claude, "Work Claude", new Credential("secret-claude-token", "secret-claude-refresh"));
        var codex = new Account(Guid.Parse("1a2b3c4d-0000-0000-0000-000000000001"), ProviderKind.Codex, "Personal Codex", new Credential("secret-codex-token"));
        var cursor = new Account(Guid.Parse("22222222-0000-0000-0000-000000000002"), ProviderKind.Cursor, "Cursor Pro", new Credential("secret-cursor-token"));
        var antigravity = new Account(Guid.Parse("33333333-0000-0000-0000-000000000003"), ProviderKind.Antigravity, "Antigravity", new Credential("secret-ag-token"));
        var copilot = new Account(Guid.Parse("44444444-0000-0000-0000-000000000004"), ProviderKind.Copilot, "Copilot", new Credential("secret-copilot-token"));
        var grok = new Account(Guid.Parse("55555555-0000-0000-0000-000000000005"), ProviderKind.Grok, "Grok", new Credential("secret-grok-token"));
        var ollama = new Account(Guid.Parse("66666666-0000-0000-0000-000000000006"), ProviderKind.Ollama, "Ollama", new Credential("secret-ollama-token"));
        var opencode = new Account(Guid.Parse("77777777-0000-0000-0000-000000000007"), ProviderKind.OpenCode, "OpenCode", new Credential("secret-opencode-token"));
        var openrouter = new Account(Guid.Parse("88888888-0000-0000-0000-000000000008"), ProviderKind.OpenRouter, "OpenRouter", new Credential("secret-openrouter-token"));
        var zai = new Account(Guid.Parse("99999999-0000-0000-0000-000000000009"), ProviderKind.Zai, "Z.ai", new Credential("secret-zai-token"));
        var unfetched = new Account(Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a"), ProviderKind.Claude, "Unfetched", new Credential("secret-unfetched-token"));

        // Deliberate non-alphabetical insertion order to assert order preservation.
        var accounts = new List<Account> { codex, claude, cursor, antigravity, copilot, grok, ollama, opencode, openrouter, zai, unfetched };

        var statuses = new ConcurrentDictionary<Guid, AccountStatus>
        {
            [claude.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Max 5x", [
                    new Metric("Session", 25, ResetsAt: resetAt),
                    new Metric("Weekly", 40, ResetsAt: resetAt.AddDays(5)),
                    new Metric("Sonnet", 10),
                    new Metric("Fable", 5),
                    new Metric("Extra Usage", 12.5, 50, "usd"),
                    new Metric("Limit Resets", 2, Unit: "resets")
                ])
            },
            [codex.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Pro 200", [
                    new Metric("Session", 42, ResetsAt: resetAt),
                    new Metric("Weekly", 60, ResetsAt: resetAt.AddDays(5)),
                    new Metric("Spark", 15),
                    new Metric("Spark Weekly", 20),
                    new Metric("Extra Usage", 821, Unit: "credits"),
                    new Metric("Limit Resets", 1, Unit: "resets")
                ])
            },
            [cursor.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Pro", [
                    new Metric("Total Usage", 30, 500, "requests", resetAt),
                    new Metric("Cursor Models", 18),
                    new Metric("Other Models", 22),
                    new Metric("Extra Usage", 4.5, 20, "usd"),
                    new Metric("Grok Bot", 12),
                    new Metric("Requests", 30, 500, "requests", resetAt),
                    new Metric("Credits", 15.25, Unit: "usd")
                ])
            },
            [antigravity.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Google AI Pro", [
                    new Metric("Gemini 5h", 10),
                    new Metric("Gemini", 20),
                    new Metric("Argon", 30),
                    new Metric("Claude 5h", 40),
                    new Metric("Claude Weekly", 50)
                ])
            },
            [copilot.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Individual Pro", [
                    new Metric("Credits", 25, ResetsAt: resetAt),
                    new Metric("Extra Usage", 3, Unit: "count"),
                    new Metric("Chat", 10),
                    new Metric("Completions", 5)
                ])
            },
            [grok.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("SuperGrok", [
                    new Metric("Weekly", 45, ResetsAt: resetAt),
                    new Metric("Extra Usage", 0, Unit: "count", Text: "Disabled")
                ])
            },
            [ollama.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Pro", [
                    new Metric("Session", 10),
                    new Metric("Weekly", 20),
                    new Metric("Monthly", 5, 20, "usd", resetAt),
                    new Metric("Extra Usage", 12, Unit: "usd")
                ])
            },
            [opencode.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Go", [
                    new Metric("Session", 11, ResetsAt: resetAt),
                    new Metric("Weekly", 22, ResetsAt: resetAt.AddDays(3)),
                    new Metric("Monthly", 33, ResetsAt: resetAt.AddDays(10))
                ])
            },
            [openrouter.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Pay-as-you-go", [
                    new Metric("Balance", 42.5, Unit: "usd"),
                    new Metric("Today", 1.2, Unit: "usd"),
                    new Metric("This Week", 3.4, Unit: "usd"),
                    new Metric("This Month", 9.8, Unit: "usd")
                ])
            },
            [zai.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Max", [
                    new Metric("Session", 10),
                    new Metric("Weekly", 30),
                    new Metric("Web Searches", 4, 100, "searches", resetAt)
                ])
            }
        };

        var display = new DisplayPreferences { RefreshInterval = RefreshInterval.FiveMinutes };
        writer.Write(accounts, statuses, display, generatedAt);

        Check(File.Exists(writer.CachePath), "Cache file must be created");
        Check(Directory.GetFiles(cacheDir, "*.tmp").Length == 0, "Atomic write must not leave temporary files behind");

        var rawJson = File.ReadAllText(writer.CachePath, Encoding.UTF8);
        Check(!rawJson.Contains("secret-", StringComparison.Ordinal), "Cache file must never contain credentials");

        var doc = JsonNode.Parse(rawJson)!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", "Schema must be openusage.limits.v1");
        Check(doc["generatedAt"]?.GetValue<string>() == "2026-07-13T01:40:00.000Z", "generatedAt must be UTC ISO-8601");
        Check(doc["errors"]!.AsArray().Count == 0, "errors must be empty array");

        var providers = doc["providers"]!.AsObject();
        var keys = providers.Select(kv => kv.Key).ToArray();
        var expectedOrder = new[]
        {
            "codex@1a2b3c4d", "claude@11111111", "cursor@22222222", "antigravity@33333333",
            "copilot@44444444", "grok@55555555", "ollama@66666666", "opencode@77777777",
            "openrouter@88888888", "zai@99999999"
        };
        Check(keys.SequenceEqual(expectedOrder), "Provider keys must match account ID format, preserve saved order, and omit unfetched accounts");

        var codexNode = providers["codex@1a2b3c4d"]!.AsObject();
        Check(codexNode["displayName"]?.GetValue<string>() == "ChatGPT", "Codex displayName must be ChatGPT");
        Check(codexNode["plan"]?.GetValue<string>() == "Pro 200", "Codex plan must match");
        Check(codexNode["fetchedAt"]?.GetValue<string>() == "2026-07-13T01:39:30.000Z", "fetchedAt must match");
        Check(codexNode["expiresAt"]?.GetValue<string>() == "2026-07-13T01:44:30.000Z", "expiresAt must be fetchedAt + 5m");
        Check(codexNode["stale"]?.GetValue<bool>() == false, "Fresh snapshot must have stale=false");

        var codexSession = codexNode["resources"]!["session"]!.AsObject();
        Check(codexSession["kind"]?.GetValue<string>() == "consumption", "session kind must be consumption");
        Check(codexSession["unit"]?.GetValue<string>() == "percent", "session unit must be percent");
        Check(codexSession["used"]?.GetValue<double>() == 42, "session used must be 42");
        Check(codexSession["limit"]?.GetValue<double>() == 100, "session limit must be 100");
        Check(codexSession["remaining"]?.GetValue<double>() == 58, "session remaining must be 58");
        Check(Math.Abs(codexSession["utilization"]!.GetValue<double>() - 0.42) < 1e-9, "session utilization must be 0.42");
        Check(codexSession["windowSeconds"]?.GetValue<double>() == 18000, "session windowSeconds must be 18000");

        var codexCredits = codexNode["resources"]!["credits"]!.AsObject();
        Check(codexCredits["kind"]?.GetValue<string>() == "balance", "codex credits kind must be balance");
        Check(codexCredits["available"]?.GetValue<double>() == 821, "codex credits available must be 821");

        // Verify all 10 providers' expected resource key sets.
        Check(ResourceKeys(providers["claude@11111111"]).SequenceEqual(["session", "weekly", "sonnet", "fable", "extraUsage", "rateLimitResets"]), "Claude resource keys");
        Check(ResourceKeys(providers["codex@1a2b3c4d"]).SequenceEqual(["session", "weekly", "spark", "sparkWeekly", "credits", "rateLimitResets"]), "Codex resource keys");
        Check(ResourceKeys(providers["cursor@22222222"]).SequenceEqual(["totalUsage", "autoUsage", "apiUsage", "onDemand", "grokBot", "requests", "credits"]), "Cursor resource keys");
        Check(providers["cursor@22222222"]!["resources"]!["totalUsage"]!["unit"]?.GetValue<string>() == "requests", "Cursor totalUsage unit must follow metric unit");
        Check(ResourceKeys(providers["antigravity@33333333"]).SequenceEqual(["geminiSession", "geminiWeekly", "argonWeekly", "nonGeminiSession", "nonGeminiWeekly"]), "Antigravity resource keys");
        Check(ResourceKeys(providers["copilot@44444444"]).SequenceEqual(["premiumCredits", "extraUsage", "chat", "completions"]), "Copilot resource keys");
        Check(ResourceKeys(providers["grok@55555555"]).SequenceEqual(["weekly"]), "Grok must export only weekly (not badge)");
        Check(ResourceKeys(providers["ollama@66666666"]).SequenceEqual(["session", "weekly", "monthly", "purchasedCredits"]), "Ollama resource keys");
        Check(ResourceKeys(providers["opencode@77777777"]).SequenceEqual(["session", "weekly", "monthly"]), "OpenCode resource keys");
        Check(ResourceKeys(providers["openrouter@88888888"]).SequenceEqual(["balance"]), "OpenRouter must omit spend period metrics");
        Check(ResourceKeys(providers["zai@99999999"]).SequenceEqual(["session", "weekly", "webSearches"]), "Z.ai resource keys");

        // Verify pruning when an account is removed.
        accounts.Remove(codex);
        statuses.TryRemove(codex.Id, out _);
        writer.Write(accounts, statuses, display, generatedAt.AddMinutes(10));
        var pruned = JsonNode.Parse(File.ReadAllText(writer.CachePath))!["providers"]!.AsObject();
        Check(!pruned.ContainsKey("codex@1a2b3c4d"), "Removed account must be pruned from cache");
        Check(pruned["claude@11111111"]!["stale"]?.GetValue<bool>() == true, "Snapshot past expiresAt must have stale=true");

        // Verify coalesced background writes preserve the latest state and respect cancellation.
        var bgDir = Path.Combine(directory, "limits-cache-bg");
        Directory.CreateDirectory(bgDir);
        var bgWriter = new LimitsCacheWriter(bgDir);
        var latestAccounts = new List<Account> { claude };
        var latestStatuses = new ConcurrentDictionary<Guid, AccountStatus>
        {
            [claude.Id] = statuses[claude.Id]
        };
        var latestDisplay = new DisplayPreferences { RefreshInterval = RefreshInterval.FiveMinutes };
        for (var i = 0; i < 8; i++)
        {
            var currentAccounts = i == 7 ? latestAccounts.ToArray() : new[] { claude, cursor };
            bgWriter.ScheduleWrite(() => (currentAccounts, latestStatuses, latestDisplay, null));
        }
        bgWriter.WaitForIdleAsync().GetAwaiter().GetResult();
        Check(File.Exists(bgWriter.CachePath), "Scheduled background write must create cache file");
        var bgProviders = JsonNode.Parse(File.ReadAllText(bgWriter.CachePath))!["providers"]!.AsObject();
        Check(bgProviders.Count == 1 && bgProviders.ContainsKey("claude@11111111"), "Coalesced background writes must persist latest state");

        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        var canceledDir = Path.Combine(directory, "limits-cache-canceled");
        Directory.CreateDirectory(canceledDir);
        var canceledWriter = new LimitsCacheWriter(canceledDir);
        canceledWriter.ScheduleWrite(() => (latestAccounts.ToArray(), latestStatuses, latestDisplay, null), canceledCts.Token);
        canceledWriter.WaitForIdleAsync().GetAwaiter().GetResult();
        Check(!File.Exists(canceledWriter.CachePath), "Canceled background write must not write cache file");
    }

    private static string[] ResourceKeys(JsonNode? providerNode)
        => providerNode!["resources"]!.AsObject().Select(kv => kv.Key).ToArray();
}
