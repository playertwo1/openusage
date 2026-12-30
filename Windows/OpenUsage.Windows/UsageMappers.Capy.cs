using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>Capy organization balances read through the public usage API with a read-only key.</summary>
public static partial class UsageMappers
{
    public const string CapyBalanceUrl = "https://api.capy.ai/api/v1/usage/balance";

    /// <summary>Credits are dollars as Capy reports them (grantedDollars/remainingDollars); Reviews and Minutes come from the "included" allowances.</summary>
    public static UsageSnapshot MapBalance(JsonNode? balanceBody)
    {
        if (balanceBody is not JsonObject body) throw Json.Invalid();
        var rows = new List<Metric>();
        var reset = F(body, "resetsAt").Date();
        if (CapyBalance("Credits", "usd", F(body, "unlimited").Bool() == true, F(body, "remainingDollars").Number(), F(body, "grantedDollars").Number(), reset) is { } credits)
            rows.Add(credits);
        var included = Items(F(body, "included")).ToList();
        var features = included.Select(a => F(a, "feature").Text()).ToList();
        if (features.Distinct().Count() != features.Count) throw Json.Invalid();
        foreach (var allowance in included)
        {
            var unit = F(allowance, "unit").Text()?.ToLowerInvariant();
            var label = (F(allowance, "feature").Text(), unit) switch
            {
                ("review_credits", "credits") => "Reviews",
                ("machine_minutes", "minutes") => "Minutes",
                _ => null
            };
            if (label is null) continue;
            if (CapyBalance(label, label == "Minutes" ? "minutes" : "count", false, F(allowance, "remaining").Number(), F(allowance, "granted").Number(), F(allowance, "resetsAt").Date()) is { } row)
                rows.Add(row);
        }
        return Result(null, rows);
    }

    /// <summary>The organization a balance answer names, so a new account is labelled after it.</summary>
    public static string? OrganizationName(JsonNode? balanceBody)
    {
        var name = F(F(balanceBody, "organization"), "name").Text()?.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private static Metric? CapyBalance(string label, string unit, bool unlimited, double? remaining, double? granted, DateTimeOffset? reset)
    {
        if (unlimited) return new(label, 0, Unit: unit, Text: "Unlimited");
        if (remaining is not double left) return null;
        if (granted is not double total || total <= 0)
            return new(label, left, Unit: unit, Text: unit == "usd" ? string.Create(CultureInfo.InvariantCulture, $"{(left < 0 ? "-" : "")}${Math.Abs(left):0.00} left") : string.Create(CultureInfo.InvariantCulture, $"{left:0.##} left"));
        // Overdrawn (negative remaining): a used-up meter at 100% used with its reset kept; Text carries the signed amount owed.
        if (left < 0 || left > total)
            return left < 0
                ? new(label, total, total, unit, reset, unit == "usd" ? string.Create(CultureInfo.InvariantCulture, $"-${-left:0.00}") : string.Create(CultureInfo.InvariantCulture, $"{left:0.##}"))
                : new(label, left, Unit: unit, Text: string.Create(CultureInfo.InvariantCulture, $"{left:0.##} left"));
        return new(label, total - left, total, unit, reset);
    }

    /// <summary>Reads /api/v1/usage/balance with the key as Bearer; a brief 503 (UsageUnavailable) is retried twice more.</summary>
    public static async Task<UsageSnapshot> FetchCapyAsync(Api api, Credential credential, CancellationToken ct = default, TimeSpan? retryDelay = null)
    {
        var body = await CapyBalanceBodyAsync(api, credential, ct, retryDelay);
        return MapBalance(body);
    }

    public static async Task<JsonNode> CapyBalanceBodyAsync(Api api, Credential credential, CancellationToken ct = default, TimeSpan? retryDelay = null)
    {
        var delay = retryDelay ?? TimeSpan.FromSeconds(1);
        for (var attempt = 0; ; attempt++)
        {
            try { return await api.GetAsync(CapyBalanceUrl, credential.AccessToken, ct: ct); }
            catch (ProviderException ex) when (ex.StatusCode == 503 && attempt < 2) { await Task.Delay(delay, ct); }
            catch (ProviderException ex) when (ex.StatusCode == 403)
            {
                throw new ProviderException("Capy didn't allow this key to read the organization's usage. Use a key with access to the whole organization.", 403, messageKey: "Error.Usage.CapyForbidden");
            }
        }
    }
}

/// <summary>Entry points the coordinator can wire into UsageService without touching UsageMappers.</summary>
public static class CapyUsage
{
    public static Task<UsageSnapshot> FetchAsync(Api api, Credential credential, CancellationToken ct = default, TimeSpan? retryDelay = null)
        => UsageMappers.FetchCapyAsync(api, credential, ct, retryDelay);
    public static UsageSnapshot MapBalance(JsonNode? body) => UsageMappers.MapBalance(body);
    public static string? OrganizationName(JsonNode? body) => UsageMappers.OrganizationName(body);
}
