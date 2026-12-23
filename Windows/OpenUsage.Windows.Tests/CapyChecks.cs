using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>Capy: balance mapping, overdrawn grant, organization name, 401 re-auth and transient 503 retry.</summary>
public static class CapyChecks
{
    private const string Normal = """
        {"organization":{"id":"org_1","name":"Studio"},"grantedDollars":320,"usedDollars":208,"remainingDollars":112,
         "resetsAt":"2027-01-04T00:00:00.000Z","unlimited":false,
         "included":[{"feature":"review_credits","unit":"credits","granted":100,"remaining":72,"resetsAt":"2026-12-29T00:00:00.000Z"},
                     {"feature":"machine_minutes","unit":"minutes","granted":300,"remaining":144,"resetsAt":"2027-01-04T00:00:00.000Z"}]}
        """;
    private const string Overdrawn = """
        {"organization":{"id":"org_1","name":"Studio"},"grantedDollars":320,"usedDollars":323.25,"remainingDollars":-3.25,
         "resetsAt":"2027-01-04T00:00:00.000Z","unlimited":false,"included":[]}
        """;

    private static void Check(bool condition, string message) { if (!condition) throw new Exception("Capy: " + message); }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(reply(request));
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        var snapshot = CapyUsage.MapBalance(JsonNode.Parse(Normal));
        Check(snapshot.Metrics.Select(m => m.Label).SequenceEqual(["Credits", "Reviews", "Minutes"]), "metric order must be Credits, Reviews, Minutes");
        var credits = snapshot.Metrics[0];
        Check(credits.Unit == "usd" && credits.Value == 208 && credits.Limit == 320 && Math.Abs(credits.Percent!.Value - 65) < 0.01, "credits used/limit in dollars");
        Check(credits.ResetsAt == DateTimeOffset.Parse("2027-01-04T00:00:00Z"), "credits keep their reset");
        Check(snapshot.Metrics[1].Value == 28 && snapshot.Metrics[1].Limit == 100, "reviews used/limit");
        Check(snapshot.Metrics[2].Value == 156 && snapshot.Metrics[2].Limit == 300 && snapshot.Metrics[2].Unit == "minutes", "minutes used/limit");
        Check(CapyUsage.OrganizationName(JsonNode.Parse(Normal)) == "Studio", "organization name");
        Check(CapyUsage.OrganizationName(JsonNode.Parse("""{"organization":{"name":""}}""")) is null, "empty organization name is null");

        var over = CapyUsage.MapBalance(JsonNode.Parse(Overdrawn)).Metrics.Single();
        Check(over.Percent == 100 && over.Limit == 320 && over.ResetsAt == DateTimeOffset.Parse("2027-01-04T00:00:00Z"), "overdrawn grant is 100% used with its reset");
        Check(over.Limit - over.Value == 0 && over.Display == "-$3.25", "overdrawn grant has 0 left and shows the signed dollars owed");

        var unlimited = CapyUsage.MapBalance(JsonNode.Parse("""{"grantedDollars":0,"remainingDollars":0,"unlimited":true}""")).Metrics.Single();
        Check(unlimited.Display == "Unlimited", "unlimited credits show a badge text");

        var duplicate = """{"remainingDollars":1,"grantedDollars":2,"included":[{"feature":"review_credits","unit":"credits","remaining":1},{"feature":"review_credits","unit":"credits","remaining":2}]}""";
        try { CapyUsage.MapBalance(JsonNode.Parse(duplicate)); Check(false, "duplicate features must be rejected"); }
        catch (ProviderException) { }

        // Fetch: bearer key, the exact endpoint.
        var ok = new Handler(_ => Reply(HttpStatusCode.OK, Normal));
        using (var api = new Api(ok))
        {
            var fetched = await CapyUsage.FetchAsync(api, new Credential("capy_key"));
            Check(fetched.Metrics.Count == 3, "fetch maps the balance");
            Check(ok.Requests.Count == 1 && ok.Requests[0].RequestUri!.AbsoluteUri == "https://api.capy.ai/api/v1/usage/balance"
                && ok.Requests[0].Headers.Authorization?.Parameter == "capy_key", "fetch sends the key to /api/v1/usage/balance");
        }

        // 401 asks for re-auth.
        using (var api = new Api(new Handler(_ => Reply(HttpStatusCode.Unauthorized, "{}"))))
        {
            try { await CapyUsage.FetchAsync(api, new Credential("bad")); Check(false, "401 must throw"); }
            catch (ProviderException ex) { Check(ex.RequiresReauth, "401 must require reauth"); }
        }

        // Transient 503: succeeds on the third attempt.
        var calls = 0;
        var flaky = new Handler(_ => ++calls < 3 ? Reply(HttpStatusCode.ServiceUnavailable, """{"error":"UsageUnavailable"}""") : Reply(HttpStatusCode.OK, Normal));
        using (var api = new Api(flaky))
        {
            var fetched = await CapyUsage.FetchAsync(api, new Credential("k"), retryDelay: TimeSpan.Zero);
            Check(fetched.Metrics.Count == 3 && flaky.Requests.Count == 3, "a brief 503 is retried twice before succeeding");
        }

        // Persistent 503: three attempts, then fails.
        var down = new Handler(_ => Reply(HttpStatusCode.ServiceUnavailable, "{}"));
        using (var api = new Api(down))
        {
            try { await CapyUsage.FetchAsync(api, new Credential("k"), retryDelay: TimeSpan.Zero); Check(false, "persistent 503 must fail"); }
            catch (ProviderException ex) { Check(ex.StatusCode == 503 && down.Requests.Count == 3, "persistent 503 stops after three attempts"); }
        }
    }
}
