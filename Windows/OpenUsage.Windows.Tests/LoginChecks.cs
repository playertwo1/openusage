using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class LoginChecks
{
    public static void Run()
    {
        Check(ProviderLogin.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", "RFC 7636 PKCE challenge");
        Check(ProviderLogin.ParseAuthorizationCode("https://localhost/callback?code=a%2Bb&state=s%20t", "s t") == "a+b", "encoded pasted callback");
        Check(ProviderLogin.ParseAuthorizationCode("code#state", "state") == "code", "pasted code and state");
        Reject(() => ProviderLogin.ParseAuthorizationCode("code", "state"), "bare code without state");
        Reject(() => ProviderLogin.ParseAuthorizationCode("code#wrong", "state"), "mismatched state");
        Reject(() => ProviderLogin.ParseAuthorizationCode("https://localhost/?code=a&state=s&state=s", "s"), "duplicate state");
        Reject(() => ProviderLogin.Token(JsonNode.Parse("{}")!), "missing access token");
        Reject(() => ProviderLogin.Token(JsonNode.Parse("[]")!), "non-object token response");
        Check(ProviderLogin.Jwt("invalid") is null && ProviderLogin.Jwt("x.@@@@.x") is null, "invalid JWT");
        Check(ProviderLogin.Jwt("x." + ProviderLogin.Base64Url(Encoding.UTF8.GetBytes("[]")) + ".x") is null, "non-object JWT claims");
        Check(ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":"auth0|user-id"}""")) == "user-id", "Cursor subject with provider prefix");
        Check(ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":"plain-user"}""")) == "plain-user", "Cursor plain subject without pipe");
        Check(ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":"  plain-user  "}""")) == "plain-user", "Cursor trimmed plain subject");
        Check(ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":""}""")) is null
            && ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":"   "}""")) is null
            && ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":"auth0|"}""")) is null
            && ProviderLogin.CursorUserId(JsonNode.Parse("""{"sub":"auth0|   "}""")) is null
            && ProviderLogin.CursorUserId(JsonNode.Parse("{}")) is null
            && ProviderLogin.CursorUserId(null) is null, "Cursor empty, trailing-pipe, and missing subjects");
        RefreshChecksAsync().GetAwaiter().GetResult();
        BrowserSignInChecksAsync().GetAwaiter().GetResult();
        DevicePollingChecksAsync().GetAwaiter().GetResult();
        CallbackChecksAsync().GetAwaiter().GetResult();
    }

    private static async Task BrowserSignInChecksAsync()
    {
        string? claudeAuthorizeUrl = null;
        string? claudeTokenBody = null;
        using (var api = new Api(new ReplyHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/oauth/token")
            {
                claudeTokenBody = request.Content is null ? null : await request.Content.ReadAsStringAsync();
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"claude-access\",\"refresh_token\":\"claude-refresh\",\"expires_in\":3600}") };
            }
            if (path == "/api/oauth/profile")
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"account\":{\"email\":\"claude@example.com\",\"uuid\":\"u1\"}}") };
            throw new Exception("Unexpected Claude Login Request: " + path);
        })))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var login = await new ProviderLogin(api).SignInAsync(ProviderKind.Claude, (value, _) =>
            {
                claudeAuthorizeUrl = value.Url;
                var query = ProviderLogin.Query(new Uri(value.Url!).Query);
                return Task.FromResult<string?>("fake-code#" + query["state"]);
            }, timeout.Token);
            Check(login.Label == "claude@example.com", "Claude browser login label");
        }
        Check(!string.IsNullOrEmpty(claudeAuthorizeUrl) && !string.IsNullOrEmpty(claudeTokenBody), "Claude browser login captured authorize URL and token body");
        var claudeQuery = ProviderLogin.Query(new Uri(claudeAuthorizeUrl!).Query);
        var claudeAuthorizeState = claudeQuery["state"];
        var claudeChallenge = claudeQuery["code_challenge"];
        var claudePayload = JsonNode.Parse(claudeTokenBody!)!;
        var claudeTokenState = claudePayload["state"].Text();
        var claudeVerifier = claudePayload["code_verifier"].Text();
        Check(!string.IsNullOrEmpty(claudeAuthorizeState) && claudeTokenState == claudeAuthorizeState, "Claude state is non-empty and echoed in token request");
        Check(!string.IsNullOrEmpty(claudeVerifier) && claudeAuthorizeState != claudeVerifier, "Claude state differs from PKCE code_verifier");
        Check(!claudeAuthorizeUrl!.Contains(claudeVerifier!, StringComparison.Ordinal), "Claude authorize URL excludes PKCE code_verifier");
        Check(claudeChallenge == ProviderLogin.Challenge(claudeVerifier!), "Claude code_challenge matches S256(code_verifier)");

        string? googleAuthorizeUrl = null;
        string? googleTokenBody = null;
        using (var api = new Api(new ReplyHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/token")
            {
                googleTokenBody = request.Content is null ? null : await request.Content.ReadAsStringAsync();
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"google-access\",\"refresh_token\":\"google-refresh\",\"expires_in\":3600}") };
            }
            if (path == "/oauth2/v1/userinfo")
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"email\":\"google@example.com\",\"id\":\"g1\"}") };
            throw new Exception("Unexpected Antigravity Login Request: " + path);
        })))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var login = await new ProviderLogin(api).SignInAsync(ProviderKind.Antigravity, (value, _) =>
            {
                googleAuthorizeUrl = value.Url;
                var query = ProviderLogin.Query(new Uri(value.Url!).Query);
                return Task.FromResult<string?>("http://localhost:51121/oauth-callback?code=fake-code&state=" + Uri.EscapeDataString(query["state"]));
            }, timeout.Token);
            Check(login.Label == "google@example.com", "Antigravity browser login label");
        }
        Check(!string.IsNullOrEmpty(googleAuthorizeUrl) && !string.IsNullOrEmpty(googleTokenBody), "Antigravity browser login captured authorize URL and token body");
        var googleQuery = ProviderLogin.Query(new Uri(googleAuthorizeUrl!).Query);
        var googleAuthorizeState = googleQuery["state"];
        var googleChallenge = googleQuery["code_challenge"];
        var googleForm = ProviderLogin.Query(googleTokenBody!);
        var googleVerifier = googleForm.GetValueOrDefault("code_verifier");
        Check(!string.IsNullOrEmpty(googleAuthorizeState), "Antigravity state is non-empty");
        Check(!string.IsNullOrEmpty(googleVerifier) && googleAuthorizeState != googleVerifier, "Antigravity state differs from PKCE code_verifier");
        Check(!googleAuthorizeUrl!.Contains(googleVerifier!, StringComparison.Ordinal), "Antigravity authorize URL excludes PKCE code_verifier");
        Check(googleChallenge == ProviderLogin.Challenge(googleVerifier!), "Antigravity code_challenge matches S256(code_verifier)");
    }

    private static async Task DevicePollingChecksAsync()
    {
        var polls = 0;
        using var api = new Api(new ReplyHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var status = HttpStatusCode.OK;
            var body = path switch
            {
                "/login/device/code" => "{\"device_code\":\"device\",\"user_code\":\"USER-CODE\",\"verification_uri\":\"https://github.com/login/device\",\"expires_in\":30,\"interval\":1}",
                "/login/oauth/access_token" when ++polls == 1 => "{\"error\":\"authorization_pending\"}",
                "/login/oauth/access_token" => "{\"access_token\":\"authorized\"}",
                "/user" => "{\"login\":\"test-user\",\"id\":123}",
                _ => throw new Exception("Unexpected Login Request")
            };
            if (body.Contains("authorization_pending")) status = HttpStatusCode.BadRequest;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }));
        var prompted = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var login = await new ProviderLogin(api).SignInAsync(ProviderKind.Copilot, async (value, token) =>
        {
            prompted = value.Code == "USER-CODE" && value.Url == "https://github.com/login/device";
            await Task.Delay(Timeout.Infinite, token);
            return null;
        }, timeout.Token);
        Check(prompted && polls == 2 && login.Label == "test-user", "device polling survives authorization_pending");
        Check(login.Credential.Extras?["account_identity"] == "github:123", "device identity");

        // slow_down backs off by +5s and still completes when access_token arrives.
        var slowPolls = 0;
        var pollTimes = new List<DateTimeOffset>();
        using (var slowApi = new Api(new ReplyHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/login/oauth/access_token") pollTimes.Add(DateTimeOffset.UtcNow);
            var status = HttpStatusCode.OK;
            var body = path switch
            {
                "/login/device/code" => "{\"device_code\":\"device\",\"user_code\":\"SLOW-1\",\"verification_uri\":\"https://github.com/login/device\",\"expires_in\":30,\"interval\":1}",
                "/login/oauth/access_token" when ++slowPolls == 1 => "{\"error\":\"slow_down\"}",
                "/login/oauth/access_token" => "{\"access_token\":\"authorized-slow\"}",
                "/user" => "{\"login\":\"slow-user\",\"id\":456}",
                _ => throw new Exception("Unexpected Slow Login Request")
            };
            if (body.Contains("slow_down")) status = HttpStatusCode.BadRequest;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        })))
        {
            using var slowTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var slowLogin = await new ProviderLogin(slowApi).SignInAsync(ProviderKind.Copilot, async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return null;
            }, slowTimeout.Token);
            Check(slowPolls == 2 && slowLogin.Label == "slow-user", "device polling survives slow_down");
            Check(pollTimes.Count == 2 && (pollTimes[1] - pollTimes[0]).TotalSeconds >= 5.0, "slow_down increases polling interval by 5 seconds");
        }

        // expired_token throws expected ProviderException.
        using (var expiredApi = new Api(new ReplyHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path == "/login/device/code"
                ? "{\"device_code\":\"device\",\"user_code\":\"EXP-1\",\"verification_uri\":\"https://github.com/login/device\",\"expires_in\":30,\"interval\":1}"
                : "{\"error\":\"expired_token\"}";
            return Task.FromResult(new HttpResponseMessage(path == "/login/device/code" ? HttpStatusCode.OK : HttpStatusCode.BadRequest) { Content = new StringContent(body) });
        })))
        {
            try
            {
                await new ProviderLogin(expiredApi).SignInAsync(ProviderKind.Copilot, async (_, token) => { await Task.Delay(Timeout.Infinite, token); return null; }, CancellationToken.None);
                Check(false, "expired_token must fail");
            }
            catch (ProviderException error)
            {
                Check(error.MessageKey == "Error.Login.DeviceExpired", "expired_token message key mismatch: " + error.MessageKey);
            }
        }

        // Provider-specific access_denied messages for Copilot, OpenCode, and Amp.
        foreach (var (kind, startPath, expectedDeniedKey) in new[]
        {
            (ProviderKind.Copilot, "/login/device/code", "Error.Login.DeviceDenied"),
            (ProviderKind.OpenCode, "/console/auth/device/code", "Error.Login.OpenCodeDeviceDenied"),
            (ProviderKind.Amp, "/user_management/authorize/device", "Error.Login.AmpDeviceDenied")
        })
        {
            using var deniedApi = new Api(new ReplyHandler(request =>
            {
                var isStart = request.RequestUri!.AbsolutePath == startPath;
                var body = isStart
                    ? "{\"device_code\":\"device\",\"user_code\":\"DENY-1\",\"verification_uri\":\"https://example.com/device\",\"expires_in\":30,\"interval\":1}"
                    : "{\"error\":\"access_denied\"}";
                return Task.FromResult(new HttpResponseMessage(isStart ? HttpStatusCode.OK : HttpStatusCode.BadRequest) { Content = new StringContent(body) });
            }));
            try
            {
                await new ProviderLogin(deniedApi).SignInAsync(kind, async (_, token) => { await Task.Delay(Timeout.Infinite, token); return null; }, CancellationToken.None);
                Check(false, $"{kind} access_denied must fail");
            }
            catch (ProviderException error)
            {
                Check(error.MessageKey == expectedDeniedKey, $"{kind} access_denied message key mismatch: {error.MessageKey}");
            }
        }

        // Strict callers reject missing expires_in while Amp defaults to 300 seconds.
        foreach (var (kind, startPath) in new[]
        {
            (ProviderKind.Copilot, "/login/device/code"),
            (ProviderKind.OpenCode, "/console/auth/device/code")
        })
        {
            using var missingExpiryApi = new Api(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"device_code\":\"device\",\"user_code\":\"NOEXP-1\",\"verification_uri\":\"https://example.com/device\",\"interval\":1}")
            })));
            try
            {
                await new ProviderLogin(missingExpiryApi).SignInAsync(kind, async (_, token) => { await Task.Delay(Timeout.Infinite, token); return null; }, CancellationToken.None);
                Check(false, $"{kind} missing expires_in must fail");
            }
            catch (ProviderException) { }
        }
        using (var ampDefaultExpiryApi = new Api(new ReplyHandler(request =>
        {
            var isStart = request.RequestUri!.AbsolutePath == "/user_management/authorize/device";
            var body = isStart
                ? "{\"device_code\":\"device\",\"user_code\":\"AMP-300\",\"verification_uri\":\"https://example.com/device\",\"interval\":1}"
                : "{\"error\":\"access_denied\"}";
            return Task.FromResult(new HttpResponseMessage(isStart ? HttpStatusCode.OK : HttpStatusCode.BadRequest) { Content = new StringContent(body) });
        })))
        {
            try
            {
                await new ProviderLogin(ampDefaultExpiryApi).AmpAsync(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return null; }, CancellationToken.None);
                Check(false, "Amp default-300 test expected access_denied after start");
            }
            catch (ProviderException error)
            {
                Check(error.MessageKey == "Error.Login.AmpDeviceDenied", "Amp missing expires_in must default to 300 and proceed to polling");
            }
        }
    }

    private static async Task RefreshChecksAsync()
    {
        foreach (var kind in new[] { ProviderKind.Claude, ProviderKind.Codex, ProviderKind.Cursor, ProviderKind.Antigravity, ProviderKind.Grok })
        {
            string? body = null;
            using var api = new Api(new ReplyHandler(async request =>
            {
                body = await request.Content!.ReadAsStringAsync();
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"new-access\",\"expires_in\":3600}") };
            }));
            var previous = new Credential("old-access", "old-refresh", Extras: new() { ["chatgpt_account_id"] = "account-id" });
            var next = await new ProviderLogin(api).RefreshAsync(kind, previous, CancellationToken.None);
            Check(next.AccessToken == "new-access", kind + " refresh access token");
            Check(next.RefreshToken == (kind == ProviderKind.Cursor ? "new-access" : "old-refresh"), kind + " refresh token preservation");
            Check(next.Extras?["chatgpt_account_id"] == "account-id", kind + " account preservation");
            Check(body is not null && body.Contains("old-refresh") && body.Contains("refresh_token"), kind + " refresh request");
        }
        using var rotatingApi = new Api(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"access_token\":\"new\",\"refresh_token\":\"rotated\",\"expires_in\":3600}")
        })));
        var rotated = await new ProviderLogin(rotatingApi).RefreshAsync(ProviderKind.Claude, new("old", "previous"), CancellationToken.None);
        Check(rotated.RefreshToken == "rotated", "refresh token rotation");
        using var logoutApi = new Api(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"shouldLogout\":true,\"access_token\":\"ignored\"}")
        })));
        try
        {
            await new ProviderLogin(logoutApi).RefreshAsync(ProviderKind.Cursor, new("old", "previous"), CancellationToken.None);
            throw new Exception("Login Check Failed: Cursor Logout Must Be Rejected");
        }
        catch (ProviderException error)
        {
            Check(error.RequiresReauth && MainForm.IsReauthError(error), "Cursor Logout Signal Must Set RequiresReauth");
        }
        using var unauthorizedApi = new Api(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))));
        try
        {
            await unauthorizedApi.GetAsync("https://api.anthropic.com/usage", "expired-token");
            throw new Exception("Login Check Failed: HTTP 401 Must Be Rejected");
        }
        catch (ProviderException error)
        {
            Check(error.StatusCode == 401 && error.RequiresReauth && MainForm.IsReauthError(error), "HTTP 401 Must Set RequiresReauth");
            Check(!error.Message.Contains("Remove", StringComparison.OrdinalIgnoreCase), "HTTP 401 Guidance Must Not Tell Users To Remove Their Account");
            var enOAuth = MainForm.ErrorMessage(ProviderKind.Codex, error, new DisplayPreferences { Language = AppLanguage.En });
            var enKey = MainForm.ErrorMessage(ProviderKind.OpenRouter, error, new DisplayPreferences { Language = AppLanguage.En });
            var ptOAuth = MainForm.ErrorMessage(ProviderKind.Codex, error, new DisplayPreferences { Language = AppLanguage.PtBr });
            var ptKey = MainForm.ErrorMessage(ProviderKind.OpenRouter, error, new DisplayPreferences { Language = AppLanguage.PtBr });
            Check(enOAuth.Contains("Sign in again", StringComparison.OrdinalIgnoreCase) && !enOAuth.Contains("Remove", StringComparison.OrdinalIgnoreCase), "OAuth 401 Error Must Guide Sign In Again");
            Check(enKey.Contains("Update your API key", StringComparison.OrdinalIgnoreCase) && !enKey.Contains("Remove", StringComparison.OrdinalIgnoreCase), "API-Key 401 Error Must Guide Updating API Key");
            Check(ptOAuth.Contains("Entre novamente", StringComparison.OrdinalIgnoreCase) && ptKey.Contains("Atualize sua chave de API", StringComparison.OrdinalIgnoreCase), "Portuguese 401 Errors Must Localize By Auth Mode");
        }
        Check(!MainForm.IsReauthError(new ProviderException("Forbidden", 403)), "HTTP 403 Must Not Trigger Reauth");
        Check(!MainForm.IsReauthError(new ProviderException("Rate Limited", 429)), "HTTP 429 Must Not Trigger Reauth");

        // HTTP 400 invalid_grant on refresh marks RequiresReauth.
        using (var invalidGrantApi = new Api(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"error\":\"invalid_grant\",\"error_description\":\"Refresh token expired\"}")
        }))))
        {
            try
            {
                await new ProviderLogin(invalidGrantApi).RefreshAsync(ProviderKind.Claude, new("old", "expired-refresh"), CancellationToken.None);
                throw new Exception("Login Check Failed: HTTP 400 invalid_grant Must Be Rejected");
            }
            catch (ProviderException error)
            {
                Check(error.StatusCode == 400 && error.RequiresReauth && MainForm.IsReauthError(error),
                    "HTTP 400 invalid_grant Must Set RequiresReauth");
                Check(error.ResponseBody?.Contains("invalid_grant", StringComparison.Ordinal) == true,
                    "HTTP 400 invalid_grant Must Preserve ResponseBody");
            }
        }

        // Claude invalid_scope retry returning HTTP 400 invalid_grant also marks RequiresReauth.
        var scopeRetryCalls = 0;
        using (var scopeThenGrantApi = new Api(new ReplyHandler(_ =>
        {
            var body = ++scopeRetryCalls == 1
                ? "{\"error\":\"invalid_scope\"}"
                : "{\"error\":\"invalid_grant\"}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(body)
            });
        })))
        {
            try
            {
                await new ProviderLogin(scopeThenGrantApi).RefreshAsync(ProviderKind.Claude, new("old", "expired-refresh"), CancellationToken.None);
                throw new Exception("Login Check Failed: invalid_scope Retry invalid_grant Must Be Rejected");
            }
            catch (ProviderException error)
            {
                Check(scopeRetryCalls == 2 && error.StatusCode == 400 && error.RequiresReauth,
                    "Claude invalid_scope Retry Returning invalid_grant Must Set RequiresReauth");
            }
        }

        // Other HTTP 400 errors (invalid_request or non-JSON body) must NOT mark RequiresReauth.
        foreach (var (label, responseBody) in new[]
        {
            ("invalid_request", "{\"error\":\"invalid_request\"}"),
            ("non-JSON", "Bad Request")
        })
        {
            using var badRequestApi = new Api(new ReplyHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(responseBody)
            })));
            try
            {
                await new ProviderLogin(badRequestApi).RefreshAsync(ProviderKind.Claude, new("old", "still-valid-refresh"), CancellationToken.None);
                throw new Exception($"Login Check Failed: HTTP 400 {label} Must Be Rejected");
            }
            catch (ProviderException error)
            {
                Check(error.StatusCode == 400 && !error.RequiresReauth && !MainForm.IsReauthError(error),
                    $"HTTP 400 {label} Must Not Set RequiresReauth");
            }
        }
    }

    private static async Task CallbackChecksAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var callback = new LoopbackLogin("expected-state");
        var pending = callback.WaitForCodeAsync(timeout.Token);
        var port = new Uri(callback.RedirectUri).Port;
        var rejected = await RequestAsync(port, "/callback?code=stolen&state=wrong", timeout.Token);
        Check(rejected.StartsWith("HTTP/1.1 400") && !pending.IsCompleted, "callback rejects mismatched state");
        var wrongPath = await RequestAsync(port, "/other?code=value&state=expected-state", timeout.Token);
        Check(wrongPath.StartsWith("HTTP/1.1 404") && !pending.IsCompleted, "callback rejects other paths");
        var accepted = await RequestAsync(port, "/callback?code=accepted%2Bcode&state=expected-state", timeout.Token);
        Check(accepted.StartsWith("HTTP/1.1 200") && !accepted.Contains("Location:"), "callback fixed completion page");
        Check(await pending == "accepted+code", "callback accepts fragmented request");

        // pt-BR callback HTML uses lang="pt-BR" and localized completion text.
        using var ptCallback = new LoopbackLogin("pt-state", display: new DisplayPreferences { Language = AppLanguage.PtBr });
        var ptPending = ptCallback.WaitForCodeAsync(timeout.Token);
        var ptPort = new Uri(ptCallback.RedirectUri).Port;
        var ptAccepted = await RequestAsync(ptPort, "/callback?code=pt-code&state=pt-state", timeout.Token);
        Check(ptAccepted.Contains("lang=\"pt-BR\"", StringComparison.Ordinal)
            && ptAccepted.Contains(AppStrings.Get("Loopback.Complete", AppLanguage.PtBr), StringComparison.Ordinal),
            "pt-BR callback page must include lang=\"pt-BR\" and localized completion copy");
        Check(await ptPending == "pt-code", "pt-BR callback accepts authorization code");
    }
    private static async Task<string> RequestAsync(int port, string target, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, ct);
        var stream = client.GetStream();
        var bytes = Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: localhost:{port}\r\n\r\n");
        await stream.WriteAsync(bytes.AsMemory(0, 7), ct);
        await stream.WriteAsync(bytes.AsMemory(7), ct);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(ct);
    }
    private static void Reject(Action action, string description)
    {
        try { action(); } catch (ProviderException) { return; }
        throw new Exception("Login Check Failed: " + description);
    }
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("Login Check Failed: " + description);
    }
    private sealed class ReplyHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request);
    }
}
