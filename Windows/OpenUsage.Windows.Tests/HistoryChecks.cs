using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class HistoryChecks
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("History: " + message);
    }

    private static JsonNode J(string text) => JsonNode.Parse(text)!;

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK, TimeSpan? retryAfter = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (retryAfter is TimeSpan delta)
            response.Headers.RetryAfter = new RetryConditionHeaderValue(delta);
        return response;
    }

    private static string MakeCursorJwt(string subject)
    {
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"alg":"none"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"sub":"{{subject}}"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{header}.{payload}.sig";
    }

    public static void Run()
    {
        var now = DateTimeOffset.Parse("2026-12-30T12:00:00Z", CultureInfo.InvariantCulture);

        // 1. OpenRouter /api/v1/activity 30-day UTC mapping, aggregation, and model breakdown.
        var openRouterBody = J("""
            {
              "data": [
                {"date":"2026-12-01","model":"anthropic/claude-sonnet-4","usage":1.25,"requests":10,"prompt_tokens":1000,"completion_tokens":500,"reasoning_tokens":100},
                {"date":"2026-12-01","model":"openai/gpt-4.1","usage":0.75,"requests":4,"prompt_tokens":600,"completion_tokens":200},
                {"date":"2026-12-30 00:00:00","model":"anthropic/claude-sonnet-4","usage":2.50,"requests":15,"prompt_tokens":2000,"completion_tokens":1000}
              ]
            }
            """);
        var openRouter = ProviderHistoryMappers.OpenRouter(openRouterBody, now);
        Check(openRouter.Provider == ProviderKind.OpenRouter, "OpenRouter provider mismatch");
        Check(openRouter.RangeStartUtc == new DateOnly(2026, 12, 1) && openRouter.RangeEndUtc == new DateOnly(2026, 12, 30), "OpenRouter 30-day UTC range mismatch");
        Check(openRouter.PrimaryMetric == HistoryPrimaryMetric.SpendUsd, "OpenRouter primary metric must be SpendUsd");
        Check(openRouter.Days.Count == 2, "OpenRouter must group entries by UTC date");
        Check(Math.Abs((openRouter.Days[0].SpendUsd ?? -1) - 2.0) < 1e-6 && openRouter.Days[0].Requests == 14 && openRouter.Days[0].TotalTokens == 2400, "OpenRouter day 1 aggregate mismatch");
        Check(Math.Abs((openRouter.TotalSpendUsd ?? -1) - 4.5) < 1e-6 && openRouter.TotalRequests == 29 && openRouter.TotalTokens == 5400, "OpenRouter totals mismatch");
        Check(openRouter.Models.Count == 2 && openRouter.Models[0].Model == "anthropic/claude-sonnet-4" && Math.Abs((openRouter.Models[0].SpendUsd ?? -1) - 3.75) < 1e-6, "OpenRouter model breakdown ordering mismatch");

        // 2. Missing/omitted fields remain null (never zero), and partial data is flagged.
        var omittedSpend = ProviderHistoryMappers.OpenRouter(J("""
            {"data":[{"date":"2026-12-20","model":"test/model","requests":0}]}
            """), now);
        Check(omittedSpend.TotalSpendUsd is null && omittedSpend.TotalTokens is null, "Omitted spend and tokens must stay null, not zero");
        Check(omittedSpend.TotalRequests == 0, "Explicit zero requests must stay zero");
        Check(omittedSpend.PrimaryMetric == HistoryPrimaryMetric.Requests, "Primary metric must fall back to Requests when spend and tokens are omitted");

        var partial = ProviderHistoryMappers.OpenRouter(J("""
            {"data":[
              {"date":"2026-12-20","model":"m1","usage":1.0,"requests":2},
              {"date":"2026-12-20","model":"m2","requests":3}
            ]}
            """), now);
        Check(partial.IsPartial && partial.Days[0].HasPartialData, "Partially omitted spend across rows must set IsPartial");
        Check(Math.Abs((partial.TotalSpendUsd ?? -1) - 1.0) < 1e-6 && partial.TotalRequests == 5, "Partial aggregation must sum only reported values");

        // 3. Malformed payload rejection.
        foreach (var bad in new[] { "[]", "{}", """{"data":"not-an-array"}""" })
        {
            var rejected = false;
            try { ProviderHistoryMappers.OpenRouter(J(bad), now); }
            catch (ProviderException) { rejected = true; }
            Check(rejected, $"Malformed OpenRouter payload must be rejected: {bad}");
        }

        // 4. Codex, Cursor, and Ollama mappers (provider-reported fields only, no estimated USD).
        var codex = ProviderHistoryMappers.Codex(J("""
            {"daily_usage":[
              {"date":"2026-12-28","models":[{"model":"gpt-5-codex","input_tokens":5000,"output_tokens":1500,"requests":8}]},
              {"date":"2026-12-29","by_model":{"o4-mini":{"total_tokens":2000,"request_count":3}}}
            ]}
            """), now);
        Check(codex.TotalSpendUsd is null, "Codex without provider-reported spend must keep TotalSpendUsd null");
        Check(codex.PrimaryMetric == HistoryPrimaryMetric.Tokens && codex.TotalTokens == 8500 && codex.TotalRequests == 11, "Codex token and request totals mismatch");
        Check(codex.Models.Count == 2 && codex.Models[0].Model == "gpt-5-codex", "Codex model breakdown mismatch");

        var cursor = ProviderHistoryMappers.Cursor(J("""
            {"usageEventsDisplay":[
              {"timestamp":1767052800000,"model":"claude-4-sonnet","tokenUsage":{"inputTokens":400,"outputTokens":100,"totalCents":50}},
              {"timestamp":1767052860000,"model":"claude-4-sonnet","tokenUsage":{"inputTokens":200,"outputTokens":50}}
            ]}
            """), now);
        Check(cursor.Days.Count == 1 && cursor.TotalRequests == 2 && cursor.TotalTokens == 750, "Cursor event aggregation mismatch");
        Check(Math.Abs((cursor.TotalSpendUsd ?? -1) - 0.50) < 1e-6 && cursor.IsPartial, "Cursor cents conversion and partial flag mismatch");

        var ollamaEmpty = ProviderHistoryMappers.Ollama(J("""{"data":[]}"""), now);
        Check(ollamaEmpty.Days.Count == 0 && ollamaEmpty.Models.Count == 0 && ollamaEmpty.TotalSpendUsd is null, "Empty Ollama history must remain empty");

        // 5. ProviderHistoryService adapters, TTL cache, force bypass, unsupported providers, 401/429, and UsageService.ForgetAccount eviction.
        var clockNow = now;
        var requests = new List<HttpRequestMessage>();
        var nextStatus = HttpStatusCode.OK;
        TimeSpan? nextRetryAfter = null;
        using var api = new Api(new StubHandler(req =>
        {
            requests.Add(req);
            if (nextStatus != HttpStatusCode.OK)
                return JsonResponse("""{"error":"fail"}""", nextStatus, nextRetryAfter);
            var url = req.RequestUri!.AbsoluteUri;
            if (url == ProviderHistoryService.OpenRouterActivityUrl)
                return JsonResponse("""{"data":[{"date":"2026-12-29","model":"openai/gpt-4.1","usage":1.5,"requests":5,"prompt_tokens":300,"completion_tokens":200}]}""");
            if (url == ProviderHistoryService.CodexHistoryUrl)
                return JsonResponse("""{"daily_usage":[{"date":"2026-12-29","model":"gpt-5-codex","total_tokens":1200,"requests":2}]}""");
            if (url == ProviderHistoryService.CursorHistoryUrl)
                return JsonResponse("""{"usageEventsDisplay":[{"timestamp":1767052800000,"model":"claude-4-sonnet","tokenUsage":{"inputTokens":100,"outputTokens":50,"totalCents":25}}]}""");
            if (url == ProviderHistoryService.OllamaHistoryUrl)
                return JsonResponse("""{"data":[{"date":"2026-12-29","model":"qwen3-coder","requests":4,"total_tokens":900}]}""");
            return JsonResponse("{}", HttpStatusCode.NotFound);
        }));

        var usage = new UsageService(api, () => clockNow);
        var orAccount = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "OR", new Credential("sk-or-test"));
        var orAccount2 = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "OR-2", new Credential("sk-or-test-2"));
        var codexAccount = new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex", new Credential("codex-tok", Extras: new() { ["chatgpt_account_id"] = "acct-123" }));
        var cursorAccount = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Cursor", new Credential(MakeCursorJwt("auth0|user_1")));
        var ollamaAccount = new Account(Guid.NewGuid(), ProviderKind.Ollama, "Ollama", new Credential("ollama-tok"));
        var claudeAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude", new Credential("claude-tok"));

        // Unsupported provider makes zero HTTP requests.
        Check(!ProviderHistoryService.SupportsHistory(ProviderKind.Claude), "Claude must report unsupported history");
        var unsupportedThrown = false;
        try { usage.History.FetchAsync(claudeAccount).GetAwaiter().GetResult(); }
        catch (ProviderException) { unsupportedThrown = true; }
        Check(unsupportedThrown && requests.Count == 0, "Unsupported provider must throw without making HTTP calls");

        // Cache hit within TTL, force bypass, expiry after TTL, and ForgetAccount eviction.
        var (firstSnap, firstFromCache) = usage.History.FetchAsync(orAccount).GetAwaiter().GetResult();
        Check(!firstFromCache && requests.Count == 1 && firstSnap.Days.Count == 1, "Initial OpenRouter fetch must hit API");

        clockNow = clockNow.AddMinutes(5);
        var (secondSnap, secondFromCache) = usage.History.FetchAsync(orAccount).GetAwaiter().GetResult();
        Check(secondFromCache && requests.Count == 1 && secondSnap.TotalSpendUsd == firstSnap.TotalSpendUsd, "Fetch within TTL must reuse cache");

        var (_, forcedFromCache) = usage.History.FetchAsync(orAccount, force: true).GetAwaiter().GetResult();
        Check(!forcedFromCache && requests.Count == 2, "Force refresh must bypass cache");

        // Populate second account, then evict first via UsageService.ForgetAccount.
        usage.History.FetchAsync(orAccount2).GetAwaiter().GetResult();
        Check(usage.History.CacheCount == 2, "Both accounts must be cached");
        usage.ForgetAccount(orAccount.Id);
        Check(usage.History.GetCached(orAccount.Id) is null && usage.History.GetCached(orAccount2.Id) is not null, "UsageService.ForgetAccount must evict only the forgotten account's history");

        // Expire second account after TTL.
        clockNow = clockNow.AddMinutes(16);
        Check(usage.History.GetCached(orAccount2.Id) is null, "History cache must expire after TTL");
        var (_, expiredFromCache) = usage.History.FetchAsync(orAccount2).GetAwaiter().GetResult();
        Check(!expiredFromCache, "Fetch after TTL expiry must query provider again");

        // Codex, Cursor, Ollama adapter requests and headers.
        requests.Clear();
        var (codexSnap, _) = usage.History.FetchAsync(codexAccount).GetAwaiter().GetResult();
        Check(codexSnap.TotalTokens == 1200 && requests[0].Headers.TryGetValues("ChatGPT-Account-Id", out var ids) && ids.Single() == "acct-123", "Codex history request must send ChatGPT-Account-Id");

        var (cursorSnap, _) = usage.History.FetchAsync(cursorAccount).GetAwaiter().GetResult();
        Check(Math.Abs((cursorSnap.TotalSpendUsd ?? -1) - 0.25) < 1e-6 && requests[1].Headers.TryGetValues("Cookie", out var cookies) && cookies.Single().Contains("WorkosCursorSessionToken=user_1%3A%3A", StringComparison.Ordinal), "Cursor history request must send session cookie");

        var (ollamaSnap, _) = usage.History.FetchAsync(ollamaAccount).GetAwaiter().GetResult();
        Check(ollamaSnap.TotalRequests == 4 && ollamaSnap.TotalTokens == 900, "Ollama history fetch mismatch");

        // HTTP 401 -> RequiresReauth, HTTP 429 -> RetryAfterDelay.
        nextStatus = HttpStatusCode.Unauthorized;
        ProviderException? authEx = null;
        try { usage.History.FetchAsync(orAccount, force: true).GetAwaiter().GetResult(); }
        catch (ProviderException ex) { authEx = ex; }
        Check(authEx is { StatusCode: 401, RequiresReauth: true }, "HTTP 401 must surface RequiresReauth");

        nextStatus = HttpStatusCode.TooManyRequests;
        nextRetryAfter = TimeSpan.FromSeconds(120);
        ProviderException? rateEx = null;
        try { usage.History.FetchAsync(orAccount, force: true).GetAwaiter().GetResult(); }
        catch (ProviderException ex) { rateEx = ex; }
        Check(rateEx is { StatusCode: 429 } && rateEx.RetryAfterDelay == TimeSpan.FromSeconds(120), "HTTP 429 must preserve Retry-After delay");

        // Compact number formatting helper.
        Check(ProviderHistoryMappers.FormatCompactNumber(950, CultureInfo.InvariantCulture) == "950", "Compact number <1K mismatch");
        Check(ProviderHistoryMappers.FormatCompactNumber(12_500, CultureInfo.InvariantCulture) == "12.5K", "Compact number K mismatch");
        Check(ProviderHistoryMappers.FormatCompactNumber(2_400_000, CultureInfo.InvariantCulture) == "2.4M", "Compact number M mismatch");
    }
}
