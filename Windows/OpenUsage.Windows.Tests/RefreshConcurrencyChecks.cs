using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;

namespace OpenUsage.Windows;

public static class RefreshConcurrencyChecks
{
    private const string ClaudeFixture = """
        {"five_hour":{"utilization":15,"resets_at":1800000000},"seven_day":{"utilization":35}}
        """;
    private const string ClaudeGrantsFixture = """
        {"cedar_ember":{"eligible":true,"grants":[{"id":"w","resets_left":2,"ends_at":"2099-01-01T00:00:00Z"}]}}
        """;
    private const string ClaudeProfileFixture = """
        {"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}
        """;
    private const string CodexFixture = """
        {"plan_type":"prolite","rate_limit":{"primary_window":{"used_percent":80,"limit_window_seconds":604800},
         "secondary_window":{"used_percent":20,"limit_window_seconds":18000}}}
        """;
    private const string CopilotFixture = """
        {"copilot_plan":"individual_pro","quota_reset_date":"2027-01-01","quota_snapshots":{
         "premium_interactions":{"entitlement":300,"remaining":225}}}
        """;
    private const string OpenCodeFixture = """
        {"usage":{"rolling":{"percent":10,"resetsAt":"2027-01-01T00:00:00Z"},"weekly":{"percent":20,"resetsAt":"2027-01-02T00:00:00Z"},
         "monthly":{"percent":30,"resetsAt":"2027-01-03T00:00:00Z"}}}
        """;
    private const string GrokFixture = """
        {"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-10-01T00:00:00Z","end":"2026-10-08T00:00:00Z"},
         "creditUsagePercent":45}}
        """;
    private const string OllamaFixture = """
        {"included":{"session":{"remaining_percent":80},"weekly":{"remaining_percent":60},"allowance_usd":20,
         "balance_usd":15,"period":{"until":"2027-01-01T00:00:00Z"}}}
        """;
    private const string ZaiFixture = """
        {"data":{"limits":[{"type":"CREDIT_LIMIT","unit":6,"number":1,"percentage":30,"nextResetTime":1800000000000},
         {"name":"TOKENS_LIMIT","unit":3,"number":5,"percentage":10}]}}
        """;
    private const string CursorRequestModeUsage = """
        {"enabled":true,"billingCycleEnd":1800000000000,"planUsage":{},"spendLimitUsage":{"limitType":"user"}}
        """;
    private const string CursorRegularPlan = """
        {"isMerged":false,"planInfo":{"planName":"Pro"}}
        """;
    private const string CursorMergedPlan = """
        {"isMerged":true,"planInfo":{"planName":"Ultra"}}
        """;
    private const string CursorMergedUsage = """
        {"enabled":true,"billingCycleEnd":"1795333076119","planUsage":{"autoPercentUsed":10,"totalPercentUsed":10},
         "spendLimitUsage":{"limitType":"user"}}
        """;

    private const string AntigravityFixture = """
        {"groups":[{"displayName":"Gemini","buckets":[{"bucketId":"gemini-5h","remainingFraction":0.8},
         {"bucketId":"gemini-weekly","remainingFraction":0.6},{"bucketId":"3p-5h","remainingFraction":0.7},
         {"bucketId":"3p-weekly","remainingFraction":0.4}]},{"displayName":"Gemini 4 Argon",
         "buckets":[{"bucketId":"argon-weekly","window":"weekly","remainingFraction":0.9}]}]}
        """;

    private static readonly string CursorSessionToken =
        "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"auth0|user_parallel"}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";
    private static readonly string CursorRenewedSessionToken =
        "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"auth0|user_parallel","exp":4102444800}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig2";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Concurrency: " + message);
    }

    public static void Run(string directory)
    {
        RunAsync(directory).GetAwaiter().GetResult();
    }

    private static async Task RunAsync(string directory)
    {
        await ProviderEndpointBarrierChecks();
        await OpenRouterErrorPrecedenceCheck();
        await PrimaryFailureWithOptionalFaultChecks();
        await MultiAccountBarrierAndAffinityChecks(Path.Combine(directory, "multi-barrier"));
        await SecondaryRefreshBarrierCheck(Path.Combine(directory, "secondary-barrier"));
        await SecondaryRefreshTokenRenewalChecks(Path.Combine(directory, "secondary-token-renewal"));
        await ConcurrentRenewalSingleFlightCheck(Path.Combine(directory, "concurrent-renewal"));
        await TimeoutIsolationCheck(Path.Combine(directory, "timeout-isolation"));
        await SingleAccount401RenewalRetryCheck(Path.Combine(directory, "retry-401"));
        await SecondaryCached401RenewalRetryChecks(Path.Combine(directory, "retry-401-secondary"));
        await MultiEndpoint401RenewalRetryChecks(Path.Combine(directory, "retry-401-multi"));
        await RateLimit429BackoffPersistenceCheck(Path.Combine(directory, "backoff-429"));
        await RefreshIntervalStalenessChecks(Path.Combine(directory, "refresh-interval-staleness"));
        await MainFormTimerLifecycleChecks(Path.Combine(directory, "mainform-timers"));
        await AccountRemovalCancellationCheck(Path.Combine(directory, "remove-cancel"));
        await WeeklyBatchOffUiThreadAndSingleWriteCheck(Path.Combine(directory, "weekly-batch"));
        await SecondaryRefreshCacheGuardAndOffloadCheck(Path.Combine(directory, "secondary-cache-guard"));
        await RenderCoalescingCheck(Path.Combine(directory, "render-coalesce"));
        await CredentialExpiryCallbackChecks(Path.Combine(directory, "credential-expiry-callback"));
        await BenchmarkChecks(Path.Combine(directory, "benchmark"));
        await ConcurrentAppLogChecks(Path.Combine(directory, "applog"));
    }

    private static async Task ProviderEndpointBarrierChecks()
    {
        // Cursor non-merged: Wave 1 (2 endpoints) + Wave 2 (5 endpoints)
        {
            var wave1 = new AsyncBarrier(2);
            var wave2 = new AsyncBarrier(5);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path is "/aiserver.v1.DashboardService/GetCurrentPeriodUsage" or "/aiserver.v1.DashboardService/GetPlanInfo")
                    await wave1.SignalAndWaitAsync(ct);
                else
                    await wave2.SignalAndWaitAsync(ct);

                var body = path switch
                {
                    "/aiserver.v1.DashboardService/GetCurrentPeriodUsage" => CursorRequestModeUsage,
                    "/aiserver.v1.DashboardService/GetPlanInfo" => CursorRegularPlan,
                    "/api/usage-summary" => """{"membershipType":"pro"}""",
                    "/api/usage" => """{"gpt-4":{"maxRequestUsage":500,"numRequests":25}}""",
                    "/aiserver.v1.DashboardService/GetCreditGrantsBalance" => "{}",
                    "/api/auth/stripe" => """{"customerBalance":0}""",
                    "/aiserver.v1.DashboardService/GetSandUsageStatus" => """{"hasNonZeroIncludedLimit":true,"usagePercent":12}""",
                    _ => "{}"
                };
                return Ok(body);
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Cursor, new Credential(CursorSessionToken));
            Check(snapshot.Metrics.Any(m => m.Label == "Requests"), "Cursor non-merged parallel waves must return mapped metrics");
            Check(wave1.Arrivals == 2 && wave2.Arrivals == 5, "Cursor non-merged must run 2 Wave-1 and 5 Wave-2 endpoints concurrently");
        }

        // Cursor merged: Wave 1 (2 endpoints) + Wave 2 (3 endpoints)
        {
            var wave1 = new AsyncBarrier(2);
            var wave2 = new AsyncBarrier(3);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path is "/aiserver.v1.DashboardService/GetCurrentPeriodUsage" or "/aiserver.v1.DashboardService/GetPlanInfo")
                    await wave1.SignalAndWaitAsync(ct);
                else
                    await wave2.SignalAndWaitAsync(ct);

                var body = path switch
                {
                    "/aiserver.v1.DashboardService/GetCurrentPeriodUsage" => CursorMergedUsage,
                    "/aiserver.v1.DashboardService/GetPlanInfo" => CursorMergedPlan,
                    "/api/usage-summary" => """{"membershipType":"unified_ultra"}""",
                    "/aiserver.v1.DashboardService/GetComplatCreditBalance" => """{"usdRemainingCents":"5000"}""",
                    "/api/dashboard/v2/usage-status" => """{"availability":"available","monthlyUsage":{"additionalUsageOff":false,"limitCents":10000,"usedCents":1000}}""",
                    _ => "{}"
                };
                return Ok(body);
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Cursor, new Credential(CursorSessionToken));
            Check(snapshot.Metrics.Any(m => m.Label == "Credits"), "Cursor merged parallel waves must return mapped metrics");
            Check(wave1.Arrivals == 2 && wave2.Arrivals == 3, "Cursor merged must run 2 Wave-1 and 3 Wave-2 endpoints concurrently");
        }

        // OpenRouter: /v1/credits + /v1/key
        {
            var barrier = new AsyncBarrier(2);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return req.RequestUri!.AbsolutePath.EndsWith("/credits")
                    ? Ok("""{"data":{"total_credits":100,"total_usage":25}}""")
                    : Ok("""{"data":{"usage_daily":5}}""");
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.OpenRouter, new Credential("or-key"));
            Check(barrier.Arrivals == 2 && snapshot.Metrics.Any(m => m.Label == "Balance") && snapshot.Metrics.Any(m => m.Label == "Today"),
                "OpenRouter must fetch credits and key concurrently");
        }

        // Claude: /api/oauth/usage + cedar_ember grants
        {
            var barrier = new AsyncBarrier(2);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return req.RequestUri!.PathAndQuery.Contains("cedar_ember")
                    ? Ok(ClaudeGrantsFixture)
                    : Ok(ClaudeFixture);
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Claude, new Credential("claude-tok"));
            Check(barrier.Arrivals == 2 && snapshot.Metrics.Any(m => m.Label == "Limit Resets"),
                "Claude must fetch primary usage and grants concurrently");
        }

        // Grok: /v1/billing + /v1/settings
        {
            var barrier = new AsyncBarrier(2);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return req.RequestUri!.AbsolutePath.EndsWith("/billing")
                    ? Ok(GrokFixture)
                    : Ok("""{"plan":"SuperGrok"}""");
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Grok, new Credential("grok-tok"));
            Check(barrier.Arrivals == 2 && snapshot.Metrics.Any(m => m.Label == "Weekly"),
                "Grok must fetch billing and settings concurrently");
        }

        // Ollama: /api/balance + /api/me
        {
            var barrier = new AsyncBarrier(2);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return req.RequestUri!.AbsolutePath == "/api/balance"
                    ? Ok(OllamaFixture)
                    : Ok("""{"plan":"Pro"}""");
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Ollama, new Credential("ollama-tok"));
            Check(barrier.Arrivals == 2 && snapshot.Metrics.Any(m => m.Label == "Session"),
                "Ollama must fetch balance and plan concurrently");
        }

        // Zai: /api/monitor/usage/quota/limit + /api/biz/subscription/list
        {
            var barrier = new AsyncBarrier(2);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return req.RequestUri!.AbsolutePath.EndsWith("/limit")
                    ? Ok(ZaiFixture)
                    : Ok("""{"data":[]}""");
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.Zai, new Credential("zai-tok"));
            Check(barrier.Arrivals == 2 && snapshot.Metrics.Any(m => m.Label == "Session"),
                "Zai must fetch quota and subscription concurrently");
        }
    }

    private static async Task OpenRouterErrorPrecedenceCheck()
    {
        // /v1/key fails immediately with 403; /v1/credits fails 50ms later with 401.
        // /v1/credits error (401) must still take precedence.
        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/key"))
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            await Task.Delay(50, ct);
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }));
        try
        {
            await new UsageService(api).FetchAsync(ProviderKind.OpenRouter, new Credential("or-key"));
            throw new Exception("OpenRouter dual failure unexpectedly succeeded");
        }
        catch (ProviderException ex)
        {
            Check(ex.StatusCode == 401, $"OpenRouter must preserve /v1/credits error precedence (expected 401, got {ex.StatusCode})");
        }
    }

    private static async Task PrimaryFailureWithOptionalFaultChecks()
    {
        var unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> onUnobserved = (_, e) =>
        {
            Interlocked.Increment(ref unobserved);
            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += onUnobserved;
        try
        {
            foreach (var (kind, cred) in new (ProviderKind, Credential)[]
            {
                (ProviderKind.Cursor, new Credential(CursorSessionToken)),
                (ProviderKind.Claude, new Credential("claude-fail-tok")),
                (ProviderKind.Grok, new Credential("grok-fail-tok")),
                (ProviderKind.Ollama, new Credential("ollama-fail-tok")),
                (ProviderKind.Zai, new Credential("zai-fail-tok"))
            })
            {
                using var api = new Api(new AsyncHandler(async (req, ct) =>
                {
                    var pq = req.RequestUri!.PathAndQuery;
                    var isPrimary = pq.Contains("GetCurrentPeriodUsage")
                        || pq == "/api/oauth/usage"
                        || pq.Contains("/v1/billing")
                        || pq == "/api/balance"
                        || pq.Contains("/quota/limit");
                    if (isPrimary)
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    await Task.Delay(30, ct);
                    throw new HttpRequestException("secondary failed");
                }));
                try
                {
                    await new UsageService(api).FetchAsync(kind, cred);
                    throw new Exception($"{kind} primary 401 unexpectedly succeeded");
                }
                catch (ProviderException ex) when (ex.StatusCode == 401) { }
            }
            await Task.Delay(80);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(unobserved == 0, $"Expected 0 unobserved task exceptions, saw {unobserved}");
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= onUnobserved;
        }
    }

    private static async Task MultiAccountBarrierAndAffinityChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var a1 = new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex 1", new Credential("tok-codex"));
        var a2 = new Account(Guid.NewGuid(), ProviderKind.Copilot, "Copilot 1", new Credential("tok-copilot"));
        var a3 = new Account(Guid.NewGuid(), ProviderKind.OpenCode, "OpenCode 1", new Credential("tok-opencode"));
        var a4 = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "OpenRouter 1", new Credential("tok-openrouter"));
        store.Add(a1); store.Add(a2); store.Add(a3); store.Add(a4);

        var allFourInFlight = new AsyncBarrier(4);
        var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/key") return Ok("""{"data":{"usage_daily":3}}""");
            await allFourInFlight.SignalAndWaitAsync(ct);
            if (path == "/zen/go/v1/usage")
                await releaseSlow.Task.WaitAsync(ct);
            return path switch
            {
                "/backend-api/wham/usage" => Ok(CodexFixture),
                "/copilot_internal/user" => Ok(CopilotFixture),
                "/zen/go/v1/usage" => Ok(OpenCodeFixture),
                "/api/v1/credits" => Ok("""{"data":{"total_credits":50,"total_usage":10}}"""),
                _ => Ok("{}")
            };
        }));

        await SingleThreadedContext.RunAsync(async uiThreadId =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var renderThreads = new List<int>();
            var notifyThreads = new List<int>();
            var progressiveSeenBeforeSlowFinished = false;
            var coordinator = new AccountRefreshCoordinator(
                store,
                new UsageService(api),
                new ProviderLogin(api),
                statuses,
                CancellationToken.None,
                onNotify: (_, _) => notifyThreads.Add(Environment.CurrentManagedThreadId),
                onRender: () =>
                {
                    renderThreads.Add(Environment.CurrentManagedThreadId);
                    if (statuses.TryGetValue(a1.Id, out var s1) && s1.Snapshot is not null
                        && (!statuses.TryGetValue(a3.Id, out var s3) || s3.Snapshot is null))
                    {
                        progressiveSeenBeforeSlowFinished = true;
                        releaseSlow.TrySetResult();
                    }
                });

            await coordinator.RefreshAsync(force: true);
            Check(allFourInFlight.Arrivals == 4, "All 4 accounts must be in flight concurrently");
            Check(progressiveSeenBeforeSlowFinished, "Fast accounts must render progressively before slow account completes");
            Check(renderThreads.Count == 4 && renderThreads.All(id => id == uiThreadId), "All Render callbacks must execute on the UI thread");
            Check(notifyThreads.Count == 4 && notifyThreads.All(id => id == uiThreadId), "All Notify callbacks must execute on the UI thread");
            Check(statuses.Values.All(s => s.Snapshot is not null && s.Error is null), "All 4 accounts must populate snapshots");
        });
    }

    private static async Task SecondaryRefreshBarrierCheck(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var c1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude A", new Credential("claude-a"));
        var c2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude B", new Credential("claude-b"));
        store.Add(c1); store.Add(c2);

        var profileBarrier = new AsyncBarrier(2);
        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            var pq = req.RequestUri!.PathAndQuery;
            if (pq == "/api/oauth/profile")
            {
                await profileBarrier.SignalAndWaitAsync(ct);
                return Ok(ClaudeProfileFixture);
            }
            if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
            return Ok(ClaudeFixture);
        }));

        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
            await coordinator.RefreshAsync(force: true);
            await coordinator.RefreshSecondaryAsync();
            Check(profileBarrier.Arrivals == 2, "RefreshSecondaryAsync must refresh both Claude accounts concurrently");
            Check(statuses[c1.Id].Snapshot?.Plan == "Max 5x" && statuses[c2.Id].Snapshot?.Plan == "Max 5x",
                "Both Claude accounts must receive updated profile plan");
        });
    }

    private static async Task SecondaryRefreshTokenRenewalChecks(string dir)
    {
        // 1. Proactive renewal when token is within the 5-minute NeedsRefresh window.
        {
            var subDir = Path.Combine(dir, "proactive");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var currentNow = now;
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Proactive",
                new Credential("claude-initial", "claude-refresh-1", now.AddMinutes(10)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var host = req.RequestUri!.Host;
                var path = req.RequestUri.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (host == "platform.claude.com" && path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    Check(Volatile.Read(ref profileCalls) == 0, "Proactive secondary renewal must happen before profile request");
                    return Task.FromResult(Ok("""{"access_token":"claude-proactive","refresh_token":"claude-refresh-2","expires_in":3600}"""));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    Check(req.Headers.Authorization?.Parameter == "claude-proactive",
                        "Proactive secondary profile request must use renewed access token");
                    return Task.FromResult(Ok(ClaudeProfileFixture));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => currentNow), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => currentNow);
                await coordinator.RefreshAsync(force: true);
                Check(refreshCalls == 0, "Primary refresh must not renew before the 5-minute window");

                currentNow = now.AddMinutes(7);
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 1 && profileCalls == 1,
                    $"Proactive secondary refresh must renew once and fetch profile once (refresh={refreshCalls}, profile={profileCalls})");
                var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                Check(persisted.AccessToken == "claude-proactive" && persisted.RefreshToken == "claude-refresh-2",
                    "Proactive secondary renewal must persist renewed credential in AccountStore");
                Check(statuses[account.Id].Snapshot?.Plan == "Max 5x" && statuses[account.Id].Error is null && !statuses[account.Id].NeedsReauth,
                    "Proactive secondary renewal must update snapshot without error or reauth");
            });
        }

        // 2. Single 401 retry with store persistence.
        {
            var subDir = Path.Combine(dir, "retry-401");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Secondary 401",
                new Credential("claude-old", "claude-refresh-1", now.AddHours(1)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var host = req.RequestUri!.Host;
                var path = req.RequestUri.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                var bearer = req.Headers.Authorization?.Parameter;
                if (host == "platform.claude.com" && path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Task.FromResult(Ok("""{"access_token":"claude-renewed","refresh_token":"claude-refresh-2","expires_in":3600}"""));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    if (bearer == "claude-old")
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                    Check(bearer == "claude-renewed", "Secondary 401 retry must use renewed access token");
                    return Task.FromResult(Ok(ClaudeProfileFixture));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                await coordinator.RefreshAsync(force: true);
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 1 && profileCalls == 2,
                    $"Secondary 401 must trigger single renewal and retry (refresh={refreshCalls}, profile={profileCalls})");
                var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                Check(persisted.AccessToken == "claude-renewed" && persisted.RefreshToken == "claude-refresh-2",
                    "Secondary 401 renewal must persist renewed credential in AccountStore");
                Check(statuses[account.Id].Snapshot?.Plan == "Max 5x" && statuses[account.Id].Error is null && !statuses[account.Id].NeedsReauth,
                    "Secondary 401 retry must update snapshot without error or reauth");
            });
        }

        // 3. Missing refresh token on 401 sets NeedsReauth without attempting renewal.
        {
            var subDir = Path.Combine(dir, "no-refresh-token");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude No Refresh",
                new Credential("claude-no-refresh", null, now.AddHours(1)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Task.FromResult(Ok("""{"access_token":"unexpected","refresh_token":"unexpected","expires_in":3600}"""));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                await coordinator.RefreshAsync(force: true);
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 0 && profileCalls == 1,
                    $"Secondary 401 without refresh token must not attempt renewal (refresh={refreshCalls}, profile={profileCalls})");
                Check(statuses[account.Id].NeedsReauth && statuses[account.Id].Error is not null,
                    "Secondary 401 without refresh token must set Error and NeedsReauth");
            });
        }

        // 4. Failed renewal sets NeedsReauth without retrying profile.
        {
            var subDir = Path.Combine(dir, "failed-renewal");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Failed Renewal",
                new Credential("claude-old", "claude-bad-refresh", now.AddHours(1)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                await coordinator.RefreshAsync(force: true);
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 1 && profileCalls == 1,
                    $"Failed secondary renewal must not retry profile (refresh={refreshCalls}, profile={profileCalls})");
                Check(statuses[account.Id].NeedsReauth && statuses[account.Id].Error is not null,
                    "Failed secondary renewal must set Error and NeedsReauth");
                Check(store.State.Accounts.Single(a => a.Id == account.Id).Credential.AccessToken == "claude-old",
                    "Failed secondary renewal must leave stored credential unchanged");
            });
        }

        // 5. Persistent 401 on the single retry sets NeedsReauth without renewing a second time.
        {
            var subDir = Path.Combine(dir, "persistent-401");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Persistent 401",
                new Credential("claude-old", "claude-refresh-1", now.AddHours(1)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Task.FromResult(Ok("""{"access_token":"claude-still-401","refresh_token":"claude-refresh-2","expires_in":3600}"""));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                await coordinator.RefreshAsync(force: true);
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 1 && profileCalls == 2,
                    $"Persistent 401 on secondary retry must not renew twice (refresh={refreshCalls}, profile={profileCalls})");
                Check(statuses[account.Id].NeedsReauth && statuses[account.Id].Error is not null,
                    "Persistent 401 on secondary retry must set Error and NeedsReauth");
            });
        }

        // 6. Account removed before 401 retry stops without renewing or mutating snapshot.
        {
            var subDir = Path.Combine(dir, "removed-before-retry");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Removed",
                new Credential("claude-old", "claude-refresh-1", now.AddHours(1)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Task.FromResult(Ok("""{"access_token":"claude-renewed","refresh_token":"claude-refresh-2","expires_in":3600}"""));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    store.Remove(account.Id);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                await coordinator.RefreshAsync(force: true);
                var beforeSnap = statuses[account.Id].Snapshot;
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 0 && profileCalls == 1,
                    $"Removed account must stop before secondary 401 renewal (refresh={refreshCalls}, profile={profileCalls})");
                Check(!store.State.Accounts.Any(a => a.Id == account.Id),
                    "Removed account must not be re-added to AccountStore");
                Check(ReferenceEquals(statuses[account.Id].Snapshot, beforeSnap) && statuses[account.Id].Snapshot?.Plan is null && !statuses[account.Id].NeedsReauth && statuses[account.Id].Error is null,
                    "Removed account must not update snapshot or set reauth state");
            });
        }

        // 7. Account removed during proactive renewal skips subsequent secondary profile request.
        {
            var subDir = Path.Combine(dir, "removed-during-proactive");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var currentNow = now;
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Removed Proactive",
                new Credential("claude-initial", "claude-refresh-1", now.AddMinutes(10)));
            store.Add(account);

            var refreshCalls = 0;
            var profileCalls = 0;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    store.Remove(account.Id);
                    return Task.FromResult(Ok("""{"access_token":"claude-proactive","refresh_token":"claude-refresh-2","expires_in":3600}"""));
                }
                if (path == "/api/oauth/profile")
                {
                    Interlocked.Increment(ref profileCalls);
                    return Task.FromResult(Ok(ClaudeProfileFixture));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => currentNow), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => currentNow);
                await coordinator.RefreshAsync(force: true);
                var beforeSnap = statuses[account.Id].Snapshot;

                currentNow = now.AddMinutes(7);
                await coordinator.RefreshSecondaryAsync();
                Check(refreshCalls == 1 && profileCalls == 0,
                    $"Account removed during proactive renewal must skip profile request (refresh={refreshCalls}, profile={profileCalls})");
                Check(!store.State.Accounts.Any(a => a.Id == account.Id),
                    "Removed account must not be re-added to AccountStore after proactive renewal");
                Check(ReferenceEquals(statuses[account.Id].Snapshot, beforeSnap) && !statuses[account.Id].NeedsReauth && statuses[account.Id].Error is null,
                    "Account removed during proactive renewal must not mutate snapshot or error state");
            });
        }
    }

    private static async Task TimeoutIsolationCheck(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var fast = new Account(Guid.NewGuid(), ProviderKind.Codex, "Fast Codex", new Credential("fast-tok"));
        var stalled = new Account(Guid.NewGuid(), ProviderKind.Copilot, "Stalled Copilot", new Credential("stalled-tok"));
        store.Add(fast); store.Add(stalled);

        var fastCompletedBeforeTimeout = false;
        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/copilot_internal/user")
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return Ok(CopilotFixture);
            }
            return Ok(CodexFixture);
        }));

        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None,
                (_, _) => { },
                () =>
                {
                    if (statuses.TryGetValue(fast.Id, out var fs) && fs.Snapshot is not null
                        && (!statuses.TryGetValue(stalled.Id, out var ss) || ss.Error is null))
                        fastCompletedBeforeTimeout = true;
                },
                primaryTimeout: TimeSpan.FromMilliseconds(180));

            await coordinator.RefreshAsync(force: true);
            Check(fastCompletedBeforeTimeout, "Fast account must complete and render before stalled account times out");
            Check(statuses[fast.Id].Snapshot is not null && statuses[fast.Id].Error is null, "Fast account must succeed");
            Check(statuses[stalled.Id].Snapshot is null && statuses[stalled.Id].Error == AppStrings.Get("Error.Timeout", store.State.Display),
                "Stalled account must fail with isolated timeout error");
        });
    }

    private static async Task SingleAccount401RenewalRetryCheck(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var renewing = new Account(Guid.NewGuid(), ProviderKind.Codex, "Renewing Codex", new Credential("old-access", "refresh-1", DateTimeOffset.UtcNow.AddHours(1)));
        var healthy = new Account(Guid.NewGuid(), ProviderKind.Copilot, "Healthy Copilot", new Credential("copilot-tok"));
        store.Add(renewing); store.Add(healthy);

        var codexAttempts = 0;
        var refreshCalls = 0;
        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/oauth/token")
            {
                Interlocked.Increment(ref refreshCalls);
                return Ok("""{"access_token":"new-access","refresh_token":"refresh-2","expires_in":3600}""");
            }
            if (path == "/backend-api/wham/usage")
            {
                var attempt = Interlocked.Increment(ref codexAttempts);
                if (attempt == 1 && req.Headers.Authorization?.Parameter == "old-access")
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                Check(req.Headers.Authorization?.Parameter == "new-access", "Retry after 401 must use renewed access token");
                return Ok(CodexFixture);
            }
            await Task.Delay(20, ct);
            return Ok(CopilotFixture);
        }));

        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
            await coordinator.RefreshAsync(force: true);
            Check(refreshCalls == 1 && codexAttempts == 2, "401 must trigger single token renewal and retry");
            Check(store.State.Accounts.Single(a => a.Id == renewing.Id).Credential.AccessToken == "new-access",
                "Renewed credential must be persisted in AccountStore");
            Check(statuses[renewing.Id].Snapshot is not null && statuses[healthy.Id].Snapshot is not null,
                "Both renewed and healthy accounts must succeed");
        });
    }

    private static async Task SecondaryCached401RenewalRetryChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        var unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> onUnobserved = (_, e) =>
        {
            Interlocked.Increment(ref unobserved);
            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += onUnobserved;
        try
        {
            var store = new AccountStore(dir);
            var futureExpiry = DateTimeOffset.UtcNow.AddDays(30);
            var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude 401",
                new Credential("old-claude", "claude-refresh", futureExpiry, new() { ["account_identity"] = "claude-401/org" }));
            var grok = new Account(Guid.NewGuid(), ProviderKind.Grok, "Grok 401",
                new Credential("old-grok", "grok-refresh", futureExpiry));
            var ollama = new Account(Guid.NewGuid(), ProviderKind.Ollama, "Ollama 401",
                new Credential("ollama-tok", "ollama-refresh", futureExpiry));
            var zai = new Account(Guid.NewGuid(), ProviderKind.Zai, "Zai 401",
                new Credential("zai-tok", "zai-refresh", futureExpiry));
            var cursor = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Cursor 401",
                new Credential(CursorSessionToken, "cursor-refresh", futureExpiry));
            var antigravity = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "Antigravity 401",
                new Credential("old-ag", "ag-refresh", futureExpiry));
            foreach (var account in new[] { claude, grok, ollama, zai, cursor, antigravity }) store.Add(account);

            var expiredClaudeGrantsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var expiredClaudeGrantsCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ollamaBalanceAttempts = 0;
            var ollamaPlanAttempts = 0;
            var zaiUsageAttempts = 0;
            var zaiPlanAttempts = 0;

            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var host = req.RequestUri!.Host;
                var path = req.RequestUri.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                var tok = req.Headers.Authorization?.Parameter;

                // OAuth token renewal endpoints
                if (host == "platform.claude.com" && path == "/v1/oauth/token")
                    return Ok("""{"access_token":"new-claude","refresh_token":"claude-refresh-2","expires_in":3600}""");
                if (host == "auth.x.ai" && path == "/oauth2/token")
                    return Ok("""{"access_token":"new-grok","refresh_token":"grok-refresh-2","expires_in":3600}""");
                if (host == "api2.cursor.sh" && path == "/oauth/token")
                    return Ok($$"""{"access_token":"{{CursorRenewedSessionToken}}","refresh_token":"cursor-refresh-2"}""");
                if (host == "oauth2.googleapis.com" && path == "/token")
                    return Ok("""{"access_token":"new-ag","refresh_token":"ag-refresh-2","expires_in":3600}""");

                // Claude (slow expired grants must be detached/canceled when usage returns 401)
                if (pq.Contains("cedar_ember"))
                {
                    if (tok == "old-claude")
                    {
                        expiredClaudeGrantsStarted.TrySetResult();
                        try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                        catch (OperationCanceledException)
                        {
                            expiredClaudeGrantsCanceled.TrySetResult();
                            throw;
                        }
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    return Ok(ClaudeGrantsFixture);
                }
                if (path == "/api/oauth/usage")
                {
                    if (tok == "old-claude")
                    {
                        await expiredClaudeGrantsStarted.Task.WaitAsync(ct);
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    return Ok(ClaudeFixture);
                }

                // Grok
                if (path == "/v1/billing")
                    return tok == "old-grok" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok(GrokFixture);
                if (path == "/v1/settings")
                    return tok == "old-grok" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok("""{"subscription_tier_display":"SuperGrok"}""");

                // Ollama
                if (path == "/api/balance")
                    return Interlocked.Increment(ref ollamaBalanceAttempts) == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok(OllamaFixture);
                if (path == "/api/me")
                    return Interlocked.Increment(ref ollamaPlanAttempts) == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok("""{"plan":"Pro"}""");

                // Zai
                if (path == "/api/monitor/usage/quota/limit")
                    return Interlocked.Increment(ref zaiUsageAttempts) == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok(ZaiFixture);
                if (path == "/api/biz/subscription/list")
                    return Interlocked.Increment(ref zaiPlanAttempts) == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok("""{"data":[{"productName":"GLM Coding Pro"}]}""");

                // Cursor
                if (path == "/aiserver.v1.DashboardService/GetCurrentPeriodUsage")
                    return tok == CursorSessionToken ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok(CursorMergedUsage);
                if (path == "/aiserver.v1.DashboardService/GetPlanInfo")
                    return tok == CursorSessionToken ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok(CursorMergedPlan);
                if (path == "/api/usage-summary")
                    return Ok("""{"membershipType":"unified_ultra"}""");
                if (path == "/aiserver.v1.DashboardService/GetComplatCreditBalance")
                    return Ok("""{"usdRemainingCents":"5000"}""");
                if (path == "/api/dashboard/v2/usage-status")
                    return Ok("""{"availability":"available","monthlyUsage":{"additionalUsageOff":false,"limitCents":10000,"usedCents":1000}}""");

                // Antigravity
                if (path == "/v1internal:loadCodeAssist")
                    return tok == "old-ag" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok("""{"cloudaicompanionProject":"proj-1","paidTier":{"id":"g1-pro-tier"}}""");
                if (path == "/v1internal:retrieveUserQuotaSummary")
                    return tok == "old-ag" ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Ok(AntigravityFixture);

                return Ok("{}");
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
                await coordinator.RefreshAsync(force: true);

                await expiredClaudeGrantsCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(statuses[claude.Id].Error is null && statuses[claude.Id].Snapshot?.Metrics.Any(m => m.Label == "Limit Resets" && m.Value == 2) == true,
                    "Claude 401 renewal retry must populate Limit Resets immediately without waiting on slow expired grants");
                Check(statuses[grok.Id].Error is null && statuses[grok.Id].Snapshot?.Plan == "SuperGrok",
                    "Grok 401 renewal retry must populate Plan from /v1/settings");
                Check(statuses[ollama.Id].Error is null && statuses[ollama.Id].Snapshot?.Plan == "Pro",
                    "Ollama 401 renewal retry must populate Plan from /api/me");
                Check(statuses[zai.Id].Error is null && statuses[zai.Id].Snapshot?.Plan == "GLM Coding Pro",
                    "Zai 401 renewal retry must populate Plan from /api/biz/subscription/list");
                Check(statuses[cursor.Id].Error is null && statuses[cursor.Id].Snapshot?.Plan == "Ultra"
                    && statuses[cursor.Id].Snapshot?.Metrics.Any(m => m.Label == "Credits" && m.Value == 50) == true,
                    "Cursor 401 renewal retry must populate Plan and Credits");
                Check(statuses[antigravity.Id].Error is null && statuses[antigravity.Id].Snapshot?.Plan == "Google AI Pro"
                    && statuses[antigravity.Id].Snapshot?.Metrics.Count == 5,
                    "Antigravity 401 renewal retry must populate Plan from loadCodeAssist and quota metrics");
            });

            await Task.Delay(80);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(unobserved == 0, $"SecondaryCached401RenewalRetryChecks expected 0 unobserved task exceptions, saw {unobserved}");
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= onUnobserved;
        }
    }

    private static async Task MultiEndpoint401RenewalRetryChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        static string MakeCursorJwt(string sub, DateTimeOffset exp) =>
            "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"sub":"{{sub}}","exp":{{exp.ToUnixTimeSeconds()}}}"""))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";

        // 1. Merged Cursor: parallel GetPlanInfo 401 must not poison 1-hour plan cache before renewal retry.
        {
            var cursorDir = Path.Combine(dir, "cursor");
            Directory.CreateDirectory(cursorDir);
            var store = new AccountStore(cursorDir);
            var exp = DateTimeOffset.UtcNow.AddDays(14);
            var oldToken = MakeCursorJwt("auth0|cursor_old", exp);
            var newToken = MakeCursorJwt("auth0|cursor_new", exp.AddDays(14));
            var account = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Merged Cursor", new Credential(oldToken, "cursor-refresh-1", exp));
            store.Add(account);

            var refreshCalls = 0;
            var planCalls = 0;
            var oldPlan401Sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Ok($$"""{"access_token":"{{newToken}}","refresh_token":"cursor-refresh-2"}""");
                }
                var bearer = req.Headers.Authorization?.Parameter;
                if (path == "/aiserver.v1.DashboardService/GetPlanInfo")
                {
                    Interlocked.Increment(ref planCalls);
                    if (bearer == oldToken)
                    {
                        oldPlan401Sent.TrySetResult();
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    Check(bearer == newToken, "Cursor GetPlanInfo retry must use renewed access token");
                    return Ok(CursorMergedPlan);
                }
                if (path == "/aiserver.v1.DashboardService/GetCurrentPeriodUsage")
                {
                    if (bearer == oldToken)
                    {
                        await oldPlan401Sent.Task.WaitAsync(ct);
                        await Task.Delay(20, ct);
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    Check(bearer == newToken, "Cursor GetCurrentPeriodUsage retry must use renewed access token");
                    return Ok(CursorMergedUsage);
                }
                return path switch
                {
                    "/api/usage-summary" => Ok("""{"membershipType":"unified_ultra"}"""),
                    "/aiserver.v1.DashboardService/GetComplatCreditBalance" => Ok("""{"usdRemainingCents":"5000"}"""),
                    "/api/dashboard/v2/usage-status" => Ok("""{"availability":"available","monthlyUsage":{"additionalUsageOff":false,"limitCents":10000,"usedCents":1000}}"""),
                    _ => Ok("{}")
                };
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
                await coordinator.RefreshAsync(force: true);
                Check(refreshCalls == 1 && planCalls == 2, $"Merged Cursor 401 must renew once and refetch GetPlanInfo (refresh={refreshCalls}, plan={planCalls})");
                Check(store.State.Accounts.Single(a => a.Id == account.Id).Credential.AccessToken == newToken,
                    "Renewed Cursor credential must be persisted");
                var snap = statuses[account.Id].Snapshot;
                Check(snap is not null && snap.Metrics.Any(m => m.Label == "Credits") && snap.Metrics.Any(m => m.Label == "Extra Usage"),
                    "Merged Cursor retry must preserve merged plan and return Credits and Extra Usage");
            });
        }

        // 2. Claude: renewal retry must not reuse an in-flight expired grants request, and a late 401 must not clobber fresh grants.
        {
            var claudeDir = Path.Combine(dir, "claude");
            Directory.CreateDirectory(claudeDir);
            var store = new AccountStore(claudeDir);
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Renewing Claude",
                new Credential("claude-old", "claude-refresh-1", DateTimeOffset.UtcNow.AddHours(1),
                    new() { ["account_identity"] = "claude-401-race" }));
            store.Add(account);

            var refreshCalls = 0;
            var oldGrantsCalls = 0;
            var newGrantsCalls = 0;
            var oldGrantsInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseOldGrants = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldGrantsCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (path == "/v1/oauth/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Ok("""{"access_token":"claude-new","refresh_token":"claude-refresh-2","expires_in":3600}""");
                }
                var bearer = req.Headers.Authorization?.Parameter;
                if (pq.Contains("cedar_ember"))
                {
                    if (bearer == "claude-old")
                    {
                        Interlocked.Increment(ref oldGrantsCalls);
                        oldGrantsInFlight.TrySetResult();
                        await releaseOldGrants.Task;
                        oldGrantsCompleted.TrySetResult();
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    Check(bearer == "claude-new", "Renewed Claude grants request must use new access token");
                    Interlocked.Increment(ref newGrantsCalls);
                    return Ok(ClaudeGrantsFixture);
                }
                if (bearer == "claude-old")
                {
                    await oldGrantsInFlight.Task.WaitAsync(ct);
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }
                Check(bearer == "claude-new", "Renewed Claude usage request must use new access token");
                return Ok(ClaudeFixture);
            }));

            var usage = new UsageService(api);
            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, usage, new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
                await coordinator.RefreshAsync(force: true);
                Check(refreshCalls == 1 && oldGrantsCalls == 1 && newGrantsCalls == 1,
                    $"Claude 401 race must renew once and launch a fresh grants request (refresh={refreshCalls}, oldGrants={oldGrantsCalls}, newGrants={newGrantsCalls})");
                var snap = statuses[account.Id].Snapshot;
                Check(snap is not null && snap.Metrics.Any(m => m.Label == "Limit Resets" && m.Value == 2),
                    "Claude retry must return fresh Limit Resets without waiting on or reusing expired in-flight grants");

                // Let the superseded expired grants request complete with 401 and verify it does not clobber cached grants.
                releaseOldGrants.TrySetResult();
                await oldGrantsCompleted.Task;
                await Task.Delay(30);
                var renewedCred = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                var followUp = await usage.FetchAsync(ProviderKind.Claude, renewedCred, accountId: account.Id);
                Check(newGrantsCalls == 1 && followUp.Metrics.Any(m => m.Label == "Limit Resets" && m.Value == 2),
                    "Late 401 from superseded Claude grants request must not overwrite fresh cached grants");
            });
        }

        // 3. Grok: parallel /v1/settings 401 must not poison 1-hour plan cache before renewal retry.
        {
            var grokDir = Path.Combine(dir, "grok");
            Directory.CreateDirectory(grokDir);
            var store = new AccountStore(grokDir);
            var account = new Account(Guid.NewGuid(), ProviderKind.Grok, "Renewing Grok",
                new Credential("grok-old", "grok-refresh-1", DateTimeOffset.UtcNow.AddHours(1)));
            store.Add(account);

            var refreshCalls = 0;
            var billingCalls = 0;
            var settingsCalls = 0;
            var oldSettings401Sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path == "/oauth2/token")
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Ok("""{"access_token":"grok-new","refresh_token":"grok-refresh-2","expires_in":3600}""");
                }
                var bearer = req.Headers.Authorization?.Parameter;
                if (path == "/v1/settings")
                {
                    Interlocked.Increment(ref settingsCalls);
                    if (bearer == "grok-old")
                    {
                        oldSettings401Sent.TrySetResult();
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    Check(bearer == "grok-new", "Grok /v1/settings retry must use renewed access token");
                    return Ok("""{"subscription_tier_display":"SuperGrok"}""");
                }
                if (path == "/v1/billing")
                {
                    Interlocked.Increment(ref billingCalls);
                    if (bearer == "grok-old")
                    {
                        await oldSettings401Sent.Task.WaitAsync(ct);
                        await Task.Delay(20, ct);
                        return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                    }
                    Check(bearer == "grok-new", "Grok /v1/billing retry must use renewed access token");
                    return Ok(GrokFixture);
                }
                return Ok("{}");
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
                await coordinator.RefreshAsync(force: true);
                Check(refreshCalls == 1 && billingCalls == 2 && settingsCalls == 2,
                    $"Grok 401 must renew once and refetch /v1/settings (refresh={refreshCalls}, billing={billingCalls}, settings={settingsCalls})");
                var snap = statuses[account.Id].Snapshot;
                Check(snap is not null && snap.Plan == "SuperGrok" && snap.Metrics.Any(m => m.Label == "Weekly"),
                    "Grok retry must populate plan from /v1/settings and Weekly metric");
            });
        }
    }

    private static async Task RateLimit429BackoffPersistenceCheck(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var limited = new Account(Guid.NewGuid(), ProviderKind.Codex, "Limited Codex", new Credential("codex-429"));
        var healthy = new Account(Guid.NewGuid(), ProviderKind.Copilot, "Healthy Copilot", new Credential("copilot-ok"));
        store.Add(limited); store.Add(healthy);

        using var api = new Api(new AsyncHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/backend-api/wham/usage")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            return Task.FromResult(Ok(CopilotFixture));
        }));

        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
            await coordinator.RefreshAsync(force: true);
            Check(store.State.RetryAfter.ContainsKey(limited.Id) && store.State.RetryAfter[limited.Id] > DateTimeOffset.UtcNow,
                "429 backoff must persist RetryAfter for rate-limited account");
            Check(!store.State.RetryAfter.ContainsKey(healthy.Id) && statuses[healthy.Id].Snapshot is not null && statuses[healthy.Id].Error is null,
                "429 on one account must not affect other accounts");
        });
    }

    private static async Task AccountRemovalCancellationCheck(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var removed = new Account(Guid.NewGuid(), ProviderKind.Codex, "To Remove", new Credential("remove-tok"));
        var kept = new Account(Guid.NewGuid(), ProviderKind.Copilot, "To Keep", new Credential("keep-tok"));
        store.Add(removed); store.Add(kept);

        var bothStarted = new AsyncBarrier(2);
        var releaseKept = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removedWasCanceled = false;
        var keptWasCanceled = false;

        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            var isRemoved = req.RequestUri!.AbsolutePath == "/backend-api/wham/usage";
            try
            {
                await bothStarted.SignalAndWaitAsync(ct);
                if (isRemoved)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                    return Ok(CodexFixture);
                }
                await releaseKept.Task.WaitAsync(ct);
                return Ok(CopilotFixture);
            }
            catch (OperationCanceledException)
            {
                if (isRemoved) removedWasCanceled = true;
                else keptWasCanceled = true;
                throw;
            }
        }));

        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var usage = new UsageService(api);
            var coordinator = new AccountRefreshCoordinator(
                store, usage, new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });

            var refreshTask = coordinator.RefreshAsync(force: true);
            await bothStarted.WaitUntilFullAsync();

            // Simulate MainForm.Remove on the UI thread while both requests are in flight.
            store.Remove(removed.Id);
            usage.ForgetAccount(removed.Id);
            coordinator.CancelAccount(removed.Id);
            statuses.TryRemove(removed.Id, out AccountStatus? _);

            releaseKept.TrySetResult();
            await refreshTask;

            Check(removedWasCanceled, "Removing an account must cancel its in-flight request");
            Check(!keptWasCanceled && statuses[kept.Id].Snapshot is not null && statuses[kept.Id].Error is null,
                "Removing one account must not cancel or disrupt other accounts");
        });
    }

    private static async Task WeeklyBatchOffUiThreadAndSingleWriteCheck(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        const int accountCount = 6;
        var accounts = Enumerable.Range(0, accountCount)
            .Select(i => new Account(Guid.NewGuid(), ProviderKind.OpenCode, $"OpenCode {i}", new Credential($"tok-oc-{i}")))
            .ToArray();
        foreach (var account in accounts) store.Add(account);

        var barrier = new AsyncBarrier(accountCount);
        using var api = new Api(new AsyncHandler(async (_, ct) =>
        {
            await barrier.SignalAndWaitAsync(ct);
            return Ok(OpenCodeFixture);
        }));

        var writeThreadIds = new ConcurrentQueue<int>();
        store.OnDiskWrite = threadId => writeThreadIds.Enqueue(threadId);
        var fixedNow = DateTimeOffset.Parse("2026-12-28T12:00:00Z");

        await SingleThreadedContext.RunAsync(async uiThreadId =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store,
                new UsageService(api),
                new ProviderLogin(api),
                statuses,
                CancellationToken.None,
                (_, _) => { },
                () => { },
                clock: () => fixedNow);

            await coordinator.RefreshAsync(force: true);

            var writes = writeThreadIds.ToArray();
            Check(writes.Length == 1, $"Expected exactly 1 batched accounts.dat write for {accountCount} accounts, saw {writes.Length}");
            Check(writes.All(id => id != uiThreadId), "Batched weekly persistence must execute on a non-UI thread");
            Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "Batched weekly persistence must not leave orphan .tmp files");

            var reloaded = new AccountStore(dir);
            foreach (var account in accounts)
            {
                Check(store.State.History.TryGetValue(account.Id, out var samples) && samples.Count == 1,
                    $"Expected 1 weekly sample in memory for {account.Label}");
                Check(reloaded.State.History.TryGetValue(account.Id, out var persisted) && persisted.Count == 1,
                    $"Expected 1 weekly sample on disk for {account.Label}");
            }

            // Second refresh within 6-hour deduplication window with identical weekly percent must skip disk write.
            var accountsPath = Path.Combine(dir, "accounts.dat");
            var sentinelTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(accountsPath, sentinelTime);
            while (writeThreadIds.TryDequeue(out _)) { }

            var dedupCoordinator = new AccountRefreshCoordinator(
                store,
                new UsageService(api),
                new ProviderLogin(api),
                new ConcurrentDictionary<Guid, AccountStatus>(),
                CancellationToken.None,
                (_, _) => { },
                () => { },
                clock: () => fixedNow.AddHours(1));
            await dedupCoordinator.RefreshAsync(force: true);

            Check(writeThreadIds.IsEmpty, $"Expected 0 disk writes for deduplicated weekly batch, saw {writeThreadIds.Count}");
            Check(File.GetLastWriteTimeUtc(accountsPath) == sentinelTime,
                "Deduplicated weekly batch must not rewrite accounts.dat");
        });
    }

    private static async Task RenderCoalescingCheck(string dir)
    {
        // Part 1: 10 simultaneous completions must collapse to strictly fewer than N+2 renders.
        {
            var burstDir = Path.Combine(dir, "burst");
            Directory.CreateDirectory(burstDir);
            var store = new AccountStore(burstDir);
            const int accountCount = 10;
            var accounts = Enumerable.Range(0, accountCount)
                .Select(i => new Account(Guid.NewGuid(), ProviderKind.Codex, $"Codex {i}", new Credential($"tok-burst-{i}")))
                .ToArray();
            foreach (var account in accounts) store.Add(account);

            var allTen = new AsyncBarrier(accountCount);
            using var api = new Api(new AsyncHandler(async (_, ct) =>
            {
                await allTen.SignalAndWaitAsync(ct);
                return Ok(CodexFixture);
            }));

            await SingleThreadedContext.RunAsync(async uiThreadId =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var renderThreads = new List<int>();
                var renderCalls = 0;
                var allPopulatedOnFinalRender = false;
                Action doRender = () =>
                {
                    renderCalls++;
                    renderThreads.Add(Environment.CurrentManagedThreadId);
                    if (accounts.All(a => statuses.TryGetValue(a.Id, out var s) && s.Snapshot is not null && s.Error is null))
                        allPopulatedOnFinalRender = true;
                };

                using var scheduler = new CoalescedRenderScheduler(doRender, TimeSpan.FromMilliseconds(50));
                var coordinator = new AccountRefreshCoordinator(
                    store,
                    new UsageService(api),
                    new ProviderLogin(api),
                    statuses,
                    CancellationToken.None,
                    (_, _) => { },
                    scheduler.RequestRender);

                // Mimic MainForm.RefreshAsync: initial refreshing render, coordinator refresh, final completion render.
                scheduler.FlushNow();
                await coordinator.RefreshAsync(force: true);
                scheduler.FlushNow();

                Check(renderCalls < accountCount + 2,
                    $"Coalesced 10-account refresh must trigger strictly fewer than {accountCount + 2} renders, saw {renderCalls}");
                Check(renderThreads.All(id => id == uiThreadId), "All coalesced renders must execute on the UI thread");
                Check(allPopulatedOnFinalRender, "Final coalesced render must observe populated snapshots for all 10 accounts");
            });
        }

        // Part 2: Fast account must still render progressively via coalesced scheduler before slow account finishes.
        {
            var progressiveDir = Path.Combine(dir, "progressive");
            Directory.CreateDirectory(progressiveDir);
            var store = new AccountStore(progressiveDir);
            var fast = new Account(Guid.NewGuid(), ProviderKind.Codex, "Fast", new Credential("tok-fast"));
            var slow = new Account(Guid.NewGuid(), ProviderKind.Copilot, "Slow", new Credential("tok-slow"));
            store.Add(fast); store.Add(slow);

            var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                if (req.RequestUri!.AbsolutePath == "/copilot_internal/user")
                {
                    await releaseSlow.Task.WaitAsync(ct);
                    return Ok(CopilotFixture);
                }
                return Ok(CodexFixture);
            }));

            await SingleThreadedContext.RunAsync(async uiThreadId =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var progressiveSeen = false;
                var renderThreads = new List<int>();
                using var scheduler = new CoalescedRenderScheduler(() =>
                {
                    renderThreads.Add(Environment.CurrentManagedThreadId);
                    if (statuses.TryGetValue(fast.Id, out var fs) && fs.Snapshot is not null
                        && (!statuses.TryGetValue(slow.Id, out var ss) || ss.Snapshot is null))
                    {
                        progressiveSeen = true;
                        releaseSlow.TrySetResult();
                    }
                }, TimeSpan.FromMilliseconds(30));

                var coordinator = new AccountRefreshCoordinator(
                    store,
                    new UsageService(api),
                    new ProviderLogin(api),
                    statuses,
                    CancellationToken.None,
                    (_, _) => { },
                    scheduler.RequestRender);

                await coordinator.RefreshAsync(force: true);
                scheduler.FlushNow();

                Check(progressiveSeen, "Coalesced scheduler must still render fast account progressively before slow account finishes");
                Check(renderThreads.All(id => id == uiThreadId), "All progressive coalesced renders must execute on the UI thread");
                Check(statuses[fast.Id].Snapshot is not null && statuses[slow.Id].Snapshot is not null,
                    "Both fast and slow accounts must populate snapshots");
            });
        }
    }

    private static async Task BenchmarkChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        const int accountDelayMs = 150;
        const int cursorDelayMs = 100;

        // 4-account benchmark: sequential baseline vs parallel AccountRefreshCoordinator
        var store = new AccountStore(dir);
        var accounts = new[]
        {
            new Account(Guid.NewGuid(), ProviderKind.Codex, "Bench Codex", new Credential("b-codex")),
            new Account(Guid.NewGuid(), ProviderKind.Copilot, "Bench Copilot", new Credential("b-copilot")),
            new Account(Guid.NewGuid(), ProviderKind.OpenCode, "Bench OpenCode", new Credential("b-opencode")),
            new Account(Guid.NewGuid(), ProviderKind.Grok, "Bench Grok", new Credential("b-grok"))
        };
        foreach (var a in accounts) store.Add(a);

        using var api = new Api(new AsyncHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            await Task.Delay(path.EndsWith("/settings") ? 1 : accountDelayMs, ct);
            return path switch
            {
                "/backend-api/wham/usage" => Ok(CodexFixture),
                "/copilot_internal/user" => Ok(CopilotFixture),
                "/zen/go/v1/usage" => Ok(OpenCodeFixture),
                "/v1/billing" => Ok(GrokFixture),
                "/v1/settings" => Ok("""{"plan":"SuperGrok"}"""),
                _ => Ok("{}")
            };
        }));

        var seqUsage = new UsageService(api);
        var swSeq = Stopwatch.StartNew();
        foreach (var a in accounts)
            await seqUsage.FetchAsync(a.Kind, a.Credential, force: true, accountId: a.Id);
        swSeq.Stop();

        var swPar = Stopwatch.StartNew();
        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { });
            await coordinator.RefreshAsync(force: true);
        });
        swPar.Stop();

        var reductionPct = (1.0 - (double)swPar.ElapsedMilliseconds / Math.Max(1, swSeq.ElapsedMilliseconds)) * 100.0;
        Console.WriteLine($"BENCHMARK 4-account refresh (150ms/req): sequential={swSeq.ElapsedMilliseconds}ms, parallel={swPar.ElapsedMilliseconds}ms, reduction={reductionPct:F1}%");
        Check(reductionPct >= 30.0, $"Expected >= 30% speedup for 4-account refresh, got {reductionPct:F1}% (seq={swSeq.ElapsedMilliseconds}ms, par={swPar.ElapsedMilliseconds}ms)");

        // 7-endpoint cold Cursor benchmark: 2 waves (~200ms) vs 7 sequential (~700ms)
        var cursorCalls = 0;
        using var cursorApi = new Api(new AsyncHandler(async (req, ct) =>
        {
            Interlocked.Increment(ref cursorCalls);
            await Task.Delay(cursorDelayMs, ct);
            var body = req.RequestUri!.AbsolutePath switch
            {
                "/aiserver.v1.DashboardService/GetCurrentPeriodUsage" => CursorRequestModeUsage,
                "/aiserver.v1.DashboardService/GetPlanInfo" => CursorRegularPlan,
                "/api/usage-summary" => """{"membershipType":"pro"}""",
                "/api/usage" => """{"gpt-4":{"maxRequestUsage":500,"numRequests":25}}""",
                "/aiserver.v1.DashboardService/GetCreditGrantsBalance" => "{}",
                "/api/auth/stripe" => """{"customerBalance":0}""",
                "/aiserver.v1.DashboardService/GetSandUsageStatus" => """{"hasNonZeroIncludedLimit":true,"usagePercent":12}""",
                _ => "{}"
            };
            return Ok(body);
        }));
        var swCursor = Stopwatch.StartNew();
        var cursorSnap = await new UsageService(cursorApi).FetchAsync(ProviderKind.Cursor, new Credential(CursorSessionToken));
        swCursor.Stop();
        var sequentialCursorEstimateMs = cursorCalls * cursorDelayMs;
        Console.WriteLine($"BENCHMARK 7-endpoint Cursor cold refresh (100ms/req): sequential_baseline~{sequentialCursorEstimateMs}ms ({cursorCalls} calls), parallel={swCursor.ElapsedMilliseconds}ms");
        Check(cursorCalls == 7 && cursorSnap.Metrics.Any(m => m.Label == "Requests"), $"Expected 7 Cursor calls, saw {cursorCalls}");
        Check(swCursor.ElapsedMilliseconds < 450, $"Expected 2-wave Cursor refresh (<450ms), took {swCursor.ElapsedMilliseconds}ms");

        // 10-account weekly persistence benchmark: per-account single-item UI-thread writes vs batched off-UI-thread writes
        const int weeklyAccountCount = 10;
        var benchNow = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        var weeklySnap = new UsageSnapshot("Pro", [new("Weekly", 20, ResetsAt: benchNow.AddDays(5))]);

        var beforeDir = Path.Combine(dir, "weekly-before");
        Directory.CreateDirectory(beforeDir);
        var beforeStore = new AccountStore(beforeDir);
        var beforeAccounts = Enumerable.Range(0, weeklyAccountCount)
            .Select(i => new Account(Guid.NewGuid(), ProviderKind.OpenCode, $"Before {i}", new Credential($"tok-before-{i}")))
            .ToArray();
        foreach (var account in beforeAccounts) beforeStore.Add(account);

        var baselineWrites = 0;
        var baselineUiWrites = 0;
        long baselineUiBlockMs = 0;
        await SingleThreadedContext.RunAsync(uiThreadId =>
        {
            beforeStore.OnDiskWrite = threadId =>
            {
                Interlocked.Increment(ref baselineWrites);
                if (threadId == uiThreadId) Interlocked.Increment(ref baselineUiWrites);
            };
            var swUi = Stopwatch.StartNew();
            foreach (var account in beforeAccounts)
                beforeStore.RecordWeeklyBatch([(account, weeklySnap, benchNow)]);
            swUi.Stop();
            baselineUiBlockMs = swUi.ElapsedMilliseconds;
            return Task.CompletedTask;
        });

        var afterDir = Path.Combine(dir, "weekly-after");
        Directory.CreateDirectory(afterDir);
        var afterStore = new AccountStore(afterDir);
        var afterAccounts = Enumerable.Range(0, weeklyAccountCount)
            .Select(i => new Account(Guid.NewGuid(), ProviderKind.OpenCode, $"After {i}", new Credential($"tok-after-{i}")))
            .ToArray();
        foreach (var account in afterAccounts) afterStore.Add(account);

        using var weeklyApi = new Api(new AsyncHandler(async (_, ct) =>
        {
            await Task.Delay(5, ct);
            return Ok(OpenCodeFixture);
        }));

        var afterWrites = 0;
        var afterUiWrites = 0;
        long afterUiPersistenceMs = 0;
        await SingleThreadedContext.RunAsync(async uiThreadId =>
        {
            afterStore.OnDiskWrite = threadId =>
            {
                Interlocked.Increment(ref afterWrites);
                if (threadId == uiThreadId) Interlocked.Increment(ref afterUiWrites);
            };
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                afterStore,
                new UsageService(weeklyApi),
                new ProviderLogin(weeklyApi),
                statuses,
                CancellationToken.None,
                (_, _) => { },
                () => { },
                clock: () => benchNow);
            await coordinator.RefreshAsync(force: true);
        });

        Console.WriteLine($"BENCHMARK 10-account weekly persistence: before={baselineWrites} writes ({baselineUiBlockMs}ms on UI thread), after={afterWrites} write ({afterUiPersistenceMs}ms on UI thread)");
        Check(baselineWrites == weeklyAccountCount && baselineUiWrites == weeklyAccountCount,
            $"Baseline must perform {weeklyAccountCount} UI-thread writes, saw total={baselineWrites}, ui={baselineUiWrites}");
        Check(afterWrites == 1, $"Batched refresh must perform 1 disk write for {weeklyAccountCount} accounts, saw {afterWrites}");
        Check(afterUiWrites == 0 && afterUiPersistenceMs == 0,
            $"Batched refresh must perform 0 UI-thread disk writes, saw {afterUiWrites}");
        Check(Directory.GetFiles(afterDir, "*.tmp").Length == 0, "Batched benchmark must leave 0 orphan .tmp files");
        var reloadedAfter = new AccountStore(afterDir);
        foreach (var account in afterAccounts)
            Check(reloadedAfter.State.History.TryGetValue(account.Id, out var samples) && samples.Count == 1,
                $"Reloaded store must contain weekly sample for {account.Label}");
    }

    private static async Task ConcurrentAppLogChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        var tasks = Enumerable.Range(0, 16).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
                AppLog.WriteTo(dir, $"2026-12-01T00:00:00Z worker={worker} iter={i} padding=0123456789abcdef\n", maxBytes: 512);
        })).ToArray();
        await Task.WhenAll(tasks);
        var logPath = Path.Combine(dir, "errors.log");
        var prevPath = logPath + ".previous";
        Check(File.Exists(logPath) && File.Exists(prevPath), "Concurrent AppLog writes must rotate cleanly without IOException");
        var lines = File.ReadAllLines(logPath);
        Check(lines.Length > 0 && lines.All(l => l.StartsWith("2026-12-01T00:00:00Z worker=", StringComparison.Ordinal)),
            "Concurrent AppLog lines must not interleave or corrupt");
    }

    private static async Task RefreshIntervalStalenessChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex Cadence", new Credential("tok-cadence"));
        store.Add(account);

        var currentNow = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        var fetchCount = 0;
        var return429 = false;
        using var api = new Api(new AsyncHandler((_, _) =>
        {
            Interlocked.Increment(ref fetchCount);
            if (return429)
            {
                var limited = new HttpResponseMessage((HttpStatusCode)429);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
                return Task.FromResult(limited);
            }
            return Task.FromResult(Ok(CodexFixture));
        }));

        await SingleThreadedContext.RunAsync(async _ =>
        {
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api, () => currentNow), new ProviderLogin(api), statuses, CancellationToken.None,
                (_, _) => { }, () => { }, clock: () => currentNow);

            // Manual mode: initial pass loads usage once; subsequent non-forced pass skips; forced pass refreshes.
            store.Edit(s => s.Display.RefreshInterval = RefreshInterval.Manual);
            await coordinator.RefreshAsync(force: false);
            Check(fetchCount == 1, $"Manual mode must fetch initial usage once (saw {fetchCount})");

            currentNow = currentNow.AddHours(1);
            await coordinator.RefreshAsync(force: false);
            Check(fetchCount == 1, $"Manual mode must skip non-forced refresh after initial load (saw {fetchCount})");

            await coordinator.RefreshAsync(force: true);
            Check(fetchCount == 2, $"Manual mode must allow forced refresh (saw {fetchCount})");

            // OneMinute mode: skips within 1m, refreshes after 1m.
            store.Edit(s => s.Display.RefreshInterval = RefreshInterval.OneMinute);
            currentNow = currentNow.AddSeconds(30);
            await coordinator.RefreshAsync(force: false);
            Check(fetchCount == 2, $"OneMinute mode must skip non-forced refresh at +30s (saw {fetchCount})");

            currentNow = currentNow.AddSeconds(31);
            await coordinator.RefreshAsync(force: false);
            Check(fetchCount == 3, $"OneMinute mode must run non-forced refresh at +61s (saw {fetchCount})");

            // FifteenMinutes mode: skips at +10m, refreshes at +16m.
            store.Edit(s => s.Display.RefreshInterval = RefreshInterval.FifteenMinutes);
            currentNow = currentNow.AddMinutes(10);
            await coordinator.RefreshAsync(force: false);
            Check(fetchCount == 3, $"FifteenMinutes mode must skip non-forced refresh at +10m (saw {fetchCount})");

            currentNow = currentNow.AddMinutes(6);
            await coordinator.RefreshAsync(force: false);
            Check(fetchCount == 4, $"FifteenMinutes mode must run non-forced refresh at +16m (saw {fetchCount})");

            // HTTP 429 RetryAfter backoff must still be respected under a shorter 1m interval.
            store.Edit(s => s.Display.RefreshInterval = RefreshInterval.OneMinute);
            return429 = true;
            await coordinator.RefreshAsync(force: true);
            Check(fetchCount == 5 && statuses[account.Id].RetryAfter == currentNow.AddMinutes(10),
                "HTTP 429 must record RetryAfter backoff");

            return429 = false;
            currentNow = currentNow.AddMinutes(2);
            await coordinator.RefreshAsync(force: false);
            await coordinator.RefreshAsync(force: true);
            Check(fetchCount == 5, $"RetryAfter backoff must still block refreshes at +2m under OneMinute mode (saw {fetchCount})");
        });
    }

    private static async Task MainFormTimerLifecycleChecks(string dir)
    {
        // 1. Changing RefreshInterval during RefreshSecondaryAsync defers and resumes both timers with the new intervals.
        {
            var subDir = Path.Combine(dir, "interval-change-during-secondary");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            store.Edit(s =>
            {
                s.Display.Language = AppLanguage.En;
                s.Display.Theme = ColorTheme.Light;
                s.Display.MiniWidget = false;
                s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Timer 1", new Credential("claude-timer-1"));
            store.Add(account);

            var profileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseProfile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var pq = req.RequestUri!.PathAndQuery;
                if (pq == "/api/oauth/profile")
                {
                    profileStarted.TrySetResult();
                    await releaseProfile.Task.WaitAsync(ct);
                    return Ok(ClaudeProfileFixture);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                using var form = new MainForm(store, api, background: true);
                await form.RefreshAsync(force: true);
                Check(form.PrimaryTimerEnabled && form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Primary refresh must start both polling timers without pending restart");

                var secondaryTask = form.TriggerSecondaryTimerTickAsync();
                await profileStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Secondary tick must stop secondaryTimer while leaving primary timer active");

                store.Edit(s => s.Display.RefreshInterval = RefreshInterval.OneMinute);
                form.SyncRefreshTimers();
                Check(!form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && form.PendingTimerRestart,
                    "Interval change during RefreshSecondaryAsync must stop timers and record PendingTimerRestart");
                Check(form.PrimaryTimerInterval == 60_000 && form.SecondaryTimerInterval == 30_000,
                    "Interval change during RefreshSecondaryAsync must update timer intervals immediately");

                releaseProfile.TrySetResult();
                await secondaryTask;
                Check(form.PrimaryTimerEnabled && form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Completing RefreshSecondaryAsync must resume deferred polling timers and clear PendingTimerRestart");
                Check(form.PrimaryTimerInterval == 60_000 && form.SecondaryTimerInterval == 30_000,
                    "Resumed polling timers must preserve updated OneMinute intervals");
            }, sta: true);
        }

        // 2. Cancelling SignInAgain while RefreshSecondaryAsync is still running defers and resumes both timers on completion.
        {
            var subDir = Path.Combine(dir, "signin-cancel-during-secondary");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            store.Edit(s =>
            {
                s.Display.Language = AppLanguage.En;
                s.Display.Theme = ColorTheme.Light;
                s.Display.MiniWidget = false;
                s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Timer 2", new Credential("claude-timer-2"));
            store.Add(account);

            var profileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseProfile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var pq = req.RequestUri!.PathAndQuery;
                if (pq == "/api/oauth/profile")
                {
                    profileStarted.TrySetResult();
                    await releaseProfile.Task.WaitAsync(ct);
                    return Ok(ClaudeProfileFixture);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                using var form = new MainForm(store, api, background: true);
                await form.RefreshAsync(force: true);

                var secondaryTask = form.TriggerSecondaryTimerTickAsync();
                await profileStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                await form.SignInAgainAsync(account, () => Task.FromResult<(ProviderKind, Credential)?>(null));
                Check(!form.IsReauthenticating && !form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && form.PendingTimerRestart,
                    "Cancelling SignInAgain during RefreshSecondaryAsync must keep timers stopped and record PendingTimerRestart");

                releaseProfile.TrySetResult();
                await secondaryTask;
                Check(form.PrimaryTimerEnabled && form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Completing RefreshSecondaryAsync after SignInAgain cancel must restart both polling timers");
            }, sta: true);
        }

        // 3. RefreshSecondaryAsync completing while ReauthenticateForm stays open must keep timers stopped until SignInAgain exits.
        {
            var subDir = Path.Combine(dir, "secondary-completes-during-reauth");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            store.Edit(s =>
            {
                s.Display.Language = AppLanguage.En;
                s.Display.Theme = ColorTheme.Light;
                s.Display.MiniWidget = false;
                s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Timer 3", new Credential("claude-timer-3"));
            store.Add(account);

            var profileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseProfile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var pq = req.RequestUri!.PathAndQuery;
                if (pq == "/api/oauth/profile")
                {
                    profileStarted.TrySetResult();
                    await releaseProfile.Task.WaitAsync(ct);
                    return Ok(ClaudeProfileFixture);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                using var form = new MainForm(store, api, background: true);
                await form.RefreshAsync(force: true);

                var secondaryTask = form.TriggerSecondaryTimerTickAsync();
                await profileStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var dialogOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var closeDialog = new TaskCompletionSource<(ProviderKind, Credential)?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var signInTask = form.SignInAgainAsync(account, () =>
                {
                    dialogOpened.TrySetResult();
                    return closeDialog.Task;
                });
                await dialogOpened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(form.IsReauthenticating && !form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled,
                    "Open ReauthenticateForm must mark reauthenticating and keep timers stopped");

                releaseProfile.TrySetResult();
                await secondaryTask;
                Check(form.IsReauthenticating && !form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled,
                    "RefreshSecondaryAsync completing while ReauthenticateForm is open must not restart timers");

                closeDialog.TrySetResult(null);
                await signInTask;
                Check(!form.IsReauthenticating && form.PrimaryTimerEnabled && form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Exiting SignInAgain after RefreshSecondaryAsync completed must restart both polling timers");
            }, sta: true);
        }

        // 4. Normal uninterrupted RefreshSecondaryAsync must leave PendingTimerRestart false and preserve timer states.
        {
            var subDir = Path.Combine(dir, "uninterrupted-secondary");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            store.Edit(s =>
            {
                s.Display.Language = AppLanguage.En;
                s.Display.Theme = ColorTheme.Light;
                s.Display.MiniWidget = false;
                s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Timer 4", new Credential("claude-timer-4"));
            store.Add(account);

            var profileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseProfile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var pq = req.RequestUri!.PathAndQuery;
                if (pq == "/api/oauth/profile")
                {
                    profileStarted.TrySetResult();
                    await releaseProfile.Task.WaitAsync(ct);
                    return Ok(ClaudeProfileFixture);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                using var form = new MainForm(store, api, background: true);
                await form.RefreshAsync(force: true);

                var secondaryTask = form.TriggerSecondaryTimerTickAsync();
                await profileStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Uninterrupted secondary refresh must leave primary timer active and PendingTimerRestart false");

                releaseProfile.TrySetResult();
                await secondaryTask;
                Check(form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Normal uninterrupted RefreshSecondaryAsync must not restart secondaryTimer or set PendingTimerRestart");
            }, sta: true);
        }

        // 5. Switching RefreshInterval to Manual during RefreshSecondaryAsync clears PendingTimerRestart so timers stay stopped.
        {
            var subDir = Path.Combine(dir, "manual-during-secondary");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            store.Edit(s =>
            {
                s.Display.Language = AppLanguage.En;
                s.Display.Theme = ColorTheme.Light;
                s.Display.MiniWidget = false;
                s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Timer 5", new Credential("claude-timer-5"));
            store.Add(account);

            var profileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseProfile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var pq = req.RequestUri!.PathAndQuery;
                if (pq == "/api/oauth/profile")
                {
                    profileStarted.TrySetResult();
                    await releaseProfile.Task.WaitAsync(ct);
                    return Ok(ClaudeProfileFixture);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                using var form = new MainForm(store, api, background: true);
                await form.RefreshAsync(force: true);

                var secondaryTask = form.TriggerSecondaryTimerTickAsync();
                await profileStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                store.Edit(s => s.Display.RefreshInterval = RefreshInterval.OneMinute);
                form.SyncRefreshTimers();
                Check(!form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && form.PendingTimerRestart,
                    "Changing to a non-manual interval during RefreshSecondaryAsync must set PendingTimerRestart");

                store.Edit(s => s.Display.RefreshInterval = RefreshInterval.Manual);
                form.SyncRefreshTimers();
                Check(!form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Switching to Manual during RefreshSecondaryAsync must clear PendingTimerRestart");

                releaseProfile.TrySetResult();
                await secondaryTask;
                Check(!form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Completing RefreshSecondaryAsync under Manual mode must keep both polling timers stopped");
            }, sta: true);
        }

        // 6. Primary RefreshAsync completing while ReauthenticateForm stays open must defer timer restart until SignInAgain exits.
        {
            var subDir = Path.Combine(dir, "primary-completes-during-reauth");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            store.Edit(s =>
            {
                s.Display.Language = AppLanguage.En;
                s.Display.Theme = ColorTheme.Light;
                s.Display.MiniWidget = false;
                s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Timer 6", new Credential("claude-timer-6"));
            store.Add(account);

            var gatePrimary = false;
            var primaryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePrimary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var pq = req.RequestUri!.PathAndQuery;
                if (pq == "/api/oauth/usage" && Volatile.Read(ref gatePrimary))
                {
                    primaryStarted.TrySetResult();
                    await releasePrimary.Task.WaitAsync(ct);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                using var form = new MainForm(store, api, background: true);
                await form.RefreshAsync(force: true);

                Volatile.Write(ref gatePrimary, true);
                var primaryTask = form.RefreshAsync(force: true);
                await primaryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                var dialogOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var closeDialog = new TaskCompletionSource<(ProviderKind, Credential)?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var signInTask = form.SignInAgainAsync(account, () =>
                {
                    dialogOpened.TrySetResult();
                    return closeDialog.Task;
                });
                await dialogOpened.Task.WaitAsync(TimeSpan.FromSeconds(5));

                releasePrimary.TrySetResult();
                await primaryTask;
                Check(form.IsReauthenticating && !form.PrimaryTimerEnabled && !form.SecondaryTimerEnabled && form.PendingTimerRestart,
                    "Primary RefreshAsync completing while ReauthenticateForm is open must defer timer restart");

                closeDialog.TrySetResult(null);
                await signInTask;
                Check(!form.IsReauthenticating && form.PrimaryTimerEnabled && form.SecondaryTimerEnabled && !form.PendingTimerRestart,
                    "Exiting SignInAgain after primary RefreshAsync completed must restart both polling timers");
            }, sta: true);
        }
    }

    private static async Task SecondaryRefreshCacheGuardAndOffloadCheck(string directory)
    {
        // 1. No Claude accounts -> RefreshSecondaryAsync must skip onCacheWrite.
        {
            var dir = Path.Combine(directory, "no-claude");
            Directory.CreateDirectory(dir);
            var store = new AccountStore(dir);
            store.Add(new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex Only", new Credential("tok")));
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var cacheWrites = 0;
            using var api = new Api(new AsyncHandler((_, _) => Task.FromResult(Ok("{}"))));
            using var cts = new CancellationTokenSource();
            var coordinator = new AccountRefreshCoordinator(store, new UsageService(api), new ProviderLogin(api), statuses, cts.Token, (_, _) => { }, () => { }, onCacheWrite: () => Interlocked.Increment(ref cacheWrites));
            await coordinator.RefreshSecondaryAsync();
            Check(cacheWrites == 0, "RefreshSecondaryAsync must skip cache write when no Claude accounts exist");
        }

        // 2. Claude account without prior status (no snapshot updated) -> must skip onCacheWrite.
        {
            var dir = Path.Combine(directory, "no-update");
            Directory.CreateDirectory(dir);
            var store = new AccountStore(dir);
            store.Add(new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude NoStatus", new Credential("tok")));
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var cacheWrites = 0;
            using var api = new Api(new AsyncHandler((_, _) => Task.FromResult(Ok(ClaudeGrantsFixture))));
            using var cts = new CancellationTokenSource();
            var coordinator = new AccountRefreshCoordinator(store, new UsageService(api), new ProviderLogin(api), statuses, cts.Token, (_, _) => { }, () => { }, onCacheWrite: () => Interlocked.Increment(ref cacheWrites));
            await coordinator.RefreshSecondaryAsync();
            Check(cacheWrites == 0, "RefreshSecondaryAsync must skip cache write when no snapshot updates");
        }

        // 3. Claude account updates snapshot -> onCacheWrite runs once off the UI thread.
        {
            var dir = Path.Combine(directory, "offload");
            Directory.CreateDirectory(dir);
            var store = new AccountStore(dir);
            var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Active", new Credential("tok"));
            store.Add(claude);
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var body = path.Contains("usage") ? ClaudeFixture : path.Contains("profile") ? ClaudeProfileFixture : ClaudeGrantsFixture;
                return Task.FromResult(Ok(body));
            }));
            using var cts = new CancellationTokenSource();
            var usageService = new UsageService(api);
            var cacheWrites = 0;
            var cacheWriteThreadId = -1;
            var coordinator = new AccountRefreshCoordinator(store, usageService, new ProviderLogin(api), statuses, cts.Token, (_, _) => { }, () => { }, onCacheWrite: () =>
            {
                Interlocked.Increment(ref cacheWrites);
                cacheWriteThreadId = Environment.CurrentManagedThreadId;
            });
            await coordinator.RefreshAsync(force: true);
            Interlocked.Exchange(ref cacheWrites, 0);
            cacheWriteThreadId = -1;

            await SingleThreadedContext.RunAsync(async uiThreadId =>
            {
                await coordinator.RefreshSecondaryAsync();
                Check(cacheWrites == 1, "RefreshSecondaryAsync must write cache when Claude snapshot updates");
                Check(cacheWriteThreadId != uiThreadId, "RefreshSecondaryAsync must offload cache write off UI SynchronizationContext");
            });
        }
    }

    private static async Task ConcurrentRenewalSingleFlightCheck(string dir)
    {
        // Two concurrent refreshes (primary + secondary) on the same Claude account
        // must call the token endpoint only once and both use the renewed credential.
        {
            var subDir = Path.Combine(dir, "single-flight");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var currentNow = now;
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude SingleFlight",
                new Credential("claude-initial", "claude-refresh-1", now.AddMinutes(10)));
            store.Add(account);

            var refreshCalls = 0;
            var primaryBearer = "";
            var secondaryBearer = "";
            var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstRefreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var host = req.RequestUri!.Host;
                var path = req.RequestUri.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (host == "platform.claude.com" && path == "/v1/oauth/token")
                {
                    if (Interlocked.Increment(ref refreshCalls) == 1)
                    {
                        firstRefreshStarted.TrySetResult();
                        await releaseRefresh.Task.WaitAsync(ct);
                    }
                    return Ok("""{"access_token":"claude-renewed","refresh_token":"claude-refresh-2","expires_in":3600}""");
                }
                if (path == "/api/oauth/profile")
                {
                    secondaryBearer = req.Headers.Authorization?.Parameter ?? "";
                    return Ok(ClaudeProfileFixture);
                }
                if (pq.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                primaryBearer = req.Headers.Authorization?.Parameter ?? "";
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => currentNow), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => currentNow);

                // Prime AccountStatus so RefreshSecondaryAsync runs for this account.
                await coordinator.RefreshAsync(force: true);
                Check(refreshCalls == 0, "Initial prime must not trigger token refresh");

                currentNow = now.AddMinutes(7);
                var primaryTask = coordinator.RefreshAsync(force: true);
                var secondaryTask = coordinator.RefreshSecondaryAsync();
                await firstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(50);
                releaseRefresh.TrySetResult();
                await Task.WhenAll(primaryTask, secondaryTask);

                Check(refreshCalls == 1, $"Concurrent primary+secondary renewal must hit token endpoint once, saw {refreshCalls}");
                Check(primaryBearer == "claude-renewed" && secondaryBearer == "claude-renewed",
                    $"Both callers must use renewed token (primary={primaryBearer}, secondary={secondaryBearer})");
                var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                Check(persisted.AccessToken == "claude-renewed" && persisted.RefreshToken == "claude-refresh-2",
                    "Persisted credential must match the single renewed token pair");
            });
        }

        // If the stored credential is replaced concurrently while RefreshAsync is in flight,
        // RenewAsync must return the newer credential without overwriting it.
        {
            var subDir = Path.Combine(dir, "concurrent-reauth");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Reauth Race",
                new Credential("claude-stale", "claude-refresh-stale", now.AddMinutes(1)));
            store.Add(account);

            var usageBearer = "";
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (req.RequestUri.Host == "platform.claude.com" && path == "/v1/oauth/token")
                {
                    store.UpdateCredential(account.Id, ProviderKind.Claude,
                        new Credential("claude-reauthed", "claude-refresh-reauthed", now.AddHours(1)));
                    return Task.FromResult(Ok("""{"access_token":"claude-from-stale-refresh","refresh_token":"claude-refresh-stale-2","expires_in":3600}"""));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                usageBearer = req.Headers.Authorization?.Parameter ?? "";
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                await coordinator.RefreshAsync(force: true);

                var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                Check(persisted.AccessToken == "claude-reauthed" && persisted.RefreshToken == "claude-refresh-reauthed",
                    "RenewAsync must not overwrite a credential replaced concurrently during refresh");
                Check(usageBearer == "claude-reauthed",
                    $"Refresh must use the newer reauthenticated token, saw {usageBearer}");
            });
        }

        // Concurrent AccountRefreshCoordinator.RefreshAsync and ResetClaimService.ClaimAsync on an expiring account
        // must serialize through the shared per-account lock, hit the token endpoint once, and both use the renewed token.
        {
            var subDir = Path.Combine(dir, "reset-claim-single-flight");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var extras = new Dictionary<string, string> { ["account_identity"] = "acct-1/org-1" };
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Reset SingleFlight",
                new Credential("claude-initial", "claude-refresh-1", now.AddMinutes(1), extras));
            store.Add(account);

            var refreshCalls = 0;
            var usageBearer = "";
            var claimBearer = "";
            var firstRefreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            const string claimableGrants = """
                {"cedar_ember":{"eligible":true,"next_grant_id":"g_session","grants":[{"id":"g_session","resets_left":1,"ends_at":"2099-01-01T00:00:00Z","usable_now":true,"type":"session"}]}}
                """;
            using var api = new Api(new AsyncHandler(async (req, ct) =>
            {
                var host = req.RequestUri!.Host;
                var path = req.RequestUri.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (host == "platform.claude.com" && path == "/v1/oauth/token")
                {
                    if (Interlocked.Increment(ref refreshCalls) == 1)
                    {
                        firstRefreshStarted.TrySetResult();
                        await releaseRefresh.Task.WaitAsync(ct);
                    }
                    return Ok("""{"access_token":"claude-renewed","refresh_token":"claude-refresh-2","expires_in":3600}""");
                }
                if (req.Method == HttpMethod.Post && path.EndsWith("/reset_rate_limits", StringComparison.Ordinal))
                {
                    claimBearer = req.Headers.Authorization?.Parameter ?? "";
                    return Ok("""{"result":"reset"}""");
                }
                if (pq.Contains("cedar_ember")) return Ok(claimableGrants);
                usageBearer = req.Headers.Authorization?.Parameter ?? "";
                return Ok(ClaudeFixture);
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var usage = new UsageService(api, () => now);
                var login = new ProviderLogin(api);
                var coordinator = new AccountRefreshCoordinator(
                    store, usage, login, statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                var resetClaims = new ResetClaimService(api, usage, login, store, () => now, coordinator.RenewAsync);
                var resetItem = new ResetItem("claude:g_session:1", ResetKind.Session, "Session", "Refills", now.AddDays(3), true, GrantId: "g_session");

                var refreshTask = coordinator.RefreshAsync(force: true);
                var claimTask = resetClaims.ClaimAsync(account, resetItem, "req-concurrent");
                await firstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Task.Delay(50);
                releaseRefresh.TrySetResult();
                await Task.WhenAll(refreshTask, claimTask);
                var outcome = await claimTask;

                Check(refreshCalls == 1, $"Concurrent background refresh + reset claim must hit token endpoint once, saw {refreshCalls}");
                Check(outcome.Status == ResetClaimStatus.Claimed, $"Reset claim must succeed, saw {outcome.Status}: {outcome.Message}");
                Check(usageBearer == "claude-renewed" && claimBearer == "claude-renewed",
                    $"Both background refresh and reset claim must use renewed token (usage={usageBearer}, claim={claimBearer})");
                var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                Check(persisted.AccessToken == "claude-renewed" && persisted.RefreshToken == "claude-refresh-2",
                    "AccountStore must persist the single renewed credential pair");
            });
        }

        // Concurrent re-authentication during a reset claim refresh must not be overwritten by the stale refresh response.
        {
            var subDir = Path.Combine(dir, "reset-claim-concurrent-reauth");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var extras = new Dictionary<string, string> { ["account_identity"] = "acct-1/org-1" };
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Reset Reauth Race",
                new Credential("claude-stale", "claude-refresh-stale", now.AddMinutes(1), extras));
            store.Add(account);

            var claimBearer = "";
            const string claimableGrants = """
                {"cedar_ember":{"eligible":true,"next_grant_id":"g_session","grants":[{"id":"g_session","resets_left":1,"ends_at":"2099-01-01T00:00:00Z","usable_now":true,"type":"session"}]}}
                """;
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                var pq = req.RequestUri.PathAndQuery;
                if (req.RequestUri.Host == "platform.claude.com" && path == "/v1/oauth/token")
                {
                    store.UpdateCredential(account.Id, ProviderKind.Claude,
                        new Credential("claude-reauthed", "claude-refresh-reauthed", now.AddHours(1), extras));
                    return Task.FromResult(Ok("""{"access_token":"claude-from-stale-refresh","refresh_token":"claude-refresh-stale-2","expires_in":3600}"""));
                }
                if (req.Method == HttpMethod.Post && path.EndsWith("/reset_rate_limits", StringComparison.Ordinal))
                {
                    claimBearer = req.Headers.Authorization?.Parameter ?? "";
                    return Task.FromResult(Ok("""{"result":"reset"}"""));
                }
                if (pq.Contains("cedar_ember")) return Task.FromResult(Ok(claimableGrants));
                return Task.FromResult(Ok(ClaudeFixture));
            }));

            await SingleThreadedContext.RunAsync(async _ =>
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var usage = new UsageService(api, () => now);
                var login = new ProviderLogin(api);
                var coordinator = new AccountRefreshCoordinator(
                    store, usage, login, statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);
                var resetClaims = new ResetClaimService(api, usage, login, store, () => now, coordinator.RenewAsync);
                var resetItem = new ResetItem("claude:g_session:1", ResetKind.Session, "Session", "Refills", now.AddDays(3), true, GrantId: "g_session");

                var outcome = await resetClaims.ClaimAsync(account, resetItem, "req-reauth");
                Check(outcome.Status == ResetClaimStatus.Claimed, $"Reset claim must succeed after concurrent reauth, saw {outcome.Status}: {outcome.Message}");
                var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
                Check(persisted.AccessToken == "claude-reauthed" && persisted.RefreshToken == "claude-refresh-reauthed",
                    "Reset claim refresh must not overwrite a concurrently re-authenticated credential");
                Check(claimBearer == "claude-reauthed",
                    $"Reset claim must use the newer re-authenticated token, saw {claimBearer}");
            });
        }

        // CancelAccount must remove the renewLocks entry and dispose its SemaphoreSlim safely:
        // immediately when idle, and after all in-flight holders/waiters exit without ObjectDisposedException.
        {
            var subDir = Path.Combine(dir, "cancel-account-renew-lock-disposal");
            Directory.CreateDirectory(subDir);
            var store = new AccountStore(subDir);
            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");

            // Case 1: Idle lock is removed and disposed immediately on CancelAccount.
            var idleAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Idle Cancel",
                new Credential("claude-idle-1", "claude-idle-r1", now.AddMinutes(1)));
            store.Add(idleAccount);

            using (var idleApi = new Api(new AsyncHandler((req, _) =>
            {
                if (req.RequestUri!.Host == "platform.claude.com" && req.RequestUri.AbsolutePath == "/v1/oauth/token")
                    return Task.FromResult(Ok("""{"access_token":"claude-idle-2","refresh_token":"claude-idle-r2","expires_in":3600}"""));
                if (req.RequestUri.PathAndQuery.Contains("cedar_ember")) return Task.FromResult(Ok(ClaudeGrantsFixture));
                return Task.FromResult(Ok(ClaudeFixture));
            })))
            {
                var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
                var coordinator = new AccountRefreshCoordinator(
                    store, new UsageService(idleApi, () => now), new ProviderLogin(idleApi), statuses, CancellationToken.None,
                    (_, _) => { }, () => { }, clock: () => now);

                await coordinator.RefreshAsync(force: true);
                Check(coordinator.HasRenewLock(idleAccount.Id), "RenewAsync must populate renewLocks for the account");
                var idleSem = coordinator.GetRenewSemaphoreForTest(idleAccount.Id);
                Check(idleSem is not null, "Expected SemaphoreSlim for renewed account");

                store.Remove(idleAccount.Id);
                coordinator.CancelAccount(idleAccount.Id);
                Check(!coordinator.HasRenewLock(idleAccount.Id), "CancelAccount must remove idle account from renewLocks");
                var disposed = false;
                try { idleSem!.Wait(0); }
                catch (ObjectDisposedException) { disposed = true; }
                Check(disposed, "CancelAccount must dispose idle account's SemaphoreSlim");
            }

            // Case 2: In-flight holder + waiting caller complete/cancel without ObjectDisposedException,
            // and the SemaphoreSlim is disposed once the last caller exits.
            var activeAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Active Cancel",
                new Credential("claude-active-1", "claude-active-r1", now.AddMinutes(1)));
            store.Add(activeAccount);

            var tokenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseToken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var activeApi = new Api(new AsyncHandler(async (req, _) =>
            {
                if (req.RequestUri!.Host == "platform.claude.com" && req.RequestUri.AbsolutePath == "/v1/oauth/token")
                {
                    tokenStarted.TrySetResult();
                    await releaseToken.Task;
                    return Ok("""{"access_token":"claude-active-2","refresh_token":"claude-active-r2","expires_in":3600}""");
                }
                if (req.RequestUri.PathAndQuery.Contains("cedar_ember")) return Ok(ClaudeGrantsFixture);
                return Ok(ClaudeFixture);
            }));

            var activeStatuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var activeCoordinator = new AccountRefreshCoordinator(
                store, new UsageService(activeApi, () => now), new ProviderLogin(activeApi), activeStatuses, CancellationToken.None,
                (_, _) => { }, () => { }, clock: () => now);

            var holderTask = activeCoordinator.RenewAsync(activeAccount, CancellationToken.None);
            await tokenStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var waiterTask = activeCoordinator.RenewAsync(activeAccount, CancellationToken.None);
            using var canceledWaiterCts = new CancellationTokenSource();
            var canceledWaiterTask = activeCoordinator.RenewAsync(activeAccount, canceledWaiterCts.Token);
            await Task.Delay(50);

            var activeSem = activeCoordinator.GetRenewSemaphoreForTest(activeAccount.Id);
            Check(activeSem is not null, "Expected active SemaphoreSlim while RenewAsync is in flight");

            store.Remove(activeAccount.Id);
            activeCoordinator.CancelAccount(activeAccount.Id);
            Check(!activeCoordinator.HasRenewLock(activeAccount.Id), "CancelAccount must remove active account from renewLocks immediately");

            // Must NOT be disposed while holder and waiters are still active.
            Check(activeSem!.CurrentCount == 0, "SemaphoreSlim must stay alive while in-flight callers remain");

            canceledWaiterCts.Cancel();
            var waiterCanceled = false;
            try { await canceledWaiterTask; }
            catch (OperationCanceledException) { waiterCanceled = true; }
            Check(waiterCanceled, "Canceled waiter must throw OperationCanceledException without ObjectDisposedException");
            Check(activeSem.CurrentCount == 0, "SemaphoreSlim must remain alive while holder and second waiter remain");

            releaseToken.TrySetResult();
            await Task.WhenAll(holderTask, waiterTask);

            var activeDisposed = false;
            try { activeSem.Wait(0); }
            catch (ObjectDisposedException) { activeDisposed = true; }
            Check(activeDisposed, "SemaphoreSlim must be disposed after the last in-flight RenewAsync caller exits");
        }
    }

    private static async Task CredentialExpiryCallbackChecks(string directory)
    {
        // Primary re-auth error invokes onAuthError on UI context; transient 429/500/offline errors do not invoke it
        // and do not reset an active expiry episode; a fresh snapshot clears the episode; secondary refresh 401 also invokes it.
        await SingleThreadedContext.RunAsync(async uiThreadId =>
        {
            var store = new AccountStore(directory);
            store.Edit(s => { s.CredentialExpiryAlerts = true; s.Display.Language = AppLanguage.En; });
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "work@private.example", new Credential("claude-tok"));
            store.Add(account);

            var mode = "401";
            using var api = new Api(new AsyncHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path.Contains("profile", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(mode == "secondary-401"
                        ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                        : Ok(ClaudeProfileFixture));
                }
                if (req.RequestUri.PathAndQuery.Contains("cedar_ember", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(Ok(ClaudeGrantsFixture));
                return mode switch
                {
                    "401" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)),
                    "429" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
                    "500" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                    "offline" => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError, "offline")),
                    _ => Task.FromResult(Ok(ClaudeFixture))
                };
            }));

            var tracker = new UsageAlertTracker();
            var emitted = new List<UsageAlert>();
            var authErrorCalls = 0;
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var now = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
                (acc, snap) => tracker.Evaluate(store, acc, snap, now),
                () => { },
                clock: () => now,
                offlineRetryDelay: TimeSpan.Zero,
                onAuthError: acc =>
                {
                    Check(Environment.CurrentManagedThreadId == uiThreadId, "onAuthError must run on UI context");
                    authErrorCalls++;
                    if (tracker.EvaluateCredentialExpiry(store, acc) is { } alert)
                        emitted.Add(alert);
                });

            // 1. Primary 401 -> invokes onAuthError and emits once.
            await coordinator.RefreshAsync(force: true);
            Check(authErrorCalls == 1 && emitted.Count == 1 && statuses[account.Id].NeedsReauth,
                "Primary 401 must invoke onAuthError and emit one credential expiry alert");

            // 2. Repeated primary 401 -> invokes onAuthError, deduplicated by tracker.
            await coordinator.RefreshAsync(force: true);
            Check(authErrorCalls == 2 && emitted.Count == 1,
                "Repeated 401 in same episode must not emit duplicate alert");

            // 3. Transient 500, offline, and 429 must NOT invoke onAuthError and must NOT reset episode.
            mode = "500";
            await coordinator.RefreshAsync(force: true);
            Check(authErrorCalls == 2 && !statuses[account.Id].NeedsReauth, "HTTP 500 must not invoke onAuthError");

            mode = "offline";
            await coordinator.RefreshAsync(force: true);
            Check(authErrorCalls == 2 && !statuses[account.Id].NeedsReauth, "Offline error must not invoke onAuthError");

            mode = "429";
            await coordinator.RefreshAsync(force: true);
            Check(authErrorCalls == 2 && !statuses[account.Id].NeedsReauth, "HTTP 429 must not invoke onAuthError");

            // Advance past 429 backoff and fail with 401 again -> still same episode (no fresh snapshot yet).
            now = now.AddHours(2);
            mode = "401";
            await coordinator.RefreshAsync(force: true);
            Check(authErrorCalls == 3 && emitted.Count == 1,
                "Transient errors must not reset an active credential expiry episode");

            // 4. Fresh primary snapshot clears the episode.
            mode = "ok";
            await coordinator.RefreshAsync(force: true);
            Check(!statuses[account.Id].NeedsReauth, "Fresh snapshot must clear NeedsReauth");

            // 5. Secondary refresh 401 invokes onAuthError on UI context and emits for the new episode.
            now = now.AddHours(2);
            mode = "secondary-401";
            await coordinator.RefreshSecondaryAsync();
            Check(authErrorCalls == 4 && emitted.Count == 2 && statuses[account.Id].NeedsReauth,
                "Secondary refresh 401 must invoke onAuthError on UI context and emit alert for new episode");
        });
    }

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }

    private sealed class AsyncBarrier(int participants)
    {
        private int count;
        private readonly TaskCompletionSource full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Arrivals => Volatile.Read(ref count);

        public async Task SignalAndWaitAsync(CancellationToken ct, int timeoutMs = 5000)
        {
            if (Interlocked.Increment(ref count) >= participants)
                full.TrySetResult();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            try { await full.Task.WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Barrier timed out waiting for {participants} concurrent callers (only {Arrivals} arrived).");
            }
        }

        public async Task WaitUntilFullAsync(int timeoutMs = 5000)
        {
            using var timeout = new CancellationTokenSource(timeoutMs);
            await full.Task.WaitAsync(timeout.Token);
        }
    }

    private sealed class SingleThreadedContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try { queue.Add((d, state)); }
            catch (InvalidOperationException) when (queue.IsAddingCompleted) { }
        }

        public static Task RunAsync(Func<int, Task> body, bool sta = false)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var ctx = new SingleThreadedContext();
                SetSynchronizationContext(ctx);
                var uiThreadId = Environment.CurrentManagedThreadId;
                Task task;
                try { task = body(uiThreadId); }
                catch (Exception ex) { tcs.SetException(ex); return; }
                task.ContinueWith(_ => ctx.queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (callback, state) in ctx.queue.GetConsumingEnumerable())
                    callback(state);
                try { task.GetAwaiter().GetResult(); tcs.SetResult(); }
                catch (Exception ex) { tcs.SetException(ex); }
            })
            { IsBackground = true, Name = "TestUiThread" };
            if (sta && OperatingSystem.IsWindows())
                thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }
    }
}
