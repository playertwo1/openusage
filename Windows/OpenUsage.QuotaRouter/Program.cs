using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenUsage.QuotaRouter;

// Commands:
//   mcp      [--config F] [--snapshot-file F --now ISO]   stdio MCP server (the T3 integration)
//   suggest  --provider P --model M --profile short|long [--catalog F] [--config F] [--snapshot-file F --now ISO]
//   pair     [--config F]                                 dedicated pairing; code typed here, token to Credential Manager
//   unpair   [--config F]                                 forget the local token (revoke the device in the app too)
var argList = args.ToList();
string? Opt(string name)
{
    var i = argList.IndexOf(name);
    return i >= 0 && i + 1 < argList.Count ? argList[i + 1] : null;
}

Console.OutputEncoding = new UTF8Encoding(false);
var command = argList.FirstOrDefault() ?? "help";
var configPath = Opt("--config") ?? RouterConfig.DefaultPath;

try
{
    switch (command)
    {
        case "mcp":
            {
                var (service, bridgeClient) = BuildService();
                using (bridgeClient)
                {
                    var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
                    var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                    await new McpServer(service).RunAsync(stdin, stdout);
                    return 0;
                }
            }
        case "suggest":
            {
                var (service, bridgeClient) = BuildService();
                using (bridgeClient)
                {
                    var a = new JsonObject
                    {
                        ["provider"] = Opt("--provider"),
                        ["model"] = Opt("--model"),
                        ["profile"] = Opt("--profile") ?? "short",
                        ["quotaGroup"] = Opt("--quota-group"),
                        ["environment"] = Opt("--environment")
                    };
                    if (Opt("--catalog") is string catalogFile)
                    {
                        var cat = JsonNode.Parse(File.ReadAllText(catalogFile));
                        a["availableInstances"] = (cat is JsonObject catObj && catObj["providers"] is JsonNode providers ? providers : cat)?.DeepClone();
                    }
                    var result = await service.SuggestAsync(McpServer.ParseRequest(a), CancellationToken.None);
                    Console.WriteLine(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                    return result["recommendation"] is null ? 2 : 0;
                }
            }
        case "pair":
            {
                var config = File.Exists(configPath) ? RouterConfig.Load(configPath) : new RouterConfig();
                using var client = new BridgeClient(BridgeClient.RequireLoopback(config.BridgeUrl));
                string? code;
                if (Opt("--code-file") is string codeFile)
                {
                    code = File.ReadAllText(codeFile).Trim(); // one-time code, valid 5 min; file is read once and never logged
                }
                else
                {
                    Console.Write("No OpenUsage deste notebook: Settings → Android Companion → gerar código de pareamento.\nDigite o código aqui (não cole em chat): ");
                    code = Console.ReadLine()?.Trim();
                }
                if (string.IsNullOrEmpty(code)) { Console.Error.WriteLine("Nenhum código digitado."); return 1; }
                var (token, deviceId, hostId) = await client.PairAsync(code);
                CredentialStore.Write(token);
                config.PairedDeviceId = deviceId;
                if (!string.IsNullOrWhiteSpace(hostId)) config.HostId = hostId;
                config.Save(configPath);
                Console.WriteLine($"Pareado como dispositivo {deviceId}{(string.IsNullOrWhiteSpace(hostId) ? "" : $" (host {hostId})")}. Token guardado no Credential Manager ({CredentialStore.Target}).");
                return 0;
            }
        case "accounts":
            {
                // For the manual mapping step: opaque IDs, provider and window percentages only (no labels, e-mails or tokens).
                var config = File.Exists(configPath) ? RouterConfig.Load(configPath) : new RouterConfig();
                var token = CredentialStore.Read() ?? throw new RouterException("not_paired", "Roteador não pareado. Rode: OpenUsage.QuotaRouter pair.");
                var snap = Snapshot.Parse(await BridgeClient.FetchSnapshotWithFallbackAsync(config, token, CancellationToken.None));
                foreach (var a in snap.Accounts)
                {
                    var mapped = config.Accounts.FirstOrDefault(e => e.AccountId == a.AccountId);
                    var limits = string.Join("  ", a.Limits.Select(l => $"{l.MetricId}={(l.UsedPercent is double u ? $"{100 - u:0.#}% livre" : "?")}({l.Status}{(l.ObservedAt is DateTimeOffset o ? $", {(DateTimeOffset.UtcNow - o).TotalMinutes:0} min" : "")})"));
                    Console.WriteLine($"{a.AccountId}  {a.Provider,-11}  {(mapped is null ? "(sem mapa)" : $"→ {mapped.ProviderInstanceId}")}\n    {limits}");
                }
                return 0;
            }
        case "on":
        case "off":
            {
                var config = RouterConfig.Load(configPath);
                config.Enabled = command == "on";
                config.Save(configPath);
                Console.WriteLine(config.Enabled ? "Roteador ligado: agentes do T3 voltam a escolher subagente pela cota." : "Roteador desligado: agentes delegam normalmente.");
                return 0;
            }
        case "status":
            {
                var config = RouterConfig.Load(configPath);
                Console.WriteLine($"Roteador: {(config.Enabled ? "ligado" : "desligado")}");
                Console.WriteLine($"Pareado: {(CredentialStore.Read() is null ? "não" : $"sim ({config.PairedDeviceId})")}");
                Console.WriteLine($"Fallback LAN (127.0.0.1:{config.LanPort}): {(config.LanFallback && !string.IsNullOrWhiteSpace(config.HostId) ? $"pronto ({config.HostId})" : "inativo (re-pareie para salvar hostId)")}");
                Console.WriteLine($"Contas mapeadas: {config.Accounts.Count}; erros de mapa: {config.Validate().Count}");
                return 0;
            }
        case "unpair":
            {
                var removed = CredentialStore.Delete();
                var device = File.Exists(configPath) ? RouterConfig.Load(configPath).PairedDeviceId : null;
                Console.WriteLine(removed ? "Token local removido do Credential Manager." : "Nenhum token local encontrado.");
                Console.WriteLine($"Revogue também no OpenUsage (Settings → Android Companion → dispositivos){(device is null ? "" : $": {device}")}.");
                return 0;
            }
        default:
            Console.WriteLine("Uso: OpenUsage.QuotaRouter mcp | suggest | accounts | on | off | status | pair | unpair  (veja README-quota-router.md)");
            return command == "help" ? 0 : 1;
    }
}
catch (RouterException ex)
{
    // Only our own messages; never tokens, prompts or raw bridge bodies.
    Console.Error.WriteLine($"[{ex.Code}] {ex.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    return 0;
}
catch (Exception ex)
{
    // Concise fallback; never log credentials, tokens, prompts or raw payloads.
    Console.Error.WriteLine($"[internal_error] Erro inesperado ({ex.GetType().Name}).");
    return 1;
}

(SuggestService Service, BridgeClient? BridgeClient) BuildService()
{
    var config = RouterConfig.Load(configPath);
    if (Opt("--snapshot-file") is string fixture)
    {
        var now = Opt("--now") is string n ? DateTimeOffset.Parse(n, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : DateTimeOffset.UtcNow;
        return (new SuggestService(config, _ => Task.FromResult(Snapshot.Parse(File.ReadAllText(fixture))), () => now, "fixture"), null);
    }
    if (Opt("--now") is not null) throw new RouterException("now_requires_fixture", "--now só vale com --snapshot-file.");
    var baseUrl = BridgeClient.RequireLoopback(config.BridgeUrl);
    var bridgeClient = new BridgeClient(baseUrl);
    var fetcher = new BridgeSnapshotFetcher(config, bridgeClient);
    var service = new SuggestService(config, async ct =>
    {
        var token = CredentialStore.Read() ?? throw new RouterException("not_paired", "Roteador não pareado. Rode: OpenUsage.QuotaRouter pair.");
        return Snapshot.Parse(await fetcher.FetchAsync(token, ct));
    }, () => DateTimeOffset.UtcNow, "bridge",
    // Re-read the switch on every call so on/off takes effect without restarting the MCP server.
    RouterConfig.CreateEnabledReloadProbe(configPath, config.Enabled));
    return (service, bridgeClient);
}
