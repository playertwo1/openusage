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
            var service = BuildService();
            var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            await new McpServer(service).RunAsync(stdin, stdout);
            return 0;
        }
        case "suggest":
        {
            var service = BuildService();
            var a = new JsonObject
            {
                ["provider"] = Opt("--provider"), ["model"] = Opt("--model"), ["profile"] = Opt("--profile") ?? "short",
                ["quotaGroup"] = Opt("--quota-group"), ["environment"] = Opt("--environment")
            };
            if (Opt("--catalog") is string catalogFile)
            {
                var cat = JsonNode.Parse(File.ReadAllText(catalogFile));
                a["availableInstances"] = (cat?["providers"] ?? cat)?.DeepClone();
            }
            var result = await service.SuggestAsync(McpServer.ParseRequest(a), CancellationToken.None);
            Console.WriteLine(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return result["recommendation"] is null ? 2 : 0;
        }
        case "pair":
        {
            var config = File.Exists(configPath) ? RouterConfig.Load(configPath) : new RouterConfig();
            using var client = new BridgeClient(BridgeClient.RequireLoopback(config.BridgeUrl));
            Console.Write("No OpenUsage deste notebook: Settings → Android Companion → gerar código de pareamento.\nDigite o código aqui (não cole em chat): ");
            var code = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(code)) { Console.Error.WriteLine("Nenhum código digitado."); return 1; }
            var (token, deviceId) = await client.PairAsync(code);
            CredentialStore.Write(token);
            config.PairedDeviceId = deviceId;
            config.Save(configPath);
            Console.WriteLine($"Pareado como dispositivo {deviceId}. Token guardado no Credential Manager ({CredentialStore.Target}).");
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
            Console.WriteLine("Uso: OpenUsage.QuotaRouter mcp | suggest | pair | unpair  (veja README-quota-router.md)");
            return command == "help" ? 0 : 1;
    }
}
catch (RouterException ex)
{
    // Only our own messages; never tokens, prompts or raw bridge bodies.
    Console.Error.WriteLine($"[{ex.Code}] {ex.Message}");
    return 1;
}

SuggestService BuildService()
{
    var config = RouterConfig.Load(configPath);
    if (Opt("--snapshot-file") is string fixture)
    {
        var now = Opt("--now") is string n ? DateTimeOffset.Parse(n, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : DateTimeOffset.UtcNow;
        return new SuggestService(config, _ => Task.FromResult(Snapshot.Parse(File.ReadAllText(fixture))), () => now, "fixture");
    }
    if (Opt("--now") is not null) throw new RouterException("now_requires_fixture", "--now só vale com --snapshot-file.");
    var baseUrl = BridgeClient.RequireLoopback(config.BridgeUrl);
    return new SuggestService(config, async ct =>
    {
        var token = CredentialStore.Read() ?? throw new RouterException("not_paired", "Roteador não pareado. Rode: OpenUsage.QuotaRouter pair.");
        using var client = new BridgeClient(baseUrl);
        return Snapshot.Parse(await client.GetSnapshotJsonAsync(token, ct));
    }, () => DateTimeOffset.UtcNow, "bridge");
}
