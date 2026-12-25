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

        RunCapyChecks(writer, display, fetchedAt, generatedAt);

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

    private static void RunCapyChecks(LimitsCacheWriter writer, DisplayPreferences display, DateTimeOffset fetchedAt, DateTimeOffset generatedAt)
    {
        var bounded = new Account(Guid.Parse("c1111111-0000-0000-0000-000000000001"), ProviderKind.Capy, "Capy Bounded", new Credential("secret-capy-1"));
        var unbounded = new Account(Guid.Parse("c2222222-0000-0000-0000-000000000002"), ProviderKind.Capy, "Capy Unbounded", new Credential("secret-capy-2"));
        var overGrant = new Account(Guid.Parse("c3333333-0000-0000-0000-000000000003"), ProviderKind.Capy, "Capy OverGrant", new Credential("secret-capy-3"));
        var overdrawn = new Account(Guid.Parse("c4444444-0000-0000-0000-000000000004"), ProviderKind.Capy, "Capy Overdrawn", new Credential("secret-capy-4"));
        var unlimited = new Account(Guid.Parse("c5555555-0000-0000-0000-000000000005"), ProviderKind.Capy, "Capy Unlimited", new Credential("secret-capy-5"));
        var unlimitedWithIncluded = new Account(Guid.Parse("c6666666-0000-0000-0000-000000000006"), ProviderKind.Capy, "Capy Unlimited Included", new Credential("secret-capy-6"));
        var fallbackUnits = new Account(Guid.Parse("c7777777-0000-0000-0000-000000000007"), ProviderKind.Capy, "Capy Fallback Units", new Credential("secret-capy-7"));

        var capyAccounts = new List<Account> { bounded, unbounded, overGrant, overdrawn, unlimited, unlimitedWithIncluded, fallbackUnits };
        var capyStatuses = new Dictionary<Guid, AccountStatus>
        {
            [bounded.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = CapyUsage.MapBalance(JsonNode.Parse("""
                    {"organization":{"id":"org_1","name":"Studio"},"grantedDollars":320,"usedDollars":208,"remainingDollars":112,
                     "resetsAt":"2027-01-04T00:00:00.000Z","unlimited":false,
                     "included":[{"feature":"review_credits","unit":"credits","granted":100,"remaining":72,"resetsAt":"2026-12-29T00:00:00.000Z"},
                                 {"feature":"machine_minutes","unit":"minutes","granted":300,"remaining":144,"resetsAt":"2027-01-04T00:00:00.000Z"}]}
                    """))
            },
            [unbounded.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = CapyUsage.MapBalance(JsonNode.Parse("""
                    {"grantedDollars":0,"remainingDollars":45.5,"unlimited":false,
                     "included":[{"feature":"review_credits","unit":"credits","granted":0,"remaining":18},
                                 {"feature":"machine_minutes","unit":"minutes","remaining":-5}]}
                    """))
            },
            [overGrant.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = CapyUsage.MapBalance(JsonNode.Parse("""
                    {"grantedDollars":100,"remainingDollars":145.25,"unlimited":false,
                     "included":[{"feature":"review_credits","unit":"credits","granted":50,"remaining":75},
                                 {"feature":"machine_minutes","unit":"minutes","granted":60,"remaining":90}]}
                    """))
            },
            [overdrawn.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = CapyUsage.MapBalance(JsonNode.Parse("""
                    {"grantedDollars":320,"usedDollars":323.25,"remainingDollars":-3.25,
                     "resetsAt":"2027-01-04T00:00:00.000Z","unlimited":false,"included":[]}
                    """))
            },
            [unlimited.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = CapyUsage.MapBalance(JsonNode.Parse("""{"grantedDollars":0,"remainingDollars":0,"unlimited":true,"included":[]}"""))
            },
            [unlimitedWithIncluded.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = CapyUsage.MapBalance(JsonNode.Parse("""
                    {"grantedDollars":0,"remainingDollars":0,"unlimited":true,
                     "included":[{"feature":"review_credits","unit":"credits","granted":100,"remaining":40}]}
                    """))
            },
            [fallbackUnits.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot(null, [
                    new Metric("Credits", 0, Unit: "", Text: "unlimited"),
                    new Metric("Reviews", 12, Unit: ""),
                    new Metric("Minutes", 30, Unit: "")
                ])
            }
        };

        var payload = writer.Serialize(capyAccounts, capyStatuses, display, generatedAt);
        var capyProviders = JsonNode.Parse(payload)!["providers"]!.AsObject();

        // Bounded Capy metrics serialize as bounded consumption.
        var boundedResources = capyProviders["capy@c1111111"]!["resources"]!.AsObject();
        Check(ResourceKeys(capyProviders["capy@c1111111"]).SequenceEqual(["credits", "reviews", "minutes"]), "Capy bounded resource keys");
        var boundedCredits = boundedResources["credits"]!.AsObject();
        Check(boundedCredits["kind"]?.GetValue<string>() == "consumption", "Capy bounded credits kind must be consumption");
        Check(boundedCredits["unit"]?.GetValue<string>() == "usd", "Capy bounded credits unit must be usd");
        Check(boundedCredits["used"]?.GetValue<double>() == 208, "Capy bounded credits used must be 208");
        Check(boundedCredits["limit"]?.GetValue<double>() == 320, "Capy bounded credits limit must be 320");
        Check(boundedCredits["remaining"]?.GetValue<double>() == 112, "Capy bounded credits remaining must be 112");
        Check(Math.Abs(boundedCredits["utilization"]!.GetValue<double>() - 0.65) < 1e-9, "Capy bounded credits utilization must be 0.65");
        Check(!boundedCredits.ContainsKey("available"), "Capy bounded credits must not emit available");
        Check(boundedCredits["resetsAt"]?.GetValue<string>() == "2027-01-04T00:00:00.000Z", "Capy bounded credits resetsAt must match");

        var boundedReviews = boundedResources["reviews"]!.AsObject();
        Check(boundedReviews["kind"]?.GetValue<string>() == "consumption" && boundedReviews["used"]?.GetValue<double>() == 28 && boundedReviews["limit"]?.GetValue<double>() == 100 && boundedReviews["remaining"]?.GetValue<double>() == 72,
            "Capy bounded reviews must serialize as bounded consumption");

        var boundedMinutes = boundedResources["minutes"]!.AsObject();
        Check(boundedMinutes["kind"]?.GetValue<string>() == "consumption" && boundedMinutes["unit"]?.GetValue<string>() == "minutes" && boundedMinutes["used"]?.GetValue<double>() == 156 && boundedMinutes["limit"]?.GetValue<double>() == 300 && boundedMinutes["remaining"]?.GetValue<double>() == 144,
            "Capy bounded minutes must serialize as bounded consumption");

        // Unbounded (granted <= 0 or missing) Capy metrics serialize as balance with available and no used.
        var unboundedResources = capyProviders["capy@c2222222"]!["resources"]!.AsObject();
        Check(ResourceKeys(capyProviders["capy@c2222222"]).SequenceEqual(["credits", "reviews", "minutes"]), "Capy unbounded resource keys");
        var unboundedCredits = unboundedResources["credits"]!.AsObject();
        Check(unboundedCredits["kind"]?.GetValue<string>() == "balance", "Capy unbounded credits kind must be balance");
        Check(unboundedCredits["unit"]?.GetValue<string>() == "usd", "Capy unbounded credits unit must be usd");
        Check(unboundedCredits["available"]?.GetValue<double>() == 45.5, "Capy unbounded credits available must be 45.5");
        Check(!unboundedCredits.ContainsKey("used"), "Capy unbounded credits must not emit used");
        Check(!unboundedCredits.ContainsKey("limit"), "Capy unbounded credits must not emit limit");

        var unboundedReviews = unboundedResources["reviews"]!.AsObject();
        Check(unboundedReviews["kind"]?.GetValue<string>() == "balance" && unboundedReviews["available"]?.GetValue<double>() == 18 && !unboundedReviews.ContainsKey("used"),
            "Capy unbounded reviews must serialize as balance");

        var unboundedMinutes = unboundedResources["minutes"]!.AsObject();
        Check(unboundedMinutes["kind"]?.GetValue<string>() == "balance" && unboundedMinutes["unit"]?.GetValue<string>() == "minutes" && unboundedMinutes["available"]?.GetValue<double>() == 0 && !unboundedMinutes.ContainsKey("used"),
            "Capy negative unbounded minutes must clamp available to 0");

        // Over-grant (remaining > granted) Capy metrics serialize as balance with available and no used.
        var overGrantResources = capyProviders["capy@c3333333"]!["resources"]!.AsObject();
        var overGrantCredits = overGrantResources["credits"]!.AsObject();
        Check(overGrantCredits["kind"]?.GetValue<string>() == "balance" && overGrantCredits["unit"]?.GetValue<string>() == "usd" && overGrantCredits["available"]?.GetValue<double>() == 145.25 && !overGrantCredits.ContainsKey("used"),
            "Capy over-grant credits must serialize as balance");
        var overGrantReviews = overGrantResources["reviews"]!.AsObject();
        Check(overGrantReviews["kind"]?.GetValue<string>() == "balance" && overGrantReviews["available"]?.GetValue<double>() == 75 && !overGrantReviews.ContainsKey("used"),
            "Capy over-grant reviews must serialize as balance");
        var overGrantMinutes = overGrantResources["minutes"]!.AsObject();
        Check(overGrantMinutes["kind"]?.GetValue<string>() == "balance" && overGrantMinutes["unit"]?.GetValue<string>() == "minutes" && overGrantMinutes["available"]?.GetValue<double>() == 90 && !overGrantMinutes.ContainsKey("used"),
            "Capy over-grant minutes must serialize as balance");

        // Overdrawn bounded Capy metrics stay bounded consumption at 100% utilization.
        var overdrawnCredits = capyProviders["capy@c4444444"]!["resources"]!["credits"]!.AsObject();
        Check(overdrawnCredits["kind"]?.GetValue<string>() == "consumption", "Capy overdrawn bounded credits kind must stay consumption");
        Check(overdrawnCredits["used"]?.GetValue<double>() == 320, "Capy overdrawn bounded credits used must equal limit");
        Check(overdrawnCredits["limit"]?.GetValue<double>() == 320, "Capy overdrawn bounded credits limit must be 320");
        Check(overdrawnCredits["remaining"]?.GetValue<double>() == 0, "Capy overdrawn bounded credits remaining must be 0");
        Check(Math.Abs(overdrawnCredits["utilization"]!.GetValue<double>() - 1.0) < 1e-9, "Capy overdrawn bounded credits utilization must be 1.0");
        Check(!overdrawnCredits.ContainsKey("available"), "Capy overdrawn bounded credits must not emit available");

        // Unlimited organizations omit the Unlimited credits badge from resources.
        var unlimitedResources = capyProviders["capy@c5555555"]!["resources"]!.AsObject();
        Check(unlimitedResources.Count == 0, "Capy unlimited org without included allowances must emit empty resources");

        var unlimitedIncludedResources = capyProviders["capy@c6666666"]!["resources"]!.AsObject();
        Check(ResourceKeys(capyProviders["capy@c6666666"]).SequenceEqual(["reviews"]), "Capy unlimited org must omit credits while preserving included allowances");

        // Case-insensitive Unlimited omission and fallback unit resolution.
        var fallbackResources = capyProviders["capy@c7777777"]!["resources"]!.AsObject();
        Check(ResourceKeys(capyProviders["capy@c7777777"]).SequenceEqual(["reviews", "minutes"]), "Capy lowercase unlimited badge must be omitted");
        Check(fallbackResources["reviews"]!["unit"]?.GetValue<string>() == "credits" && fallbackResources["reviews"]!["kind"]?.GetValue<string>() == "balance" && fallbackResources["reviews"]!["available"]?.GetValue<double>() == 12,
            "Capy reviews fallback unit must be credits");
        Check(fallbackResources["minutes"]!["unit"]?.GetValue<string>() == "minutes" && fallbackResources["minutes"]!["kind"]?.GetValue<string>() == "balance" && fallbackResources["minutes"]!["available"]?.GetValue<double>() == 30,
            "Capy minutes fallback unit must be minutes");
    }

    private static string[] ResourceKeys(JsonNode? providerNode)
        => providerNode!["resources"]!.AsObject().Select(kv => kv.Key).ToArray();
}
