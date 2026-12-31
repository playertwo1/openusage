using System.Net;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class ResetClaimChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("ResetClaim: " + message);
    }

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    private sealed class Reply(Func<HttpRequestMessage, string, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return await handle(request, body);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };
    private static string Date(int days) => Now.AddDays(days).ToString("O");

    private static string Grants(string grants, string next = "g_session", bool eligible = true) =>
        $"{{\"cedar_ember\":{{\"eligible\":{(eligible ? "true" : "false")},\"next_grant_id\":\"{next}\",\"grants\":[{grants}]}}}}";

    private static string Grant(string id, int left, int days, string extra) =>
        $"{{\"id\":\"{id}\",\"resets_left\":{left},\"ends_at\":\"{Date(days)}\",\"usable_now\":true,{extra}}}";

    private static readonly List<string> TempDirectories = [];

    public static void Run()
    {
        try
        {
            MapperChecks();
            LoginScopeCheckAsync().GetAwaiter().GetResult();
            RefreshScopeFallbackCheckAsync().GetAwaiter().GetResult();
            ClaimChecksAsync().GetAwaiter().GetResult();
            ExtraClaimChecksAsync().GetAwaiter().GetResult();
        }
        finally
        {
            string[] directories;
            lock (TempDirectories) directories = [.. TempDirectories];
            foreach (var directory in directories)
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }
    }

    private static void MapperChecks()
    {
        // Empty list, ineligible account and expired grants leave nothing to list.
        Check(UsageMappers.ClaudeResets(J("{}"), Now).Count == 0, "no cedar_ember block lists nothing");
        Check(UsageMappers.ClaudeResets(J(Grants("")), Now).Count == 0, "empty grants list nothing");
        Check(UsageMappers.ClaudeResets(J(Grants(Grant("g_session", 1, 3, "\"type\":\"session\""), eligible: false)), Now).Count == 0, "ineligible account lists nothing");
        var expired = Grants(Grant("g_old", 2, -1, "\"type\":\"session\"") + "," + Grant("g_zero", 0, 5, "\"type\":\"session\""));
        Check(UsageMappers.ClaudeResets(J(expired), Now).Count == 0, "expired grants and grants with no reset left are filtered");
        Check(UsageMappers.CodexResets(J("{\"credits\":[]}"), Now).Count == 0, "empty Codex credit list");
        Check(UsageMappers.CodexResets(J($"{{\"credits\":[{{\"id\":\"c1\",\"status\":\"available\",\"expires_at\":\"{Date(-1)}\"}}]}}"), Now).Count == 0, "expired Codex credit filtered");

        // Kinds and ordering by expiry.
        var mixed = Grants(string.Join(",",
            Grant("g_other", 1, 40, "\"clears\":[\"mystery_window\"]"),
            Grant("g_fable", 1, 10, "\"type\":\"session\",\"gives_back_weekly\":true,\"clears\":[\"five_hour\",\"seven_day_overage_included\"]"),
            Grant("g_full", 1, 30, "\"clears\":[\"five_hour\",\"seven_day\"]"),
            Grant("g_weekly", 2, 20, "\"type\":\"weekly\",\"paused\":true"),
            Grant("g_session", 1, 5, "\"clears\":[\"five_hour\"]")));
        var items = UsageMappers.ClaudeResets(J(mixed), Now);
        Check(items.Count == 6, "one item per reset left (6, got " + items.Count + ")");
        Check(items.Select(i => i.GrantId).SequenceEqual(["g_session", "g_fable", "g_weekly", "g_weekly", "g_full", "g_other"]), "ordered by expiry");
        Check(items.Select(i => i.Kind).SequenceEqual([ResetKind.Session, ResetKind.Fable, ResetKind.Weekly, ResetKind.Weekly, ResetKind.FullReset, ResetKind.Other]), "Session, Fable, Weekly, Full Reset and Other classified");
        Check(items[1].Title == "Fable" && items[1].RefillsDescription.Contains("Fable"), "a Fable reset says it refills Fable");
        Check(items[0].Title == "Session" && items[4].Title == "Full Reset", "titles by kind");
        Check(items[0].UsableNow && !items[2].UsableNow, "a paused grant is not usable now");
        Check(items.Select(i => i.Id).Distinct().Count() == items.Count, "ids are unique");

        // Codex lists every credit as a Full Reset, soonest first, skipping non-available ones.
        var codex = UsageMappers.CodexResets(J($"{{\"credits\":[{{\"id\":\"b\",\"expires_at\":\"{Date(9)}\"}},{{\"id\":\"a\",\"status\":\"available\",\"expires_at\":\"{Date(2)}\",\"reset_type\":\"future_kind\"}},{{\"id\":\"used\",\"status\":\"redeemed\",\"expires_at\":\"{Date(1)}\"}}]}}"), Now);
        Check(codex.Count == 2 && codex[0].RecordId == "a" && codex[1].RecordId == "b" && codex.All(i => i.Kind == ResetKind.FullReset), "Codex credits are Full Resets ordered by expiry");

        // The mappers hand the list to the snapshot.
        var snapshot = UsageMappers.Claude(J("{\"five_hour\":{\"utilization\":10}}"), null, J(mixed), Now);
        Check(snapshot.Resets is { Count: 6 }, "Claude snapshot carries the resets");
        var codexSnapshot = UsageMappers.Codex(J("{\"rate_limit\":{\"primary_window\":{\"used_percent\":1,\"limit_window_seconds\":18000}}}"), Now, J($"{{\"credits\":[{{\"id\":\"a\",\"expires_at\":\"{Date(2)}\"}}]}}"));
        Check(codexSnapshot.Resets is { Count: 1 }, "Codex snapshot carries the resets");
        Check(UsageMappers.Copilot(J("{\"quota_snapshots\":{\"chat\":{\"entitlement\":10,\"remaining\":5}}}")).Resets is null, "providers without resets keep Resets null");
    }

    private static async Task LoginScopeCheckAsync()
    {
        string? authorizeUrl = null;
        using var api = new Api(new Reply((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/v1/oauth/token" => Json(HttpStatusCode.OK, "{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":3600}"),
            "/api/oauth/profile" => Json(HttpStatusCode.OK, "{\"account\":{\"email\":\"c@example.com\",\"uuid\":\"u1\"}}"),
            _ => throw new Exception("Unexpected request " + request.RequestUri)
        })));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await new ProviderLogin(api).SignInAsync(ProviderKind.Claude, (prompt, _) =>
        {
            authorizeUrl = prompt.Url;
            return Task.FromResult<string?>("code#" + ProviderLogin.Query(new Uri(prompt.Url!).Query)["state"]);
        }, timeout.Token);
        var scope = ProviderLogin.Query(new Uri(authorizeUrl!).Query)["scope"];
        Check(scope.Split(' ').Contains("user:inference") && scope.Split(' ').Contains("user:profile"), "Claude authorize URL asks for user:profile and user:inference");
        Check(ProviderLogin.ClaudeScopes == "user:profile user:inference", "Claude scope constant");
    }

    private sealed class Server
    {
        public readonly List<(string Url, string Body)> Posts = [];
        public readonly List<string?> PostAuth = [];
        public int TokenCalls;
        public string Fetch = Grants(Grant("g_session", 1, 3, "\"type\":\"session\"") + "," + Grant("g_weekly", 1, 9, "\"type\":\"weekly\""));
        public Func<HttpRequestMessage, string, Task<HttpResponseMessage>> OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"reset\"}"));
        public Api Api() => new(new Reply((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/oauth/token")
            {
                var n = Interlocked.Increment(ref TokenCalls);
                return Task.FromResult(Json(HttpStatusCode.OK, $"{{\"access_token\":\"new-{n}\",\"refresh_token\":\"refresh-{n}\",\"expires_in\":315360000}}"));
            }
            if (request.Method == HttpMethod.Post)
            {
                lock (Posts) { Posts.Add((request.RequestUri!.ToString(), body)); PostAuth.Add(request.Headers.Authorization?.Parameter); }
                return OnPost(request, body);
            }
            return Task.FromResult(request.RequestUri!.Host switch
            {
                "api.anthropic.com" => Json(HttpStatusCode.OK, Fetch),
                "chatgpt.com" => Json(HttpStatusCode.OK, Fetch),
                _ => throw new Exception("Unexpected request " + request.RequestUri)
            });
        }));
    }

    private static (ResetClaimService Service, Account Account, Server Server, Api Api) Setup(ProviderKind kind, Server? server = null)
    {
        var (service, account, srv, api, _, _) = SetupFull(kind, server);
        return (service, account, srv, api);
    }

    private static (ResetClaimService Service, Account Account, Server Server, Api Api, AccountStore Store, UsageService Usage) SetupFull(
        ProviderKind kind, Server? server = null, bool expired = false)
    {
        server ??= new Server();
        var api = server.Api();
        var directory = Path.Combine(Path.GetTempPath(), "openusage-reset-" + Guid.NewGuid().ToString("N"));
        lock (TempDirectories) TempDirectories.Add(directory);
        var store = new AccountStore(directory);
        var extras = kind == ProviderKind.Claude
            ? new Dictionary<string, string> { ["account_identity"] = "acct-1/org-1" }
            : new Dictionary<string, string> { ["chatgpt_account_id"] = "gpt-1" };
        var account = new Account(Guid.NewGuid(), kind, "test", new Credential("token", "refresh", expired ? Now.AddMinutes(-1) : Now.AddHours(8), extras));
        store.Add(account);
        var usage = new UsageService(api, () => Now);
        var service = new ResetClaimService(api, usage, new ProviderLogin(api), store, () => Now);
        return (service, account, server, api, store, usage);
    }

    private static ResetItem Item(string grantId, ResetKind kind = ResetKind.Session) =>
        new("claude:" + grantId + ":1", kind, UsageMappers.ResetTitle(kind), "Refills", Now.AddDays(3), true, GrantId: grantId);

    private static async Task RefreshScopeFallbackCheckAsync()
    {
        var bodies = new List<string>();
        using var api = new Api(new Reply((request, body) =>
        {
            Check(request.RequestUri!.AbsolutePath == "/v1/oauth/token", "only the token endpoint is called");
            lock (bodies) bodies.Add(body);
            return Task.FromResult(bodies.Count == 1
                ? Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_scope\"}")
                : Json(HttpStatusCode.OK, "{\"access_token\":\"a2\",\"refresh_token\":\"r2\",\"expires_in\":3600}"));
        }));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var renewed = await new ProviderLogin(api).RefreshAsync(ProviderKind.Claude, new Credential("old", "r1", Now.AddMinutes(-1), null), timeout.Token);
        Check(renewed.AccessToken == "a2" && bodies.Count == 2, "invalid_scope on refresh retries once");
        Check(J(bodies[0])["scope"].Text() == "user:profile user:inference", "first refresh asks for both scopes");
        Check(J(bodies[1])["scope"].Text() == "user:profile" && J(bodies[1])["refresh_token"].Text() == "r1", "the retry asks for user:profile alone with the same refresh token");
    }

    private static async Task ExtraClaimChecksAsync()
    {
        // A1: a cancelled POST keeps its request id, and the next attempt replays exactly that id.
        {
            var (service, account, server, api, _, _) = SetupFull(ProviderKind.Claude);
            using var _a = api;
            using var cts = new CancellationTokenSource();
            server.OnPost = (_, _) => { cts.Cancel(); throw new OperationCanceledException(cts.Token); };
            var cancelled = false;
            try { await service.ClaimAsync(account, Item("g_session"), "req-a", cts.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && server.Posts.Count == 1, "a cancelled claim propagates the cancellation after one POST");
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"already_used\"}"));
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-b");
            Check(server.Posts.Count == 2 && J(server.Posts[1].Body)["request_id"].Text() == "req-a", "the attempt after a cancelled POST replays the same request id");
            Check(outcome.Status == ResetClaimStatus.Claimed, "already_used counts as claimed");
            await service.ClaimAsync(account, Item("g_session"), "req-c");
            Check(J(server.Posts[2].Body)["request_id"].Text() == "req-c", "a definite answer ends the unsettled request id");
        }
        // A2: after a claim the cached reset list is dropped, so the next read shows the new state.
        {
            var cedar = Grants(Grant("g_session", 1, 3, "\"type\":\"session\""));
            var server = new Server { Fetch = "{\"five_hour\":{\"utilization\":10},\"cedar_ember\":" + cedar[("{\"cedar_ember\":".Length)..] };
            var (service, account, _, api, _, usage) = SetupFull(ProviderKind.Claude, server);
            using var _a = api;
            var before = await usage.FetchAsync(ProviderKind.Claude, account.Credential, force: true, accountId: account.Id);
            Check(before.Resets is { Count: 1 }, "the list shows the reset before the claim");
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(outcome.Status == ResetClaimStatus.Claimed, "claim succeeds");
            server.Fetch = "{\"five_hour\":{\"utilization\":10},\"cedar_ember\":{\"eligible\":true,\"next_grant_id\":\"\",\"grants\":[]}}";
            var after = await usage.FetchAsync(ProviderKind.Claude, account.Credential, force: true, accountId: account.Id);
            Check(after.Resets is null or { Count: 0 }, "InvalidateResetCache forces a new read: the list shows 0 resets after the claim");
        }
        // A3: a second claim with the old Account reads the rotated credential from the store and never refreshes twice.
        {
            var (service, account, server, api, store, _) = SetupFull(ProviderKind.Claude, expired: true);
            using var _a = api;
            await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(server.TokenCalls == 1 && server.PostAuth[0] == "new-1", "the first claim refreshes once and uses the new token");
            var stored = store.State.Accounts.First(a => a.Id == account.Id).Credential;
            Check(stored.AccessToken == "new-1" && stored.RefreshToken == "refresh-1", "the rotated credential is stored");
            await service.ClaimAsync(account, Item("g_session"), "req-2");
            Check(server.TokenCalls == 1, "the stale Account never triggers a second refresh with the used refresh token");
            Check(server.PostAuth[1] == "new-1", "the second claim uses the credential from the store");
        }
        // A4: ResetClaimService delegates token renewal to the optional renewCredential callback when expired,
        // skips it when fresh, and preserves concurrently re-authenticated credentials in standalone mode.
        {
            var (service, account, server, api, store, usage) = SetupFull(ProviderKind.Claude, expired: true);
            using var _a = api;
            var callbackCalls = 0;
            var coordinated = new ResetClaimService(api, usage, new ProviderLogin(api), store, () => Now, (acc, _) =>
            {
                callbackCalls++;
                var renewed = acc.Credential with { AccessToken = "via-callback", RefreshToken = "refresh-cb", ExpiresAt = Now.AddHours(8) };
                store.UpdateCredential(acc.Id, acc.Kind, renewed);
                return Task.FromResult(renewed);
            });
            var outcome = await coordinated.ClaimAsync(account, Item("g_session"), "req-cb-1");
            Check(outcome.Status == ResetClaimStatus.Claimed && callbackCalls == 1 && server.TokenCalls == 0,
                "optional renewCredential callback handles expired renewal without direct login.RefreshAsync");
            Check(server.PostAuth[0] == "via-callback", "claim uses token returned by renewCredential callback");
            var second = await coordinated.ClaimAsync(account, Item("g_session"), "req-cb-2");
            Check(second.Status == ResetClaimStatus.Claimed && callbackCalls == 1,
                "fresh credential skips renewCredential callback");
        }
        {
            var directory = Path.Combine(Path.GetTempPath(), "openusage-reset-reauth-" + Guid.NewGuid().ToString("N"));
            lock (TempDirectories) TempDirectories.Add(directory);
            var store = new AccountStore(directory);
            var extras = new Dictionary<string, string> { ["account_identity"] = "acct-1/org-1" };
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "test", new Credential("stale", "r-stale", Now.AddMinutes(-1), extras));
            store.Add(account);
            var postAuth = "";
            using var api = new Api(new Reply((request, _) =>
            {
                if (request.RequestUri!.AbsolutePath == "/v1/oauth/token")
                {
                    store.UpdateCredential(account.Id, ProviderKind.Claude, new Credential("reauthed", "r-reauthed", Now.AddHours(8), extras));
                    return Task.FromResult(Json(HttpStatusCode.OK, "{\"access_token\":\"from-stale\",\"refresh_token\":\"r-stale-2\",\"expires_in\":3600}"));
                }
                if (request.Method == HttpMethod.Post)
                {
                    postAuth = request.Headers.Authorization?.Parameter ?? "";
                    return Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"reset\"}"));
                }
                return Task.FromResult(Json(HttpStatusCode.OK, Grants(Grant("g_session", 1, 3, "\"type\":\"session\""))));
            }));
            var usage = new UsageService(api, () => Now);
            var service = new ResetClaimService(api, usage, new ProviderLogin(api), store, () => Now);
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-reauth-standalone");
            Check(outcome.Status == ResetClaimStatus.Claimed && postAuth == "reauthed",
                "standalone ResetClaimService uses concurrently re-authenticated credential");
            var persisted = store.State.Accounts.Single(a => a.Id == account.Id).Credential;
            Check(persisted.AccessToken == "reauthed" && persisted.RefreshToken == "r-reauthed",
                "standalone ResetClaimService does not overwrite concurrently re-authenticated credential");
        }
        // M5: HTTP 200 with an unknown result or a body that isn't an object is Ambiguous and keeps the request id.
        var odd = new (string Name, string Body)[] { ("unknown result", "{\"result\":\"brand_new_state\"}"), ("body that isn't JSON", "ok"), ("JSON string body", "\"ok\"") };
        foreach (var (name, body) in odd)
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _a = api;
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, body));
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-a");
            Check(outcome.Status == ResetClaimStatus.Ambiguous && outcome.ShouldRefresh, name + " is Ambiguous with a refresh");
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"reset\"}"));
            await service.ClaimAsync(account, Item("g_session"), "req-b");
            Check(server.Posts.Count == 2 && J(server.Posts[1].Body)["request_id"].Text() == "req-a", name + " keeps the request id for the next attempt");
        }
    }

    private static async Task ClaimChecksAsync()
    {
        // The reset vanished: the re-fetch aborts and nothing is posted.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            server.Fetch = Grants("");
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(outcome.Status == ResetClaimStatus.Refused && outcome.ShouldRefresh, "vanished reset is refused with a refresh");
            Check(server.Posts.Count == 0, "no POST when the reset is gone");
            server.Fetch = Grants(Grant("g_session", 1, -2, "\"type\":\"session\""));
            outcome = await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(outcome.Status == ResetClaimStatus.Refused && server.Posts.Count == 0, "expired reset is refused without a POST");
        }
        // An unusable grant is refused before any POST too.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            server.Fetch = Grants("{\"id\":\"g_session\",\"resets_left\":1,\"ends_at\":\"" + Date(3) + "\",\"usable_now\":false,\"type\":\"session\"}");
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(outcome.Status == ResetClaimStatus.Refused && server.Posts.Count == 0, "a reset that isn't usable now is refused without a POST");
        }
        // Success: exactly one POST to the organization's endpoint, with the grant and request id.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(outcome.Status == ResetClaimStatus.Claimed && outcome.ShouldRefresh, "claim succeeds with a refresh");
            Check(server.Posts.Count == 1, "success sends exactly one POST");
            var (url, body) = server.Posts[0];
            Check(url == "https://api.anthropic.com/api/organizations/org-1/reset_rate_limits", "claim URL names the organization");
            var sent = J(body);
            Check(sent["program"].Text() == "cedar_ember" && sent["grant_id"].Text() == "g_session" && sent["request_id"].Text() == "req-1", "claim body");
        }
        // A malformed request id never reaches the network.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            var outcome = await service.ClaimAsync(account, Item("g_session"), "bad id!");
            Check(outcome.Status == ResetClaimStatus.Refused && server.Posts.Count == 0, "malformed request id is refused without a POST");
        }
        // Timeout, 502 and network error: Ambiguous after exactly one POST, and a repeat replays the request id.
        var failures = new (string Name, Func<HttpRequestMessage, string, Task<HttpResponseMessage>> Fail)[]
        {
            ("timeout", (_, _) => throw new TaskCanceledException("timed out", new TimeoutException())),
            ("502", (_, _) => Task.FromResult(Json(HttpStatusCode.BadGateway, "{}"))),
            ("network error", (_, _) => throw new HttpRequestException("connection reset")),
            ("unconfirmed result", (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"reset_unconfirmed\"}")))
        };
        foreach (var (name, fail) in failures)
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            server.OnPost = fail;
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-a");
            Check(outcome.Status == ResetClaimStatus.Ambiguous && outcome.ShouldRefresh, name + " is Ambiguous with a refresh");
            Check(server.Posts.Count == 1, name + " sends exactly one POST (no automatic retry), got " + server.Posts.Count);
            await service.ClaimAsync(account, Item("g_session"), "req-b");
            Check(server.Posts.Count == 2 && J(server.Posts[1].Body)["request_id"].Text() == "req-a", name + ": a later confirmed claim replays the unsettled request id");
        }
        // 401 after the sign-in was renewed: a refusal naming the remedy, never an expired session.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.Unauthorized, "{}"));
            var outcome = await service.ClaimAsync(account, Item("g_session"), "req-1");
            Check(outcome.Status == ResetClaimStatus.Refused && outcome.Message.Contains("Sign In Again") && !outcome.Message.Contains("Remove the account") && server.Posts.Count == 1, "401 is a refusal that points at Sign In Again, not at re-adding the account");
        }
        // not_next_grant names the reset to use first.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"not_next_grant\"}"));
            var outcome = await service.ClaimAsync(account, Item("g_weekly", ResetKind.Weekly), "req-1");
            Check(outcome.Status == ResetClaimStatus.Refused && outcome.ShouldRefresh && outcome.Message.Contains("Session"), "not_next_grant names the reset to use first: " + outcome.Message);
            Check(server.Posts.Count == 1, "not_next_grant sent one POST");
        }
        // ChatGPT: success, vanished credit and ambiguity.
        {
            var credits = $"{{\"credits\":[{{\"id\":\"cr1\",\"status\":\"available\",\"expires_at\":\"{Date(4)}\"}}]}}";
            var item = new ResetItem("codex:cr1", ResetKind.FullReset, "Full Reset", "Refills all your limits", Now.AddDays(4), true, RecordId: "cr1");
            var server = new Server { Fetch = credits, OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"code\":\"reset\"}")) };
            var (service, account, _, api) = Setup(ProviderKind.Codex, server);
            using var _ = api;
            var outcome = await service.ClaimAsync(account, item, "req-1");
            Check(outcome.Status == ResetClaimStatus.Claimed && outcome.ShouldRefresh && server.Posts.Count == 1, "Codex claim succeeds with one POST");
            Check(J(server.Posts[0].Body)["credit_id"].Text() == "cr1" && J(server.Posts[0].Body)["redeem_request_id"].Text() == "req-1", "Codex claim body");
            server.Fetch = "{\"credits\":[]}";
            server.Posts.Clear();
            outcome = await service.ClaimAsync(account, item, "req-2");
            Check(outcome.Status == ResetClaimStatus.Refused && outcome.ShouldRefresh && server.Posts.Count == 0, "Codex credit that vanished is refused without a POST");
            server.Fetch = credits;
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.BadGateway, "{}"));
            outcome = await service.ClaimAsync(account, item, "req-3");
            Check(outcome.Status == ResetClaimStatus.Ambiguous && server.Posts.Count == 1, "Codex 502 is Ambiguous after one POST");
            server.OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"code\":\"mystery_code\"}"));
            outcome = await service.ClaimAsync(account, item, "req-4");
            Check(outcome.Status == ResetClaimStatus.Ambiguous && J(server.Posts[1].Body)["redeem_request_id"].Text() == "req-3", "Codex unknown HTTP 200 is Ambiguous and replays unsettled requestId");
        }
        // N4: 502 -> 429 -> third attempt must preserve the original request id A, A, A.
        {
            var (service, account, server, api) = Setup(ProviderKind.Claude);
            using var _ = api;
            var step = 0;
            server.OnPost = (_, _) =>
            {
                step++;
                return Task.FromResult(step switch
                {
                    1 => Json(HttpStatusCode.BadGateway, "{}"),
                    2 => Json(HttpStatusCode.TooManyRequests, "{}"),
                    _ => Json(HttpStatusCode.OK, "{\"result\":\"already_used\"}")
                });
            };
            var first = await service.ClaimAsync(account, Item("g_session"), "req-A");
            var second = await service.ClaimAsync(account, Item("g_session"), "req-B");
            var third = await service.ClaimAsync(account, Item("g_session"), "req-C");
            Check(first.Status == ResetClaimStatus.Ambiguous && second.Status == ResetClaimStatus.Refused && third.Status == ResetClaimStatus.Claimed, "N4 sequence statuses");
            Check(server.Posts.Count == 3
                && J(server.Posts[0].Body)["request_id"].Text() == "req-A"
                && J(server.Posts[1].Body)["request_id"].Text() == "req-A"
                && J(server.Posts[2].Body)["request_id"].Text() == "req-A", "N4: 4xx on replay must never discard unsettled request_id");
        }
        // N2, N5 & N6: follow-up refresh error must not overwrite Claimed status or restore spent row; pt-BR localization; MiniWidget badges.
        {
            Exception? staError = null;
            var sta = new Thread(() =>
            {
                try
                {
                    var acct = new Account(Guid.NewGuid(), ProviderKind.Claude, "Pt", new Credential("tok"));
                    var spent = Item("g_session");
                    var other = Item("g_weekly", ResetKind.Weekly);
                    using var form = new ResetDetailForm(acct, [spent, other], new DisplayPreferences { Language = AppLanguage.PtBr },
                        (_, _, _) => Task.FromResult(new ResetClaimOutcome(ResetClaimStatus.Claimed, "Reset claimed. Enjoy!", true)),
                        () => Task.FromException<IReadOnlyList<ResetItem>>(new HttpRequestException("offline after claim")));
                    var claimTask = form.RunClaimForTestAsync(spent);
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!claimTask.IsCompleted && DateTime.UtcNow < deadline)
                    {
                        System.Windows.Forms.Application.DoEvents();
                        Thread.Sleep(5);
                    }
                    claimTask.GetAwaiter().GetResult();
                    Check(form.StatusText == "Reset utilizado com sucesso!", "N2+N5: follow-up read failure must preserve Claimed message: " + form.StatusText);
                    Check(form.CurrentItems.Count == 1 && form.CurrentItems[0].Id == other.Id, "N2: spent item must be removed from list even if follow-up read fails");
                    Check(form.TranslateOutcome("The reset may still be going through. Check the list again before trying once more.").Contains("Confira a lista"), "N5: pt-BR ambiguous message");
                    var prevCulture = Thread.CurrentThread.CurrentUICulture;
                    try
                    {
                        Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
                        using var autoForm = new ResetDetailForm(acct, [], new DisplayPreferences { Language = AppLanguage.Auto },
                            (_, _, _) => Task.FromResult(new ResetClaimOutcome(ResetClaimStatus.Claimed, "Reset claimed. Enjoy!", true)));
                        Check(autoForm.TranslateOutcome("Reset claimed. Enjoy!") == "Reset utilizado com sucesso!", "N5: Auto language under pt-BR must translate outcome");
                    }
                    finally { Thread.CurrentThread.CurrentUICulture = prevCulture; }
                }
                catch (Exception ex) { staError = ex; }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (staError is not null) throw staError;
            var copilot = new Account(Guid.NewGuid(), ProviderKind.Copilot, "Cop", new Credential("t"));
            var amp = new Account(Guid.NewGuid(), ProviderKind.Amp, "Amp", new Credential("t"));
            var capy = new Account(Guid.NewGuid(), ProviderKind.Capy, "Cap", new Credential("t"));
            var all = new[] { copilot, amp, capy };
            Check(MiniRow.ShortName(copilot, all) == "Cp" && MiniRow.ShortName(amp, all) == "Am" && MiniRow.ShortName(capy, all) == "Cy", "N6: Copilot (Cp), Amp (Am) and Capy (Cy) must have distinct badges");
        }
        // N3: AccountRefreshCoordinator refreshes multiple target IDs in a single parallel pass.
        {
            var dir = Path.Combine(Path.GetTempPath(), "openusage-n3-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new AccountStore(dir);
                var a1 = new Account(Guid.NewGuid(), ProviderKind.Ollama, "O1", new Credential("k1"));
                var a2 = new Account(Guid.NewGuid(), ProviderKind.Ollama, "O2", new Credential("k2"));
                var a3 = new Account(Guid.NewGuid(), ProviderKind.Ollama, "O3", new Credential("k3"));
                store.Add(a1); store.Add(a2); store.Add(a3);
                var inFlight = 0; var maxInFlight = 0;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var api = new Api(new AsyncHandler(async req =>
                {
                    if (req.RequestUri!.AbsolutePath == "/api/balance")
                    {
                        var now = Interlocked.Increment(ref inFlight);
                        try
                        {
                            int prev;
                            while (now > (prev = Volatile.Read(ref maxInFlight)))
                                Interlocked.CompareExchange(ref maxInFlight, now, prev);
                            if (now >= 2) gate.TrySetResult();
                            await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        }
                        finally { Interlocked.Decrement(ref inFlight); }
                        return Json(HttpStatusCode.OK, """{"included":{"session":{"remaining_percent":80}}}""");
                    }
                    return Json(HttpStatusCode.OK, """{"plan":"pro"}""");
                }));
                var statuses = new System.Collections.Concurrent.ConcurrentDictionary<Guid, AccountStatus>();
                using var cts = new CancellationTokenSource();
                var coord = new AccountRefreshCoordinator(store, new UsageService(api), new ProviderLogin(api), statuses, cts.Token, (_, _) => { }, () => { });
                await coord.RefreshAsync(force: true, onlyAccountIds: new HashSet<Guid> { a1.Id, a2.Id });
                Check(maxInFlight >= 2 && statuses.ContainsKey(a1.Id) && statuses.ContainsKey(a2.Id) && !statuses.ContainsKey(a3.Id),
                    "N3: RefreshAsync(onlyAccountIds) must refresh target subset in parallel without touching excluded accounts");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
    }
}
