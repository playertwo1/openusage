namespace OpenUsage.Windows;

public enum ProviderKind
{
    Claude = 0,
    Codex = 1,
    Cursor = 2,
    Antigravity = 3,
    Copilot = 4,
    Grok = 5,
    Ollama = 6,
    OpenCode = 7,
    OpenRouter = 8,
    Zai = 9,
    Amp = 10,
    Capy = 11
}

public static class Providers
{
    public static string Name(this ProviderKind kind) => kind switch
    {
        ProviderKind.Codex => "ChatGPT",
        ProviderKind.Zai => "Z.ai",
        _ => kind.ToString()
    };
    public static bool UsesApiKey(this ProviderKind kind) => kind is ProviderKind.Capy or ProviderKind.Ollama or ProviderKind.OpenCode or ProviderKind.OpenRouter or ProviderKind.Zai;
    /// <summary>OpenCode accounts saved before the Console sign-in hold a bare Go API key; a Console sign-in always carries its workspace.</summary>
    public const string OpenCodeOrgKey = "org_id";
    public static bool IsOpenCodeConsole(this Credential credential) => !string.IsNullOrWhiteSpace(credential.Extras?.GetValueOrDefault(OpenCodeOrgKey));
    /// <summary>Whether this saved credential is a pasted API key (old OpenCode accounts and Go keys stay keys).</summary>
    public static bool UsesApiKey(this ProviderKind kind, Credential credential) => kind.UsesApiKey() && !(kind == ProviderKind.OpenCode && credential.IsOpenCodeConsole());
    /// <summary>Providers that offer both a browser sign-in and an API key when adding an account.</summary>
    public static bool OffersConsoleSignIn(this ProviderKind kind) => kind == ProviderKind.OpenCode;
    public static string? KeyPage(this ProviderKind kind) => kind switch
    {
        ProviderKind.Capy => "https://capy.ai/settings/api",
        ProviderKind.Ollama => "https://ollama.com/settings/keys",
        ProviderKind.OpenCode => "https://opencode.ai/console",
        ProviderKind.OpenRouter => "https://openrouter.ai/settings/management-keys",
        ProviderKind.Zai => "https://z.ai/manage-apikey/apikey-list",
        _ => null
    };
    // Keep the Swift descriptor defaults; these also determine the tray summary.
    public static bool Pinned(this ProviderKind kind, string label) => kind switch
    {
        ProviderKind.Claude or ProviderKind.Codex => label is "Session" or "Weekly",
        ProviderKind.Cursor => label is "Cursor Models" or "Other Models",
        ProviderKind.Amp => label is "Agent Usage" or "Amp Free",
        ProviderKind.Antigravity => label is "Gemini 5h" or "Gemini",
        ProviderKind.Capy => label == "Credits",
        ProviderKind.Copilot => label == "Credits",
        ProviderKind.Grok => label == "Weekly",
        ProviderKind.Ollama => label == "Monthly",
        ProviderKind.OpenCode => label == "Session",
        ProviderKind.OpenRouter => label == "Balance",
        ProviderKind.Zai => label is "Session" or "Weekly",
        _ => false
    };
}

public sealed record Credential(string AccessToken, string? RefreshToken = null, DateTimeOffset? ExpiresAt = null,
    Dictionary<string, string>? Extras = null);
public sealed record Account(Guid Id, ProviderKind Kind, string Label, Credential Credential);
public sealed record Metric(string Label, double Value, double? Limit = null, string Unit = "percent", DateTimeOffset? ResetsAt = null, string? Text = null)
{
    public double? Percent => Limit is > 0 ? Math.Clamp(Value / Limit.Value * 100, 0, 100) : Unit == "percent" ? Math.Clamp(Value, 0, 100) : null;
    public string Display => Text ?? (Unit == "percent" ? $"{Value:0.#}% Used" : Limit.HasValue ? $"{Format(Value)} / {Format(Limit.Value)}" : Format(Value));
    private string Format(double value) => Unit == "usd" ? $"${value:0.00}" : $"{value:0.##}{(Unit is "count" or "percent" ? "" : " " + Unit)}";
}
public sealed record UsageSnapshot(string? Plan, IReadOnlyList<Metric> Metrics, IReadOnlyList<ResetItem>? Resets = null);
public enum ResetKind { Session, Weekly, Fable, FullReset, Other }
public sealed record ResetItem(string Id, ResetKind Kind, string Title, string RefillsDescription, DateTimeOffset? ExpiresAt, bool UsableNow, string? GrantId = null, string? RecordId = null);
public enum ResetClaimStatus { Claimed, Refused, Ambiguous, Failed }
public sealed record ResetClaimOutcome(ResetClaimStatus Status, string Message, bool ShouldRefresh);
public sealed record LoginResult(string Label, Credential Credential);
public sealed record LoginPrompt(
    string Message,
    string? Url = null,
    string? Code = null,
    bool AcceptsPastedCode = false,
    string? MessageKey = null,
    object[]? MessageArgs = null)
{
    internal static LoginPrompt Localized(
        string messageKey,
        string? url = null,
        string? code = null,
        bool acceptsPastedCode = false,
        object[]? messageArgs = null)
        => new(
            messageArgs is { Length: > 0 } ? AppStrings.Format(messageKey, AppLanguage.En, null, messageArgs) : AppStrings.Get(messageKey, AppLanguage.En),
            url,
            code,
            acceptsPastedCode,
            messageKey,
            messageArgs);
}

public sealed class ProviderException(
    string message,
    int? statusCode = null,
    DateTimeOffset? retryAfter = null,
    bool requiresReauth = false,
    TimeSpan? retryAfterDelay = null,
    string? messageKey = null,
    object[]? messageArgs = null) : Exception(message)
{
    /// <summary>Raw HTTP error body when the provider sent one; used to tell an OpenCode EntitlementError from a rejected key.</summary>
    public string? ResponseBody { get; init; }
    public int? StatusCode { get; } = statusCode;
    public DateTimeOffset? RetryAfter { get; } = retryAfter;
    /// <summary>Atraso relativo do cabeçalho Retry-After; o coordenador o aplica sobre o relógio atual.</summary>
    public TimeSpan? RetryAfterDelay { get; } = retryAfterDelay;
    public bool RequiresReauth { get; } = requiresReauth || statusCode == 401;
    public string? MessageKey { get; init; } = messageKey;
    public object[]? MessageArgs { get; init; } = messageArgs;

    internal static ProviderException Localized(
        string messageKey,
        int? statusCode = null,
        DateTimeOffset? retryAfter = null,
        bool requiresReauth = false,
        TimeSpan? retryAfterDelay = null,
        string? responseBody = null,
        object[]? messageArgs = null)
        => new(
            messageArgs is { Length: > 0 } ? AppStrings.Format(messageKey, AppLanguage.En, null, messageArgs) : AppStrings.Get(messageKey, AppLanguage.En),
            statusCode,
            retryAfter,
            requiresReauth,
            retryAfterDelay,
            messageKey,
            messageArgs)
        {
            ResponseBody = responseBody
        };
}
