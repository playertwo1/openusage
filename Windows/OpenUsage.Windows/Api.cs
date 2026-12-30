using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public sealed class Api : IDisposable
{
    private readonly HttpClient client;
    public Api(HttpMessageHandler? handler = null)
    {
        client = handler is null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) : new HttpClient(handler);
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenUsage");
    }
    public async Task<JsonNode> SendAsync(HttpMethod method, string url, string? token = null,
        object? body = null, Dictionary<string, string>? headers = null, CancellationToken ct = default, bool allowOAuthError = false)
    {
        var sendsCredential = token is not null
            || headers?.Keys.Any(k => k.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || k.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) == true;
        if (sendsCredential || BodyHasOAuthSecret(body)) ValidateCredentialUrl(url);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (headers is not null)
            foreach (var (key, value) in headers)
            {
                request.Headers.Remove(key);
                request.Headers.TryAddWithoutValidation(key, value);
            }
        if (body is Dictionary<string, string> form) request.Content = new FormUrlEncodedContent(form);
        else if (body is not null) request.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode && !(allowOAuthError && response.StatusCode == HttpStatusCode.BadRequest))
        {
            string? errorBody = null;
            try { errorBody = await response.Content.ReadAsStringAsync(ct); } catch (Exception ex) when (ex is HttpRequestException or IOException) { }
            var statusCode = (int)response.StatusCode;
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => ProviderException.Localized("Error.Provider.Unauthorized", statusCode, retryAfterDelay: RetryAfterDelay(response), responseBody: errorBody),
                HttpStatusCode.Forbidden => ProviderException.Localized("Error.Provider.Forbidden", statusCode, retryAfterDelay: RetryAfterDelay(response), responseBody: errorBody),
                HttpStatusCode.TooManyRequests => ProviderException.Localized("Error.Provider.RateLimited", statusCode, retryAfterDelay: RetryAfterDelay(response), responseBody: errorBody),
                _ => ProviderException.Localized("Error.Provider.HttpStatus", statusCode, retryAfterDelay: RetryAfterDelay(response), responseBody: errorBody, messageArgs: [statusCode])
            };
        }
        try
        {
            var content = await response.Content.ReadAsStringAsync(ct);
            if (allowOAuthError && response.StatusCode == HttpStatusCode.Accepted && string.IsNullOrWhiteSpace(content)) return new JsonObject();
            return JsonNode.Parse(content)
                ?? throw ProviderException.Localized("Error.Provider.EmptyResponse", (int)response.StatusCode);
        }
        catch (System.Text.Json.JsonException) { throw ProviderException.Localized("Error.Provider.InvalidResponse", (int)response.StatusCode); }
    }
    private static readonly HashSet<string> TrustedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "platform.claude.com", "claude.ai", "api.anthropic.com", "chatgpt.com", "auth.openai.com", "api.openai.com",
        "api2.cursor.sh", "cursor.com", "oauth2.googleapis.com", "www.googleapis.com", "accounts.google.com",
        "cloudcode-pa.googleapis.com", "daily-cloudcode-pa.googleapis.com", "api.github.com", "github.com",
        "auth.x.ai", "api.x.ai", "cli-chat-proxy.grok.com", "ollama.com", "opencode.ai", "openrouter.ai",
        "api.z.ai", "z.ai", "api.capy.ai", "capy.ai", "ampcode.com", "authapi.ampcode.com",
        "localhost", "127.0.0.1", "::1", "[::1]"
    };

    private static bool BodyHasOAuthSecret(object? body) => body switch
    {
        null => false,
        Dictionary<string, string> form => form.Keys.Any(IsOAuthSecretKey),
        _ => System.Text.Json.JsonSerializer.SerializeToNode(body) is JsonObject obj && obj.Any(p => IsOAuthSecretKey(p.Key))
    };
    private static bool IsOAuthSecretKey(string key)
        => key.Equals("refresh_token", StringComparison.OrdinalIgnoreCase) || key.Equals("client_secret", StringComparison.OrdinalIgnoreCase);

    public static void ValidateCredentialUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw ProviderException.Localized("Error.Provider.InvalidUrl");
        var isHttps = uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isLoopbackHttp = uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLoopbackHttp)
            throw ProviderException.Localized("Error.Provider.InsecureUrl");
        if (!TrustedHosts.Contains(uri.Host))
            throw ProviderException.Localized("Error.Provider.UntrustedHost");
    }

    private static TimeSpan? RetryAfterDelay(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry is null) return null;
        if (retry.Delta is { } delta) return delta;
        return retry.Date is { } date ? date - DateTimeOffset.UtcNow : null;
    }

    public Task<JsonNode> GetAsync(string url, string? token = null, Dictionary<string, string>? headers = null, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, url, token, headers: headers, ct: ct);
    public void Dispose() => client.Dispose();
}

public static class Json
{
    public static string? Text(this JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
    public static double? Number(this JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        return double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
    }
    public static bool? Bool(this JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var value) ? value : null;
    public static DateTimeOffset? Date(this JsonNode? node)
    {
        if (node.Number() is double n)
        {
            try { return DateTimeOffset.FromUnixTimeSeconds(checked((long)n)); } catch (ArgumentOutOfRangeException) { return null; } catch (OverflowException) { return null; }
        }
        return DateTimeOffset.TryParse(node.Text(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }
    public static ProviderException Invalid() => ProviderException.Localized("Error.Provider.InvalidData");
}
