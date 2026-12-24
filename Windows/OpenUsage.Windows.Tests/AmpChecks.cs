using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>Amp: balance-text mapping, e-mail extraction, invalid answers, the five-minute token renewal and the device sign-in.</summary>
public static class AmpChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("Amp: " + message); }

    private static JsonNode Body(string lines) =>
        JsonNode.Parse(new JsonObject { ["ok"] = true, ["result"] = new JsonObject { ["displayText"] = "Signed in as amp@example.com (example)\n" + lines } }.ToJsonString())!;

    private const string Megawatt =
        "**Amp Megawatt Tier**: agent usage $19.98 of $20.00 remaining (100%), orb usage 737.6h of 750h a1.small orb hours remaining (98%) - period 2026-11-09 to 2026-12-09, ends in 29 days\n" +
        "Individual credits: $57.45 remaining (set up auto-reload to avoid running out) - https://ampcode.com/settings";

    private sealed class Handler(Func<HttpRequestMessage, string, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests) Requests.Add((request, body));
            return reply(request, body);
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Jwt(string payload)
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "eyJhbGciOiJub25lIn0." + encoded + ".signature";
    }

    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        // Full tier: agent usage, orb hours and credits, with the billing period ending as the reset.
        var tier = AmpUsage.Map(Body(Megawatt));
        var end = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        Check(tier.Plan == "Megawatt", "The tier names the plan");
        Check(tier.Metrics.Select(m => m.Label).SequenceEqual(["Agent Usage", "Orb Hours", "Individual Credits"]), "Tier rows: " + string.Join(",", tier.Metrics.Select(m => m.Label)));
        Check(tier.Metrics[0] is { Value: 0.02, Limit: 20, Unit: "usd" } && tier.Metrics[0].ResetsAt == end, "Agent usage is the dollars spent of the limit, reset at the period end");
        Check(tier.Metrics[1] is { Value: 12.4, Limit: 750, Unit: "hours" } && tier.Metrics[1].ResetsAt == end, "Orb hours are the hours spent of the limit");
        Check(tier.Metrics[2] is { Value: 57.45, Unit: "usd", Limit: null }, "Credits are a plain dollar balance");

        // Amp Free, as a percentage of the day and in dollars; an empty credit balance still shows.
        var freePercent = AmpUsage.Map(Body("Amp Free: 61% remaining today (resets daily) - https://ampcode.com/settings#amp-free\nIndividual credits: $0 remaining - https://ampcode.com/settings"));
        Check(freePercent.Plan == "Free" && freePercent.Metrics.Count == 2, "A free account shows Amp Free and its credits");
        Check(Math.Abs(freePercent.Metrics[0].Value - 39) < 1e-9 && freePercent.Metrics[0].Unit == "percent" && freePercent.Metrics[0].ResetsAt is null, "61% remaining reads as 39% used with no invented reset");
        Check(freePercent.Metrics[1] is { Label: "Individual Credits", Value: 0 }, "A balance shows even at $0");
        var freeDollars = AmpUsage.Map(Body("Amp Free: $7.50/$10.00 remaining (replenishes +$0.42/hour) - https://ampcode.com/settings#amp-free"));
        Check(freeDollars.Metrics.Count == 1 && Math.Abs(freeDollars.Metrics[0].Value - 25) < 1e-9, "Amp Free in dollars reads as the share spent");

        // E-mail and bad answers.
        Check(AmpUsage.Email(Body(Megawatt)) == "amp@example.com", "The e-mail follows 'Signed in as'");
        Check(AmpUsage.Email(JsonNode.Parse("{}")) is null && AmpUsage.Email(null) is null, "No text means no e-mail");
        foreach (var bad in new JsonNode?[] { Body("Amp is down for maintenance"), JsonNode.Parse("{\"ok\":false}"), JsonNode.Parse("[]"), null })
        {
            try { AmpUsage.Map(bad); Check(false, "An answer with no allowance must be rejected"); }
            catch (ProviderException) { }
        }

        // Fetch: one authenticated POST of the JSON-RPC call.
        var fetch = new Handler((_, _) => Reply(HttpStatusCode.OK, Body(Megawatt).ToJsonString()));
        using (var api = new Api(fetch))
        {
            var snapshot = await AmpUsage.FetchAsync(api, new Credential("amp-access"), CancellationToken.None);
            Check(snapshot.Plan == "Megawatt" && fetch.Requests.Count == 1, "Fetch makes one read");
            var (request, body) = fetch.Requests[0];
            Check(request.Method == HttpMethod.Post && request.RequestUri!.AbsoluteUri == AmpUsage.BalanceUrl, "Fetch posts to the balance endpoint");
            Check(request.Headers.Authorization is { Scheme: "Bearer", Parameter: "amp-access" }, "Fetch sends the bearer token");
            Check(body == """{"method":"userDisplayBalanceInfo","params":{}}""", "Fetch sends the JSON-RPC call: " + body);
        }

        // Renewal: rotated refresh token kept, expiry from the access token's own exp.
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var renewed = Jwt("{\"sub\":\"user_1\",\"exp\":" + exp + "}");
        var refresh = new Handler((_, _) => Reply(HttpStatusCode.OK, $$"""{"user":{"id":"user_1"},"access_token":"{{renewed}}","refresh_token":"refresh-2"}"""));
        using (var api = new Api(refresh))
        {
            var old = new Credential("amp-old", "refresh-1", DateTimeOffset.UtcNow.AddMinutes(1), new() { ["account_identity"] = "amp:user_1" });
            var next = await new ProviderLogin(api).RefreshAmpAsync(old, CancellationToken.None);
            var fields = JsonNode.Parse(refresh.Requests[0].Body)!;
            Check(refresh.Requests[0].Request.RequestUri!.AbsoluteUri == ProviderLogin.AmpAuthenticateUrl, "Renewal goes to the WorkOS authenticate URL");
            Check(fields["client_id"].Text() == ProviderLogin.AmpClient && fields["grant_type"].Text() == "refresh_token" && fields["refresh_token"].Text() == "refresh-1", "Renewal sends the client, grant and refresh token");
            Check(next.AccessToken == renewed && next.RefreshToken == "refresh-2", "WorkOS rotates the refresh token on every renewal");
            Check(next.ExpiresAt?.ToUnixTimeSeconds() == exp, "The expiry is the access token's exp");
            Check(next.Extras?["account_identity"] == "amp:user_1", "The account identity survives a renewal");
            var renewedAt = DateTimeOffset.FromUnixTimeSeconds(exp).AddMinutes(-5);
            Check(!ProviderLogin.NeedsRefresh(ProviderKind.Amp, next, renewedAt), "Freshly renewed 5-minute Amp token must not immediately need refresh");
            Check(ProviderLogin.NeedsRefresh(ProviderKind.Amp, next, DateTimeOffset.FromUnixTimeSeconds(exp).AddMinutes(-1)), "Amp token at 1 minute before expiry must need refresh");
        }

        // A refused renewal asks to sign in again.
        var refused = new Handler((_, _) => Reply(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Invalid refresh token."}"""));
        using (var api = new Api(refused))
        {
            try { await new ProviderLogin(api).RefreshAmpAsync(new Credential("amp-old", "refresh-1", DateTimeOffset.UtcNow), CancellationToken.None); Check(false, "A refused renewal must fail"); }
            catch (ProviderException error) { Check(error.RequiresReauth, "A refused renewal requires signing in again"); }
        }

        // Device sign-in: code prompt through the Amp page, poll until approved, account named by the e-mail.
        var access = Jwt("{\"sub\":\"user_9\",\"exp\":" + exp + "}");
        var polls = 0;
        var device = new Handler((request, _) => request.RequestUri!.AbsoluteUri switch
        {
            "https://authapi.ampcode.com/user_management/authorize/device" =>
                Reply(HttpStatusCode.OK, """{"device_code":"dev-1","user_code":"ABCD-EFGH","verification_uri":"https://authkit.example/device","expires_in":300,"interval":1}"""),
            ProviderLogin.AmpAuthenticateUrl => ++polls == 1
                ? Reply(HttpStatusCode.BadRequest, """{"error":"authorization_pending"}""")
                : Reply(HttpStatusCode.OK, $$"""{"access_token":"{{access}}","refresh_token":"refresh-9"}"""),
            AmpUsage.BalanceUrl => Reply(HttpStatusCode.OK, Body(Megawatt).ToJsonString()),
            _ => Reply(HttpStatusCode.NotFound, "{}")
        });
        using (var api = new Api(device))
        {
            LoginPrompt? shown = null;
            var result = await new ProviderLogin(api).AmpAsync((p, token) => { shown = p; return Task.Delay(Timeout.Infinite, token).ContinueWith(_ => (string?)null); }, CancellationToken.None);
            Check(shown?.Code == "ABCD-EFGH" && shown.Url == "https://ampcode.com/auth/cli/device?user_code=ABCD-EFGH", "The prompt shows the code and the Amp device page");
            Check(result.Label == "amp@example.com", "The account takes the e-mail Amp reports");
            Check(result.Credential.RefreshToken == "refresh-9" && result.Credential.Extras?["account_identity"] == "amp:user_9", "The sign-in keeps the refresh token and the account identity");
            Check(device.Requests.Any(r => r.Body.Contains("client_id=" + ProviderLogin.AmpClient)), "The sign-in uses the Amp CLI's WorkOS client");
        }
    }
}
