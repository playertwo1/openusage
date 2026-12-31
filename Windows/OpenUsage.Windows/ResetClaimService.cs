using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenUsage.Windows;

/// <summary>
/// Spends one accumulated reset (Claude grant or ChatGPT credit) the user picked. A claim is never retried
/// by this class: a POST whose answer never arrived may have landed, so the outcome is <see cref="ResetClaimStatus.Ambiguous"/>,
/// the caller refreshes, and the user confirms again (under the same request id, so the provider can answer "already used").
/// </summary>
public sealed partial class ResetClaimService(
    Api api,
    UsageService usage,
    ProviderLogin login,
    AccountStore store,
    Func<DateTimeOffset>? clock = null,
    Func<Account, CancellationToken, Task<Credential>>? renewCredential = null)
{
    private static readonly Dictionary<string, string> ClaudeHeaders = new()
    {
        ["anthropic-beta"] = "oauth-2025-04-20",
        ["User-Agent"] = "claude-cli/2.1.294 (external, cli)"
    };

    /// <summary>The request id of each claim whose answer never arrived, by account and reset, so a retry replays the same claim.</summary>
    private readonly ConcurrentDictionary<string, string> unsettled = new(StringComparer.Ordinal);

    private DateTimeOffset Now() => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    [GeneratedRegex("^[a-z0-9_-]{1,40}$")] private static partial Regex GrantIdPattern();
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex RequestIdPattern();

    private static ResetClaimOutcome Outcome(ResetClaimStatus status, string message, bool refresh) => new(status, message, refresh);
    private static ResetClaimOutcome Gone() =>
        Outcome(ResetClaimStatus.Refused, "That reset is no longer available.", true);

    private const string SignInAgain = "Your sign-in expired. Use Sign In Again to renew it (your settings are kept).";

    public async Task<ResetClaimOutcome> ClaimAsync(Account account, ResetItem item, string requestId, CancellationToken ct = default)
    {
        // A refresh token is single-use: always start from the credential the store holds now, never from a stale Account the caller kept.
        var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id) ?? account;
        var outcome = await ClaimCoreAsync(latest, item, requestId, ct);
        // After a claim that landed or may have landed, the cached reset lists are stale.
        if (outcome.ShouldRefresh) usage.InvalidateResetCache(account.Kind, account.Id);
        return outcome;
    }

    private async Task<ResetClaimOutcome> ClaimCoreAsync(Account account, ResetItem item, string requestId, CancellationToken ct)
    {
        if (account.Kind is not (ProviderKind.Claude or ProviderKind.Codex))
            return Outcome(ResetClaimStatus.Refused, "This provider has no resets to use.", false);
        var recordKey = account.Kind == ProviderKind.Claude ? item.GrantId : item.RecordId;
        if (string.IsNullOrEmpty(recordKey)) return Gone();

        Credential credential;
        try { credential = await FreshCredentialAsync(account, ct); }
        catch (ProviderException error)
        {
            return Outcome(ResetClaimStatus.Failed, error.RequiresReauth || error.StatusCode == 401
                ? SignInAgain : error.Message, false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or TaskCanceledException)
        {
            return Outcome(ResetClaimStatus.Failed, "Couldn't connect. Check your internet connection and try again.", false);
        }

        // Re-read the provider's state right before spending: the list on screen may be hours old.
        JsonNode source;
        try { source = await usage.FetchResetSourceAsync(account.Kind, credential, ct); }
        catch (ProviderException error) when (error.StatusCode == 401)
        {
            return Outcome(ResetClaimStatus.Failed, SignInAgain, false);
        }
        catch (ProviderException error)
        {
            return Outcome(ResetClaimStatus.Failed, "Couldn't check the reset before using it: " + error.Message, false);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or TaskCanceledException)
        {
            return Outcome(ResetClaimStatus.Failed, "Couldn't connect. Check your internet connection and try again.", false);
        }
        var live = account.Kind == ProviderKind.Claude ? UsageMappers.ClaudeResets(source, Now()) : UsageMappers.CodexResets(source, Now());
        var current = live.FirstOrDefault(r => (account.Kind == ProviderKind.Claude ? r.GrantId : r.RecordId) == recordKey);
        if (current is null) return Gone();
        if (!current.UsableNow)
            return Outcome(ResetClaimStatus.Refused, "That reset can't be used right now.", true);

        return account.Kind == ProviderKind.Claude
            ? await ClaimClaudeAsync(account, credential, current, source, requestId, ct)
            : await ClaimCodexAsync(account, credential, current, requestId, ct);
    }

    private async Task<Credential> FreshCredentialAsync(Account account, CancellationToken ct)
    {
        var credential = account.Credential;
        if (!ProviderLogin.NeedsRefresh(account.Kind, credential, Now())) return credential;
        if (renewCredential is not null) return await renewCredential(account, ct);
        credential = await login.RefreshAsync(account.Kind, credential, ct);
        var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
        if (latest is not null && !CredentialsMatch(latest.Credential, account.Credential)) return latest.Credential;
        try { store.UpdateCredential(account.Id, account.Kind, credential); }
        catch (InvalidOperationException) { /* the account was removed meanwhile; this claim still runs with the renewed token */ }
        return credential;
    }

    private static bool CredentialsMatch(Credential a, Credential b) =>
        string.Equals(a.AccessToken, b.AccessToken, StringComparison.Ordinal)
        && string.Equals(a.RefreshToken, b.RefreshToken, StringComparison.Ordinal);

    private async Task<ResetClaimOutcome> ClaimClaudeAsync(Account account, Credential credential, ResetItem item, JsonNode grants, string requestId, CancellationToken ct)
    {
        var grantId = item.GrantId!;
        var key = account.Id.ToString("N") + "/" + grantId;
        // A claim whose answer never arrived may have landed; replaying its request id lets Anthropic answer "already_used".
        var hadUnsettled = unsettled.TryGetValue(key, out var priorRequest);
        var request = hadUnsettled ? priorRequest! : requestId;
        if (!GrantIdPattern().IsMatch(grantId) || !RequestIdPattern().IsMatch(request))
            return Outcome(ResetClaimStatus.Refused, "Couldn't use this reset: its identifier isn't valid.", false);

        string? organization = credential.Extras?.GetValueOrDefault("account_identity") is { } identity && identity.Contains('/')
            ? identity[(identity.LastIndexOf('/') + 1)..] : null;
        if (string.IsNullOrEmpty(organization))
        {
            try
            {
                var profile = await api.GetAsync("https://api.anthropic.com/api/oauth/profile", credential.AccessToken,
                    new() { ["anthropic-beta"] = "oauth-2025-04-20" }, ct);
                organization = profile["organization"]?["uuid"].Text();
            }
            catch (ProviderException error) when (error.StatusCode == 401)
            {
                return Outcome(ResetClaimStatus.Failed, SignInAgain, false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is ProviderException or HttpRequestException or TaskCanceledException)
            {
                return Outcome(ResetClaimStatus.Failed, "Couldn't prepare the reset. Check your internet connection and try again.", false);
            }
        }
        if (string.IsNullOrEmpty(organization) || !Regex.IsMatch(organization, "^[A-Za-z0-9-]{1,64}$"))
            return Outcome(ResetClaimStatus.Failed, "Couldn't identify this Claude organization, so the reset wasn't used.", false);

        // Remember the request id before anything leaves the machine: if the POST is cancelled or dies unexpectedly, the next attempt must replay it.
        unsettled[key] = request;
        JsonNode answer;
        try
        {
            answer = await api.SendAsync(HttpMethod.Post, $"https://api.anthropic.com/api/organizations/{organization}/reset_rate_limits",
                credential.AccessToken, new { program = "cedar_ember", grant_id = grantId, request_id = request }, ClaudeHeaders, ct);
        }
        catch (ProviderException error) { return Settle(key, request, ClassifyClaudeError(error), keepIfUnsettled: hadUnsettled); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { return Settle(key, request, Unconfirmed()); }

        // HTTP 200 whose body isn't an object can't be read as an answer: the claim may have landed.
        if (answer is not JsonObject) return Settle(key, request, Unconfirmed());
        var result = answer["result"].Text();
        if (result == "unavailable") result = answer["reason"].Text();
        var outcome = result switch
        {
            "reset" or "already_used" => Outcome(ResetClaimStatus.Claimed, "Reset claimed. Enjoy!", true),
            "not_limited" => Outcome(ResetClaimStatus.Refused, "Your usage doesn't need a reset yet.", false),
            "ineligible" or "no_grant" or "unknown_grant" => Gone(),
            "not_next_grant" => Outcome(ResetClaimStatus.Refused, NotNextMessage(item, UsageMappers.ClaudeNextGrantKind(grants)), true),
            "reset_unconfirmed" or "stamp_indeterminate" => Unconfirmed(),
            "cooldown" or "paused" or "low_priority_active" => Outcome(ResetClaimStatus.Refused, "Resets can't be used right now. Try again later.", true),
            // An answer we don't know (HTTP 200) never proves the claim failed.
            _ => Unconfirmed()
        };
        return Settle(key, request, outcome);
    }

    private static string NotNextMessage(ResetItem item, ResetKind? next) => next is { } kind && kind != item.Kind
        ? $"Use the {UsageMappers.ResetTitle(kind)} reset first. Anthropic spends your resets in order."
        : "Use your other reset first. Anthropic spends your resets in order.";

    private static ResetClaimOutcome Unconfirmed() => Outcome(ResetClaimStatus.Ambiguous,
        "The reset may still be going through. Check the list again before trying once more.", true);

    private ResetClaimOutcome Settle(string key, string request, ResetClaimOutcome outcome, bool keepIfUnsettled = false)
    {
        // Only an unanswered or unconfirmed claim keeps its request id; a 4xx during a replay of an already-uncertain claim
        // (e.g. 429 after an earlier 502) must NOT discard the request id, because the earlier POST may have landed.
        if (outcome.Status == ResetClaimStatus.Ambiguous || keepIfUnsettled) unsettled[key] = request;
        else unsettled.TryRemove(key, out _);
        return outcome;
    }

    private static ResetClaimOutcome ClassifyClaudeError(ProviderException error)
    {
        if (error.StatusCode == 403 && error.ResponseBody?.Contains("scope requirement", StringComparison.Ordinal) == true)
            return Outcome(ResetClaimStatus.Refused, "This sign-in can't use resets. Remove the account and add it again to grant that permission.", false);
        return error.StatusCode switch
        {
            // A 401 is an expired or revoked session; Sign In Again renews it (and asks for user:inference) without losing settings.
            401 => Outcome(ResetClaimStatus.Refused, "This sign-in isn't accepted for resets. Use Sign In Again to renew it (your settings are kept).", false),
            403 => Outcome(ResetClaimStatus.Refused, "Anthropic refused to use this reset for this account.", false),
            429 => Outcome(ResetClaimStatus.Refused, "Anthropic is rate limiting requests. Try again later.", false),
            408 or >= 500 => Unconfirmed(),
            null => Unconfirmed(),
            // A 2xx that could not be read: the claim may have landed.
            >= 200 and < 300 => Unconfirmed(),
            _ => Outcome(ResetClaimStatus.Failed, "Couldn't reset usage. Please try again.", false)
        };
    }

    private async Task<ResetClaimOutcome> ClaimCodexAsync(Account account, Credential credential, ResetItem item, string requestId, CancellationToken ct)
    {
        var key = account.Id.ToString("N") + "/" + item.RecordId;
        var hadUnsettled = unsettled.TryGetValue(key, out var priorRequest);
        var request = hadUnsettled ? priorRequest! : requestId;
        if (string.IsNullOrWhiteSpace(request) || request.Length > 128)
            return Outcome(ResetClaimStatus.Refused, "Couldn't use this reset: its request identifier isn't valid.", false);
        unsettled[key] = request;
        JsonNode answer;
        try
        {
            answer = await api.SendAsync(HttpMethod.Post, "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits/consume",
                credential.AccessToken, new { redeem_request_id = request, credit_id = item.RecordId },
                UsageService.CodexResetHeaders(credential), ct);
        }
        catch (ProviderException error)
        {
            return Settle(key, request, error.StatusCode switch
            {
                401 or 403 => Outcome(ResetClaimStatus.Failed, SignInAgain, false),
                429 => Outcome(ResetClaimStatus.Refused, "ChatGPT is rate limiting requests. Try again later.", false),
                408 or >= 500 or null => Unconfirmed(),
                >= 200 and < 300 => Unconfirmed(),
                _ => Outcome(ResetClaimStatus.Failed, "Couldn't reset usage. Please try again.", false)
            }, keepIfUnsettled: hadUnsettled);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { return Settle(key, request, Unconfirmed()); }

        // Every protocol code arrives as HTTP 200 with the outcome in the body; already_redeemed proves an earlier claim landed.
        if (answer is not JsonObject) return Settle(key, request, Unconfirmed());
        return Settle(key, request, answer["code"].Text() switch
        {
            "reset" or "already_redeemed" => Outcome(ResetClaimStatus.Claimed, "Reset claimed. Enjoy!", true),
            "nothing_to_reset" => Outcome(ResetClaimStatus.Refused, "Your usage doesn't need a reset yet.", false),
            "no_credit" => Gone(),
            _ => Unconfirmed()
        });
    }
}
