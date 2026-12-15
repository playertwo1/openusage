using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public sealed class UsageService(Api api, Func<DateTimeOffset>? clock = null)
{
    private sealed class GrantsEntry
    {
        public DateTimeOffset? AskedAt;
        public JsonNode? Body;
        public bool HasAnswered;
        public Task<JsonNode?>? InFlight;
        public string? InFlightToken;
        public readonly object Gate = new();
    }

    private static readonly TimeSpan SecondaryTtl = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, JsonNode? Body)> secondary = new();
    private readonly ConcurrentDictionary<string, JsonNode> claudeUsage = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> claudeBackoff = new();
    private readonly ConcurrentDictionary<string, GrantsEntry> claudeGrants = new();
    private DateTimeOffset Now() => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    private static readonly Dictionary<string, string> ClaudeHeaders = new()
    {
        ["anthropic-beta"] = "oauth-2025-04-20", ["User-Agent"] = "claude-cli/2.1.294 (external, cli)"
    };
    private static readonly Dictionary<string, string> ConnectHeaders = new() { ["Connect-Protocol-Version"] = "1" };

    public async Task<UsageSnapshot> FetchAsync(ProviderKind kind, Credential credential, CancellationToken ct = default, bool force = false, Guid? accountId = null)
    {
        var token = credential.AccessToken;
        if (string.IsNullOrWhiteSpace(token)) throw new ProviderException("Sign In To This Account Again.");
        return kind switch
        {
            ProviderKind.Claude => await Claude(credential, force, ct, accountId),
            ProviderKind.Codex => await Codex(credential, ct),
            ProviderKind.Cursor => await Cursor(credential, ct, accountId),
            ProviderKind.Antigravity => await Antigravity(credential, ct, accountId),
            ProviderKind.Copilot => UsageMappers.Copilot(await api.GetAsync("https://api.github.com/copilot_internal/user", headers: new()
            {
                ["Authorization"] = "token " + token, ["Editor-Version"] = "vscode/1.96.2",
                ["Editor-Plugin-Version"] = "copilot-chat/0.26.7", ["User-Agent"] = "GitHubCopilotChat/0.26.7",
                ["X-Github-Api-Version"] = "2025-04-01"
            }, ct: ct)),
            ProviderKind.Grok => await Grok(credential, ct, accountId),
            ProviderKind.Ollama => await Ollama(credential, ct, accountId),
            ProviderKind.OpenCode => UsageMappers.OpenCode(await api.GetAsync("https://opencode.ai/zen/go/v1/usage", token, ct: ct)),
            ProviderKind.OpenRouter => await OpenRouter(token, ct),
            ProviderKind.Zai => await Zai(credential, ct, accountId),
            _ => throw new ProviderException("This Provider Is Not Supported.")
        };
    }

    private async Task<UsageSnapshot> Claude(Credential credential, bool force, CancellationToken ct, Guid? accountId)
    {
        var token = credential.AccessToken;
        var usageTask = ClaudeRequest(credential, () => api.GetAsync("https://api.anthropic.com/api/oauth/usage", token, ClaudeHeaders, ct), accountId);
        if (usageTask.IsFaulted) await usageTask;
        var grantsTask = ReadClaudeGrantsAsync(credential, force, ct, accountId);
        Observe(grantsTask);
        var usage = await usageTask;
        claudeUsage[ClaudeKey(credential, accountId)] = usage;
        secondary.TryGetValue(CacheKey(ProviderKind.Claude, credential, "profile", accountId), out var profile);
        var grants = await grantsTask;
        return UsageMappers.Claude(usage, profile.Body, grants, Now());
    }

    // The caller runs this halfway between usage passes; reset grants are read after usage in FetchAsync.
    public async Task<UsageSnapshot?> RefreshSecondaryAsync(ProviderKind kind, Credential credential, CancellationToken ct = default, Guid? accountId = null)
    {
        if (kind != ProviderKind.Claude || !claudeUsage.TryGetValue(ClaudeKey(credential, accountId), out var usage)) return null;
        var token = credential.AccessToken;
        var profile = await Hourly(kind, credential, "profile", () => ClaudeRequest(credential,
            () => api.GetAsync("https://api.anthropic.com/api/oauth/profile", token, ClaudeHeaders, ct), accountId), ct, true, accountId);
        claudeGrants.TryGetValue(ClaudeKey(credential, accountId), out var grants);
        return UsageMappers.Claude(usage, profile, grants?.Body, Now());
    }

    private Task<JsonNode?> ReadClaudeGrantsAsync(Credential credential, bool force, CancellationToken ct, Guid? accountId)
    {
        var entry = claudeGrants.GetOrAdd(ClaudeKey(credential, accountId), _ => new GrantsEntry());
        var maxAge = force ? TimeSpan.FromMinutes(15) : TimeSpan.FromHours(1);
        TaskCompletionSource<JsonNode?> tcs;
        lock (entry.Gate)
        {
            if (entry.AskedAt is DateTimeOffset asked && Now() - asked < maxAge) return Task.FromResult(entry.Body);
            if (entry.InFlight is not null && string.Equals(entry.InFlightToken, credential.AccessToken, StringComparison.Ordinal))
                return entry.InFlight;
            tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            entry.InFlight = tcs.Task;
            entry.InFlightToken = credential.AccessToken;
        }
        _ = RunClaudeGrantsAsync(entry, tcs, credential, ct, accountId);
        return tcs.Task;
    }

    private async Task RunClaudeGrantsAsync(GrantsEntry entry, TaskCompletionSource<JsonNode?> tcs, Credential credential, CancellationToken ct, Guid? accountId)
    {
        try
        {
            var body = await ClaudeRequest(credential, () => api.GetAsync("https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1", credential.AccessToken, ClaudeHeaders, ct), accountId);
            lock (entry.Gate)
            {
                if (ReferenceEquals(entry.InFlight, tcs.Task))
                {
                    entry.Body = body;
                    entry.HasAnswered = true;
                    entry.AskedAt = Now();
                    entry.InFlight = null;
                    entry.InFlightToken = null;
                }
            }
            tcs.TrySetResult(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (entry.Gate)
            {
                if (ReferenceEquals(entry.InFlight, tcs.Task))
                {
                    entry.InFlight = null;
                    entry.InFlightToken = null;
                }
            }
            tcs.TrySetCanceled(ct);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or TaskCanceledException)
        {
            var isConnectionError = ex is HttpRequestException or TaskCanceledException;
            var isUnauthorized = ex is ProviderException { StatusCode: 401 };
            JsonNode? kept;
            lock (entry.Gate)
            {
                var retryNextPass = isUnauthorized || (!entry.HasAnswered && isConnectionError);
                AppLog.Error("Claude resets" + (retryNextPass ? " retrying on next pass" : ""), ex);
                if (ReferenceEquals(entry.InFlight, tcs.Task))
                {
                    if (!retryNextPass) entry.AskedAt = Now();
                    entry.InFlight = null;
                    entry.InFlightToken = null;
                }
                kept = entry.Body;
            }
            tcs.TrySetResult(kept);
        }
        catch (Exception ex)
        {
            lock (entry.Gate)
            {
                if (ReferenceEquals(entry.InFlight, tcs.Task))
                {
                    entry.InFlight = null;
                    entry.InFlightToken = null;
                }
            }
            tcs.TrySetException(ex);
        }
    }

    private static string ClaudeKey(Credential credential, Guid? accountId = null) =>
        credential.Extras?.GetValueOrDefault("account_identity")
        ?? (accountId is Guid id ? "acct:" + id.ToString("N") : CacheKey(ProviderKind.Claude, credential, "identity"));

    private async Task<JsonNode> ClaudeRequest(Credential credential, Func<Task<JsonNode>> request, Guid? accountId = null)
    {
        var key = ClaudeKey(credential, accountId);
        if (claudeBackoff.TryGetValue(key, out var until) && until > Now())
            throw new ProviderException("Claude Is Rate Limiting This Account. Waiting Before Trying Again.", 429, until);
        try { return await request(); }
        catch (ProviderException error) when (error.StatusCode == 429)
        {
            until = Now().AddHours(1);
            claudeBackoff[key] = until;
            throw new ProviderException(error.Message, 429, until);
        }
    }

    private async Task<UsageSnapshot> Codex(Credential credential, CancellationToken ct)
    {
        Dictionary<string, string>? headers = null;
        if (credential.Extras?.GetValueOrDefault("chatgpt_account_id") is { Length: > 0 } id)
            headers = new() { ["ChatGPT-Account-Id"] = id };
        return UsageMappers.Codex(await api.GetAsync("https://chatgpt.com/backend-api/wham/usage", credential.AccessToken, headers, ct));
    }

    private async Task<UsageSnapshot> Grok(Credential credential, CancellationToken ct, Guid? accountId)
    {
        var token = credential.AccessToken;
        var headers = new Dictionary<string, string> { ["X-XAI-Token-Auth"] = "xai-grok-cli" };
        var usageTask = api.GetAsync("https://cli-chat-proxy.grok.com/v1/billing?format=credits", token, headers, ct);
        var settingsTask = Hourly(ProviderKind.Grok, credential, "plan", () => api.GetAsync("https://cli-chat-proxy.grok.com/v1/settings", token, headers, ct), ct, accountId: accountId);
        Observe(settingsTask);
        var usage = await usageTask;
        var settings = await settingsTask;
        return UsageMappers.Grok(usage, settings);
    }

    private async Task<UsageSnapshot> Ollama(Credential credential, CancellationToken ct, Guid? accountId)
    {
        var token = credential.AccessToken;
        var usageTask = api.GetAsync("https://ollama.com/api/balance", token, ct: ct);
        var planTask = Hourly(ProviderKind.Ollama, credential, "plan", () => api.SendAsync(HttpMethod.Post, "https://ollama.com/api/me", token, ct: ct), ct, accountId: accountId);
        Observe(planTask);
        var usage = await usageTask;
        var plan = await planTask;
        return UsageMappers.Ollama(usage, plan);
    }

    private async Task<UsageSnapshot> Zai(Credential credential, CancellationToken ct, Guid? accountId)
    {
        var token = credential.AccessToken;
        var usageTask = api.GetAsync("https://api.z.ai/api/monitor/usage/quota/limit", token, ct: ct);
        var planTask = Hourly(ProviderKind.Zai, credential, "plan", () => api.GetAsync("https://api.z.ai/api/biz/subscription/list", token, ct: ct), ct, accountId: accountId);
        Observe(planTask);
        var usage = await usageTask;
        var plan = await planTask;
        return UsageMappers.Zai(usage, plan);
    }

    private async Task<UsageSnapshot> OpenRouter(string token, CancellationToken ct)
    {
        // Endpoint permissions differ by key type: one refusal must not hide the other endpoint's data.
        async Task<(JsonNode? Body, Exception? Error)> TryGet(string url)
        {
            try { return (await api.GetAsync(url, token, ct: ct), null); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is ProviderException or HttpRequestException or TaskCanceledException)
            { return (null, ex); }
        }
        var creditsTask = TryGet("https://openrouter.ai/api/v1/credits");
        var keyTask = TryGet("https://openrouter.ai/api/v1/key");
        await Task.WhenAll(creditsTask, keyTask);
        var (credits, creditsError) = creditsTask.Result;
        var (key, keyError) = keyTask.Result;
        var first = creditsError ?? keyError;
        if (credits is null && key is null) throw first ?? Json.Invalid();
        var result = UsageMappers.OpenRouter(credits, key);
        if (result.Metrics.Count == 0) throw first ?? Json.Invalid();
        return result;
    }

    private async Task<UsageSnapshot> Cursor(Credential credential, CancellationToken ct, Guid? accountId)
    {
        var token = credential.AccessToken;
        Task<JsonNode> Connect(string method) => api.SendAsync(HttpMethod.Post,
            "https://api2.cursor.sh/aiserver.v1.DashboardService/" + method, token, new { }, ConnectHeaders, ct);
        var usageTask = Connect("GetCurrentPeriodUsage");
        var planTask = Hourly(ProviderKind.Cursor, credential, "plan", () => Connect("GetPlanInfo"), ct, accountId: accountId);
        Observe(planTask);
        var usage = await usageTask;
        if (usage is not JsonObject) throw Json.Invalid();
        if (usage["planUsage"] is { } rawPlan && rawPlan is not JsonObject) throw Json.Invalid();
        var plan = await planTask;
        var isMerged = (plan as JsonObject)?["isMerged"].Bool() == true;
        var session = CursorSession(token);
        var sessionHeaders = session is { } s
            ? new Dictionary<string, string> { ["Cookie"] = "WorkosCursorSessionToken=" + s.Session }
            : null;
        Task<JsonNode?> summaryTask = sessionHeaders is not null
            ? Optional("Cursor Summary", () => api.GetAsync("https://cursor.com/api/usage-summary", headers: sessionHeaders, ct: ct), ct)
            : Task.FromResult<JsonNode?>(null);
        Task<JsonNode?> requestsTask = sessionHeaders is not null && !isMerged
            && usage["planUsage"]?["limit"].Number() is null && usage["planUsage"]?["totalPercentUsed"].Number() is null
            ? Optional("Cursor Requests", () => api.GetAsync("https://cursor.com/api/usage?user=" + Uri.EscapeDataString(session!.Value.User), headers: sessionHeaders, ct: ct), ct)
            : Task.FromResult<JsonNode?>(null);
        Task<JsonNode?> complatCreditsTask, usageStatusTask, creditsTask, stripeTask, grokBotTask;
        if (isMerged)
        {
            complatCreditsTask = Optional("Cursor Credit Balance", () => Connect("GetComplatCreditBalance"), ct);
            usageStatusTask = sessionHeaders is not null
                ? Optional("Cursor Usage Status", () => api.GetAsync("https://cursor.com/api/dashboard/v2/usage-status?scope=user", headers: sessionHeaders, ct: ct), ct)
                : Task.FromResult<JsonNode?>(null);
            creditsTask = Task.FromResult<JsonNode?>(null);
            stripeTask = Task.FromResult<JsonNode?>(null);
            grokBotTask = Task.FromResult<JsonNode?>(null);
        }
        else
        {
            complatCreditsTask = Task.FromResult<JsonNode?>(null);
            usageStatusTask = Task.FromResult<JsonNode?>(null);
            creditsTask = Hourly(ProviderKind.Cursor, credential, "credits", () => Connect("GetCreditGrantsBalance"), ct, accountId: accountId);
            stripeTask = sessionHeaders is not null
                ? Hourly(ProviderKind.Cursor, credential, "stripe", () => api.GetAsync("https://cursor.com/api/auth/stripe", headers: sessionHeaders, ct: ct), ct, accountId: accountId)
                : Task.FromResult<JsonNode?>(null);
            grokBotTask = Optional("Cursor Grok Bot", () => Connect("GetSandUsageStatus"), ct);
        }
        await Task.WhenAll(summaryTask, requestsTask, creditsTask, stripeTask, grokBotTask, complatCreditsTask, usageStatusTask);
        return UsageMappers.Cursor(usage, plan, creditsTask.Result, stripeTask.Result, summaryTask.Result, requestsTask.Result, grokBotTask.Result, isMerged, complatCreditsTask.Result, usageStatusTask.Result);
    }

    public static (string User, string Session)? CursorSession(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            var subject = JsonNode.Parse(Convert.FromBase64String(payload))?["sub"].Text()?.Trim();
            if (string.IsNullOrEmpty(subject)) return null;
            var subjectParts = subject.Split('|');
            var user = subjectParts.Length > 1 ? subjectParts[1] : subjectParts[0];
            return string.IsNullOrEmpty(user) ? null : (user, user + "%3A%3A" + token);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException) { return null; }
    }

    private async Task<UsageSnapshot> Antigravity(Credential credential, CancellationToken ct, Guid? accountId)
    {
        var token = credential.AccessToken;
        // Cloud Code gates Gemini quota buckets on the hub identity; the bare client identity returns only 3P quotas.
        var headers = new Dictionary<string, string> { ["User-Agent"] = "antigravity/hub/2.24.0 (aidev_client; os_type=windows; arch=amd64)" };
        var bases = new[] { "https://cloudcode-pa.googleapis.com", "https://daily-cloudcode-pa.googleapis.com" };
        var quotaBases = new[] { "https://daily-cloudcode-pa.googleapis.com", "https://cloudcode-pa.googleapis.com" };
        var assist = await Hourly(ProviderKind.Antigravity, credential, "plan", async () =>
        {
            Exception? failure = null;
            foreach (var host in bases)
            {
                try
                {
                    return await api.SendAsync(HttpMethod.Post, host + "/v1internal:loadCodeAssist", token,
                        new { metadata = new { ideType = "ANTIGRAVITY", platform = "PLATFORM_UNSPECIFIED", pluginType = "GEMINI" } }, headers, ct);
                }
                catch (ProviderException ex) when (ex.StatusCode is not 401 and not 403) { failure = ex; }
                catch (HttpRequestException ex) { failure = ex; }
                catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { failure = ex; }
            }
            throw failure ?? Json.Invalid();
        }, ct, accountId: accountId);
        var bodies = new List<JsonNode>();
        Exception? error = null;
        foreach (var host in quotaBases)
        {
            try
            {
                object body = (assist as JsonObject)?["cloudaicompanionProject"].Text() is { Length: > 0 } project ? new { project } : new { };
                var summary = await api.SendAsync(HttpMethod.Post, host + "/v1internal:retrieveUserQuotaSummary", token, body, headers, ct);
                bodies.Add(summary);
                if (UsageMappers.CompleteAntigravity(summary)) break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is ProviderException or HttpRequestException or TaskCanceledException)
            { if (error is not ProviderException { StatusCode: 401 or 403 }) error = ex; }
        }
        if (bodies.Count == 0) throw error ?? Json.Invalid();
        return UsageMappers.Antigravity(bodies, assist);
    }

    private static string CacheKey(ProviderKind kind, Credential credential, string name, Guid? accountId = null)
    {
        if (accountId is Guid id) return kind + ":" + name + ":acct:" + id.ToString("N");
        var identity = credential.Extras?.GetValueOrDefault("account_identity");
        if (!string.IsNullOrEmpty(identity))
            return kind + ":" + name + ":id:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return kind + ":" + name + ":tok:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential.AccessToken)));
    }

    private void PruneExpiredSecondary(DateTimeOffset now)
    {
        foreach (var pair in secondary)
        {
            if (now - pair.Value.At >= SecondaryTtl)
                secondary.TryRemove(pair);
        }
    }

    internal int SecondaryCacheCount => secondary.Count;

    // Cache entries are keyed by account id, so a re-sign-in (possibly into a different provider account) must drop them.
    public void ForgetAccount(Guid accountId)
    {
        var id = accountId.ToString("N");
        var suffix = ":acct:" + id;
        foreach (var key in secondary.Keys)
            if (key.EndsWith(suffix, StringComparison.Ordinal)) secondary.TryRemove(key, out _);
        var claudeKey = "acct:" + id;
        claudeUsage.TryRemove(claudeKey, out _);
        claudeBackoff.TryRemove(claudeKey, out _);
        claudeGrants.TryRemove(claudeKey, out _);
    }

    private async Task<JsonNode?> Hourly(ProviderKind kind, Credential credential, string name, Func<Task<JsonNode>> request, CancellationToken ct, bool propagateRateLimit = false, Guid? accountId = null)
    {
        var now = Now();
        var key = CacheKey(kind, credential, name, accountId);
        if (secondary.TryGetValue(key, out var entry) && now - entry.At < SecondaryTtl) return entry.Body;
        JsonNode? body;
        try
        {
            body = await Optional(kind + " " + name, request, ct, propagateRateLimit, propagateUnauthorized: true);
        }
        catch (ProviderException ex) when (ex.StatusCode == 401)
        {
            AppLog.Error("Optional " + kind + " " + name, ex);
            return entry.Body;
        }
        var kept = body ?? entry.Body;
        PruneExpiredSecondary(now);
        if (body is null)
        {
            var stored = secondary.AddOrUpdate(
                key,
                _ => (now, kept),
                (_, current) => current.At >= now ? current : (now, kept));
            return stored.Body;
        }
        secondary[key] = (now, kept);
        return kept;
    }

    private static async Task<JsonNode?> Optional(string operation, Func<Task<JsonNode>> request, CancellationToken ct, bool propagateRateLimit = false, bool propagateUnauthorized = false)
    {
        try { return await request(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ProviderException error) when (propagateRateLimit && error.StatusCode == 429) { throw; }
        catch (ProviderException error) when (propagateUnauthorized && error.StatusCode == 401) { throw; }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or TaskCanceledException)
        {
            AppLog.Error("Optional " + operation, ex);
            return null;
        }
    }

    private static void Observe(Task task)
    {
        if (task.IsCompleted)
        {
            if (task.IsFaulted) _ = task.Exception;
            return;
        }
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
