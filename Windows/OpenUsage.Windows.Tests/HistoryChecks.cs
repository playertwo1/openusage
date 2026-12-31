using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace OpenUsage.Windows;

public static class HistoryChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("History: " + message);
    }

    public static void Run(string directory)
    {
        RunAsync(directory).GetAwaiter().GetResult();
    }

    private static async Task RunAsync(string directory)
    {
        var now = DateTimeOffset.Parse("2026-04-15T12:00:00Z");

        // 1. OpenRouter /api/v1/activity maps 30-day UTC spend, requests, tokens, and model breakdown.
        {
            var calls = 0;
            using var api = new Api(new StubHandler((req, _) =>
            {
                Interlocked.Increment(ref calls);
                Check(req.RequestUri!.ToString() == "https://openrouter.ai/api/v1/activity",
                    $"Unexpected OpenRouter URL: {req.RequestUri}");
                Check(req.Headers.Authorization?.Scheme == "Bearer" && req.Headers.Authorization?.Parameter == "sk-or-test",
                    "OpenRouter history must pass Bearer token");
                return Task.FromResult(Ok("""
                {
                  "data": [
                    { "date": "2026-04-15", "model": "anthropic/claude-3.7-sonnet", "usage": 1.25, "requests": 10, "prompt_tokens": 1000, "completion_tokens": 500 },
                    { "date": "2026-04-15", "model": "openai/gpt-4.1", "usage": 0.75, "requests": 5, "prompt_tokens": 400, "completion_tokens": 200 },
                    { "date": "2026-04-14", "model": "anthropic/claude-3.7-sonnet", "usage": 2.00, "requests": 12, "prompt_tokens": 2000, "completion_tokens": 1000 }
                  ]
                }
                """));
            }));
            var service = new UsageHistoryService(api, () => now);
            var account = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "OR", new Credential("sk-or-test"));
            var result = await service.FetchAsync(account, force: false, CancellationToken.None);
            Check(result.Status == UsageHistoryStatus.Supported, $"Expected Supported, got {result.Status}");
            Check(result.TotalSpendUsd is { } spend && Math.Abs(spend - 4.0) < 0.0001, $"Expected $4.00 spend, got {result.TotalSpendUsd}");
            Check(result.TotalRequests == 27, $"Expected 27 requests, got {result.TotalRequests}");
            Check(result.TotalTokens == 5100, $"Expected 5100 tokens, got {result.TotalTokens}");
            Check(result.Days.Count == 2, $"Expected 2 daily buckets, got {result.Days.Count}");
            Check(result.Models.Count == 2 && result.Models[0].Model == "anthropic/claude-3.7-sonnet",
                "Models must be sorted descending by spend");
            Check(calls == 1, "Initial fetch must make 1 network call");

            // Cache hit within TTL must not call network again.
            var cached = await service.FetchAsync(account, force: false, CancellationToken.None);
            Check(calls == 1 && ReferenceEquals(result, cached), "Within TTL must reuse cached history");

            // ForgetAccount evicts cache.
            service.ForgetAccount(account.Id);
            _ = await service.FetchAsync(account, force: false, CancellationToken.None);
            Check(calls == 2, "ForgetAccount must evict cached history");
        }

        // 2. Codex partial payload: tokens present, spend/requests missing -> stay null (never fabricated as 0).
        {
            using var api = new Api(new StubHandler((req, _) =>
            {
                Check(req.RequestUri!.Host == "chatgpt.com", $"Unexpected Codex host: {req.RequestUri}");
                return Task.FromResult(Ok("""
                {
                  "daily_breakdown": [
                    { "date": "2026-04-14", "total_tokens": 12000 },
                    { "date": "2026-04-15", "total_tokens": 8000 }
                  ]
                }
                """));
            }));
            var service = new UsageHistoryService(api, () => now);
            var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex", new Credential("tok-codex"));
            var result = await service.FetchAsync(account, force: true, CancellationToken.None);
            Check(result.Status == UsageHistoryStatus.Supported && result.IsPartial, $"Expected Supported+IsPartial when spend/requests absent, got {result.Status} partial={result.IsPartial}");
            Check(result.TotalTokens == 20000, $"Expected 20000 tokens, got {result.TotalTokens}");
            Check(result.TotalSpendUsd is null, "Missing spend must remain null, never 0");
            Check(result.TotalRequests is null, "Missing requests must remain null, never 0");
        }

        // 3. Cursor filtered usage events: cents -> USD, requests counted, tokens summed.
        {
            using var api = new Api(new StubHandler((req, _) =>
            {
                Check(req.RequestUri!.Host == "cursor.com", $"Unexpected Cursor host: {req.RequestUri}");
                return Task.FromResult(Ok("""
                {
                  "usageEvents": [
                    { "timestamp": 1776211200000, "model": "claude-4-sonnet", "costCents": 150, "tokenUsage": { "inputTokens": 300, "outputTokens": 200 } },
                    { "timestamp": 1776211260000, "model": "claude-4-sonnet", "costCents": 50, "tokenUsage": { "inputTokens": 100, "outputTokens": 100 } }
                  ]
                }
                """));
            }));
            var service = new UsageHistoryService(api, () => now);
            var cursorJwt = "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"sub":"auth0|user_history"}"""))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";
            var account = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Cursor", new Credential(cursorJwt));
            var result = await service.FetchAsync(account, force: true, CancellationToken.None);
            Check(result.Status == UsageHistoryStatus.Supported, $"Expected Supported for Cursor, got {result.Status}");
            Check(result.TotalSpendUsd is { } spend && Math.Abs(spend - 2.0) < 0.0001, $"Expected $2.00 Cursor spend, got {result.TotalSpendUsd}");
            Check(result.TotalRequests == 2 && result.TotalTokens == 700, "Cursor requests and tokens must aggregate");
        }

        // 4. Ollama usage history: 404/unsupported returns Unsupported cleanly.
        {
            using var api = new Api(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
            var service = new UsageHistoryService(api, () => now);
            var account = new Account(Guid.NewGuid(), ProviderKind.Ollama, "Ollama", new Credential("ol-tok"));
            var result = await service.FetchAsync(account, force: true, CancellationToken.None);
            Check(result.Status == UsageHistoryStatus.Unsupported, $"Ollama 404 must map to Unsupported, got {result.Status}");
        }

        // 5. Unsupported provider (Claude) returns Unsupported with zero network calls.
        {
            var calls = 0;
            using var api = new Api(new StubHandler((_, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(Ok("{}"));
            }));
            var service = new UsageHistoryService(api, () => now);
            var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude", new Credential("cl-tok"));
            var result = await service.FetchAsync(account, force: true, CancellationToken.None);
            Check(result.Status == UsageHistoryStatus.Unsupported && calls == 0,
                $"Unsupported provider must not hit network (status={result.Status}, calls={calls})");
        }

        // 6. 401 -> ProviderException(401), 429 -> ProviderException(429), malformed JSON -> throws cleanly.
        {
            using var api401 = new Api(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))));
            var s401 = new UsageHistoryService(api401, () => now);
            var acc = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "OR", new Credential("bad"));
            var got401 = false;
            try { await s401.FetchAsync(acc, force: true, CancellationToken.None); }
            catch (ProviderException ex) when (ex.StatusCode == 401) { got401 = true; }
            Check(got401, "401 must throw ProviderException(401)");

            using var api429 = new Api(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)429))));
            var s429 = new UsageHistoryService(api429, () => now);
            var got429 = false;
            try { await s429.FetchAsync(acc, force: true, CancellationToken.None); }
            catch (ProviderException ex) when (ex.StatusCode == 429) { got429 = true; }
            Check(got429, "429 must throw ProviderException(429)");

            using var apiBad = new Api(new StubHandler((_, _) => Task.FromResult(Ok("not-json"))));
            var sBad = new UsageHistoryService(apiBad, () => now);
            var gotJsonErr = false;
            try { await sBad.FetchAsync(acc, force: true, CancellationToken.None); }
            catch (Exception) { gotJsonErr = true; }
            Check(gotJsonErr, "Malformed JSON must throw cleanly");
        }

        // 7. Overview polling (AccountRefreshCoordinator) never calls history endpoints.
        {
            var histDir = Path.Combine(directory, "history-no-poll");
            Directory.CreateDirectory(histDir);
            var store = new AccountStore(histDir);
            var orAcct = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "OR Poll", new Credential("or-poll"));
            store.Add(orAcct);
            var historyEndpointCalled = false;
            using var api = new Api(new StubHandler((req, _) =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path.Contains("activity", StringComparison.OrdinalIgnoreCase) || path.Contains("history", StringComparison.OrdinalIgnoreCase))
                    historyEndpointCalled = true;
                return Task.FromResult(path.EndsWith("/credits")
                    ? Ok("""{"data":{"total_credits":50,"total_usage":10}}""")
                    : Ok("""{"data":{"usage_daily":1}}"""));
            }));
            var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var coordinator = new AccountRefreshCoordinator(
                store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None, (_, _) => { }, () => { }, clock: () => now);
            await coordinator.RefreshAsync(force: true);
            Check(!historyEndpointCalled, "Background Overview polling must never call history endpoints");
        }
    }

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => reply(request, cancellationToken);
    }
}
