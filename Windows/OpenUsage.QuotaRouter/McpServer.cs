using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.QuotaRouter;

/// <summary>Where snapshots come from: the live bridge (token in Credential Manager) or a fixture file for tests.</summary>
public sealed class SuggestService(RouterConfig config, Func<CancellationToken, Task<Snapshot>> snapshotSource, Func<DateTimeOffset> clock, string sourceName, Func<bool>? isEnabled = null)
{
    public const string OffReason = "Roteador de cota desligado pelo usuário (OpenUsage.QuotaRouter off). Delegue como faria normalmente, sem consultar cota.";

    public async Task<JsonObject> SuggestAsync(SuggestRequest request, CancellationToken ct)
    {
        if (!(isEnabled?.Invoke() ?? config.Enabled)) return NoRecommendation("router_off", OffReason);
        Snapshot snapshot;
        try { snapshot = await snapshotSource(ct); }
        catch (RouterException ex) { return NoRecommendation(ex.Code, ex.Message + " Preserve a escolha manual."); }
        var result = Recommender.Suggest(request, config, snapshot, clock());
        return ToJson(result, sourceName, clock());
    }

    private JsonObject NoRecommendation(string code, string reason) => new()
    {
        ["recommendation"] = null,
        ["noRecommendation"] = new JsonObject { ["code"] = code, ["reason"] = reason },
        ["source"] = sourceName,
        ["delegated"] = false,
        ["costNote"] = Recommender.CostNote
    };

    public static JsonObject ToJson(SuggestResult r, string source, DateTimeOffset now)
    {
        static string Iso(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
        JsonObject Cand(Candidate c) => new()
        {
            ["alias"] = c.Alias,
            ["providerInstanceId"] = c.ProviderInstanceId,
            ["remaining5hPercent"] = c.Remaining5h,
            ["remainingWeeklyPercent"] = c.RemainingWeekly,
            ["score"] = c.Score,
            ["observedAt"] = Iso(c.ObservedAt),
            ["weeklyResetsAt"] = c.WeeklyResetsAt is DateTimeOffset w ? Iso(w) : null,
            ["hoursToWeeklyReset"] = c.HoursToWeeklyReset(now),
            ["drain"] = c.Drain
        };
        var o = new JsonObject
        {
            ["recommendation"] = r.Recommendation is null ? null : Cand(r.Recommendation),
            ["model"] = r.Recommendation is null ? null : r.Model,
            ["quotaGroup"] = r.QuotaGroup,
            ["metrics"] = r.QuotaGroup is null ? null : new JsonObject { ["fiveHour"] = r.Metric5h, ["weekly"] = r.MetricWeekly },
            ["reason"] = r.Reason,
            ["alternatives"] = new JsonArray(r.Alternatives.Select(c => (JsonNode)Cand(c)).ToArray()),
            ["rejected"] = new JsonArray(r.Rejected.Select(x => (JsonNode)new JsonObject
            { ["alias"] = x.Alias, ["providerInstanceId"] = x.ProviderInstanceId, ["reason"] = x.Reason }).ToArray()),
            ["catalogVerified"] = r.CatalogVerified,
            ["evaluatedAt"] = Iso(now),
            ["source"] = source,
            ["delegated"] = false,
            ["costNote"] = Recommender.CostNote
        };
        if (r.NoRecommendationCode is not null)
            o["noRecommendation"] = new JsonObject { ["code"] = r.NoRecommendationCode, ["reason"] = r.Reason };
        return o;
    }
}

/// <summary>Minimal MCP server over stdio (newline-delimited JSON-RPC 2.0). Exposes one read-only tool.</summary>
public sealed class McpServer(SuggestService service)
{
    public const string ToolName = "quota_suggest_target";
    private const string FallbackProtocol = "2025-06-18";

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken ct = default)
    {
        string? line;
        while ((line = await input.ReadLineAsync(ct)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonObject? reply;
            try { reply = await HandleAsync(line, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { reply = Error(null, -32603, "Internal error"); }
            if (reply is null) continue;
            await output.WriteLineAsync(reply.ToJsonString());
            await output.FlushAsync(ct);
        }
    }

    public async Task<JsonObject?> HandleAsync(string line, CancellationToken ct)
    {
        JsonObject msg;
        try { msg = JsonNode.Parse(line) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { return Error(null, -32700, "Parse error"); }

        var id = msg["id"]?.DeepClone();
        if (id is null) return null; // notification (e.g. notifications/initialized)

        try
        {
            if (!SafeJson.TryGetString(msg["method"], out var method))
                return Error(id, -32600, "Invalid Request");

            var paramsNode = msg["params"];
            if (paramsNode is not null and not JsonObject)
                return Error(id, -32602, "Invalid params");
            var paramsObj = paramsNode as JsonObject;

            switch (method)
            {
                case "initialize":
                    var requested = FallbackProtocol;
                    if (paramsObj?["protocolVersion"] is JsonNode pvNode)
                    {
                        if (!SafeJson.TryGetString(pvNode, out var pv)) return Error(id, -32602, "Invalid params");
                        requested = pv;
                    }
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = requested,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "openusage-quota-router", ["version"] = "0.1.0" },
                        ["instructions"] = "Antes de delegar_task a Claude, Antigravity ou Codex, chame quota_suggest_target com provider, model, profile e o array 'providers' de orchestrator_capabilities em availableInstances. Para Grok, use provider grok e model grok-4.7 antes de chamar grok_ask. Ela só sugere; nunca delega nem recebe o prompt da tarefa."
                    });
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = new JsonArray(ToolDefinition()) });
                case "tools/call":
                    if (paramsObj is null) return Error(id, -32602, "Invalid params");
                    if (!SafeJson.TryGetString(paramsObj["name"], out var toolName)) return Error(id, -32602, "Invalid params");
                    if (toolName != ToolName) return Error(id, -32602, "Unknown tool");
                    var argsNode = paramsObj["arguments"];
                    if (argsNode is not null and not JsonObject) return Error(id, -32602, "Invalid params");
                    JsonObject payload;
                    bool isError = false;
                    try { payload = await service.SuggestAsync(ParseRequest(argsNode as JsonObject ?? []), ct); }
                    catch (RouterException ex)
                    {
                        isError = true;
                        payload = new JsonObject { ["recommendation"] = null, ["noRecommendation"] = new JsonObject { ["code"] = ex.Code, ["reason"] = ex.Message } };
                    }
                    return Result(id, new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) }),
                        ["structuredContent"] = payload,
                        ["isError"] = isError
                    });
                default:
                    return Error(id, -32601, "Method not found");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Error(id, -32603, "Internal error"); }
    }

    public static SuggestRequest ParseRequest(JsonObject a)
    {
        static string Req(JsonObject a, string k) =>
            SafeJson.GetString(a[k]) is { Length: > 0 } s
                ? s : throw new RouterException("argument_missing", $"Argumento obrigatório ausente: {k}.");
        static string? Opt(JsonObject a, string k) => SafeJson.GetString(a[k]);

        List<CatalogInstance>? catalog = null;
        if (a["availableInstances"] is JsonArray arr)
        {
            catalog = [];
            foreach (var n in arr.OfType<JsonObject>())
            {
                var instanceId = Opt(n, "providerInstanceId");
                if (string.IsNullOrEmpty(instanceId)) continue;
                var models = (n["models"] as JsonArray ?? [])
                    .Select(m => SafeJson.GetString(m) ?? (m is JsonObject mo ? SafeJson.GetString(mo["id"]) : null))
                    .OfType<string>()
                    .ToList();
                var canRun = SafeJson.GetBool(n["canRunChildTask"]) ?? true;
                catalog.Add(new CatalogInstance(instanceId, Opt(n, "driverKind") ?? "", models, canRun));
            }
        }
        return new SuggestRequest(Req(a, "provider"), Req(a, "model"), Req(a, "profile"), Opt(a, "quotaGroup"), Opt(a, "environment") ?? "local", catalog);
    }

    private static JsonObject ToolDefinition() => new()
    {
        ["name"] = ToolName,
        ["title"] = "Sugerir instância do T3 pela cota (OpenUsage)",
        ["description"] = "Somente leitura. Diz qual instância Claude, Antigravity ou Codex do T3 (ou se o Grok, via grok_ask) tem mais margem nas janelas de 5h e semanal, segundo o OpenUsage local. Conta cujo semanal renova logo (drain: true) vem primeiro, para não perder saldo. Não delega, não recebe o prompt da tarefa. Passe em availableInstances o array 'providers' de orchestrator_capabilities para validar instância e modelo. Se não houver recomendação, escolha manualmente.",
        ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["openWorldHint"] = false },
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["provider"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("claude", "antigravity", "codex", "grok"), ["description"] = "claude = Claude Code nativo; antigravity = Antigravity; codex = Codex; grok = Grok CLI pelo MCP grok-cli (só janela semanal). Não se trocam entre si." },
                ["model"] = new JsonObject { ["type"] = "string", ["description"] = "Modelo pedido, como no catálogo do T3 (ex.: claude-sonnet-5-5, gemini-4-neon, gpt-6-luna, grok-4.7)." },
                ["profile"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("short", "long"), ["description"] = "short pesa a janela de 5h; long pesa a semanal." },
                ["quotaGroup"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("claude", "gemini", "3p", "codex", "grok"), ["description"] = "Opcional; deve coincidir com o modelo." },
                ["environment"] = new JsonObject { ["type"] = "string", ["description"] = "Ambiente do T3 no mapa (padrão: local)." },
                ["availableInstances"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "O array 'providers' de orchestrator_capabilities (providerInstanceId, driverKind, models, canRunChildTask).",
                    ["items"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["required"] = new JsonArray("provider", "model", "profile")
        }
    };

    private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    private static JsonObject Error(JsonNode? id, int code, string message) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
