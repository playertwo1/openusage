using System.Net;
using System.Text;

namespace OpenUsage.Windows;

/// <summary>OpenCode Console sign-in and Go API key accounts side by side: key validation, entitlement errors, org headers, plan names and in-place key replacement.</summary>
public static class OpenCodeChecks
{
    private const string UsageFixture = """
        {"usage":{"rolling":{"percent":10,"resetsAt":"2027-01-01T00:00:00Z"},"weekly":{"percent":20,"resetsAt":"2027-01-02T00:00:00Z"},
         "monthly":{"percent":30,"resetsAt":"2027-01-03T00:00:00Z"}}}
        """;
    private const string UsageUrl = "https://opencode.ai/zen/go/v1/usage";
    private const string StatusUrl = "https://opencode.ai/console/api/go/status";

    private static void Check(bool condition, string message) { if (!condition) throw new Exception("OpenCode: " + message); }

    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    private static Credential Console(string token = "console-token", string org = "org-1") =>
        new(token, "refresh", DateTimeOffset.UtcNow.AddHours(1), new() { [Providers.OpenCodeOrgKey] = org, ["account_identity"] = "opencode:user:" + org });

    private static async Task RunAsync()
    {
        // Old accounts: a bare key stays a key, a Console sign-in is recognised by its workspace.
        var legacy = new Credential("legacy-go-key");
        Check(!legacy.IsOpenCodeConsole() && ProviderKind.OpenCode.UsesApiKey(legacy), "A saved key account must stay an API key account");
        Check(Console().IsOpenCodeConsole() && !ProviderKind.OpenCode.UsesApiKey(Console()), "A Console account must not be treated as a key");
        Check(ProviderKind.OpenRouter.UsesApiKey(new Credential("k")) && !ProviderKind.OpenRouter.OffersConsoleSignIn() && ProviderKind.OpenCode.OffersConsoleSignIn(), "Only OpenCode offers both methods");

        // Valid key: usage metrics, no org header, no plan lookup (an API key cannot read the plan).
        var ok = new Handler(request => request.RequestUri!.AbsoluteUri == UsageUrl ? Json(HttpStatusCode.OK, UsageFixture) : Json(HttpStatusCode.NotFound, "{}"));
        using (var api = new Api(ok))
        {
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.OpenCode, legacy);
            Check(snapshot.Metrics.Select(m => m.Label).SequenceEqual(["Session", "Weekly", "Monthly"]), "A valid key must return the three windows");
            Check(snapshot.Plan == "Go", "A key account keeps the Go plan label it always had");
            Check(ok.Requests.Count == 1 && Header(ok.Requests[0], "x-opencode-org-id") is null && ok.Requests[0].Headers.Authorization?.Parameter == "legacy-go-key",
                "A key read must send the key and no workspace header, and skip the plan lookup");
        }

        // Rejected key (401 and non-entitlement 403) asks for in-place replacement.
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            using var api = new Api(new Handler(_ => Json(status, """{"error":{"type":"AuthError"}}""")));
            ProviderException? rejected = null;
            try { await new UsageService(api).FetchAsync(ProviderKind.OpenCode, new Credential("bad-key")); }
            catch (ProviderException error) { rejected = error; }
            Check(rejected is { RequiresReauth: true }, $"A {(int)status} key must require reauth");
        }

        // Missing Go subscription: its own message, and not a reauth (replacing the key would not help).
        using (var api = new Api(new Handler(_ => Json(HttpStatusCode.Forbidden, """{"error":{"type":"EntitlementError","message":"no go"}}"""))))
        {
            ProviderException? entitlement = null;
            try { await new UsageService(api).FetchAsync(ProviderKind.OpenCode, new Credential("no-go-key")); }
            catch (ProviderException error) { entitlement = error; }
            Check(entitlement is { StatusCode: 403, RequiresReauth: false } && entitlement.Message.Contains("Subscription", StringComparison.OrdinalIgnoreCase),
                "EntitlementError must say there is no Go subscription and must not ask for a new key");
        }
        Check(UsageMappers.OpenCodeErrorType("""{"error":{"type":"EntitlementError"}}""") == "EntitlementError" && UsageMappers.OpenCodeErrorType("not json") is null && UsageMappers.OpenCodeErrorType(null) is null,
            "OpenCodeErrorType must read the error type and tolerate other bodies");

        // Console sign-in: workspace headers on usage and status, plan names mapped.
        foreach (var (product, plan) in new[] { ("go", "Go"), ("go-plus", "Go Plus"), ("go-teams", "Go Teams") })
        {
            var console = new Handler(request => request.RequestUri!.AbsoluteUri switch
            {
                UsageUrl => Json(HttpStatusCode.OK, UsageFixture),
                StatusUrl => Json(HttpStatusCode.OK, $$"""{"product":"{{product}}"}"""),
                _ => Json(HttpStatusCode.NotFound, "{}")
            });
            using var api = new Api(console);
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.OpenCode, Console());
            var usage = console.Requests.Single(r => r.RequestUri!.AbsoluteUri == UsageUrl);
            var status = console.Requests.Single(r => r.RequestUri!.AbsoluteUri == StatusUrl);
            Check(Header(usage, "x-opencode-org-id") == "org-1" && Header(usage, "x-org-id") is null && usage.Headers.Authorization?.Parameter == "console-token", "Console usage read must send x-opencode-org-id");
            Check(Header(status, "x-org-id") == "org-1" && Header(status, "x-opencode-org-id") is null, "Go status read must send x-org-id");
            Check(snapshot.Plan == plan && snapshot.Metrics.Count == 3, $"Console product {product} must map to {plan}");
        }
        Check(UsageMappers.OpenCodePlan(System.Text.Json.Nodes.JsonNode.Parse("""{"product":"enterprise"}""")) is null && UsageMappers.OpenCodePlan(null) is null, "An unknown product must name no plan");

        // A failing plan lookup keeps the caps and shows no plan.
        using (var api = new Api(new Handler(request => request.RequestUri!.AbsoluteUri == UsageUrl ? Json(HttpStatusCode.OK, UsageFixture) : Json(HttpStatusCode.InternalServerError, "{}"))))
        {
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.OpenCode, Console());
            Check(snapshot.Plan is null && snapshot.Metrics.Count == 3, "A failed plan read must keep the caps and drop the plan");
        }

        // A rejected Console token is an expired sign-in, not a key problem.
        using (var api = new Api(new Handler(_ => Json(HttpStatusCode.Unauthorized, "{}"))))
        {
            ProviderException? expired = null;
            try { await new UsageService(api).FetchAsync(ProviderKind.OpenCode, Console()); }
            catch (ProviderException error) { expired = error; }
            Check(expired is { RequiresReauth: true }, "A rejected Console token must require reauth");
        }

        // Console usage and plan status overlap in flight, and a failing usage call cancels an in-flight status call.
        {
            var usageStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var statusStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                if (request.RequestUri!.AbsoluteUri == UsageUrl)
                {
                    usageStarted.TrySetResult();
                    await statusStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    return Json(HttpStatusCode.OK, UsageFixture);
                }
                statusStarted.TrySetResult();
                await usageStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return Json(HttpStatusCode.OK, """{"product":"go"}""");
            }));
            var snapshot = await new UsageService(api).FetchAsync(ProviderKind.OpenCode, Console());
            Check(snapshot.Plan == "Go" && snapshot.Metrics.Count == 3, "OpenCode Console usage and plan status must overlap in flight");
        }
        {
            var statusStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var statusCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var api = new Api(new AsyncHandler(async (request, ct) =>
            {
                if (request.RequestUri!.AbsoluteUri == UsageUrl)
                {
                    await statusStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    return Json(HttpStatusCode.Unauthorized, "{}");
                }
                statusStarted.TrySetResult();
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                catch (OperationCanceledException)
                {
                    statusCanceled.TrySetResult();
                    throw;
                }
                return Json(HttpStatusCode.OK, """{"product":"go"}""");
            }));
            try { await new UsageService(api).FetchAsync(ProviderKind.OpenCode, Console()); }
            catch (ProviderException ex) when (ex.StatusCode == 401) { }
            await statusCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        // Replacing a key in place keeps the account's id, name and position, and leaves neighbours alone.
        var directory = Path.Combine(Path.GetTempPath(), "OpenUsage-OpenCode-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AccountStore(directory);
            var first = new Account(Guid.NewGuid(), ProviderKind.OpenCode, "Work", new Credential("old-key"));
            var middle = new Account(Guid.NewGuid(), ProviderKind.OpenCode, "Console", Console());
            var last = new Account(Guid.NewGuid(), ProviderKind.OpenCode, "Home", new Credential("home-key"));
            store.Add(first); store.Add(middle); store.Add(last);
            store.Edit(state => state.Pins[AccountStore.MetricKey(first.Id, "Weekly")] = true);
            store.UpdateCredential(first.Id, ProviderKind.OpenCode, new Credential("new-key"));
            var saved = new AccountStore(directory).State;
            Check(saved.Accounts.Select(a => a.Id).SequenceEqual([first.Id, middle.Id, last.Id]), "Replacing a key must keep account order");
            Check(saved.Accounts[0].Label == "Work" && saved.Accounts[0].Credential.AccessToken == "new-key" && saved.Accounts[0].Credential.Extras is null, "The replaced key must be saved under the same account");
            Check(saved.Accounts[1].Credential.IsOpenCodeConsole() && saved.Accounts[2].Credential.AccessToken == "home-key", "Other accounts must not change");
            Check(saved.Pins.GetValueOrDefault(AccountStore.MetricKey(first.Id, "Weekly")), "Replacing a key must keep the account's preferences");
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }
}
