using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class UsageChecks
{
    private const string ClaudeFixture = """
        {"five_hour":{"utilization":15,"resets_at":1800000000},"seven_day":{"utilization":35},
         "seven_day_sonnet":{"utilization":18},"limits":[{"kind":"weekly_scoped","scope":{"model":{"display_name":"Fable"}},"percent":23}],
         "extra_usage":{"is_enabled":true,"used_credits":1234,"monthly_limit":10000}}
        """;
    private const string CodexFixture = """
        {"plan_type":"prolite","rate_limit":{"primary_window":{"used_percent":80,"limit_window_seconds":604800},
         "secondary_window":{"used_percent":20,"limit_window_seconds":18000}},
         "additional_rate_limits":[{"limit_name":"codex-spark","rate_limit":{"primary_window":{"used_percent":7}}}],
         "credits":{"balance":"99.9"},"rate_limit_reset_credits":{"available_count":2}}
        """;
    private const string CursorFixture = """
        {"enabled":true,"billingCycleEnd":1800000000000,"planUsage":{"limit":2000,"totalSpend":500,
         "totalPercentUsed":25,"autoPercentUsed":12,"apiPercentUsed":13},
         "spendLimitUsage":{"individualLimit":10000,"individualRemaining":9000}}
        """;
    private const string AntigravityFixture = """
        {"groups":[{"displayName":"Gemini","buckets":[{"bucketId":"gemini-5h","remainingFraction":0.8},
         {"bucketId":"gemini-weekly","remainingFraction":0.6},{"bucketId":"3p-5h","remainingFraction":0.7},
         {"bucketId":"3p-weekly","remainingFraction":0.4}]},{"displayName":"Gemini 4 Argon",
         "buckets":[{"bucketId":"argon-weekly","window":"weekly","remainingFraction":0.9}]}]}
        """;
    private const string CopilotFixture = """
        {"copilot_plan":"individual_pro","quota_reset_date":"2027-01-01","quota_snapshots":{
         "premium_interactions":{"entitlement":300,"remaining":225,"overage_permitted":true,"overage_count":3},
         "chat":{"unlimited":true},"completions":{"entitlement":1000,"remaining":500}}}
        """;
    private const string GrokFixture = """
        {"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-10-01T00:00:00Z","end":"2026-10-08T00:00:00Z"},
         "creditUsagePercent":45,"onDemandCap":{"val":"100"}}}
        """;
    private const string OllamaFixture = """
        {"included":{"session":{"remaining_percent":80},"weekly":{"remaining_percent":60},"allowance_usd":20,
         "balance_usd":15,"period":{"until":"2027-01-01T00:00:00Z"}},"purchased":{"balance_usd":12.5}}
        """;
    private const string OpenCodeFixture = """
        {"usage":{"rolling":{"percent":10,"resetsAt":"2027-01-01T00:00:00Z"},"weekly":{"percent":20,"resetsAt":"2027-01-02T00:00:00Z"},
         "monthly":{"percent":30,"resetsAt":"2027-01-03T00:00:00Z"}}}
        """;
    private const string ZaiFixture = """
        {"data":{"limits":[{"type":"CREDIT_LIMIT","unit":6,"number":1,"percentage":30,"nextResetTime":1800000000000},
         {"name":"TOKENS_LIMIT","unit":3,"number":5,"percentage":10},{"type":"TIME_LIMIT","currentValue":5,"usage":100}]}}
        """;
    private static JsonNode J(string text) => JsonNode.Parse(text)!;
    private static Metric Row(UsageSnapshot usage, string label) => usage.Metrics.Single(m => m.Label == label);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("Usage: " + message); }
    private static void Reject(Action action, string message)
    {
        try { action(); } catch (ProviderException) { return; }
        throw new Exception("Usage: Accepted " + message);
    }

    public static void Run()
    {
        var claude = UsageMappers.Claude(J(ClaudeFixture));
        Check(claude.Metrics.Select(m => m.Label).SequenceEqual(new[] { "Session", "Weekly", "Sonnet", "Fable", "Extra Usage" }), "Claude metric declaration order");
        Check(Row(claude, "Extra Usage").Value == 12.34 && Row(claude, "Extra Usage").Limit == 100 && Row(claude, "Extra Usage").Unit == "usd", "Claude cents to dollars");
        var codex = UsageMappers.Codex(J(CodexFixture));
        Check(codex.Plan == "Pro 100" && Row(codex, "Session").Value == 20 && Row(codex, "Weekly").Value == 80, "Codex windows classified by duration");
        Check(Row(codex, "Extra Usage").Value == 99 && Row(codex, "Extra Usage").Unit == "credits", "Codex credits floor");
        Check(codex.Metrics.Last().Label == "Limit Resets", "Codex descriptor order");
        var cursor = UsageMappers.Cursor(J(CursorFixture));
        Check(Row(cursor, "Total Usage").Value == 25 && Row(cursor, "Extra Usage").Value == 10 && Row(cursor, "Extra Usage").Limit == 100, "Cursor percentages and provider reported spend");
        var team = UsageMappers.Cursor(J("""{"enabled":true,"planUsage":{"limit":2000,"totalSpend":500,"autoPercentUsed":10,"apiPercentUsed":20},"spendLimitUsage":{"limitType":"team"}}"""));
        Check(!team.Metrics.Any(m => m.Label == "Total Usage"), "Cursor team model pools cannot synthesize stale dollar total");
        var fallback = UsageMappers.Cursor(J("{}"), summary: J("""{"membershipType":"enterprise","individualUsage":{"onDemand":{"enabled":false}},"teamUsage":{"onDemand":{"limit":200000,"used":12345}}}"""));
        Check(fallback.Plan == "Enterprise" && Row(fallback, "Extra Usage").Value == 123.45 && Row(fallback, "Extra Usage").Limit == 2000, "Cursor enterprise on-demand summary");
        var requests = UsageMappers.Cursor(J("{}"), requests: J("""{"gpt-4":{"maxRequestUsage":500,"numRequests":25}}"""));
        Check(Row(requests, "Requests").Value == 25 && Row(requests, "Requests").Limit == 500 && Row(requests, "Requests").Unit == "requests", "Cursor request-based fallback");
        var personalCap = UsageMappers.Cursor(J("""
            {"enabled":true,"planUsage":{"totalPercentUsed":10},
             "spendLimitUsage":{"individualLimit":10000,"individualUsed":0,"individualRemaining":10000,
              "pooledLimit":50000,"pooledUsed":12000,"pooledRemaining":38000,"totalSpend":12000,"limitType":"user"}}
            """));
        Check(Row(personalCap, "Extra Usage").Value == 0 && Row(personalCap, "Extra Usage").Limit == 100, "Cursor personal cap ignores team pool spend");
        var teamPool = UsageMappers.Cursor(J("""
            {"enabled":true,"planUsage":{"totalPercentUsed":10},
             "spendLimitUsage":{"pooledLimit":50000,"pooledUsed":12000,"pooledRemaining":38000,"individualUsed":3400,"limitType":"team"}}
            """));
        Check(Row(teamPool, "Extra Usage").Value == 120 && Row(teamPool, "Extra Usage").Limit == 500, "Cursor pool cap reads pooled spend");
        var inferredSame = UsageMappers.Cursor(J("""
            {"enabled":true,"planUsage":{"totalPercentUsed":10},
             "spendLimitUsage":{"individualLimit":10000,"individualRemaining":7500,"pooledUsed":12000,"totalSpend":12000}}
            """));
        Check(Row(inferredSame, "Extra Usage").Value == 25 && Row(inferredSame, "Extra Usage").Limit == 100, "Cursor falls back to same-budget limit minus remaining");
        var ownTotal = UsageMappers.Cursor(J("""
            {"enabled":true,"planUsage":{"totalPercentUsed":10},
             "spendLimitUsage":{"individualLimit":5000,"individualUsed":0,"individualRemaining":4500,"totalSpend":1200}}
            """));
        Check(Row(ownTotal, "Extra Usage").Value == 12 && Row(ownTotal, "Extra Usage").Limit == 50, "Cursor personal-only cap keeps totalSpend");
        var missingRemaining = UsageMappers.Cursor(J("""
            {"enabled":true,"planUsage":{"totalPercentUsed":10},
             "spendLimitUsage":{"individualLimit":10000,"pooledUsed":12000}}
            """));
        Check(Row(missingRemaining, "Extra Usage").Value == 0 && Row(missingRemaining, "Extra Usage").Limit == 100, "Cursor missing remaining does not treat whole cap as spent");
        var antigravity = UsageMappers.Antigravity([J(AntigravityFixture)]);
        Check(antigravity.Metrics.Select(m => m.Label).SequenceEqual(new[] { "Gemini 5h", "Gemini", "Argon", "Claude 5h", "Claude Weekly" }), "Antigravity order including Argon");
        Check(Row(antigravity, "Gemini 5h").Value == 20 && Row(antigravity, "Argon").Value == 10 && UsageMappers.CompleteAntigravity(J(AntigravityFixture)), "Antigravity remaining fraction");
        var ambiguous = J(AntigravityFixture);
        ((JsonArray)ambiguous["groups"]![1]!["buckets"]!).Add(J("""{"bucketId":"argon-2","window":"weekly","remainingFraction":0.1}"""));
        Check(!UsageMappers.Antigravity([ambiguous]).Metrics.Any(m => m.Label == "Argon"), "Ambiguous Argon bucket suppressed");
        var antigravityResets = UsageMappers.Antigravity([J("""
            {"groups":[{"displayName":"Gemini","buckets":[
              {"bucketId":"gemini-5h","remainingFraction":0.99965,"resetTime":"2026-12-01T15:00:00Z"},
              {"bucketId":"gemini-weekly","remainingFraction":1.5,"resetTime":"2026-12-08T15:00:00Z"},
              {"bucketId":"3p-5h","remainingFraction":-0.5,"resetTime":"2026-12-01T16:00:00Z"}
            ]}]}
            """)]);
        Check(Row(antigravityResets, "Gemini 5h").Value > 0 && Row(antigravityResets, "Gemini 5h").ResetsAt == DateTimeOffset.Parse("2026-12-01T15:00:00Z"), "Antigravity sub-1% usage preserves fraction and reset time");
        Check(Row(antigravityResets, "Gemini").Value == 0 && Row(antigravityResets, "Claude 5h").Value == 100, "Antigravity clamps out-of-range remaining fractions");
        var copilot = UsageMappers.Copilot(J(CopilotFixture));
        Check(Row(copilot, "Credits").Value == 25 && Row(copilot, "Extra Usage").Value == 3 && !copilot.Metrics.Any(m => m.Label == "Chat"), "Copilot unlimited suppression and overage");
        var personal = UsageMappers.Copilot(J("""{"token_based_billing":true,"quota_snapshots":{"premium_interactions":{"credits_used":12}}}"""));
        Check(Row(personal, "Credits").Value == 12 && Row(personal, "Credits").Unit == "credits", "Copilot personal token billing");
        var grok = UsageMappers.Grok(J(GrokFixture));
        Check(Row(grok, "Weekly").Value == 45 && Row(grok, "Extra Usage").Value == 1 && Row(grok, "Extra Usage").Unit == "usd" && Row(grok, "Extra Usage").Text == "$1.00 Cap", "Grok percent and cap badge in dollars");
        var grokZero = J(GrokFixture); ((JsonObject)grokZero["config"]!).Remove("creditUsagePercent");
        Check(Row(UsageMappers.Grok(grokZero), "Weekly").Value == 0, "Grok proto-JSON omitted zero");
        var grokCapDollars = J(GrokFixture.Replace("\"100\"", "\"2550\""));
        Check(Row(UsageMappers.Grok(grokCapDollars), "Extra Usage").Text == "$25.50 Cap", "Grok pay-as-you-go cap converts cents to dollars");
        var ollama = UsageMappers.Ollama(J(OllamaFixture));
        Check(Row(ollama, "Session").Value == 20 && Row(ollama, "Monthly").Value == 5 && Row(ollama, "Monthly").Limit == 20 && Row(ollama, "Monthly").Unit == "usd", "Ollama balances");
        var ollamaFree = UsageMappers.Ollama(J("""{"included":{},"purchased":{"balance_usd":12.5}}"""), J("""{"plan":"free"}"""));
        Check(ollamaFree.Plan == "Free" && ollamaFree.Metrics.Count == 1 && Row(ollamaFree, "Extra Usage").Value == 12.5 && Row(ollamaFree, "Extra Usage").Unit == "usd", "Ollama free plan accepts purchased balance with no included allowance");
        Reject(() => UsageMappers.Ollama(J("""{"included":{}}""")), "Ollama empty included and no purchased balance must still reject");
        var opencode = UsageMappers.OpenCode(J(OpenCodeFixture));
        Check(Row(opencode, "Monthly").Value == 30 && opencode.Plan == "Go", "OpenCode windows");
        var placeholder = J(OpenCodeFixture); placeholder["usage"]!["rolling"]!["percent"] = 0d; placeholder["usage"]!["rolling"]!["resetsAt"] = "2026-10-29T05:00:00Z";
        Check(Row(UsageMappers.OpenCode(placeholder, DateTimeOffset.Parse("2026-10-29T00:00:00Z")), "Session").ResetsAt is null, "OpenCode unstarted rolling reset");
        var router = UsageMappers.OpenRouter(J("""{"data":{"total_credits":100,"total_usage":25}}"""), J("""{"data":{"usage_daily":2,"usage_weekly":8,"usage_monthly":25}}"""));
        Check(Row(router, "Balance").Value == 75 && Row(router, "Today").Unit == "usd", "OpenRouter provider dollars");
        var zai = UsageMappers.Zai(J(ZaiFixture));
        Check(zai.Metrics.Select(m => m.Label).SequenceEqual(new[] { "Session", "Weekly", "Web Searches" }) && Row(zai, "Web Searches").Value == 5 && Row(zai, "Web Searches").Limit == 100, "Zai order, window units, searches");
        foreach (var map in new Func<JsonNode, UsageSnapshot>[] { n => UsageMappers.Claude(n), n => UsageMappers.Codex(n), n => UsageMappers.Copilot(n), n => UsageMappers.Ollama(n), n => UsageMappers.OpenCode(n), n => UsageMappers.Zai(n), n => UsageMappers.Grok(n), n => UsageMappers.Cursor(n) })
            Reject(() => map(J("[]")), "non-object provider response");
        Reject(() => UsageMappers.Grok(J(GrokFixture.Replace("45", "\"NaN\""))), "Grok nonnumeric percentage");
        Reject(() => UsageMappers.Grok(J(GrokFixture.Replace("45", "null"))), "Grok explicit null is not an omitted proto-JSON zero");
        Reject(() => UsageMappers.Grok(J(GrokFixture.Replace("\"100\"", "null"))), "Grok explicit null cap");
        Reject(() => UsageMappers.OpenCode(J("""{"usage":{"rolling":{"percent":20}}}""")), "OpenCode incomplete windows");
        Reject(() => UsageMappers.Zai(J("""{"limits":[{"type":"TOKENS_LIMIT","unit":3,"number":5}]}""")), "Zai missing percent");
        Reject(() => UsageMappers.Antigravity([J("{}")]), "Antigravity no recognized quotas");
        FetchChecks().GetAwaiter().GetResult();
    }

    private static async Task FetchChecks()
    {
        var fixtures = new Dictionary<string, string>
        {
            ["/api/oauth/usage"] = ClaudeFixture,
            ["/backend-api/wham/usage"] = CodexFixture,
            ["/aiserver.v1.DashboardService/GetCurrentPeriodUsage"] = CursorFixture,
            ["/api/internal"] = """{"result":{"displayText":"Signed in as amp@example.com\nAmp Free: 61% remaining today (resets daily)"}}""",
            ["/v1internal:retrieveUserQuotaSummary"] = AntigravityFixture,
            ["/api/v1/usage/balance"] = """{"organization":{"name":"Acme"},"grantedDollars":100,"remainingDollars":40,"included":[]}""",
            ["/copilot_internal/user"] = CopilotFixture,
            ["/v1/billing"] = GrokFixture,
            ["/api/balance"] = OllamaFixture,
            ["/zen/go/v1/usage"] = OpenCodeFixture,
            ["/api/v1/credits"] = """{"data":{"total_credits":100,"total_usage":25}}""",
            ["/api/v1/key"] = """{"data":{"usage_daily":2}}""",
            ["/api/monitor/usage/quota/limit"] = ZaiFixture
        };
        string? copilotAuth = null, claudeAgent = null, codexAccount = null;
        var counts = new Dictionary<string, int>();
        using var api = new Api(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            counts[path] = counts.GetValueOrDefault(path) + 1;
            if (path == "/copilot_internal/user") copilotAuth = request.Headers.Authorization?.ToString();
            if (path == "/api/oauth/usage") claudeAgent = request.Headers.UserAgent.ToString();
            if (path == "/backend-api/wham/usage") codexAccount = request.Headers.GetValues("ChatGPT-Account-Id").Single();
            return new(HttpStatusCode.OK) { Content = new StringContent(fixtures.GetValueOrDefault(path) ?? "{}") };
        }));
        var service = new UsageService(api);
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var result = await service.FetchAsync(kind, new Credential("test-token", Extras: new() { ["chatgpt_account_id"] = "test-account" }));
            Check(result.Metrics.Count > 0, "Fetch " + kind);
        }
        Check(!counts.ContainsKey("/api/oauth/profile"), "Claude secondary reads must not share the usage burst");
        await service.RefreshSecondaryAsync(ProviderKind.Claude, new Credential("test-token"));
        await service.RefreshSecondaryAsync(ProviderKind.Claude, new Credential("test-token"));
        Check(counts["/api/oauth/profile"] == 1, "Secondary plan/profile reads hourly");
        Check(copilotAuth == "token test-token", "Copilot token scheme");
        Check(claudeAgent == "claude-cli/2.1.294 (external, cli)", "Claude exact user-agent");
        Check(codexAccount == "test-account", "Codex account identity header");
        static string CursorJwt(string payload) => "x." + ProviderLogin.Base64Url(Encoding.UTF8.GetBytes(payload)) + ".x";
        var sessionToken = CursorJwt("""{"sub":"auth0|user-id"}""");
        var plainSubjectToken = CursorJwt("""{"sub":"plain-user"}""");
        Check(UsageService.CursorSession(sessionToken) == ("user-id", "user-id%3A%3A" + sessionToken), "Cursor session belongs only to this account token");
        Check(UsageService.CursorSession(plainSubjectToken) == ("plain-user", "plain-user%3A%3A" + plainSubjectToken), "Cursor session accepts plain subject without pipe");
        Check(UsageService.CursorSession(CursorJwt("""{"sub":""}""")) is null
            && UsageService.CursorSession(CursorJwt("""{"sub":"   "}""")) is null
            && UsageService.CursorSession(CursorJwt("""{"sub":"auth0|"}""")) is null
            && UsageService.CursorSession(CursorJwt("{}")) is null, "Cursor session rejects empty and missing subjects");
        Check(UsageService.CursorSession("invalid") is null
            && UsageService.CursorSession("x." + ProviderLogin.Base64Url(Encoding.UTF8.GetBytes("""{"sub":"auth0|user-id"}"""))) is null
            && UsageService.CursorSession("x.@@@@.x") is null
            && UsageService.CursorSession(CursorJwt("[]")) is null, "Cursor session rejects malformed tokens");
        using var gated = new Api(new Handler(request => request.RequestUri!.AbsolutePath.EndsWith("/credits")
            ? new(HttpStatusCode.Forbidden) : new(HttpStatusCode.OK) { Content = new StringContent("""{"data":{"usage_daily":12}}""") }));
        var partial = await new UsageService(gated).FetchAsync(ProviderKind.OpenRouter, new Credential("test-key"));
        Check(Row(partial, "Today").Value == 12, "One forbidden OpenRouter endpoint keeps other endpoint usable");
        var limitedCalls = 0;
        using var limited = new Api(new Handler(_ => { limitedCalls++; return new(HttpStatusCode.TooManyRequests); }));
        var limitedService = new UsageService(limited);
        DateTimeOffset? until = null;
        for (var i = 0; i < 2; i++)
        {
            try { await limitedService.FetchAsync(ProviderKind.Claude, new Credential("limited-test-token")); throw new Exception("Rate Limit Accepted"); }
            catch (ProviderException error) when (error.StatusCode == 429)
            {
                Check(error.RetryAfter > DateTimeOffset.UtcNow.AddMinutes(59), "Claude rate-limit deadline available for persisted backoff");
                until ??= error.RetryAfter;
                Check(error.RetryAfter == until, "Blocked calls preserve original deadline");
            }
        }
        Check(limitedCalls == 1, "Claude does not send requests inside rate-limit window");
        var agRequests = new List<string>();
        using var agApi = new Api(new Handler(request =>
        {
            agRequests.Add(request.RequestUri!.Host + request.RequestUri.AbsolutePath);
            if (request.RequestUri.AbsolutePath.Contains("loadCodeAssist"))
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"cloudaicompanionProject":"proj-1"}""") };
            if (request.RequestUri.Host == "daily-cloudcode-pa.googleapis.com")
                return new(HttpStatusCode.ServiceUnavailable);
            return new(HttpStatusCode.OK) { Content = new StringContent(AntigravityFixture) };
        }));
        var agSnapshot = await new UsageService(agApi).FetchAsync(ProviderKind.Antigravity, new Credential("ag-token"));
        Check(agSnapshot.Metrics.Count == 5 && agRequests.SequenceEqual([
            "cloudcode-pa.googleapis.com/v1internal:loadCodeAssist",
            "daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary",
            "cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary"
        ]), "Antigravity queries production for plan and daily-first with production fallback for quotas");
        await CursorUnifiedChecks();
        await ClaudeResetGrantsChecks();
        await SecondaryCacheStabilityChecks();
        await SecondaryAndGrants401NoCachePoisoningChecks();
        await ClaudeForgetAccountWithIdentityChecks();
        await ClaudeForgetAccountChecks();
        await AntigravityHedgeChecks();
    }

    private static async Task SecondaryCacheStabilityChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-01T15:00:00Z");
        var planCalls = 0;
        using var api = new Api(new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/me")
            {
                planCalls++;
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"plan":"Pro"}""") };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(OllamaFixture) };
        }));

        var svc = new UsageService(api, () => now);
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();

        await svc.FetchAsync(ProviderKind.Ollama, new Credential("oauth-token-v1"), accountId: accountA);
        Check(planCalls == 1, "Initial secondary fetch populates 1-hour cache");

        // Rotating OAuth access token with the same accountId must hit the 1-hour cache.
        now = now.AddMinutes(10);
        await svc.FetchAsync(ProviderKind.Ollama, new Credential("oauth-token-v2"), accountId: accountA);
        Check(planCalls == 1, "OAuth token rotation with stable accountId must reuse 1-hour secondary cache");

        // Advance past 1 hour and write a different account's entry; expired entry for accountA must be pruned.
        now = now.AddMinutes(55);
        await svc.FetchAsync(ProviderKind.Ollama, new Credential("other-account-token"), accountId: accountB);
        Check(planCalls == 2, "Different account fetches its own secondary entry");

        // Re-fetching accountA after expiry must call /api/me again (proving accountA was expired/evicted).
        await svc.FetchAsync(ProviderKind.Ollama, new Credential("oauth-token-v3"), accountId: accountA);
        Check(planCalls == 3, "Expired secondary cache entry refreshes after 1 hour");

        // Re-signing in (possibly to a different provider account) keeps the account id, so its cache must be dropped.
        svc.ForgetAccount(accountA);
        await svc.FetchAsync(ProviderKind.Ollama, new Credential("re-signed-token"), accountId: accountA);
        Check(planCalls == 4, "ForgetAccount drops the account's secondary cache so a re-sign-in refetches the plan");

        // HTTP 401 must skip caching in Hourly, while HTTP 500 keeps the 1-hour cooldown.
        var errorClock = DateTimeOffset.Parse("2026-12-01T16:00:00Z");
        var unauthCalls = 0;
        var serverErrCalls = 0;
        var raceCalls = 0;
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlow500 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var errorApi = new Api(new AsyncHandler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var bearer = request.Headers.Authorization?.Parameter;
            if (path == "/api/me")
            {
                if (bearer is "unauth-v1" or "unauth-v2")
                {
                    unauthCalls++;
                    return bearer == "unauth-v1"
                        ? new(HttpStatusCode.Unauthorized)
                        : new(HttpStatusCode.OK) { Content = new StringContent("""{"plan":"Pro"}""") };
                }
                if (bearer == "err500-tok")
                {
                    serverErrCalls++;
                    return serverErrCalls == 1
                        ? new(HttpStatusCode.InternalServerError)
                        : new(HttpStatusCode.OK) { Content = new StringContent("""{"plan":"Max"}""") };
                }
                if (bearer == "race-slow")
                {
                    raceCalls++;
                    slowStarted.TrySetResult();
                    await releaseSlow500.Task;
                    return new(HttpStatusCode.InternalServerError);
                }
                if (bearer == "race-fast")
                {
                    raceCalls++;
                    return new(HttpStatusCode.OK) { Content = new StringContent("""{"plan":"Pro"}""") };
                }
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(OllamaFixture) };
        }));

        var errorSvc = new UsageService(errorApi, () => errorClock);
        var accountUnauth = Guid.NewGuid();
        try
        {
            await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("unauth-v1"), accountId: accountUnauth);
            throw new Exception("Initial 401 secondary response unexpectedly succeeded");
        }
        catch (ProviderException ex) when (ex.StatusCode == 401) { }
        Check(unauthCalls == 1, "Initial 401 secondary response propagates without caching");
        var afterRenew = await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("unauth-v2"), accountId: accountUnauth);
        Check(unauthCalls == 2 && afterRenew.Plan == "Pro", "HTTP 401 in Hourly must skip caching so immediate retry succeeds");

        var account500 = Guid.NewGuid();
        var after500 = await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("err500-tok"), accountId: account500);
        Check(serverErrCalls == 1 && after500.Plan is null, "Initial 500 secondary response returns null");
        errorClock = errorClock.AddMinutes(5);
        var duringCooldown = await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("err500-tok"), accountId: account500);
        Check(serverErrCalls == 1 && duringCooldown.Plan is null, "HTTP 500 in Hourly must keep the 1-hour cooldown");
        errorClock = errorClock.AddHours(1);
        var afterCooldown = await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("err500-tok"), accountId: account500);
        Check(serverErrCalls == 2 && afterCooldown.Plan == "Max", "HTTP 500 cooldown expires after 1 hour");

        var accountRace = Guid.NewGuid();
        var slowTask = errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("race-slow"), accountId: accountRace);
        await slowStarted.Task;
        errorClock = errorClock.AddSeconds(1);
        var fastSnap = await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("race-fast"), accountId: accountRace);
        Check(fastSnap.Plan == "Pro", "Newer secondary fetch populates cache");
        releaseSlow500.TrySetResult();
        await slowTask;
        var postRace = await errorSvc.FetchAsync(ProviderKind.Ollama, new Credential("race-fast"), accountId: accountRace);
        Check(raceCalls == 2 && postRace.Plan == "Pro", "Slow non-401 failure must not overwrite a newer secondary cache entry");
    }

    private static async Task ClaudeForgetAccountChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-01T16:00:00Z");
        const string grantsTwo = """{"cedar_ember":{"eligible":true,"grants":[{"id":"w","resets_left":2,"ends_at":"2099-01-01T00:00:00Z"}]}}""";
        const string profileJson = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""";
        var rateLimitUsage = false;
        var usageCalls = 0;
        var grantsCalls = 0;
        var profileCalls = 0;

        using var api = new Api(new Handler(request =>
        {
            var pq = request.RequestUri!.PathAndQuery;
            if (pq.Contains("cedar_ember"))
            {
                grantsCalls++;
                return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
            }
            if (pq == "/api/oauth/profile")
            {
                profileCalls++;
                return new(HttpStatusCode.OK) { Content = new StringContent(profileJson) };
            }
            usageCalls++;
            return rateLimitUsage
                ? new(HttpStatusCode.TooManyRequests)
                : new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
        }));

        var svc = new UsageService(api, () => now);
        var accountId = Guid.NewGuid();
        var cred = new Credential("claude-token-1", Extras: new() { ["account_identity"] = "claude-identity-1" });

        var initial = await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(usageCalls == 1 && grantsCalls == 1 && Row(initial, "Limit Resets").Value == 2, "Initial Claude fetch populates usage and grants caches");

        var beforeForget = await svc.RefreshSecondaryAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(beforeForget is not null && profileCalls == 1, "RefreshSecondaryAsync uses cached Claude usage before ForgetAccount");

        svc.ForgetAccount(accountId);
        var afterForget = await svc.RefreshSecondaryAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(afterForget is null && profileCalls == 1, "ForgetAccount clears claudeUsage so RefreshSecondaryAsync returns null");

        now = now.AddMinutes(5);
        var refetched = await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(usageCalls == 2 && grantsCalls == 2 && Row(refetched, "Limit Resets").Value == 2, "ForgetAccount clears claudeGrants so grants refetch within the hour");

        rateLimitUsage = true;
        for (var i = 0; i < 2; i++)
        {
            try { await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId); throw new Exception("Rate Limit Accepted"); }
            catch (ProviderException error) when (error.StatusCode == 429) { }
        }
        Check(usageCalls == 3, "HTTP 429 activates 1-hour Claude backoff under accountId");

        svc.ForgetAccount(accountId);
        rateLimitUsage = false;
        var recovered = await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(usageCalls == 4 && grantsCalls == 3 && Row(recovered, "Limit Resets").Value == 2, "ForgetAccount clears claudeBackoff so re-sign-in fetches immediately");

        // Empty account_identity with null accountId falls back to CacheKey instead of sharing an empty key.
        var emptyA = new Credential("empty-id-token-a", Extras: new() { ["account_identity"] = "" });
        var emptyB = new Credential("empty-id-token-b", Extras: new() { ["account_identity"] = "" });
        await svc.FetchAsync(ProviderKind.Claude, emptyA);
        await svc.FetchAsync(ProviderKind.Claude, emptyB);
        Check(grantsCalls == 5, "Empty account_identity falls back to token-scoped CacheKey when accountId is null");
    }

    private static async Task CursorUnifiedChecks()
    {
        var sessionToken = "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"auth0|user_fake"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";
        const string weeklyUsage = """
            {"billingCycleEnd":"1795333076119","billingCycleStart":"1794728276119","enabled":true,
             "planUsage":{"autoPercentUsed":0.1083,"totalPercentUsed":0.1083},
             "spendLimitUsage":{"limitType":"user"}}
            """;
        const string mergedPlan = """
            {"isMerged":true,"planInfo":{"billingCycleEnd":"1797320277830","includedUsagePeriod":"INCLUDED_USAGE_PERIOD_WEEKLY","planName":"Ultra"}}
            """;
        const string sand = """{"hasNonZeroIncludedLimit":true,"usagePercent":0.1083}""";
        const string complat = """{"usdRemainingCents":"581149"}""";
        static string UsageStatus(string monthly) => ("""
            {"availability":"available","monthlyUsage":{__MONTHLY__,"periodStart":"2026-11-01T00:00:00.000Z","resetsAt":"2026-12-01T00:00:00.000Z"}}
            """).Replace("__MONTHLY__", monthly);

        async Task<(UsageSnapshot Snapshot, List<string> Paths)> Run(string plan, string status, string complatBody)
        {
            var paths = new List<string>();
            using var api = new Api(new Handler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                paths.Add(path);
                var body = path switch
                {
                    "/aiserver.v1.DashboardService/GetCurrentPeriodUsage" => weeklyUsage,
                    "/aiserver.v1.DashboardService/GetPlanInfo" => plan,
                    "/aiserver.v1.DashboardService/GetCreditGrantsBalance" => "{}",
                    "/api/auth/stripe" => """{"customerBalance":0}""",
                    "/aiserver.v1.DashboardService/GetSandUsageStatus" => sand,
                    "/api/usage-summary" => """{"membershipType":"unified_ultra"}""",
                    "/aiserver.v1.DashboardService/GetComplatCreditBalance" => complatBody,
                    "/api/dashboard/v2/usage-status" => status,
                    _ => "{}"
                };
                return new(HttpStatusCode.OK) { Content = new StringContent(body) };
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Cursor, new Credential(sessionToken));
            return (snapshot, paths);
        }

        var (unified, unifiedPaths) = await Run(mergedPlan, UsageStatus("\"additionalUsageOff\":false,\"limitCents\":null,\"usedCents\":0"), complat);
        Check(unified.Metrics.Select(m => m.Label).SequenceEqual(["Total Usage", "Extra Usage", "Credits"]), "Unified Cursor rows exclude Cursor Models, Other Models and Grok Bot");
        Check(Math.Abs(Row(unified, "Total Usage").Value - 0.1083) < 0.0001 && Row(unified, "Credits").Value == 5811.49 && Row(unified, "Extra Usage").Value == 0 && Row(unified, "Extra Usage").Limit is null, "Unified Cursor credits and uncapped additional usage");
        Check(unifiedPaths.Contains("/aiserver.v1.DashboardService/GetComplatCreditBalance") && unifiedPaths.Contains("/api/dashboard/v2/usage-status"), "Unified Cursor queries complat balance and usage-status");
        Check(!unifiedPaths.Contains("/aiserver.v1.DashboardService/GetCreditGrantsBalance") && !unifiedPaths.Contains("/api/auth/stripe") && !unifiedPaths.Contains("/aiserver.v1.DashboardService/GetSandUsageStatus"), "Unified Cursor skips grants, stripe and grok bot");

        var (capped, _) = await Run(mergedPlan, UsageStatus("\"additionalUsageOff\":false,\"limitCents\":10000,\"usedCents\":2500"), complat);
        Check(Row(capped, "Extra Usage").Value == 25 && Row(capped, "Extra Usage").Limit == 100 && Row(capped, "Extra Usage").ResetsAt == DateTimeOffset.Parse("2026-12-01T00:00:00.000Z"), "Unified Cursor capped additional usage");

        foreach (var hiddenMonthly in new[] { "\"additionalUsageOff\":true,\"limitCents\":null,\"usedCents\":0", "\"limitCents\":0,\"usedCents\":0" })
        {
            var (off, _) = await Run(mergedPlan, UsageStatus(hiddenMonthly), complat);
            Check(!off.Metrics.Any(m => m.Label == "Extra Usage") && off.Metrics.Any(m => m.Label == "Credits"), "Unified Cursor hides disabled or zero-limit additional usage");
        }

        var (zeroComplat, _) = await Run(mergedPlan, UsageStatus("\"additionalUsageOff\":false,\"limitCents\":null,\"usedCents\":0"), "{}");
        Check(Row(zeroComplat, "Credits").Value == 0, "Unified Cursor shows $0 Credits when field is omitted");

        foreach (var regularPlan in new[] { """{"planInfo":{"planName":"Ultra"}}""", """{"isMerged":false,"planInfo":{"planName":"Ultra"}}""" })
        {
            var (regular, regularPaths) = await Run(regularPlan, UsageStatus("\"additionalUsageOff\":false,\"limitCents\":null,\"usedCents\":0"), complat);
            Check(regular.Metrics.Any(m => m.Label == "Cursor Models") && regular.Metrics.Any(m => m.Label == "Grok Bot"), "Non-unified Cursor preserves model and Grok Bot rows");
            Check(!regularPaths.Contains("/aiserver.v1.DashboardService/GetComplatCreditBalance") && !regularPaths.Contains("/api/dashboard/v2/usage-status"), "Non-unified Cursor never calls unified endpoints");
        }
    }

    private static async Task ClaudeResetGrantsChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-01T12:00:00Z");
        const string grantsTwo = """{"cedar_ember":{"eligible":true,"grants":[{"id":"w","resets_left":2,"ends_at":"2099-01-01T00:00:00Z"}]}}""";
        const string grantsOne = """{"cedar_ember":{"eligible":true,"grants":[{"id":"w","resets_left":1,"ends_at":"2099-01-01T00:00:00Z"}]}}""";
        const string profileJson = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""";

        var offline = true;
        var calls = new List<string>();
        using var retryApi = new Api(new Handler(request =>
        {
            var pq = request.RequestUri!.PathAndQuery;
            calls.Add(pq);
            if (pq.Contains("cedar_ember"))
            {
                if (offline) throw new HttpRequestException("offline");
                return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
            }
            if (pq == "/api/oauth/profile") return new(HttpStatusCode.OK) { Content = new StringContent(profileJson) };
            return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
        }));
        var cred = new Credential("claude-grants-token");
        var service = new UsageService(retryApi, () => now);
        var first = await service.FetchAsync(ProviderKind.Claude, cred);
        Check(!first.Metrics.Any(m => m.Label == "Limit Resets") && !calls.Contains("/api/oauth/profile"), "First offline grants read keeps usage usable and profile stays out of FetchAsync");
        offline = false;
        now = now.AddMinutes(5);
        var second = await service.FetchAsync(ProviderKind.Claude, cred);
        Check(Row(second, "Limit Resets").Value == 2, "Connection failure before first grants answer retries on the very next pass");
        now = now.AddMinutes(10);
        var third = await service.FetchAsync(ProviderKind.Claude, cred);
        Check(calls.Count(c => c.Contains("cedar_ember")) == 2 && Row(third, "Limit Resets").Value == 2, "Subsequent FetchAsync within an hour reuses cached grants");
        var secondary = await service.RefreshSecondaryAsync(ProviderKind.Claude, cred);
        Check(secondary is not null && secondary.Plan == "Max 5x" && Row(secondary, "Limit Resets").Value == 2 && calls.Count(c => c.Contains("cedar_ember")) == 2, "RefreshSecondaryAsync reads only profile and preserves Limit Resets");

        now = now.AddMinutes(20); // > 15m forced threshold, < 1h normal
        var forced = await service.FetchAsync(ProviderKind.Claude, cred, force: true);
        Check(calls.Count(c => c.Contains("cedar_ember")) == 3 && Row(forced, "Limit Resets").Value == 2, "Forced refresh rereads grants after 15 minutes");

        // Failure after a good answer preserves Limit Resets and respects the hourly wait.
        var failAfterAnswer = true;
        var postAnswerCalls = new List<string>();
        using var preserveApi = new Api(new Handler(request =>
        {
            var pq = request.RequestUri!.PathAndQuery;
            postAnswerCalls.Add(pq);
            if (pq.Contains("cedar_ember"))
                return failAfterAnswer ? new(HttpStatusCode.InternalServerError) : new(HttpStatusCode.OK) { Content = new StringContent(grantsOne) };
            return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
        }));
        var preserveClock = DateTimeOffset.Parse("2026-12-01T14:00:00Z");
        var preserveSvc = new UsageService(preserveApi, () => preserveClock);
        failAfterAnswer = false;
        var initial = await preserveSvc.FetchAsync(ProviderKind.Claude, new Credential("preserve-token"));
        Check(Row(initial, "Limit Resets").Value == 1, "Initial grants answer recorded");
        failAfterAnswer = true;
        preserveClock = preserveClock.AddHours(1).AddMinutes(1);
        var afterFailure = await preserveSvc.FetchAsync(ProviderKind.Claude, new Credential("preserve-token"));
        Check(Row(afterFailure, "Limit Resets").Value == 1 && postAnswerCalls.Count(c => c.Contains("cedar_ember")) == 2, "Failed grants read after prior answer preserves Limit Resets");
        preserveClock = preserveClock.AddMinutes(5);
        _ = await preserveSvc.FetchAsync(ProviderKind.Claude, new Credential("preserve-token"));
        Check(postAnswerCalls.Count(c => c.Contains("cedar_ember")) == 2, "Failed HTTP grants read waits one hour before retrying");

        // Concurrent callers for the same Claude login share one in-flight grants request.
        var concurrentGrantsCalls = 0;
        var gate = new TaskCompletionSource();
        using var concurrentApi = new Api(new AsyncHandler(async (request, _) =>
        {
            if (request.RequestUri!.PathAndQuery.Contains("cedar_ember"))
            {
                Interlocked.Increment(ref concurrentGrantsCalls);
                await gate.Task;
                return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
        }));
        var concurrentSvc = new UsageService(concurrentApi);
        var sharedCred = new Credential("shared-token", Extras: new() { ["account_identity"] = "shared-claude-id" });
        var t1 = concurrentSvc.FetchAsync(ProviderKind.Claude, sharedCred);
        var t2 = concurrentSvc.FetchAsync(ProviderKind.Claude, sharedCred);
        gate.SetResult();
        var results = await Task.WhenAll(t1, t2);
        Check(concurrentGrantsCalls == 1 && results.All(r => Row(r, "Limit Resets").Value == 2), "Concurrent Claude callers share a single in-flight grants read");

        // HTTP 401 on grants must not stamp AskedAt (both cold and after a prior expired answer).
        var unauthClock = DateTimeOffset.Parse("2026-12-01T18:00:00Z");
        var unauthGrantsCalls = 0;
        var unauthAccountId = Guid.NewGuid();
        using var unauthGrantsApi = new Api(new Handler(request =>
        {
            var pq = request.RequestUri!.PathAndQuery;
            var bearer = request.Headers.Authorization?.Parameter;
            if (pq.Contains("cedar_ember"))
            {
                unauthGrantsCalls++;
                return bearer switch
                {
                    "tok-expired-1" or "tok-expired-2" => new(HttpStatusCode.Unauthorized),
                    "tok-fresh-1" => new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) },
                    _ => new(HttpStatusCode.OK) { Content = new StringContent(grantsOne) }
                };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
        }));
        var unauthGrantsSvc = new UsageService(unauthGrantsApi, () => unauthClock);
        try
        {
            await unauthGrantsSvc.FetchAsync(ProviderKind.Claude, new Credential("tok-expired-1"), accountId: unauthAccountId);
            throw new Exception("Cold 401 grants read unexpectedly succeeded");
        }
        catch (ProviderException ex) when (ex.StatusCode == 401) { }
        Check(unauthGrantsCalls == 1, "Cold 401 grants read propagates 401 without stamping AskedAt");
        var afterCold401 = await unauthGrantsSvc.FetchAsync(ProviderKind.Claude, new Credential("tok-fresh-1"), accountId: unauthAccountId);
        Check(unauthGrantsCalls == 2 && Row(afterCold401, "Limit Resets").Value == 2, "HTTP 401 grants read must not stamp AskedAt so immediate retry succeeds");
        unauthClock = unauthClock.AddHours(1).AddMinutes(1);
        try
        {
            await unauthGrantsSvc.FetchAsync(ProviderKind.Claude, new Credential("tok-expired-2"), accountId: unauthAccountId);
            throw new Exception("Expired-cache 401 grants read unexpectedly succeeded");
        }
        catch (ProviderException ex) when (ex.StatusCode == 401) { }
        Check(unauthGrantsCalls == 3, "Expired-cache 401 grants read propagates 401 without stamping AskedAt");
        var afterStale401 = await unauthGrantsSvc.FetchAsync(ProviderKind.Claude, new Credential("tok-fresh-2"), accountId: unauthAccountId);
        Check(unauthGrantsCalls == 4 && Row(afterStale401, "Limit Resets").Value == 1, "Immediate retry after expired-cache 401 fetches updated grants");
    }

    private static async Task SecondaryAndGrants401NoCachePoisoningChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-01T16:00:00Z");
        const string grantsTwo = """{"cedar_ember":{"eligible":true,"grants":[{"id":"w","resets_left":2,"ends_at":"2099-01-01T00:00:00Z"}]}}""";
        const string profileJson = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""";

        // 1. RefreshSecondaryAsync (Claude profile) 401 must propagate and must not poison secondary cache.
        {
            var profileCalls = 0;
            using var api = new Api(new Handler(request =>
            {
                var pq = request.RequestUri!.PathAndQuery;
                var tok = request.Headers.Authorization?.Parameter;
                if (pq == "/api/oauth/profile")
                {
                    profileCalls++;
                    return tok == "expired-profile-tok"
                        ? new(HttpStatusCode.Unauthorized)
                        : new(HttpStatusCode.OK) { Content = new StringContent(profileJson) };
                }
                if (pq.Contains("cedar_ember"))
                    return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
                return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
            }));
            var svc = new UsageService(api, () => now);
            var accountId = Guid.NewGuid();
            var expiredCred = new Credential("expired-profile-tok", Extras: new() { ["account_identity"] = "claude-prof-401/org" });
            await svc.FetchAsync(ProviderKind.Claude, expiredCred, accountId: accountId);
            try
            {
                await svc.RefreshSecondaryAsync(ProviderKind.Claude, expiredCred, accountId: accountId);
                throw new Exception("RefreshSecondaryAsync 401 unexpectedly succeeded");
            }
            catch (ProviderException ex) when (ex.StatusCode == 401) { }
            Check(svc.SecondaryCacheCount == 0, "RefreshSecondaryAsync 401 must not poison secondary cache");
            var renewed = await svc.RefreshSecondaryAsync(ProviderKind.Claude, expiredCred with { AccessToken = "fresh-profile-tok" }, accountId: accountId);
            Check(profileCalls == 2 && renewed?.Plan == "Max 5x", "RefreshSecondaryAsync retry with renewed token must populate Claude profile plan");
        }

        // 2. Claude grants 401 must not set AskedAt and slow expired grants must be detached/canceled on 401 or token change.
        {
            var expiredGrantsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var expiredGrantsCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var grantsCalls = 0;
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                var pq = request.RequestUri!.PathAndQuery;
                var tok = request.Headers.Authorization?.Parameter;
                if (pq.Contains("cedar_ember"))
                {
                    Interlocked.Increment(ref grantsCalls);
                    if (tok == "old-claude-tok")
                    {
                        expiredGrantsStarted.TrySetResult();
                        try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                        catch (OperationCanceledException)
                        {
                            expiredGrantsCanceled.TrySetResult();
                            throw;
                        }
                        return new(HttpStatusCode.Unauthorized);
                    }
                    return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
                }
                if (tok == "old-claude-tok")
                {
                    await expiredGrantsStarted.Task.WaitAsync(ct);
                    return new(HttpStatusCode.Unauthorized);
                }
                return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
            }));
            var svc = new UsageService(api, () => now);
            var accountId = Guid.NewGuid();
            var oldCred = new Credential("old-claude-tok", Extras: new() { ["account_identity"] = "claude-grants-401/org" });
            try
            {
                await svc.FetchAsync(ProviderKind.Claude, oldCred, accountId: accountId);
                throw new Exception("Claude expired token unexpectedly succeeded");
            }
            catch (ProviderException ex) when (ex.StatusCode == 401) { }

            var retried = await svc.FetchAsync(ProviderKind.Claude, oldCred with { AccessToken = "new-claude-tok" }, accountId: accountId);
            await expiredGrantsCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(grantsCalls == 2 && Row(retried, "Limit Resets").Value == 2,
                "Slow expired Claude grants must be detached/canceled and retry must populate Limit Resets immediately");
        }

        // 2b. A retry passing a different access token while an older grants request is still in flight must detach/cancel the stale flight.
        {
            var oldGrantsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldGrantsCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var grantsCalls = 0;
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                var pq = request.RequestUri!.PathAndQuery;
                var tok = request.Headers.Authorization?.Parameter;
                if (pq.Contains("cedar_ember"))
                {
                    Interlocked.Increment(ref grantsCalls);
                    if (tok == "stale-grants-tok")
                    {
                        oldGrantsStarted.TrySetResult();
                        try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                        catch (OperationCanceledException)
                        {
                            oldGrantsCanceled.TrySetResult();
                            throw;
                        }
                    }
                    return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
                }
                return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
            }));
            var svc = new UsageService(api, () => now);
            var accountId = Guid.NewGuid();
            var staleCred = new Credential("stale-grants-tok", Extras: new() { ["account_identity"] = "claude-token-swap/org" });
            var staleTask = svc.FetchAsync(ProviderKind.Claude, staleCred, accountId: accountId);
            await oldGrantsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var fresh = await svc.FetchAsync(ProviderKind.Claude, staleCred with { AccessToken = "fresh-grants-tok" }, accountId: accountId);
            await oldGrantsCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try { await staleTask; }
            catch (OperationCanceledException) { }
            Check(grantsCalls == 2 && Row(fresh, "Limit Resets").Value == 2,
                "Retry with a different access token must detach/cancel stale in-flight grants instead of joining it");
        }

        // 3. Isolated 401 on Claude grants (when usage returns 200) must propagate 401 and not set AskedAt.
        {
            var grantsCalls = 0;
            using var api = new Api(new Handler(request =>
            {
                var pq = request.RequestUri!.PathAndQuery;
                var tok = request.Headers.Authorization?.Parameter;
                if (pq.Contains("cedar_ember"))
                {
                    grantsCalls++;
                    return tok == "grants-only-401-old"
                        ? new(HttpStatusCode.Unauthorized)
                        : new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
                }
                return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
            }));
            var svc = new UsageService(api, () => now);
            var accountId = Guid.NewGuid();
            try
            {
                await svc.FetchAsync(ProviderKind.Claude, new Credential("grants-only-401-old"), accountId: accountId);
                throw new Exception("Claude grants-only 401 unexpectedly succeeded");
            }
            catch (ProviderException ex) when (ex.StatusCode == 401) { }

            var retried = await svc.FetchAsync(ProviderKind.Claude, new Credential("grants-only-401-new"), accountId: accountId);
            Check(grantsCalls == 2 && Row(retried, "Limit Resets").Value == 2,
                "Isolated Claude grants 401 must not set AskedAt and retry must fetch fresh grants");
        }

        // 4. Non-401 secondary failure (HTTP 500) must still keep last known cached body and not fail primary card.
        {
            var planFail = false;
            var clockTime = now;
            using var api = new Api(new Handler(request =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/me")
                    return planFail
                        ? new(HttpStatusCode.InternalServerError)
                        : new(HttpStatusCode.OK) { Content = new StringContent("""{"plan":"Pro"}""") };
                return new(HttpStatusCode.OK) { Content = new StringContent(OllamaFixture) };
            }));
            var svc = new UsageService(api, () => clockTime);
            var accountId = Guid.NewGuid();
            var initial = await svc.FetchAsync(ProviderKind.Ollama, new Credential("ollama-500-tok"), accountId: accountId);
            Check(initial.Plan == "Pro", "Initial Ollama plan populated");
            planFail = true;
            clockTime = clockTime.AddHours(1).AddMinutes(1);
            var after500 = await svc.FetchAsync(ProviderKind.Ollama, new Credential("ollama-500-tok"), accountId: accountId);
            Check(after500.Plan == "Pro" && Row(after500, "Session").Value == 20,
                "Non-401 secondary failure must keep last known cached plan and not fail primary usage");
        }
    }

    private static async Task ClaudeForgetAccountWithIdentityChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-01T18:00:00Z");
        const string grantsTwo = """{"cedar_ember":{"eligible":true,"grants":[{"id":"w","resets_left":2,"ends_at":"2099-01-01T00:00:00Z"}]}}""";
        const string profileJson = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""";

        var usageCalls = 0;
        var grantsCalls = 0;
        var return429 = false;
        var holdGrants = false;
        var inFlightGrantsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightGrantsCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var api = new Api(new AsyncHandler(async (request, ct) =>
        {
            var pq = request.RequestUri!.PathAndQuery;
            if (pq == "/api/oauth/profile")
                return new(HttpStatusCode.OK) { Content = new StringContent(profileJson) };
            if (pq.Contains("cedar_ember"))
            {
                Interlocked.Increment(ref grantsCalls);
                if (holdGrants)
                {
                    inFlightGrantsStarted.TrySetResult();
                    try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                    catch (OperationCanceledException)
                    {
                        inFlightGrantsCanceled.TrySetResult();
                        throw;
                    }
                }
                return new(HttpStatusCode.OK) { Content = new StringContent(grantsTwo) };
            }
            Interlocked.Increment(ref usageCalls);
            if (return429) return new(HttpStatusCode.TooManyRequests);
            return new(HttpStatusCode.OK) { Content = new StringContent(ClaudeFixture) };
        }));

        var svc = new UsageService(api, () => now);
        var accountId = Guid.NewGuid();
        var cred = new Credential("claude-id-tok", Extras: new() { ["account_identity"] = "user-uuid/org-uuid" });

        // Populate claudeUsage and claudeGrants under account_identity key.
        var first = await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(Row(first, "Limit Resets").Value == 2 && grantsCalls == 1, "Initial identified Claude fetch populates usage and grants");
        var secondaryBefore = await svc.RefreshSecondaryAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(secondaryBefore?.Plan == "Max 5x", "RefreshSecondaryAsync sees cached claudeUsage before ForgetAccount");

        // Evict via ForgetAccount(accountId): must clear claudeUsage and claudeGrants keyed by account_identity.
        svc.ForgetAccount(accountId);
        var secondaryAfter = await svc.RefreshSecondaryAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(secondaryAfter is null, "ForgetAccount must evict claudeUsage for Claude account with account_identity");

        var afterForget = await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(grantsCalls == 2 && Row(afterForget, "Limit Resets").Value == 2,
            "ForgetAccount must evict claudeGrants for Claude account with account_identity");

        // Trigger 429 backoff under account_identity key, then evict via ForgetAccount(accountId).
        return429 = true;
        var callsBefore429 = usageCalls;
        try { await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId); throw new Exception("429 unexpectedly succeeded"); }
        catch (ProviderException ex) when (ex.StatusCode == 429) { }
        try { await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId); throw new Exception("Cached 429 unexpectedly succeeded"); }
        catch (ProviderException ex) when (ex.StatusCode == 429) { }
        Check(usageCalls == callsBefore429 + 1, "429 backoff blocks immediate retry before ForgetAccount");

        return429 = false;
        svc.ForgetAccount(accountId);
        var afterBackoffForget = await svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        Check(usageCalls == callsBefore429 + 2 && Row(afterBackoffForget, "Session").Value == 15,
            "ForgetAccount must evict claudeBackoff for Claude account with account_identity");

        // ForgetAccount must also cancel an in-flight grants task for evicted keys.
        svc.ForgetAccount(accountId);
        holdGrants = true;
        var inFlightFetch = svc.FetchAsync(ProviderKind.Claude, cred, accountId: accountId);
        await inFlightGrantsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        svc.ForgetAccount(accountId);
        await inFlightGrantsCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { await inFlightFetch; }
        catch (OperationCanceledException) { }
    }

    private static async Task AntigravityHedgeChecks()
    {
        const string assistJson = """{"cloudaicompanionProject":"proj-1","currentTier":{"name":"Pro"}}""";
        const string geminiOnly = """{"groups":[{"displayName":"Gemini","buckets":[{"bucketId":"gemini-5h","remainingFraction":0.8},{"bucketId":"gemini-weekly","remainingFraction":0.6}]}]}""";
        const string thirdPartyOnly = """{"groups":[{"displayName":"Claude","buckets":[{"bucketId":"3p-5h","remainingFraction":0.7},{"bucketId":"3p-weekly","remainingFraction":0.4}]}]}""";

        // 1. Slow daily quota triggers hedged cloud request and cancels slow daily once cloud returns complete summary.
        {
            var dailyCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cloudCalled = 0;
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!.AbsoluteUri;
                if (uri.EndsWith(":loadCodeAssist", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent(assistJson) };
                if (uri.Contains("daily-cloudcode-pa", StringComparison.Ordinal))
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                    catch (OperationCanceledException)
                    {
                        dailyCanceled.TrySetResult();
                        throw;
                    }
                    return new(HttpStatusCode.OK) { Content = new StringContent(AntigravityFixture) };
                }
                Interlocked.Increment(ref cloudCalled);
                return new(HttpStatusCode.OK) { Content = new StringContent(AntigravityFixture) };
            }));
            var svc = new UsageService(api, hedgeDelay: TimeSpan.FromMilliseconds(30));
            var snap = await svc.FetchAsync(ProviderKind.Antigravity, new Credential("ag-hedge-1"));
            await dailyCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(cloudCalled == 1 && Row(snap, "Gemini 5h").Value == 20 && Row(snap, "Claude 5h").Value == 30,
                "Hedged cloud winner must complete promptly and cancel slow daily sibling");
        }

        // 2. Fast complete daily response must never call cloud backup.
        {
            var cloudCalled = 0;
            using var api = new Api(new Handler(request =>
            {
                var uri = request.RequestUri!.AbsoluteUri;
                if (uri.EndsWith(":loadCodeAssist", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent(assistJson) };
                if (uri.Contains("cloudcode-pa", StringComparison.Ordinal) && !uri.Contains("daily-", StringComparison.Ordinal))
                    Interlocked.Increment(ref cloudCalled);
                return new(HttpStatusCode.OK) { Content = new StringContent(AntigravityFixture) };
            }));
            var svc = new UsageService(api, hedgeDelay: TimeSpan.FromMilliseconds(200));
            var snap = await svc.FetchAsync(ProviderKind.Antigravity, new Credential("ag-fast-1"));
            Check(cloudCalled == 0 && Row(snap, "Gemini 5h").Value == 20,
                "Fast complete daily response must skip cloud backup");
        }

        // 3. Hedged partial responses merge in deterministic [daily, cloud] order even when cloud answers first.
        {
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!.AbsoluteUri;
                if (uri.EndsWith(":loadCodeAssist", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent(assistJson) };
                if (uri.Contains("daily-cloudcode-pa", StringComparison.Ordinal))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(80), ct);
                    return new(HttpStatusCode.OK) { Content = new StringContent(geminiOnly) };
                }
                return new(HttpStatusCode.OK) { Content = new StringContent(thirdPartyOnly) };
            }));
            var svc = new UsageService(api, hedgeDelay: TimeSpan.FromMilliseconds(20));
            var snap = await svc.FetchAsync(ProviderKind.Antigravity, new Credential("ag-merge-1"));
            Check(Row(snap, "Gemini 5h").Value == 20 && Row(snap, "Claude 5h").Value == 30,
                "Hedged partial daily + cloud responses must merge deterministically");
        }

        // 4. 401 on quota propagates immediately without waiting for slow sibling.
        {
            var slowCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                var uri = request.RequestUri!.AbsoluteUri;
                if (uri.EndsWith(":loadCodeAssist", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent(assistJson) };
                if (uri.Contains("daily-cloudcode-pa", StringComparison.Ordinal))
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                    catch (OperationCanceledException)
                    {
                        slowCanceled.TrySetResult();
                        throw;
                    }
                    return new(HttpStatusCode.OK) { Content = new StringContent(AntigravityFixture) };
                }
                return new(HttpStatusCode.Unauthorized);
            }));
            var svc = new UsageService(api, hedgeDelay: TimeSpan.FromMilliseconds(20));
            ProviderException? authErr = null;
            try { await svc.FetchAsync(ProviderKind.Antigravity, new Credential("ag-401-1")); }
            catch (ProviderException ex) { authErr = ex; }
            await slowCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(authErr is { StatusCode: 401 }, "401 on hedged sibling must propagate immediately and cancel in-flight peer");
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request, cancellationToken);
    }
}
