using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenUsage.QuotaRouter;
using W = OpenUsage.Windows;

// Console test runner (same style as OpenUsage.Windows.Tests). Synthetic data only; no real accounts.
var passed = 0;
var failures = new List<string>();
async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine($"ok   {name}"); }
    catch (Exception ex) { failures.Add(name); Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
void Check(bool cond, string msg) { if (!cond) throw new Exception(msg); }

var dir = AppContext.BaseDirectory;
var fixtureSnapshot = File.ReadAllText(Path.Combine(dir, "fixtures", "snapshot-5-accounts.json"));
var fixtureConfigPath = Path.Combine(dir, "fixtures", "router.fixture.json");
RouterConfig Cfg() => RouterConfig.Load(fixtureConfigPath);
var now = DateTimeOffset.Parse("2026-12-03T12:00:00Z");

CatalogInstance Inst(string id, string driver, params string[] models) => new(id, driver, models);
var fullCatalog = new List<CatalogInstance>
{
    Inst("claudeAgent_x1", "claudeAgent", "claude-opus-5-5", "claude-sonnet-5-5"),
    Inst("claudeAgent_x2", "claudeAgent", "claude-opus-5-5", "claude-sonnet-5-5"),
    Inst("antigravity_y1", "antigravity", "gemini-4-neon", "claude-opus-5-5"),
    Inst("antigravity_y2", "antigravity", "gemini-4-neon", "claude-opus-5-5"),
    Inst("antigravity_y3", "antigravity", "gemini-4-neon", "claude-opus-5-5"),
};
SuggestResult Run(string provider, string model, string profile, Snapshot? snap = null, RouterConfig? cfg = null, IReadOnlyList<CatalogInstance>? catalog = null, string? group = null, DateTimeOffset? at = null) =>
    Recommender.Suggest(new SuggestRequest(provider, model, profile, group, "local", catalog ?? fullCatalog), cfg ?? Cfg(), snap ?? Snapshot.Parse(fixtureSnapshot), at ?? now);

// Two accounts of the same provider with explicit windows, for focused cases.
string Iso(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'");
JsonObject Lim(string id, double? used, DateTimeOffset? obs = null, string status = "current", DateTimeOffset? reset = null) => new()
{
    ["metricId"] = id,
    ["usedPercent"] = used,
    ["status"] = status,
    ["observedAt"] = Iso(obs ?? now.AddMinutes(-2)),
    ["resetsAt"] = Iso(reset ?? now.AddHours(3))
};
Snapshot Snap(params (string Id, string Provider, JsonObject[] Limits)[] accounts)
{
    var arr = new JsonArray();
    foreach (var a in accounts) arr.Add(new JsonObject { ["accountId"] = a.Id, ["provider"] = a.Provider, ["label"] = "Conta ?", ["limits"] = new JsonArray(a.Limits.Cast<JsonNode>().ToArray()) });
    return Snapshot.Parse(new JsonObject { ["schemaVersion"] = 1, ["generatedAt"] = Iso(now), ["accounts"] = arr }.ToJsonString());
}
string Why(SuggestResult r, string alias) => r.Rejected.FirstOrDefault(x => x.Alias == alias)?.Reason ?? "(não rejeitada)";

// ---- Selection rule ----
await Test("Claude: 90% 5h + 4% semanal não compete com 60% + 70%", async () =>
{
    var r = Run("claude", "claude-sonnet-5-5", "short");
    Check(r.Recommendation?.ProviderInstanceId == "claudeAgent_x2", $"esperado claudeAgent_x2, veio {r.Recommendation?.ProviderInstanceId}");
    Check(Why(r, "claude-1").Contains("reserva"), "claude-1 deve cair pela reserva semanal");
    await Task.CompletedTask;
});

await Test("Curta pesa 5h, longa pesa semanal", async () =>
{
    var shortR = Run("antigravity", "gemini-4-neon", "short");
    var longR = Run("antigravity", "gemini-4-neon", "long");
    Check(shortR.Recommendation?.Alias == "agy-1", $"curta: esperado agy-1, veio {shortR.Recommendation?.Alias}");
    Check(longR.Recommendation?.Alias == "agy-2", $"longa: esperado agy-2, veio {longR.Recommendation?.Alias}");
    Check(shortR.Recommendation!.Score == 2 * 80 + 50 && longR.Recommendation!.Score == 45 + 2 * 90, "pontuação fora da fórmula");
    await Task.CompletedTask;
});

await Test("Gemini e Claude/GPT via Antigravity usam grupos separados; Argon nunca substitui", async () =>
{
    var r = Run("antigravity", "claude-opus-5-5", "short");
    Check(r.QuotaGroup == "3p" && r.Metric5h == "3p-5h", "grupo 3p esperado");
    Check(r.Recommendation?.Alias == "agy-2", $"só agy-2 tem 3p; veio {r.Recommendation?.Alias}");
    Check(Why(r, "agy-1").Contains("3p-5h") && Why(r, "agy-1").Contains("ausente"), "agy-1 tem Gemini/Argon mas não 3p: deve ser rejeitada");
    var g = Run("antigravity", "gemini-4-neon", "short");
    Check(g.QuotaGroup == "gemini" && g.Metric5h == "gemini-5h", "grupo gemini esperado");
    var conflict = Run("antigravity", "claude-opus-5-5", "short", group: "gemini");
    Check(conflict.Recommendation is null && conflict.NoRecommendationCode == "quota_group_unknown", "grupo explícito incompatível com o modelo deve recusar");
    var argon = Run("antigravity", "gemini-pro-orchestrator-argon", "short");
    Check(argon.Recommendation is null && argon.NoRecommendationCode == "quota_group_unknown", "modelo sem janela validada não recomenda");
    await Task.CompletedTask;
});

await Test("Claude nativo nunca vira Antigravity (aptidão antes da cota)", async () =>
{
    // agy-2 has 70/75 on 3p, much more than claude-2; still must not be picked for provider=claude.
    var r = Run("claude", "claude-opus-5-5", "short");
    Check(r.Recommendation?.ProviderInstanceId.StartsWith("claudeAgent") == true, "recomendou instância de outro provedor");
    Check(r.Alternatives.Concat([r.Recommendation!]).All(c => c.ProviderInstanceId.StartsWith("claudeAgent")), "alternativa de outro provedor");
    await Task.CompletedTask;
});

await Test("Codex: usa session/weekly da conta Codex e nunca outro provedor", async () =>
{
    var cfg = Cfg();
    cfg.Accounts.Add(new MapEntry("codex-1", "acc_fx_x1", "codex", "codex", "local"));
    var snap = Snap(("acc_fx_c2", "claude", [Lim("session", 0), Lim("weekly", 0)]),
                    ("acc_fx_x1", "codex", [Lim("session", 31), Lim("weekly", 49)]));
    var catalog = fullCatalog.Append(Inst("codex", "codex", "gpt-6-luna", "gpt-6.2-sol")).ToList();
    var r = Run("codex", "gpt-6-luna", "long", snap, cfg, catalog);
    Check(r.Recommendation?.ProviderInstanceId == "codex", r.Reason);
    Check(r.QuotaGroup == "codex" && r.Metric5h == "session" && r.MetricWeekly == "weekly", "grupo codex esperado");
    Check(r.Recommendation!.Score == 69 + 2 * 51, "pontuação fora da fórmula");
    Check(r.Alternatives.Count == 0, "Claude não pode aparecer como alternativa de Codex");
    var gemini = Run("codex", "gemini-4-neon", "short", snap, cfg, catalog);
    Check(gemini.NoRecommendationCode == "quota_group_unknown", "modelo não-GPT no Codex deve recusar");
    var low = Snap(("acc_fx_x1", "codex", [Lim("session", 95), Lim("weekly", 10)]));
    Check(Run("codex", "gpt-6-luna", "short", low, cfg, catalog).NoRecommendationCode == "no_candidates", "Codex abaixo da reserva deve recusar");
    await Task.CompletedTask;
});

await Test("Métrica ausente/oculta e percentual nulo não viram 0% nem 100%", async () =>
{
    var cfg = Cfg();
    var snap = Snap(("acc_fx_c1", "claude", [Lim("session", 0)]), // weekly hidden
                    ("acc_fx_c2", "claude", [Lim("session", 50), Lim("weekly", null)]));
    var r = Run("claude", "claude-opus-5-5", "short", snap, cfg);
    Check(r.Recommendation is null && r.NoRecommendationCode == "no_candidates", "não pode recomendar sem as duas janelas");
    Check(Why(r, "claude-1").Contains("'weekly' ausente"), Why(r, "claude-1"));
    Check(Why(r, "claude-2").Contains("percentual"), Why(r, "claude-2"));
    await Task.CompletedTask;
});

await Test("Leitura velha, status stale e reset vencido viram desconhecido", async () =>
{
    var snap = Snap(("acc_fx_c1", "claude", [Lim("session", 5, now.AddMinutes(-11)), Lim("weekly", 5, now.AddMinutes(-11))]),
                    ("acc_fx_c2", "claude", [Lim("session", 5, status: "stale"), Lim("weekly", 5)]));
    var r = Run("claude", "claude-opus-5-5", "short", snap);
    Check(r.Recommendation is null, "nada deveria ser elegível");
    Check(Why(r, "claude-1").Contains("velha"), Why(r, "claude-1"));
    Check(Why(r, "claude-2").Contains("stale"), Why(r, "claude-2"));
    var reset = Snap(("acc_fx_c1", "claude", [Lim("session", 99, now.AddMinutes(-5), reset: now.AddMinutes(-1)), Lim("weekly", 5)]));
    var rr = Run("claude", "claude-opus-5-5", "short", reset);
    Check(Why(rr, "claude-1").Contains("renovou"), Why(rr, "claude-1"));
    // Age comes from observedAt, not generatedAt: generatedAt is "now" in Snap() yet the reading is old.
    var cfg = Cfg(); cfg.MaxAgeMinutes = 20;
    Check(Run("claude", "claude-opus-5-5", "short", snap, cfg).Rejected.All(x => !x.Reason.Contains("velha")), "validade deve ser configurável");
    await Task.CompletedTask;
});

await Test("Mapa: invertido, duplicado, instância inexistente, provedor divergente", async () =>
{
    var inverted = Cfg();
    inverted.Accounts[0] = inverted.Accounts[0] with { AccountId = "acc_fx_a1" }; // claude entry → antigravity account
    inverted.Accounts[2] = inverted.Accounts[2] with { AccountId = "acc_fx_c1" };
    var r = Run("claude", "claude-opus-5-5", "short", cfg: inverted);
    Check(Why(r, "claude-1").Contains("invertido"), Why(r, "claude-1"));

    var dupAccount = Cfg();
    dupAccount.Accounts.Add(dupAccount.Accounts[1] with { Alias = "claude-2-vps", Environment = "vps", ProviderInstanceId = "claudeAgent_vps" });
    var d = Run("claude", "claude-opus-5-5", "short", cfg: dupAccount);
    Check(d.NoRecommendationCode == "map_invalid" && d.Reason.Contains("mesmo saldo"), "mesma conta em dois ambientes deve bloquear");

    var dupInstance = Cfg();
    dupInstance.Accounts[1] = dupInstance.Accounts[1] with { ProviderInstanceId = "claudeAgent_x1" };
    Check(Run("claude", "claude-opus-5-5", "short", cfg: dupInstance).NoRecommendationCode == "map_invalid", "instância duplicada deve bloquear");

    var missing = fullCatalog.Where(c => c.ProviderInstanceId != "claudeAgent_x2").ToList();
    var m = Run("claude", "claude-opus-5-5", "short", catalog: missing);
    Check(m.Recommendation is null && Why(m, "claude-2").Contains("não existe"), Why(m, "claude-2"));

    var wrongDriver = fullCatalog.Select(c => c.ProviderInstanceId == "claudeAgent_x2" ? c with { DriverKind = "antigravity" } : c).ToList();
    Check(Why(Run("claude", "claude-opus-5-5", "short", catalog: wrongDriver), "claude-2").Contains("divergente"), "driver divergente");

    var badProvider = Cfg();
    badProvider.Accounts[0] = badProvider.Accounts[0] with { Provider = "cursor" };
    Check(Run("claude", "claude-opus-5-5", "short", cfg: badProvider).NoRecommendationCode == "map_invalid", "provedor fora do MVP");
    await Task.CompletedTask;
});

await Test("Modelo não habilitado na instância é rejeitado", async () =>
{
    var cat = fullCatalog.Select(c => c.ProviderInstanceId == "claudeAgent_x2" ? c with { Models = ["claude-opus-5-5"] } : c).ToList();
    var r = Run("claude", "claude-sonnet-5-5", "short", catalog: cat);
    Check(r.Recommendation is null && Why(r, "claude-2").Contains("não habilitado"), Why(r, "claude-2"));
    await Task.CompletedTask;
});

await Test("Empate previsível: semanal, 5h, depois ID estável", async () =>
{
    var tie = Snap(("acc_fx_c2", "claude", [Lim("session", 50), Lim("weekly", 50)]),
                   ("acc_fx_c1", "claude", [Lim("session", 50), Lim("weekly", 50)]));
    var r = Run("claude", "claude-opus-5-5", "short", tie);
    Check(r.Recommendation?.ProviderInstanceId == "claudeAgent_x1", "empate total deve ir ao menor ID");
    var weeklyWins = Snap(("acc_fx_c1", "claude", [Lim("session", 40), Lim("weekly", 60)]),  // 2*60+40 = 160
                          ("acc_fx_c2", "claude", [Lim("session", 50), Lim("weekly", 40)])); // 2*50+60 = 160
    Check(Run("claude", "claude-opus-5-5", "short", weeklyWins).Recommendation?.ProviderInstanceId == "claudeAgent_x2", "mesmo score: maior semanal vence");
    await Task.CompletedTask;
});

await Test("Semanal que renova logo é esgotado primeiro (EDF), dentro da reserva", async () =>
{
    // c1: pouca sobra mas renova em 20h; c2: muito saldo, renova em 5 dias. Sem a regra, c2 venceria pela pontuação.
    var snap = Snap(("acc_fx_c1", "claude", [Lim("session", 30), Lim("weekly", 70, reset: now.AddHours(20))]),
                    ("acc_fx_c2", "claude", [Lim("session", 10), Lim("weekly", 20, reset: now.AddDays(5))]));
    foreach (var prof in new[] { "short", "long" })
    {
        var r = Run("claude", "claude-opus-5-5", prof, snap);
        Check(r.Recommendation?.ProviderInstanceId == "claudeAgent_x1", $"{prof}: esperado x1 (renova antes), veio {r.Recommendation?.ProviderInstanceId}");
        Check(r.Recommendation!.Drain && r.Recommendation.HoursToWeeklyReset(now) == 20, "x1 deve vir marcada drain com 20h");
        Check(r.Reason.Contains("renova o semanal em 20h"), r.Reason);
        Check(r.Alternatives.Single().ProviderInstanceId == "claudeAgent_x2" && !r.Alternatives[0].Drain, "x2 fora do horizonte");
    }
    // Duas no horizonte: a que renova primeiro vence, mesmo com menos saldo.
    var both = Snap(("acc_fx_c1", "claude", [Lim("session", 0), Lim("weekly", 10, reset: now.AddHours(40))]),
                    ("acc_fx_c2", "claude", [Lim("session", 0), Lim("weekly", 80, reset: now.AddHours(30))]));
    Check(Run("claude", "claude-opus-5-5", "long", both).Recommendation?.ProviderInstanceId == "claudeAgent_x2", "menor prazo deve vencer");
    // Reserva continua valendo: renova logo mas está abaixo de 10% → rejeitada, com o prazo no motivo.
    var low = Snap(("acc_fx_c1", "claude", [Lim("session", 0), Lim("weekly", 95, reset: now.AddHours(10))]),
                   ("acc_fx_c2", "claude", [Lim("session", 0), Lim("weekly", 50, reset: now.AddDays(5))]));
    var rl = Run("claude", "claude-opus-5-5", "short", low);
    Check(rl.Recommendation?.ProviderInstanceId == "claudeAgent_x2" && Why(rl, "claude-1").Contains("renova em 10h"), Why(rl, "claude-1"));
    await Task.CompletedTask;
});

await Test("Reserva semanal é liberada nas últimas horas antes da renovação", async () =>
{
    // c1: 5% semanal, renova em 3h (dentro de reserveReleaseHours=6) → elegível e drenada primeiro.
    var snap = Snap(("acc_fx_c1", "claude", [Lim("session", 0), Lim("weekly", 95, reset: now.AddHours(3))]),
                    ("acc_fx_c2", "claude", [Lim("session", 0), Lim("weekly", 50, reset: now.AddDays(5))]));
    var r = Run("claude", "claude-opus-5-5", "short", snap);
    Check(r.Recommendation?.ProviderInstanceId == "claudeAgent_x1" && r.Recommendation.Drain, $"esperado x1 drenada, veio {r.Recommendation?.ProviderInstanceId}");
    Check(r.Reason.Contains("reserva semanal liberada"), r.Reason);
    // A reserva da 5h continua valendo, e semanal zerado não volta.
    var no5h = Snap(("acc_fx_c1", "claude", [Lim("session", 95), Lim("weekly", 95, reset: now.AddHours(3))]),
                    ("acc_fx_c2", "claude", [Lim("session", 0), Lim("weekly", 100, reset: now.AddHours(3))]));
    var r2 = Run("claude", "claude-opus-5-5", "short", no5h);
    Check(r2.Recommendation is null && Why(r2, "claude-1").Contains("reserva") && Why(r2, "claude-2").Contains("reserva"), "5h baixa ou semanal zerado continuam fora");
    // 0 desliga a liberação.
    var off = Cfg(); off.ReserveReleaseHours = 0;
    Check(Run("claude", "claude-opus-5-5", "short", snap, off).Recommendation?.ProviderInstanceId == "claudeAgent_x2", "reserveReleaseHours=0 mantém a reserva");
    await Task.CompletedTask;
});

await Test("Drain: tarefa longa exige folga na 5h; horizonte 0 desliga", async () =>
{
    var snap = Snap(("acc_fx_c1", "claude", [Lim("session", 85), Lim("weekly", 50, reset: now.AddHours(10))]),  // 5h 15%
                    ("acc_fx_c2", "claude", [Lim("session", 20), Lim("weekly", 30, reset: now.AddDays(5))]));
    Check(Run("claude", "claude-opus-5-5", "short", snap).Recommendation?.ProviderInstanceId == "claudeAgent_x1", "curta aceita 5h baixa acima da reserva");
    var lr = Run("claude", "claude-opus-5-5", "long", snap);
    Check(lr.Recommendation?.ProviderInstanceId == "claudeAgent_x2" && !lr.Alternatives[0].Drain, "longa não deve drenar com 5h a 15%");
    var off = Cfg(); off.DrainHorizonHours = 0;
    var both = Snap(("acc_fx_c1", "claude", [Lim("session", 30), Lim("weekly", 70, reset: now.AddHours(20))]),
                    ("acc_fx_c2", "claude", [Lim("session", 10), Lim("weekly", 20, reset: now.AddDays(5))]));
    Check(Run("claude", "claude-opus-5-5", "long", both, off).Recommendation?.ProviderInstanceId == "claudeAgent_x2", "horizonte 0 volta à pontuação");
    var bad = Cfg(); bad.DrainHorizonHours = 500;
    Check(Run("claude", "claude-opus-5-5", "long", both, bad).NoRecommendationCode == "map_invalid", "horizonte fora da faixa deve bloquear");
    await Task.CompletedTask;
});

await Test("Ordem das contas na interface não muda o resultado", async () =>
{
    var root = JsonNode.Parse(fixtureSnapshot)!.AsObject();
    var accounts = root["accounts"]!.AsArray().Select(a => a!.DeepClone()).Reverse().ToList();
    var i = 0;
    foreach (var a in accounts) a!["label"] = $"Conta {++i}";
    root["accounts"] = new JsonArray(accounts.ToArray());
    var reordered = Snapshot.Parse(root.ToJsonString());
    foreach (var (p, model, prof) in new[] { ("claude", "claude-opus-5-5", "short"), ("antigravity", "gemini-4-neon", "short"), ("antigravity", "gemini-4-neon", "long"), ("antigravity", "claude-opus-5-5", "long") })
        Check(Run(p, model, prof).Recommendation?.ProviderInstanceId == Run(p, model, prof, reordered).Recommendation?.ProviderInstanceId, $"{p}/{model}/{prof} mudou com a ordem");
    await Task.CompletedTask;
});

await Test("Sem catálogo: recomenda, mas avisa que não verificou", async () =>
{
    var r = Recommender.Suggest(new SuggestRequest("claude", "claude-opus-5-5", "short"), Cfg(), Snapshot.Parse(fixtureSnapshot), now);
    Check(r.Recommendation is not null && !r.CatalogVerified && r.Reason.Contains("orchestrator_capabilities"), "aviso de catálogo ausente");
    await Task.CompletedTask;
});

await Test("Sem mapeamento para o ambiente preserva a escolha manual", async () =>
{
    var r = Recommender.Suggest(new SuggestRequest("claude", "claude-opus-5-5", "short", Environment: "vps"), Cfg(), Snapshot.Parse(fixtureSnapshot), now);
    Check(r.Recommendation is null && r.NoRecommendationCode == "no_mapping" && r.Reason.Contains("manualmente"), r.Reason);
    await Task.CompletedTask;
});

await Test("Snapshot com schemaVersion desconhecido é recusado", async () =>
{
    try { Snapshot.Parse("""{"schemaVersion":2,"accounts":[]}"""); throw new Exception("deveria recusar"); }
    catch (RouterException ex) { Check(ex.Code == "snapshot_unsupported", ex.Code); }
    await Task.CompletedTask;
});

// ---- Transport: loopback, redirect, size, auth, outage ----
static int FreePort() { using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); return ((IPEndPoint)l.LocalEndpoint).Port; }

await Test("bridgeUrl fora do loopback é recusado", async () =>
{
    foreach (var bad in new[] { "http://192.168.0.10:18736", "http://bookfael.tail0d87d.ts.net:18736", "https://127.0.0.1:18736", "http://example.com" })
    {
        try { BridgeClient.RequireLoopback(bad); throw new Exception($"aceitou {bad}"); }
        catch (RouterException) { }
    }
    BridgeClient.RequireLoopback("http://127.0.0.1:18736");
    BridgeClient.RequireLoopback("http://localhost:18736");
    await Task.CompletedTask;
});

// Tiny canned HTTP server for responses the real bridge never produces (redirect, oversize).
async Task<string> CannedAsync(string rawResponse, Func<BridgeClient, Task> act)
{
    var port = FreePort();
    var listener = new TcpListener(IPAddress.Loopback, port);
    listener.Start();
    var serve = Task.Run(async () =>
    {
        using var c = await listener.AcceptTcpClientAsync();
        var s = c.GetStream();
        var buf = new byte[4096]; _ = await s.ReadAsync(buf);
        await s.WriteAsync(Encoding.ASCII.GetBytes(rawResponse));
    });
    try { using var client = new BridgeClient(new Uri($"http://127.0.0.1:{port}")); await act(client); return "no-error"; }
    catch (RouterException ex) { return ex.Code; }
    finally { await serve.WaitAsync(TimeSpan.FromSeconds(3)).ContinueWith(_ => { }); listener.Stop(); }
}

await Test("Redirecionamento é recusado", async () =>
{
    var code = await CannedAsync("HTTP/1.1 302 Found\r\nLocation: http://example.com/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", c => c.GetSnapshotJsonAsync("t"));
    Check(code == "bridge_redirect", code);
});

await Test("Resposta acima do limite é recusada", async () =>
{
    var big = new string('x', BridgeClient.MaxResponseBytes + 10);
    var code = await CannedAsync($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {big.Length}\r\nConnection: close\r\n\r\n{big}", c => c.GetSnapshotJsonAsync("t"));
    Check(code == "bridge_too_large", code);
});

await Test("Ponte fora do ar vira 'sem recomendação' com motivo", async () =>
{
    var port = FreePort();
    var svc = new SuggestService(Cfg(), async ct =>
    {
        using var c = new BridgeClient(new Uri($"http://127.0.0.1:{port}"), TimeSpan.FromSeconds(2));
        return Snapshot.Parse(await c.GetSnapshotJsonAsync("t", ct));
    }, () => now, "bridge");
    var o = await svc.SuggestAsync(new SuggestRequest("claude", "claude-opus-5-5", "short"), default);
    Check(o["recommendation"] is null && o["noRecommendation"]!["code"]!.GetValue<string>() == "bridge_unavailable", o.ToJsonString());
});

await Test("Interruptor off responde router_off sem ler a ponte", async () =>
{
    var read = false;
    var svc = new SuggestService(Cfg(), _ => { read = true; return Task.FromResult(Snapshot.Parse(fixtureSnapshot)); }, () => now, "fixture", () => false);
    var o = await svc.SuggestAsync(new SuggestRequest("claude", "claude-opus-5-5", "short"), default);
    Check(o["noRecommendation"]!["code"]!.GetValue<string>() == "router_off" && !read, o.ToJsonString());
});

// ---- Contract against the shipped CompanionBridgeServer ----
await Test("Contrato real: pareamento dedicado → snapshot → recomendação → revogação 401", async () =>
{
    var root = Path.Combine(Path.GetTempPath(), "quota-router-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        var store = new W.AccountStore(root);
        var clock = DateTimeOffset.UtcNow;
        var statuses = new Dictionary<Guid, W.AccountStatus>();
        using var bridge = new W.CompanionBridgeServer(store, () => statuses, () => clock);
        var port = FreePort();
        store.Edit(s => { s.Companion.Enabled = true; s.Companion.Port = port; });
        bridge.Sync();
        bridge.MarkInitialPassDone();

        var c1 = new W.Account(Guid.NewGuid(), W.ProviderKind.Claude, "c1@secret.test", new W.Credential("secret-c1"));
        var c2 = new W.Account(Guid.NewGuid(), W.ProviderKind.Claude, "c2@secret.test", new W.Credential("secret-c2"));
        var a1 = new W.Account(Guid.NewGuid(), W.ProviderKind.Antigravity, "a1@secret.test", new W.Credential("secret-a1"));
        foreach (var acc in new[] { c1, c2, a1 }) { store.Add(acc); store.SetCompanionShared(acc.Id, true); }
        var obs = clock.AddMinutes(-1);
        statuses[c1.Id] = new W.AccountStatus { FetchedAt = obs, Snapshot = new("Max", [new("Session", 10, ResetsAt: clock.AddHours(2)), new("Weekly", 96, ResetsAt: clock.AddDays(3))]) };
        statuses[c2.Id] = new W.AccountStatus { FetchedAt = obs, Snapshot = new("Max", [new("Session", 40, ResetsAt: clock.AddHours(2)), new("Weekly", 30, ResetsAt: clock.AddDays(3))]) };
        statuses[a1.Id] = new W.AccountStatus { FetchedAt = obs, Snapshot = new("Pro", [new("Gemini 5h", 20, ResetsAt: clock.AddHours(2)), new("Gemini", 50, ResetsAt: clock.AddDays(4))]) };

        using var client = new BridgeClient(new Uri($"http://127.0.0.1:{port}"));
        var (code, _) = bridge.StartPairing();
        var (token, deviceId, hostId) = await client.PairAsync(code);
        Check(!string.IsNullOrWhiteSpace(hostId), "pareamento deve retornar hostId para fallback LAN");
        Check(store.State.Companion.PairedDevices.Any(d => d.Id == deviceId && d.Label == "quota-router"), "pareamento deve criar um dispositivo próprio, revogável e com label");

        var json = await client.GetSnapshotJsonAsync(token);
        Check(!json.Contains("secret") && !json.Contains('@'), "snapshot vazou dado sensível");
        var snap = Snapshot.Parse(json);
        string Opaque(Guid g) => store.State.Companion.AccountIds[g];
        var cfg = new RouterConfig
        {
            BridgeUrl = $"http://127.0.0.1:{port}",
            HostId = hostId,
            Accounts =
            [
                new("claude-1", Opaque(c1.Id), "claude", "claudeAgent_x1", "local"),
                new("claude-2", Opaque(c2.Id), "claude", "claudeAgent_x2", "local"),
                new("agy-1", Opaque(a1.Id), "antigravity", "antigravity_y1", "local"),
            ]
        };
        var r = Recommender.Suggest(new SuggestRequest("claude", "claude-opus-5-5", "short", Catalog: fullCatalog), cfg, snap, DateTimeOffset.UtcNow);
        Check(r.Recommendation?.ProviderInstanceId == "claudeAgent_x2", $"esperado claudeAgent_x2, veio {r.Recommendation?.ProviderInstanceId}: {r.Reason}");
        var g = Recommender.Suggest(new SuggestRequest("antigravity", "gemini-4-neon", "short", Catalog: fullCatalog), cfg, snap, DateTimeOffset.UtcNow);
        Check(g.Recommendation?.ProviderInstanceId == "antigravity_y1", g.Reason);

        // Turn HTTP bridge off, turn LAN server on (loopback ephemeral port), verify automatic fallback!
        var lanPort = FreePort();
        using var lanServer = new W.LanCompanionServer(store, () => statuses, () => DateTimeOffset.UtcNow, port: lanPort, loopbackOnly: true);
        store.Edit(s =>
        {
            s.Companion.Enabled = false;
            s.Companion.LanEnabled = true;
            s.Companion.PairedDevices.Add(new W.CompanionDevice("dev-phone", new string('0', 64), clock, "bluetooth"));
        });
        bridge.Sync();
        lanServer.Sync();
        lanServer.MarkInitialPassDone();
        cfg.LanPort = lanPort;
        cfg.LanFallback = true;

        var lanJson = await BridgeClient.FetchSnapshotWithFallbackAsync(cfg, token);
        Check(!lanJson.Contains("secret") && !json.Contains('@'), "snapshot LAN vazou dado sensível");
        var lanSnap = Snapshot.Parse(lanJson);
        var lanRec = Recommender.Suggest(new SuggestRequest("claude", "claude-opus-5-5", "short", Catalog: fullCatalog), cfg, lanSnap, DateTimeOffset.UtcNow);
        Check(lanRec.Recommendation?.ProviderInstanceId == "claudeAgent_x2", $"fallback LAN falhou: {lanRec.Reason}");

        // Multiple SuggestService calls using BridgeSnapshotFetcher against closed HTTP port + active LAN server
        var fetcher = new BridgeSnapshotFetcher(cfg, client);
        var lanService = new SuggestService(cfg, async ct => Snapshot.Parse(await fetcher.FetchAsync(token, ct)), () => DateTimeOffset.UtcNow, "bridge");
        for (var i = 0; i < 5; i++)
        {
            var res = await lanService.SuggestAsync(new SuggestRequest("claude", "claude-opus-5-5", "short", Catalog: fullCatalog), CancellationToken.None);
            Check(res["recommendation"]?["providerInstanceId"]?.GetValue<string>() == "claudeAgent_x2", $"chamada LAN {i + 1} falhou: {res.ToJsonString()}");
        }

        // Revocation returns bridge_unauthorized on LAN too (while another paired device keeps LAN active)
        store.Edit(s => s.Companion.PairedDevices.RemoveAll(d => d.Id == deviceId));
        try { await BridgeClient.FetchSnapshotWithFallbackAsync(cfg, token); throw new Exception("token revogado ainda lê via LAN"); }
        catch (RouterException ex) { Check(ex.Code == "bridge_unauthorized", ex.Code); }

        // Clearing all paired devices disables LAN; stopping LAN returns bridge_unavailable
        store.Edit(s => s.Companion.PairedDevices.Clear());
        try { await BridgeClient.FetchSnapshotWithFallbackAsync(cfg, token); throw new Exception("ponte sem pareados ainda responde"); }
        catch (RouterException ex) { Check(ex.Code is "bridge_disabled" or "bridge_unavailable", ex.Code); }

        lanServer.Stop();
        try { await BridgeClient.FetchSnapshotWithFallbackAsync(cfg, token); throw new Exception("ponte desligada ainda responde"); }
        catch (RouterException ex) { Check(ex.Code is "bridge_unavailable" or "bridge_disabled", ex.Code); }
    }
    finally { try { Directory.Delete(root, true); } catch { } }
});

// ---- MCP over stdio, through the shipped executable ----
await Test("MCP stdio: initialize → tools/list → tools/call pelo executável", async () =>
{
    var exe = Path.Combine(dir, "OpenUsage.QuotaRouter.exe");
    Check(File.Exists(exe), "executável do roteador não encontrado ao lado dos testes");
    var psi = new ProcessStartInfo(exe)
    {
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        StandardOutputEncoding = Encoding.UTF8,
        StandardInputEncoding = new UTF8Encoding(false)
    };
    foreach (var a in new[] { "mcp", "--config", fixtureConfigPath, "--snapshot-file", Path.Combine(dir, "fixtures", "snapshot-5-accounts.json"), "--now", "2026-12-03T12:00:00Z" })
        psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    async Task<JsonNode> Rpc(string json) { await p.StandardInput.WriteLineAsync(json); await p.StandardInput.FlushAsync(); return JsonNode.Parse((await p.StandardOutput.ReadLineAsync())!)!; }

    var init = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"0"}}}""");
    Check(init["result"]!["serverInfo"]!["name"]!.GetValue<string>() == "openusage-quota-router", "initialize");
    await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    var list = await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
    var tools = list["result"]!["tools"]!.AsArray();
    Check(tools.Count == 1 && tools[0]!["name"]!.GetValue<string>() == "quota_suggest_target", "tools/list");
    var call = await Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"quota_suggest_target","arguments":{"provider":"antigravity","model":"gemini-4-neon","profile":"long","availableInstances":[{"providerInstanceId":"antigravity_y1","driverKind":"antigravity","models":[{"id":"gemini-4-neon"}]},{"providerInstanceId":"antigravity_y2","driverKind":"antigravity","models":[{"id":"gemini-4-neon"}]},{"providerInstanceId":"antigravity_y3","driverKind":"antigravity","models":[{"id":"gemini-4-neon"}]}]}}}""");
    var sc = call["result"]!["structuredContent"]!;
    Check(sc["recommendation"]!["providerInstanceId"]!.GetValue<string>() == "antigravity_y2", sc.ToJsonString());
    Check(sc["catalogVerified"]!.GetValue<bool>() && !sc["delegated"]!.GetValue<bool>(), "flags");
    p.StandardInput.Close();
    Check(p.WaitForExit(5000), "servidor não encerrou com stdin fechado");
});

await Test("Grok: só janela semanal, fora do catálogo do T3, aponta para grok_ask", async () =>
{
    var cfg = Cfg();
    cfg.Accounts.Add(new MapEntry("grok", "acc-grok", "grok", "grok-cli", "local"));
    var snap = Snap(("acc-grok", "grok", [Lim("weekly", 56)]));
    var r = Run("grok", "grok-4.7", "long", snap: snap, cfg: cfg);
    Check(r.Recommendation?.ProviderInstanceId == "grok-cli", $"esperado grok-cli, veio {r.Recommendation?.ProviderInstanceId}: {r.Reason}");
    Check(r.Metric5h is null && r.MetricWeekly == "weekly" && r.Recommendation!.RemainingWeekly == 44, "janela semanal");
    Check(r.Reason.Contains("grok_ask"), r.Reason);
    var low = Run("grok", "grok-4.7", "long", snap: Snap(("acc-grok", "grok", [Lim("weekly", 95, reset: now.AddDays(3))])), cfg: cfg);
    Check(low.Recommendation is null && Why(low, "grok").Contains("reserva"), Why(low, "grok"));
    Check(Run("grok", "gpt-6-luna", "short", snap: snap, cfg: cfg).NoRecommendationCode == "quota_group_unknown", "modelo não-Grok");
    await Task.CompletedTask;
});

// ---- Fault boundaries & safe JSON accessors ----
await Test("McpServer.HandleAsync: tipos inválidos em method/params/name/protocolVersion retornam erro JSON-RPC sem lançar", async () =>
{
    var svc = new SuggestService(Cfg(), _ => Task.FromResult(Snapshot.Parse(fixtureSnapshot)), () => now, "fixture");
    var server = new McpServer(svc);

    var badRequests = new[]
    {
        """{"jsonrpc":"2.0","id":1,"method":123}""",
        """{"jsonrpc":"2.0","id":2,"method":true}""",
        """{"jsonrpc":"2.0","id":3,"method":"initialize","params":{"protocolVersion":20250618}}""",
        """{"jsonrpc":"2.0","id":4,"method":"initialize","params":"not-an-object"}""",
        """{"jsonrpc":"2.0","id":5,"method":"initialize","params":[1,2,3]}""",
        """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":999,"arguments":{}}}""",
        """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":"not-an-object"}""",
        """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"quota_suggest_target","arguments":"not-an-object"}}""",
        """{"jsonrpc":"2.0","id":9,"method":"ping","params":42}""",
    };

    foreach (var req in badRequests)
    {
        var resp = await server.HandleAsync(req, CancellationToken.None);
        Check(resp is not null && resp["error"] is JsonObject, $"esperado erro JSON-RPC para: {req}, veio: {resp?.ToJsonString()}");
        Check(SafeJson.TryGetInt32(resp!["error"]!["code"], out var code) && code is -32600 or -32602, $"código inesperado {code} para: {req}");
    }

    // Notification with non-string method still does not throw and produces no reply.
    Check(await server.HandleAsync("""{"jsonrpc":"2.0","method":123}""", CancellationToken.None) is null, "notificação malformada não deve responder nem lançar");
});

await Test("McpServer.RunAsync: sobrevive a exceções inesperadas (-32603) e respeita cancelamento", async () =>
{
    var calls = 0;
    var svc = new SuggestService(Cfg(), _ =>
    {
        calls++;
        if (calls == 1) throw new InvalidOperationException("segredo-interno-nao-vazar");
        return Task.FromResult(Snapshot.Parse(fixtureSnapshot));
    }, () => now, "fixture");
    var server = new McpServer(svc);

    var inputLines = string.Join("\n",
        """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"quota_suggest_target","arguments":{"provider":"claude","model":"claude-sonnet-5-5","profile":"short"}}}""",
        """{"jsonrpc":"2.0","id":2,"method":42}""",
        """{invalid-json""",
        """{"jsonrpc":"2.0","id":3,"method":"ping"}""",
        """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"quota_suggest_target","arguments":{"provider":"claude","model":"claude-sonnet-5-5","profile":"short"}}}""");

    using var reader = new StringReader(inputLines);
    using var writer = new StringWriter();
    await server.RunAsync(reader, writer, CancellationToken.None);

    var replies = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
    Check(replies.Count == 5, $"esperadas 5 respostas, vieram {replies.Count}");
    Check(SafeJson.TryGetInt32(replies[0]["error"]?["code"], out var c0) && c0 == -32603, $"esperado -32603, veio {replies[0].ToJsonString()}");
    Check(!replies[0].ToJsonString().Contains("segredo-interno"), "erro interno não pode vazar detalhe da exceção");
    Check(SafeJson.TryGetInt32(replies[1]["error"]?["code"], out var c1) && c1 == -32600, replies[1].ToJsonString());
    Check(SafeJson.TryGetInt32(replies[2]["error"]?["code"], out var c2) && c2 == -32700, replies[2].ToJsonString());
    Check(replies[3]["result"] is JsonObject, $"ping deveria funcionar após falhas: {replies[3].ToJsonString()}");
    Check(replies[4]["result"]?["structuredContent"]?["recommendation"]?["providerInstanceId"]?.GetValue<string>() == "claudeAgent_x2", replies[4].ToJsonString());

    // Cancellation stops RunAsync cleanly.
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    var canceled = false;
    try { await server.RunAsync(new StringReader("""{"jsonrpc":"2.0","id":1,"method":"ping"}"""), new StringWriter(), cts.Token); }
    catch (OperationCanceledException) { canceled = true; }
    Check(canceled, "RunAsync deve propagar OperationCanceledException quando o token é cancelado");
});

await Test("McpServer.ParseRequest: aceita models mistos e ignora entradas primitivas ou com id não-string", async () =>
{
    var args = JsonNode.Parse("""
    {
      "provider": "antigravity",
      "model": "gemini-4-neon",
      "profile": "short",
      "availableInstances": [
        {
          "providerInstanceId": "antigravity_y1",
          "driverKind": "antigravity",
          "models": ["gemini-4-neon", 123, true, null, ["nested"], {"id": 456}, {"id": false}, {"id": "claude-opus-5-5"}]
        }
      ]
    }
    """)!.AsObject();

    var req = McpServer.ParseRequest(args);
    Check(req.Catalog is { Count: 1 }, "esperada 1 instância no catálogo");
    var models = req.Catalog![0].Models;
    Check(models.Count == 2 && models[0] == "gemini-4-neon" && models[1] == "claude-opus-5-5", $"modelos inesperados: [{string.Join(", ", models)}]");
    await Task.CompletedTask;
});

await Test("Recommender.Suggest: accountId ou providerInstanceId duplicados não lançam ArgumentException", async () =>
{
    var dupSnap = Snap(
        ("acc_fx_c1", "claude", [Lim("session", 20), Lim("weekly", 20)]),
        ("acc_fx_c1", "claude", [Lim("session", 99), Lim("weekly", 99)]),
        ("acc_fx_c2", "claude", [Lim("session", 40), Lim("weekly", 40)]));
    var dupCatalog = new List<CatalogInstance>
    {
        Inst("claudeAgent_x1", "claudeAgent", "claude-sonnet-5-5"),
        Inst("claudeAgent_x1", "claudeAgent", "other-model"),
        Inst("claudeAgent_x2", "claudeAgent", "claude-sonnet-5-5"),
    };

    var r = Run("claude", "claude-sonnet-5-5", "short", snap: dupSnap, catalog: dupCatalog);
    Check(r.Recommendation?.ProviderInstanceId == "claudeAgent_x1", $"primeira entrada válida deveria vencer, veio {r.Recommendation?.ProviderInstanceId}: {r.Reason}");
    await Task.CompletedTask;
});

await Test("LanBridgeClient: ok não-booleano ou error/iv/data não-string lançam RouterException(bridge_error)", async () =>
{
    var badPayloads = new[]
    {
        """{"ok":"true","iv":"AAAAAAAAAAAAAAAA","data":"AAAAAAAAAAAAAAAAAAAAAA=="}""",
        """{"ok":1}""",
        """{"ok":null}""",
        """{"ok":false,"error":123}""",
        """{"ok":false,"error":{"nested":true}}""",
        """{"ok":true,"iv":123,"data":"AAAAAAAAAAAAAAAAAAAAAA=="}""",
        """{"ok":true,"iv":"AAAAAAAAAAAAAAAA","data":456}""",
    };

    foreach (var payload in badPayloads)
    {
        var port = FreePort();
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var serve = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            var s = c.GetStream();
            var reqLenBuf = new byte[4];
            await s.ReadExactlyAsync(reqLenBuf);
            var reqLen = BinaryPrimitives.ReadUInt32BigEndian(reqLenBuf);
            var reqBuf = new byte[reqLen];
            await s.ReadExactlyAsync(reqBuf);
            var respBytes = Encoding.UTF8.GetBytes(payload);
            var respLenBuf = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(respLenBuf, (uint)respBytes.Length);
            await s.WriteAsync(respLenBuf);
            await s.WriteAsync(respBytes);
            await s.FlushAsync();
        });

        try
        {
            var lan = new LanBridgeClient(port, TimeSpan.FromSeconds(2));
            string? code = null;
            try { await lan.GetSnapshotJsonAsync("test-token", "host-1"); }
            catch (RouterException ex) { code = ex.Code; }
            Check(code == "bridge_error", $"payload {payload} deveria retornar bridge_error, veio {code ?? "sem erro"}");
        }
        finally
        {
            await serve.WaitAsync(TimeSpan.FromSeconds(3)).ContinueWith(_ => { });
            listener.Stop();
        }
    }
});

await Test("Snapshot.Parse: schemaVersion ponto flutuante, fora da faixa ou não-numérico lança RouterException", async () =>
{
    var cases = new[]
    {
        """{"schemaVersion":1.5,"accounts":[]}""",
        """{"schemaVersion":1.0,"accounts":[]}""",
        """{"schemaVersion":9999999999999,"accounts":[]}""",
        """{"schemaVersion":-9999999999999,"accounts":[]}""",
        """{"schemaVersion":"1","accounts":[]}""",
        """{"accounts":[]}""",
    };

    foreach (var json in cases)
    {
        string? code = null;
        try { Snapshot.Parse(json); }
        catch (RouterException ex) { code = ex.Code; }
        Check(code is "snapshot_invalid" or "snapshot_unsupported", $"esperado snapshot_invalid/snapshot_unsupported para {json}, veio {code ?? "sem erro"}");
    }
    await Task.CompletedTask;
});

await Test("Recarga de isEnabled preserva último estado conhecido em IOException e UnauthorizedAccessException", async () =>
{
    var step = 0;
    var probe = RouterConfig.CreateEnabledReloadProbe(() =>
    {
        step++;
        return step switch
        {
            1 => throw new IOException("arquivo bloqueado temporariamente"),
            2 => false,
            3 => throw new IOException("arquivo bloqueado durante off"),
            4 => throw new UnauthorizedAccessException("permissão temporária"),
            5 => true,
            _ => true
        };
    }, initialEnabled: true);

    var svc = new SuggestService(Cfg(), _ => Task.FromResult(Snapshot.Parse(fixtureSnapshot)), () => now, "fixture", probe);
    var server = new McpServer(svc);
    const string callJson = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"quota_suggest_target","arguments":{"provider":"claude","model":"claude-sonnet-5-5","profile":"short"}}}""";

    // Step 1: transient IOException while lastKnown == true → stays enabled and recommends.
    var r1 = await server.HandleAsync(callJson, CancellationToken.None);
    Check(r1!["result"]!["structuredContent"]!["recommendation"]?["providerInstanceId"]?.GetValue<string>() == "claudeAgent_x2", $"passo 1: {r1.ToJsonString()}");

    // Step 2: reloaded as false → router_off.
    var r2 = await server.HandleAsync(callJson, CancellationToken.None);
    Check(r2!["result"]!["structuredContent"]!["noRecommendation"]?["code"]?.GetValue<string>() == "router_off", $"passo 2: {r2.ToJsonString()}");

    // Step 3: transient IOException while lastKnown == false → preserves false (router_off).
    var r3 = await server.HandleAsync(callJson, CancellationToken.None);
    Check(r3!["result"]!["structuredContent"]!["noRecommendation"]?["code"]?.GetValue<string>() == "router_off", $"passo 3: {r3.ToJsonString()}");

    // Step 4: transient UnauthorizedAccessException while lastKnown == false → preserves false (router_off).
    var r4 = await server.HandleAsync(callJson, CancellationToken.None);
    Check(r4!["result"]!["structuredContent"]!["noRecommendation"]?["code"]?.GetValue<string>() == "router_off", $"passo 4: {r4.ToJsonString()}");

    // Step 5: reloaded as true → resumes recommending.
    var r5 = await server.HandleAsync(callJson, CancellationToken.None);
    Check(r5!["result"]!["structuredContent"]!["recommendation"]?["providerInstanceId"]?.GetValue<string>() == "claudeAgent_x2", $"passo 5: {r5.ToJsonString()}");
});

await Test("BridgeSnapshotFetcher: fixa transporte LAN após fallback e evita sondar HTTP nas chamadas seguintes", async () =>
{
    var cfg = new RouterConfig { BridgeUrl = "http://127.0.0.1:18736", HostId = "host-1", LanPort = 18737, LanFallback = true };
    var httpCalls = 0;
    var lanCalls = 0;
    var fetcher = new BridgeSnapshotFetcher(
        cfg,
        (_, _) => { httpCalls++; throw new RouterException("bridge_unavailable", "HTTP fechado"); },
        (_, _) => { lanCalls++; return Task.FromResult(fixtureSnapshot); });

    for (var i = 0; i < 5; i++)
    {
        var snap = await fetcher.FetchAsync("token", CancellationToken.None);
        Check(snap == fixtureSnapshot, $"chamada {i + 1} retornou snapshot inesperado");
    }

    Check(httpCalls == 1, $"esperado 1 tentativa HTTP (cold start), ocorreram {httpCalls}");
    Check(lanCalls == 5, $"esperadas 5 chamadas LAN, ocorreram {lanCalls}");
});

await Test("BridgeSnapshotFetcher: failover bidirecional volta para HTTP quando LAN falha e pula LAN na chamada seguinte", async () =>
{
    var cfg = new RouterConfig { BridgeUrl = "http://127.0.0.1:18736", HostId = "host-1", LanPort = 18737, LanFallback = true };
    var httpAvailable = false;
    var lanAvailable = true;
    var httpCalls = 0;
    var lanCalls = 0;
    var fetcher = new BridgeSnapshotFetcher(
        cfg,
        (_, _) =>
        {
            httpCalls++;
            if (!httpAvailable) throw new RouterException("bridge_unavailable", "HTTP fechado");
            return Task.FromResult("{\"transport\":\"http\"}");
        },
        (_, _) =>
        {
            lanCalls++;
            if (!lanAvailable) throw new RouterException("bridge_unavailable", "LAN fechada");
            return Task.FromResult("{\"transport\":\"lan\"}");
        });

    // Call 1: HTTP fails -> falls back to LAN and pins preferLan = true.
    Check(await fetcher.FetchAsync("token") == "{\"transport\":\"lan\"}", "chamada 1 deveria usar LAN");
    Check(httpCalls == 1 && lanCalls == 1, $"chamada 1: http={httpCalls}, lan={lanCalls}");

    // Call 2: pinned to LAN -> skips HTTP.
    Check(await fetcher.FetchAsync("token") == "{\"transport\":\"lan\"}", "chamada 2 deveria usar LAN");
    Check(httpCalls == 1 && lanCalls == 2, $"chamada 2: http={httpCalls}, lan={lanCalls}");

    // Runtime toggle: LAN goes down, HTTP comes up -> falls back to HTTP and resets preferLan = false.
    lanAvailable = false;
    httpAvailable = true;
    Check(await fetcher.FetchAsync("token") == "{\"transport\":\"http\"}", "chamada 3 deveria voltar para HTTP");
    Check(httpCalls == 2 && lanCalls == 3, $"chamada 3: http={httpCalls}, lan={lanCalls}");

    // Call 4: pinned back to HTTP -> skips LAN.
    Check(await fetcher.FetchAsync("token") == "{\"transport\":\"http\"}", "chamada 4 deveria usar HTTP direto");
    Check(httpCalls == 3 && lanCalls == 3, $"chamada 4: http={httpCalls}, lan={lanCalls}");
});

await Test("BridgeSnapshotFetcher: bridge_unauthorized e bridge_initializing propagam sem fallback em ambos os transportes", async () =>
{
    foreach (var errorCode in new[] { "bridge_unauthorized", "bridge_initializing" })
    {
        var cfg = new RouterConfig { BridgeUrl = "http://127.0.0.1:18736", HostId = "host-1", LanPort = 18737, LanFallback = true };

        // Non-fallback error from HTTP must propagate immediately without calling LAN.
        var httpCalls = 0;
        var lanCalls = 0;
        var httpErrFetcher = new BridgeSnapshotFetcher(
            cfg,
            (_, _) => { httpCalls++; throw new RouterException(errorCode, "erro HTTP"); },
            (_, _) => { lanCalls++; return Task.FromResult(fixtureSnapshot); });

        string? actual = null;
        try { await httpErrFetcher.FetchAsync("token"); }
        catch (RouterException ex) { actual = ex.Code; }
        Check(actual == errorCode, $"HTTP deveria propagar {errorCode}, veio {actual ?? "sem erro"}");
        Check(httpCalls == 1 && lanCalls == 0, $"HTTP {errorCode} não deveria acionar LAN (http={httpCalls}, lan={lanCalls})");

        // Pin to LAN first, then verify non-fallback error from LAN propagates without calling HTTP or resetting preferLan.
        httpCalls = 0;
        lanCalls = 0;
        var lanShouldError = false;
        var lanErrFetcher = new BridgeSnapshotFetcher(
            cfg,
            (_, _) => { httpCalls++; throw new RouterException("bridge_disabled", "HTTP desligado"); },
            (_, _) =>
            {
                lanCalls++;
                if (lanShouldError) throw new RouterException(errorCode, "erro LAN");
                return Task.FromResult(fixtureSnapshot);
            });

        Check(await lanErrFetcher.FetchAsync("token") == fixtureSnapshot, "primeira chamada deveria fixar LAN");
        Check(httpCalls == 1 && lanCalls == 1, $"setup LAN: http={httpCalls}, lan={lanCalls}");

        lanShouldError = true;
        actual = null;
        try { await lanErrFetcher.FetchAsync("token"); }
        catch (RouterException ex) { actual = ex.Code; }
        Check(actual == errorCode, $"LAN deveria propagar {errorCode}, veio {actual ?? "sem erro"}");
        Check(httpCalls == 1 && lanCalls == 2, $"LAN {errorCode} não deveria acionar HTTP (http={httpCalls}, lan={lanCalls})");

        // Next healthy call must still stay on LAN (preferLan unchanged).
        lanShouldError = false;
        Check(await lanErrFetcher.FetchAsync("token") == fixtureSnapshot, "chamada seguinte deveria continuar na LAN");
        Check(httpCalls == 1 && lanCalls == 3, $"preferLan não deveria ter sido limpo (http={httpCalls}, lan={lanCalls})");
    }

    // Ineligible LAN config never calls LAN even on bridge_unavailable.
    foreach (var badCfg in new[]
    {
        new RouterConfig { BridgeUrl = "http://127.0.0.1:18736", HostId = "host-1", LanPort = 18737, LanFallback = false },
        new RouterConfig { BridgeUrl = "http://127.0.0.1:18736", HostId = "", LanPort = 18737, LanFallback = true },
        new RouterConfig { BridgeUrl = "http://127.0.0.1:18736", HostId = "host-1", LanPort = 80, LanFallback = true },
    })
    {
        var lanCalls = 0;
        var f = new BridgeSnapshotFetcher(
            badCfg,
            (_, _) => throw new RouterException("bridge_unavailable", "HTTP fechado"),
            (_, _) => { lanCalls++; return Task.FromResult(fixtureSnapshot); });
        string? code = null;
        try { await f.FetchAsync("token"); }
        catch (RouterException ex) { code = ex.Code; }
        Check(code == "bridge_unavailable" && lanCalls == 0, $"LAN inelegível não deveria ser chamada (code={code}, lanCalls={lanCalls})");
    }
});

await Test("BridgeClient.GetSnapshotWithFallbackAsync: reutiliza uma instância entre HTTP, concorrência e fallback LAN", async () =>
{
    const string httpBody = """{"schemaVersion":1,"generatedAt":"2026-12-03T12:00:00Z","accounts":[{"accountId":"acc_http","provider":"claude","label":"HTTP","limits":[]}]}""";
    const string lanBody = """{"schemaVersion":1,"generatedAt":"2026-12-03T12:00:00Z","accounts":[{"accountId":"acc_lan","provider":"claude","label":"LAN","limits":[]}]}""";

    var httpPort = FreePort();
    var lanPort = FreePort();
    var httpStatus = 200;
    var httpAuthHeaders = new List<string>();
    var authLock = new object();
    var lanHits = 0;

    using var httpCts = new CancellationTokenSource();
    using var lanCts = new CancellationTokenSource();
    var httpListener = new TcpListener(IPAddress.Loopback, httpPort);
    var lanListener = new TcpListener(IPAddress.Loopback, lanPort);
    httpListener.Start();
    lanListener.Start();

    var httpServer = Task.Run(async () =>
    {
        try
        {
            while (!httpCts.Token.IsCancellationRequested)
            {
                var tcp = await httpListener.AcceptTcpClientAsync(httpCts.Token);
                _ = Task.Run(async () =>
                {
                    using (tcp)
                    {
                        var stream = tcp.GetStream();
                        var buf = new byte[4096];
                        var read = await stream.ReadAsync(buf, httpCts.Token);
                        var reqText = Encoding.ASCII.GetString(buf, 0, read);
                        var authLine = reqText.Split("\r\n").FirstOrDefault(l => l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
                        if (authLine is not null) lock (authLock) httpAuthHeaders.Add(authLine["Authorization:".Length..].Trim());

                        var status = Volatile.Read(ref httpStatus);
                        var raw = status == 200
                            ? $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(httpBody)}\r\nConnection: close\r\n\r\n{httpBody}"
                            : "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(raw), httpCts.Token);
                        await stream.FlushAsync(httpCts.Token);
                    }
                }, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
    });

    var currentLanToken = "tok-lan-1";
    var lanServer = Task.Run(async () =>
    {
        try
        {
            while (!lanCts.Token.IsCancellationRequested)
            {
                using var tcp = await lanListener.AcceptTcpClientAsync(lanCts.Token);
                Interlocked.Increment(ref lanHits);
                var stream = tcp.GetStream();
                var lenBuf = new byte[4];
                await stream.ReadExactlyAsync(lenBuf, lanCts.Token);
                var reqLen = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                var reqBuf = new byte[reqLen];
                await stream.ReadExactlyAsync(reqBuf, lanCts.Token);
                var reqObj = JsonNode.Parse(reqBuf)!.AsObject();
                var nonce = reqObj["nonce"]!.GetValue<string>();

                var key = SHA256.HashData(Encoding.UTF8.GetBytes(Volatile.Read(ref currentLanToken)));
                var iv = RandomNumberGenerator.GetBytes(12);
                var plain = Encoding.UTF8.GetBytes(lanBody);
                var cipher = new byte[plain.Length];
                var tag = new byte[16];
                using (var aes = new AesGcm(key, 16))
                    aes.Encrypt(iv, plain, cipher, tag, Encoding.UTF8.GetBytes($"{LanBridgeClient.Protocol}|snapshot|{nonce}"));
                var sealedData = new byte[cipher.Length + tag.Length];
                cipher.CopyTo(sealedData, 0);
                tag.CopyTo(sealedData, cipher.Length);

                var respBytes = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    ok = true,
                    iv = Convert.ToBase64String(iv),
                    data = Convert.ToBase64String(sealedData)
                });
                var respLenBuf = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(respLenBuf, (uint)respBytes.Length);
                await stream.WriteAsync(respLenBuf, lanCts.Token);
                await stream.WriteAsync(respBytes, lanCts.Token);
                await stream.FlushAsync(lanCts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
    });

    try
    {
        var cfg = new RouterConfig
        {
            BridgeUrl = $"http://127.0.0.1:{httpPort}",
            HostId = "host-reuse",
            LanPort = lanPort,
            LanFallback = true
        };

        using var client = new BridgeClient(BridgeClient.RequireLoopback(cfg.BridgeUrl), TimeSpan.FromSeconds(2));

        // 1. Sequential HTTP calls on the same BridgeClient with distinct per-request tokens.
        var s1 = Snapshot.Parse(await client.GetSnapshotWithFallbackAsync(cfg, "tok-a"));
        var s2 = Snapshot.Parse(await client.GetSnapshotWithFallbackAsync(cfg, "tok-b"));
        Check(s1.Accounts.Single().AccountId == "acc_http" && s2.Accounts.Single().AccountId == "acc_http", "HTTP sequencial falhou");

        // 2. Concurrent HTTP calls on the same BridgeClient keep per-request Authorization headers isolated.
        var concurrent = await Task.WhenAll(
            client.GetSnapshotWithFallbackAsync(cfg, "tok-c1"),
            client.GetSnapshotWithFallbackAsync(cfg, "tok-c2"));
        Check(concurrent.All(j => Snapshot.Parse(j).Accounts.Single().AccountId == "acc_http"), "HTTP concorrente falhou");
        lock (authLock)
        {
            Check(httpAuthHeaders.Count == 4, $"esperadas 4 requisições HTTP, vieram {httpAuthHeaders.Count}");
            foreach (var expected in new[] { "Bearer tok-a", "Bearer tok-b", "Bearer tok-c1", "Bearer tok-c2" })
                Check(httpAuthHeaders.Contains(expected), $"cabeçalho ausente: {expected}");
        }

        // 3. HTTP returns 404 (bridge_disabled) → falls back to LAN on the same BridgeClient.
        Volatile.Write(ref httpStatus, 404);
        Volatile.Write(ref currentLanToken, "tok-lan-1");
        var lanDisabled = Snapshot.Parse(await client.GetSnapshotWithFallbackAsync(cfg, "tok-lan-1"));
        Check(lanDisabled.Accounts.Single().AccountId == "acc_lan" && Volatile.Read(ref lanHits) == 1, "fallback LAN em 404 falhou");

        // 4. HTTP recovers to 200 → same BridgeClient returns to HTTP without needing a new instance.
        Volatile.Write(ref httpStatus, 200);
        var recovered = Snapshot.Parse(await client.GetSnapshotWithFallbackAsync(cfg, "tok-http-recovered"));
        Check(recovered.Accounts.Single().AccountId == "acc_http" && Volatile.Read(ref lanHits) == 1, "retorno para HTTP falhou");

        // 5. HTTP stops completely (bridge_unavailable) → same BridgeClient falls back to LAN again.
        httpCts.Cancel();
        httpListener.Stop();
        await httpServer.WaitAsync(TimeSpan.FromSeconds(3)).ContinueWith(_ => { });

        Volatile.Write(ref currentLanToken, "tok-lan-2");
        var lanUnavailable = Snapshot.Parse(await client.GetSnapshotWithFallbackAsync(cfg, "tok-lan-2"));
        Check(lanUnavailable.Accounts.Single().AccountId == "acc_lan" && Volatile.Read(ref lanHits) == 2, "fallback LAN com HTTP parado falhou");
    }
    finally
    {
        httpCts.Cancel();
        lanCts.Cancel();
        httpListener.Stop();
        lanListener.Stop();
        await Task.WhenAll(
            httpServer.WaitAsync(TimeSpan.FromSeconds(3)).ContinueWith(_ => { }),
            lanServer.WaitAsync(TimeSpan.FromSeconds(3)).ContinueWith(_ => { }));
    }
});

await Test("BridgeSnapshotFetcher: outage duplo reseta preferLan imediatamente e Dispose libera apenas cliente próprio", async () =>
{
    var cfg = new RouterConfig
    {
        BridgeUrl = "http://127.0.0.1:18736",
        HostId = "host-failover",
        LanPort = 18737,
        LanFallback = true
    };
    var order = new List<string>();
    var httpDown = true;
    var lanDown = false;
    using var fetcher = new BridgeSnapshotFetcher(
        cfg,
        (_, _) =>
        {
            order.Add("http");
            if (httpDown) throw new RouterException("bridge_unavailable", "http down");
            return Task.FromResult(fixtureSnapshot);
        },
        (_, _) =>
        {
            order.Add("lan");
            if (lanDown) throw new RouterException("bridge_unavailable", "lan down");
            return Task.FromResult(fixtureSnapshot);
        });

    // 1. HTTP fails -> falls back to LAN and prefers LAN.
    _ = await fetcher.FetchAsync("tok");
    Check(order.SequenceEqual(["http", "lan"]), $"esperado [http, lan], veio [{string.Join(", ", order)}]");

    // 2. Both LAN and HTTP fail during an outage -> preferLan must reset to false immediately.
    order.Clear();
    lanDown = true;
    var threw = false;
    try { await fetcher.FetchAsync("tok"); }
    catch (RouterException ex) when (ex.Code == "bridge_unavailable") { threw = true; }
    Check(threw && order.SequenceEqual(["lan", "http"]), $"outage duplo deveria tentar [lan, http], veio [{string.Join(", ", order)}]");

    // 3. When HTTP recovers, next call must probe HTTP first instead of dead LAN.
    order.Clear();
    httpDown = false;
    _ = await fetcher.FetchAsync("tok");
    Check(order.SequenceEqual(["http"]), $"após outage duplo deve voltar direto para HTTP, veio [{string.Join(", ", order)}]");

    // 4. Owned BridgeSnapshotFetcher(config) throws ObjectDisposedException after Dispose.
    var owned = new BridgeSnapshotFetcher(cfg);
    owned.Dispose();
    var disposedThrown = false;
    try { await owned.FetchAsync("tok"); }
    catch (ObjectDisposedException) { disposedThrown = true; }
    Check(disposedThrown, "BridgeSnapshotFetcher descartado deve lançar ObjectDisposedException");

    // 5. Borrowed BridgeClient must stay usable after BridgeSnapshotFetcher(config, client).Dispose().
    var httpPort = FreePort();
    var borrowedListener = new TcpListener(IPAddress.Loopback, httpPort);
    borrowedListener.Start();
    using var borrowedCts = new CancellationTokenSource();
    var borrowedTask = Task.Run(async () =>
    {
        try
        {
            using var tcp = await borrowedListener.AcceptTcpClientAsync(borrowedCts.Token);
            using var s = tcp.GetStream();
            var buf = new byte[1024];
            _ = await s.ReadAsync(buf, borrowedCts.Token);
            var body = fixtureSnapshot;
            var raw = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await s.WriteAsync(Encoding.UTF8.GetBytes(raw), borrowedCts.Token);
        }
        catch { }
    });
    try
    {
        var borrowedCfg = new RouterConfig { BridgeUrl = $"http://127.0.0.1:{httpPort}", LanFallback = false };
        using var borrowedClient = new BridgeClient(BridgeClient.RequireLoopback(borrowedCfg.BridgeUrl), TimeSpan.FromSeconds(2));
        using (var borrowedFetcher = new BridgeSnapshotFetcher(borrowedCfg, borrowedClient))
        {
        }
        var json = await borrowedClient.GetSnapshotJsonAsync("tok");
        Check(Snapshot.Parse(json).Accounts.Count > 0, "BridgeClient emprestado deve continuar utilizável após Dispose do fetcher");
    }
    finally
    {
        borrowedCts.Cancel();
        borrowedListener.Stop();
        await borrowedTask.WaitAsync(TimeSpan.FromSeconds(3)).ContinueWith(_ => { });
    }
});

Console.WriteLine($"\n{passed} passaram, {failures.Count} falharam.");
return failures.Count == 0 ? 0 : 1;
