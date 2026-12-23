using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenUsage.Windows;

/// <summary>
/// Amp reports usage only as the text <c>amp usage</c> prints, through its internal JSON-RPC API (<c>userDisplayBalanceInfo</c>):
/// <code>
/// Signed in as amp@example.com (example)
/// Amp Megawatt Tier: agent usage $19.98 of $20.00 remaining (100%), orb usage 737.6h of 750h a1.small orb hours remaining (98%) - period 2026-11-09 to 2026-12-09, ends in 29 days
/// Amp Free: 61% remaining today (resets daily)
/// Individual credits: $57.45 remaining (set up auto-reload to avoid running out) - https://ampcode.com/settings
/// </code>
/// Each row shows only what its line states. Workspace balances are left out.
/// </summary>
public static class AmpUsage
{
    public const string BalanceUrl = "https://ampcode.com/api/internal?userDisplayBalanceInfo";

    private static readonly Regex Tier = new(@"Amp (?<plan>[^\n]+?) Tier: agent usage \$(?<left>[0-9.,]+) of \$(?<limit>[0-9.,]+) remaining(?<rest>[^\n]*)", RegexOptions.CultureInvariant);
    private static readonly Regex Orb = new(@"orb usage (?<left>[0-9.,]+)h of (?<limit>[0-9.,]+)h", RegexOptions.CultureInvariant);
    private static readonly Regex Period = new(@"period (?<start>\d{4}-\d{2}-\d{2}) to (?<end>\d{4}-\d{2}-\d{2})", RegexOptions.CultureInvariant);
    private static readonly Regex FreeDollars = new(@"Amp Free: \$(?<left>[0-9.,]+)\s*/\s*\$(?<limit>[0-9.,]+) remaining", RegexOptions.CultureInvariant);
    private static readonly Regex FreePercent = new(@"Amp Free: (?<left>[0-9.]+)% remaining", RegexOptions.CultureInvariant);
    private static readonly Regex Credits = new(@"Individual credits: \$(?<left>[0-9.,]+) remaining", RegexOptions.CultureInvariant);
    private static readonly Regex SignedIn = new(@"Signed in as (?<email>[^\s(]+)", RegexOptions.CultureInvariant);

    public static UsageSnapshot Map(JsonNode? body)
    {
        var text = DisplayText(body) ?? throw Json.Invalid();
        string? plan = null;
        var rows = new List<Metric>();

        var tier = Tier.Match(text);
        if (tier.Success && Number(tier.Groups["left"].Value) is double left && Number(tier.Groups["limit"].Value) is double limit && limit > 0)
        {
            plan = tier.Groups["plan"].Value;
            var rest = tier.Groups["rest"].Value;
            var reset = BillingEnd(rest);
            rows.Add(new("Agent Usage", Math.Round((limit - left) * 100) / 100, limit, "usd", reset));
            var orb = Orb.Match(rest);
            if (orb.Success && Number(orb.Groups["left"].Value) is double orbLeft && Number(orb.Groups["limit"].Value) is double orbLimit && orbLimit > 0)
                rows.Add(new("Orb Hours", Math.Round((orbLimit - orbLeft) * 10) / 10, orbLimit, "hours", reset));
        }

        var free = FreeDollars.Match(text);
        if (free.Success && Number(free.Groups["left"].Value) is double freeLeft && Number(free.Groups["limit"].Value) is double freeLimit && freeLimit > 0)
            rows.Add(new("Amp Free", Math.Clamp((freeLimit - freeLeft) / freeLimit * 100, 0, 100)));
        else if ((free = FreePercent.Match(text)).Success && Number(free.Groups["left"].Value) is double remaining)
            rows.Add(new("Amp Free", Math.Clamp(100 - remaining, 0, 100)));
        if (plan is null && rows.Any(r => r.Label == "Amp Free")) plan = "Free";

        var credits = Credits.Match(text);
        if (credits.Success && Number(credits.Groups["left"].Value) is double balance)
            rows.Add(new("Individual Credits", balance, Unit: "usd"));

        if (rows.Count == 0) throw Json.Invalid();
        return new(plan, rows);
    }

    /// <summary>The address after "Signed in as", which names the account.</summary>
    public static string? Email(JsonNode? body)
    {
        var match = DisplayText(body) is { } text ? SignedIn.Match(text) : null;
        return match is { Success: true } ? match.Groups["email"].Value : null;
    }

    /// <summary>One authenticated read of Amp's balance text; the sign-in also calls it to prove usage is readable.</summary>
    public static Task<JsonNode> FetchBodyAsync(Api api, Credential credential, CancellationToken ct) =>
        api.SendAsync(HttpMethod.Post, BalanceUrl, credential.AccessToken,
            body: new { method = "userDisplayBalanceInfo", @params = new { } }, ct: ct);

    public static async Task<UsageSnapshot> FetchAsync(Api api, Credential credential, CancellationToken ct) =>
        Map(await FetchBodyAsync(api, credential, ct));

    private static string? DisplayText(JsonNode? body) =>
        ((body as JsonObject)?["result"] as JsonObject)?["displayText"].Text()?.Replace("**", "");

    private static double? Number(string text) =>
        double.TryParse(text.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    /// <summary>The tier's billing dates are whole days, read as UTC midnights.</summary>
    private static DateTimeOffset? BillingEnd(string text)
    {
        var match = Period.Match(text);
        if (!match.Success) return null;
        const DateTimeStyles style = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        return DateTimeOffset.TryParseExact(match.Groups["start"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, style, out var start)
            && DateTimeOffset.TryParseExact(match.Groups["end"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, style, out var end)
            && end > start ? end : null;
    }
}
