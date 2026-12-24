using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenUsage.QuotaRouter;

/// <summary>Manual association: OpenUsage opaque account ID → T3 providerInstanceId. Never inferred.</summary>
public sealed record MapEntry(
    [property: JsonPropertyName("alias")] string Alias,
    [property: JsonPropertyName("accountId")] string AccountId,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("providerInstanceId")] string ProviderInstanceId,
    [property: JsonPropertyName("environment")] string Environment);

public sealed partial class RouterConfig
{
    /// <summary>User switch (on/off). Off: the tool answers router_off and agents delegate as usual.</summary>
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("bridgeUrl")] public string BridgeUrl { get; set; } = "http://127.0.0.1:18736";
    [JsonPropertyName("maxAgeMinutes")] public double MaxAgeMinutes { get; set; } = 10;
    [JsonPropertyName("reservePercent")] public double ReservePercent { get; set; } = 10;
    /// <summary>Weekly windows that renew within this many hours are drained first (0 turns it off).</summary>
    [JsonPropertyName("drainHorizonHours")] public double DrainHorizonHours { get; set; } = 48;
    /// <summary>For long tasks, a draining account still needs this much of its 5h window.</summary>
    [JsonPropertyName("drainMin5hPercent")] public double DrainMin5hPercent { get; set; } = 25;
    /// <summary>In the last hours before the weekly window renews, its reserve is released (0 keeps it always).</summary>
    [JsonPropertyName("reserveReleaseHours")] public double ReserveReleaseHours { get; set; } = 6;
    [JsonPropertyName("pairedDeviceId")] public string? PairedDeviceId { get; set; }
    [JsonPropertyName("hostId")] public string? HostId { get; set; }
    [JsonPropertyName("lanPort")] public int LanPort { get; set; } = 18737;
    [JsonPropertyName("lanFallback")] public bool LanFallback { get; set; } = true;
    [JsonPropertyName("accounts")] public List<MapEntry> Accounts { get; set; } = [];

    public static readonly string[] SupportedProviders = ["claude", "antigravity", "codex", "grok"];

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenUsage.QuotaRouter", "router.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static RouterConfig Load(string path)
    {
        if (!File.Exists(path)) throw new RouterException("config_missing", $"Configuração não encontrada: {path}. Copie router.example.json e preencha o mapa.");
        try { return JsonSerializer.Deserialize<RouterConfig>(File.ReadAllText(path), Json) ?? new RouterConfig(); }
        catch (JsonException) { throw new RouterException("config_invalid", "Configuração do roteador não é JSON válido."); }
    }

    /// <summary>Creates an enabled-state probe that preserves the last known value on transient config read errors.</summary>
    public static Func<bool> CreateEnabledReloadProbe(string path, bool initialEnabled) =>
        CreateEnabledReloadProbe(() => Load(path).Enabled, initialEnabled);

    public static Func<bool> CreateEnabledReloadProbe(Func<bool> loadEnabled, bool initialEnabled)
    {
        var lastKnown = initialEnabled;
        return () =>
        {
            try
            {
                lastKnown = loadEnabled();
                return lastKnown;
            }
            catch (Exception ex) when (ex is RouterException or IOException or UnauthorizedAccessException)
            {
                return lastKnown;
            }
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Structural validation of the whole map. Any error blocks every recommendation.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (MaxAgeMinutes is <= 0 or > 240) errors.Add("maxAgeMinutes deve estar entre 0 e 240.");
        if (ReservePercent is < 0 or >= 100) errors.Add("reservePercent deve estar entre 0 e 99.");
        if (DrainHorizonHours is < 0 or > 168) errors.Add("drainHorizonHours deve estar entre 0 e 168.");
        if (DrainMin5hPercent is < 0 or > 100) errors.Add("drainMin5hPercent deve estar entre 0 e 100.");
        if (ReserveReleaseHours is < 0 or > 48) errors.Add("reserveReleaseHours deve estar entre 0 e 48.");
        if (LanPort != 0 && LanPort is < 1024 or > 65535) errors.Add("lanPort deve ser 0 ou estar entre 1024 e 65535.");
        foreach (var e in Accounts)
        {
            if (string.IsNullOrWhiteSpace(e.Alias) || string.IsNullOrWhiteSpace(e.AccountId)
                || string.IsNullOrWhiteSpace(e.ProviderInstanceId) || string.IsNullOrWhiteSpace(e.Environment))
                errors.Add($"Entrada '{e.Alias}' incompleta: alias, accountId, provider, providerInstanceId e environment são obrigatórios.");
            else if (!IdPattern().IsMatch(e.ProviderInstanceId))
                errors.Add($"Entrada '{e.Alias}': providerInstanceId com formato inválido.");
            if (!SupportedProviders.Contains(e.Provider))
                errors.Add($"Entrada '{e.Alias}': provider '{e.Provider}' fora do MVP (claude, antigravity, codex, grok).");
        }
        foreach (var g in Accounts.GroupBy(e => e.Alias, StringComparer.Ordinal).Where(g => g.Count() > 1))
            errors.Add($"Alias duplicado: '{g.Key}'.");
        // The same OpenUsage account in two environments would count its balance twice.
        foreach (var g in Accounts.GroupBy(e => e.AccountId, StringComparer.Ordinal).Where(g => g.Count() > 1))
            errors.Add($"Conta do OpenUsage mapeada mais de uma vez ({string.Join(", ", g.Select(x => x.Alias))}); o mesmo saldo não pode ser usado duas vezes.");
        foreach (var g in Accounts.GroupBy(e => (e.Environment, e.ProviderInstanceId)).Where(g => g.Count() > 1))
            errors.Add($"providerInstanceId '{g.Key.ProviderInstanceId}' mapeado para mais de uma conta no ambiente '{g.Key.Environment}'.");
        return errors;
    }

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,128}$")]
    private static partial Regex IdPattern();
}
