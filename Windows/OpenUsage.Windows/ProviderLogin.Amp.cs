using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public sealed partial class ProviderLogin
{
    // The Amp CLI's own public WorkOS client.
    internal const string AmpClient = "client_01JNSEYM3V0J5AXK4YXNXRXTGP";
    internal const string AmpAuthenticateUrl = "https://authapi.ampcode.com/user_management/authenticate";
    private const string AmpDeviceUrl = "https://authapi.ampcode.com/user_management/authorize/device";
    private const string AmpVerificationPage = "https://ampcode.com/auth/cli/device";

    /// <summary>Amp's WorkOS device sign-in through the page <c>amp login</c> opens. The account takes the address Amp's usage text reports, so the sign-in proves it can read usage.</summary>
    public async Task<LoginResult> AmpAsync(Func<LoginPrompt, CancellationToken, Task<string?>> prompt, CancellationToken ct)
    {
        var start = await api.SendAsync(HttpMethod.Post, AmpDeviceUrl, body: new Dictionary<string, string> { ["client_id"] = AmpClient }, ct: ct);
        var userCode = Required(start, "user_code");
        string? verification = null;
        foreach (var candidate in new[] { AmpVerificationPage + "?user_code=" + Uri.EscapeDataString(userCode), start["verification_uri_complete"].Text(), start["verification_uri"].Text() })
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && uri.Scheme == "https" && !string.IsNullOrEmpty(uri.Host)) { verification = uri.AbsoluteUri; break; }
        if (verification is null) throw Json.Invalid();
        var data = await PollDeviceCodeAsync(start, AmpClient, AmpAuthenticateUrl, verification, "Amp device sign-in was denied.", "Error.Login.AmpDeviceDenied", prompt, ct, defaultExpirySeconds: 300);
        var credential = Token(data);
        var balance = await AmpUsage.FetchBodyAsync(api, credential, ct);
        var userId = Jwt(credential.AccessToken)?["sub"].Text();
        return new(AmpUsage.Email(balance) ?? "Amp Account", credential with { Extras = Identity(userId is null ? null : "amp:" + userId) });
    }

    /// <summary>WorkOS rotates the refresh token on every renewal and reports no <c>expires_in</c>; the access token's own <c>exp</c> says when it lapses, five minutes after it was granted.</summary>
    public async Task<Credential> RefreshAmpAsync(Credential credential, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(credential.RefreshToken)) return credential;
        var data = await api.SendAsync(HttpMethod.Post, AmpAuthenticateUrl,
            body: new { client_id = AmpClient, grant_type = "refresh_token", refresh_token = credential.RefreshToken }, ct: ct, allowOAuthError: true);
        if (string.IsNullOrEmpty(data["access_token"].Text()))
        {
            if (data["error"].Text() is not null) throw new ProviderException("Your sign-in has expired. Sign in again.", requiresReauth: true, messageKey: "Error.Login.SessionExpired");
            throw Json.Invalid();
        }
        var token = Token(data, credential);
        return token with { ExpiresAt = Jwt(token.AccessToken)?["exp"].Date() };
    }
}
