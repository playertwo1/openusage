using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>v0.2.12 account files keep their ProviderKind numbers (C1), credential URLs stay on trusted hosts (B4) and Capy keys are validated (M6).</summary>
public static class LegacyMigrationChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("LegacyMigration: " + message); }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }

    public static void Run()
    {
        Kinds();
        CredentialUrls();
        CapyKeyValidation().GetAwaiter().GetResult();
    }

    private static void Kinds()
    {
        string[] names = ["Claude", "Codex", "Cursor", "Antigravity", "Copilot", "Grok", "Ollama", "OpenCode", "OpenRouter", "Zai"];
        var ids = names.Select(_ => Guid.NewGuid()).ToArray();
        var accounts = string.Join(",", names.Select((n, i) =>
            $$$"""{"Id":"{{{ids[i]}}}","Kind":{{{i}}},"Label":"{{{n}}} legacy","Credential":{"AccessToken":"token-{{{i}}}","RefreshToken":null,"ExpiresAt":null,"Extras":null}}"""));
        var legacy = $$"""{"Schema":1,"Accounts":[{{accounts}}]}""";

        var directory = Path.Combine(Path.GetTempPath(), "openusage-legacy-" + Guid.NewGuid().ToString("N"));
        try
        {
            var seeded = JsonSerializer.Deserialize<AppState>(legacy)!;
            new AccountStore(directory).Edit(state => state.Accounts = seeded.Accounts);
            var loaded = new AccountStore(directory).State.Accounts;
            Check(loaded.Count == 10, "all ten v0.2.12 accounts load");
            for (var i = 0; i < names.Length; i++)
            {
                Check(loaded[i].Id == ids[i] && (int)loaded[i].Kind == i && loaded[i].Kind.ToString() == names[i], $"{names[i]} keeps ProviderKind {i}");
                Check(loaded[i].Credential.AccessToken == $"token-{i}", $"{names[i]} keeps its credential");
            }
            Check((int)ProviderKind.Amp == 10 && (int)ProviderKind.Capy == 11, "Amp is 10 and Capy is 11");
        }
        finally { try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static void CredentialUrls()
    {
        static bool Rejected(string url)
        {
            try { Api.ValidateCredentialUrl(url); return false; }
            catch (ProviderException) { return true; }
        }
        Check(Rejected("https://evil.example.com/steal"), "an HTTPS host outside the allowlist is rejected");
        Check(Rejected("http://api.anthropic.com/usage"), "non-loopback HTTP is rejected even on an allowed host");
        Check(Rejected("http://evil.example.com/usage"), "non-loopback HTTP on an unknown host is rejected");
        Check(Rejected("not-a-url"), "an invalid URL is rejected");
        foreach (var host in new[] { "platform.claude.com", "api.anthropic.com", "chatgpt.com", "auth.openai.com", "api2.cursor.sh", "cursor.com",
            "oauth2.googleapis.com", "cloudcode-pa.googleapis.com", "api.github.com", "github.com", "auth.x.ai", "api.x.ai", "cli-chat-proxy.grok.com",
            "ollama.com", "opencode.ai", "openrouter.ai", "api.z.ai", "z.ai", "api.capy.ai", "ampcode.com", "authapi.ampcode.com", "localhost" })
            Check(!Rejected($"https://{host}/x"), $"{host} is allowed");
        Check(!Rejected("http://127.0.0.1:12345/callback"), "loopback HTTP is allowed");
        Check(!Rejected("http://[::1]:12345/callback"), "IPv6 loopback HTTP is allowed");

        // An OAuth body alone (no auth header) must not reach an untrusted host.
        var called = false;
        using var api = new Api(new Handler(_ => { called = true; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }; }));
        try
        {
            api.SendAsync(HttpMethod.Post, "https://evil.example.com/token", body: new Dictionary<string, string> { ["refresh_token"] = "r" }).GetAwaiter().GetResult();
            Check(false, "a refresh_token form to an untrusted host must throw");
        }
        catch (ProviderException) { }
        try
        {
            api.SendAsync(HttpMethod.Post, "https://evil.example.com/token", body: new { client_secret = "s" }).GetAwaiter().GetResult();
            Check(false, "a client_secret JSON body to an untrusted host must throw");
        }
        catch (ProviderException) { }
        Check(!called, "no request leaves for an untrusted host");
    }

    private static async Task CapyKeyValidation()
    {
        const string Body = """{"organization":{"id":"org_1","name":"Studio"},"grantedDollars":10,"remainingDollars":4,"unlimited":false,"included":[]}""";
        using (var ok = new Api(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body, Encoding.UTF8, "application/json") })))
        {
            var body = await UsageMappers.CapyBalanceBodyAsync(ok, new Credential("capy_key"));
            Check(CapyUsage.OrganizationName(body) == "Studio", "a valid key yields the organization name");
            Check((CapyUsage.OrganizationName(JsonNode.Parse("""{"organization":{}}""")) ?? "Capy") == "Capy", "a missing organization falls back to Capy");
        }
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
            using (var rejected = new Api(new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent("{}") })))
            {
                try { await UsageMappers.CapyBalanceBodyAsync(rejected, new Credential("bad")); Check(false, $"{(int)status} must throw"); }
                catch (ProviderException error) { Check(error.StatusCode == (int)status, $"{(int)status} surfaces its status"); }
            }
    }
}
