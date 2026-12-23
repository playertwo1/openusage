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

    public static void Run()
    {
        MapperChecks();
        LoginScopeCheckAsync().GetAwaiter().GetResult();
        ClaimChecksAsync().GetAwaiter().GetResult();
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
        public string Fetch = Grants(Grant("g_session", 1, 3, "\"type\":\"session\"") + "," + Grant("g_weekly", 1, 9, "\"type\":\"weekly\""));
        public Func<HttpRequestMessage, string, Task<HttpResponseMessage>> OnPost = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"result\":\"reset\"}"));
        public Api Api() => new(new Reply((request, body) =>
        {
            if (request.Method == HttpMethod.Post) { lock (Posts) Posts.Add((request.RequestUri!.ToString(), body)); return OnPost(request, body); }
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
        server ??= new Server();
        var api = server.Api();
        var directory = Path.Combine(Path.GetTempPath(), "openusage-reset-" + Guid.NewGuid().ToString("N"));
        var store = new AccountStore(directory);
        var extras = kind == ProviderKind.Claude
            ? new Dictionary<string, string> { ["account_identity"] = "acct-1/org-1" }
            : new Dictionary<string, string> { ["chatgpt_account_id"] = "gpt-1" };
        var account = new Account(Guid.NewGuid(), kind, "test", new Credential("token", "refresh", Now.AddHours(8), extras));
        store.Add(account);
        var service = new ResetClaimService(api, new UsageService(api, () => Now), new ProviderLogin(api), store, () => Now);
        return (service, account, server, api);
    }

    private static ResetItem Item(string grantId, ResetKind kind = ResetKind.Session) =>
        new("claude:" + grantId + ":1", kind, UsageMappers.ResetTitle(kind), "Refills", Now.AddDays(3), true, GrantId: grantId);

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
            Check(outcome.Status == ResetClaimStatus.Refused && outcome.Message.Contains("add it again") && server.Posts.Count == 1, "401 is a refusal that points at re-adding the account");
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
        }
    }
}
