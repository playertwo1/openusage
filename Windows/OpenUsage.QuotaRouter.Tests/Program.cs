using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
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

Console.WriteLine($"\n{passed} passaram, {failures.Count} falharam.");
return failures.Count == 0 ? 0 : 1;
