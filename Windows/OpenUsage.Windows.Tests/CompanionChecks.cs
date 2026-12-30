using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class CompanionChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("Companion: " + message); }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public static void Run(string rootDir) => RunAsync(rootDir).GetAwaiter().GetResult();

    private static async Task RunAsync(string rootDir)
    {
        var dir = Path.Combine(rootDir, "companion-m2");
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        Check(!store.State.Companion.Enabled && store.State.Companion.Port == CompanionSettings.DefaultPort, "Companion must start disabled by default");

        var now = DateTimeOffset.Parse("2026-12-01T12:41:00Z");
        var statuses = new Dictionary<Guid, AccountStatus>();
        using var bridge = new CompanionBridgeServer(store, () => statuses, () => now);
        bridge.Sync();
        Check(!bridge.IsListening, "Bridge must not open a socket without opt-in");

        var port = FreePort();
        store.Edit(s => { s.Companion.Enabled = true; s.Companion.Port = port; });
        bridge.Sync();
        Check(bridge.IsListening && bridge.ListeningPort == port, "Bridge must bind loopback when opted in");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}")
        };

        // Unknown route & method checks
        var notFound = await http.GetAsync("/unknown");
        Check(notFound.StatusCode == HttpStatusCode.NotFound, "Unknown route must return 404");
        var wrongMethod = await http.GetAsync("/companion/v1/pair");
        Check(wrongMethod.StatusCode == HttpStatusCode.MethodNotAllowed, "GET /pair must return 405");
        var unauth = await http.GetAsync("/companion/v1/snapshot");
        Check(unauth.StatusCode == HttpStatusCode.Unauthorized, "Snapshot without token must return 401");

        // HTTP/1.1 persistent connection reuse over a single TCP socket
        using (var rawTcp = new TcpClient())
        {
            await rawTcp.ConnectAsync(IPAddress.Loopback, port);
            using var rawStream = rawTcp.GetStream();
            var req1 = Encoding.ASCII.GetBytes($"GET /unknown HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n\r\n");
            await rawStream.WriteAsync(req1);
            await rawStream.FlushAsync();
            var resp1 = await ReadSingleHttpResponseAsync(rawStream);
            Check(resp1.Contains("HTTP/1.1 404", StringComparison.Ordinal) && resp1.Contains("Connection: keep-alive", StringComparison.OrdinalIgnoreCase),
                $"First HTTP/1.1 request must advertise keep-alive, got: {resp1}");

            var req2 = Encoding.ASCII.GetBytes($"GET /companion/v1/snapshot HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n");
            await rawStream.WriteAsync(req2);
            await rawStream.FlushAsync();
            var resp2 = await ReadSingleHttpResponseAsync(rawStream);
            Check(resp2.Contains("HTTP/1.1 401", StringComparison.Ordinal) && resp2.Contains("Connection: close", StringComparison.OrdinalIgnoreCase),
                $"Second request on same socket with Connection: close must succeed and close, got: {resp2}");
        }

        // Ambiguous or oversized framing is rejected and the connection closed
        foreach (var framing in new[]
        {
            "Transfer-Encoding: chunked",
            "Content-Length: 0\r\nContent-Length: 5",
            $"Content-Length: {int.MaxValue}",
        })
        {
            using var badTcp = new TcpClient();
            await badTcp.ConnectAsync(IPAddress.Loopback, port);
            using var badStream = badTcp.GetStream();
            await badStream.WriteAsync(Encoding.ASCII.GetBytes($"GET /unknown HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n{framing}\r\n\r\n"));
            var badResponse = await ReadSingleHttpResponseAsync(badStream);
            Check(badResponse.Contains("HTTP/1.1 400", StringComparison.Ordinal) && badResponse.Contains("Connection: close", StringComparison.OrdinalIgnoreCase),
                $"'{framing}' must return 400 and close, got: {badResponse}");
        }

        // Pairing lockout after 5 failures
        var (firstCode, _) = bridge.StartPairing();
        for (var i = 0; i < 4; i++)
        {
            var bad = await http.PostAsync("/companion/v1/pair", new StringContent("""{"code":"000000"}""", Encoding.UTF8, "application/json"));
            var badJson = JsonNode.Parse(await bad.Content.ReadAsStringAsync())!;
            Check(bad.StatusCode == HttpStatusCode.Unauthorized && badJson["error"]!.GetValue<string>() == "invalid_code", "Invalid code returns 401 invalid_code");
        }
        var locked = await http.PostAsync("/companion/v1/pair", new StringContent("""{"code":"000000"}""", Encoding.UTF8, "application/json"));
        var lockedJson = JsonNode.Parse(await locked.Content.ReadAsStringAsync())!;
        Check(locked.StatusCode == HttpStatusCode.TooManyRequests && lockedJson["error"]!.GetValue<string>() == "too_many_attempts", "Fifth failure returns 429 too_many_attempts");
        var afterLock = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{firstCode}\"}}", Encoding.UTF8, "application/json"));
        var afterLockJson = JsonNode.Parse(await afterLock.Content.ReadAsStringAsync())!;
        Check(afterLock.StatusCode == HttpStatusCode.TooManyRequests && afterLockJson["error"]!.GetValue<string>() == "too_many_attempts", "Locked-out pairing rejects even the original code with too_many_attempts");

        // Stop clears pending pairing code and lockout state
        var (stoppedCode, _) = bridge.StartPairing();
        bridge.Stop();
        bridge.Sync();
        var afterStop = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{stoppedCode}\"}}", Encoding.UTF8, "application/json"));
        var afterStopJson = JsonNode.Parse(await afterStop.Content.ReadAsStringAsync())!;
        Check(afterStop.StatusCode == HttpStatusCode.Unauthorized && afterStopJson["error"]!.GetValue<string>() == "code_expired", "Stopping bridge clears pending pairing code");

        // Cancelling pairing (used by "revoke all") rejects the pending code while the bridge keeps running
        var (cancelledCode, _) = bridge.StartPairing();
        bridge.CancelPairing();
        var afterCancel = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{cancelledCode}\"}}", Encoding.UTF8, "application/json"));
        var afterCancelJson = JsonNode.Parse(await afterCancel.Content.ReadAsStringAsync())!;
        Check(afterCancel.StatusCode == HttpStatusCode.Unauthorized && afterCancelJson["error"]!.GetValue<string>() == "code_expired", "Cancelling pairing clears the pending code without stopping the bridge");

        // Expired code check
        var (expiredCode, _) = bridge.StartPairing();
        now = now.AddMinutes(6);
        var expiredResp = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{expiredCode}\"}}", Encoding.UTF8, "application/json"));
        Check(expiredResp.StatusCode == HttpStatusCode.Unauthorized, "Expired code must be rejected");
        now = now.AddMinutes(-6);

        // Valid pairing & one-time reuse rejection
        var (code, _) = bridge.StartPairing();
        var pairResp = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{code}\"}}", Encoding.UTF8, "application/json"));
        Check(pairResp.StatusCode == HttpStatusCode.OK && pairResp.Headers.CacheControl?.NoStore == true, "Valid code pairs with no-store");
        var pairJson = JsonNode.Parse(await pairResp.Content.ReadAsStringAsync())!;
        var bearer = pairJson["token"]!.GetValue<string>();
        Check(bearer.Length >= 32, "Paired token must have >= 256 bits entropy");
        var reuseResp = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{code}\"}}", Encoding.UTF8, "application/json"));
        Check(reuseResp.StatusCode == HttpStatusCode.Unauthorized, "Pairing code cannot be reused");

        // 503 before initial pass
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        var warming = await http.GetAsync("/companion/v1/snapshot");
        Check(warming.StatusCode == HttpStatusCode.ServiceUnavailable, "Before initial pass snapshot returns 503");

        bridge.MarkInitialPassDone();
        var emptyResp = await http.GetAsync("/companion/v1/snapshot");
        Check(emptyResp.StatusCode == HttpStatusCode.OK, "Empty shared accounts returns 200");
        var emptyJson = JsonNode.Parse(await emptyResp.Content.ReadAsStringAsync())!;
        Check(emptyJson["accounts"]!.AsArray().Count == 0, "Empty shared accounts list is empty");

        // Add 1 Codex + 2 Claude + 3 Antigravity (including sensitive labels/secrets to verify zero leakage)
        var codex = new Account(Guid.NewGuid(), ProviderKind.Codex, "rafael@example.com", new Credential("secret-codex-token"));
        var claude1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "claude-one@secret.test", new Credential("secret-claude-1"));
        var claude2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "claude-two@secret.test", new Credential("secret-claude-2"));
        var anti1 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-one@secret.test", new Credential("secret-anti-1"));
        var anti2 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-two@secret.test", new Credential("secret-anti-2"));
        var anti3 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-three@secret.test", new Credential("secret-anti-3"));
        foreach (var acc in new[] { codex, claude1, claude2, anti1, anti2, anti3 })
        {
            store.Add(acc);
            store.SetCompanionShared(acc.Id, true);
        }
        store.Edit(s => s.Hidden.Add(AccountStore.MetricKey(claude1.Id, "Sonnet")));

        var observed = now.AddMinutes(-1);
        statuses[codex.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Pro 200", [new("Session", 68, ResetsAt: now.AddHours(2)), new("Weekly", 34, ResetsAt: now.AddDays(5)), new("Extra Usage", 50, Unit: "credits")]) };
        statuses[claude1.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Max 5x", [new("Session", 84, ResetsAt: now.AddHours(2)), new("Weekly", 53, ResetsAt: now.AddDays(3)), new("Sonnet", 12, ResetsAt: now.AddDays(3)), new("Limit Resets", 2, Unit: "resets")]) };
        statuses[claude2.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Max", [new("Session", 38, ResetsAt: now.AddHours(3))]) };
        statuses[anti1.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Google AI Pro", [new("Gemini 5h", 42, ResetsAt: now.AddHours(2)), new("Gemini", 17, ResetsAt: now.AddDays(4))]) };
        statuses[anti2.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Google AI Ultra", [new("Gemini 5h", 63, ResetsAt: now.AddHours(2)), new("Argon", 5, ResetsAt: now.AddDays(4)), new("Claude 5h", 77, ResetsAt: now.AddHours(2))]) };
        statuses[anti3.Id] = new AccountStatus { FetchedAt = null, Snapshot = new("Google AI Pro", [new("Gemini 5h", 18, ResetsAt: now.AddHours(2))]) }; // FetchedAt == null -> unavailable!

        var snapResp = await http.GetAsync("/companion/v1/snapshot");
        Check(snapResp.StatusCode == HttpStatusCode.OK, "Snapshot with shared accounts returns 200");
        var snapRaw = await snapResp.Content.ReadAsStringAsync();
        Check(!snapRaw.Contains("secret-") && !snapRaw.Contains("@") && !snapRaw.Contains("Pro 200") && !snapRaw.Contains("Max 5x"), "Snapshot must never leak credentials, emails, labels, or plans");

        var snapJson = JsonNode.Parse(snapRaw)!;
        var accountsArr = snapJson["accounts"]!.AsArray();
        Check(accountsArr.Count == 6, "All 6 shared accounts exported");
        Check(accountsArr[0]!["label"]!.GetValue<string>() == "Conta 1" && accountsArr[1]!["label"]!.GetValue<string>() == "Conta 1" && accountsArr[2]!["label"]!.GetValue<string>() == "Conta 2", "Neutral labels per provider");
        Check(accountsArr[0]!["limits"]!.AsArray().All(l => l!["metricId"]!.GetValue<string>() is "session" or "weekly"), "Unbounded credit metrics excluded");
        Check(!accountsArr[1]!["limits"]!.AsArray().Any(l => l!["metricId"]!.GetValue<string>() == "sonnet"), "Hidden metric excluded");
        Check(accountsArr[4]!["limits"]!.AsArray().All(l => l!["kind"]!.GetValue<string>() == "group") && accountsArr[4]!["limits"]!.AsArray().Any(l => l!["metricId"]!.GetValue<string>() == "argon"), "Antigravity uses group kind and includes Argon");
        var anti3Lim = accountsArr[5]!["limits"]!.AsArray()[0]!;
        Check(anti3Lim["status"]!.GetValue<string>() == "unavailable" && anti3Lim["usedPercent"] is null && anti3Lim["observedAt"] is null, "Null FetchedAt exports as unavailable");
        Check(snapJson["staleTtlSeconds"]?.GetValue<int>() == 2100, "Default Adaptive interval emits 35m (2100s) staleTtlSeconds");

        RunFreshnessTtlProjectionChecks(now);

        // Removing an account cleans up SharedAccounts and AccountIds
        store.Remove(anti3.Id);
        Check(!store.State.Companion.SharedAccounts.Contains(anti3.Id) && !store.State.Companion.AccountIds.ContainsKey(anti3.Id), "Account removal cleans up companion IDs");

        // Re-login (remove + add) keeps the account on the bridge; the only account of its kind keeps its opaque ID
        var codexOpaque = store.State.Companion.AccountIds[codex.Id];
        store.Remove(codex.Id);
        var codexAgain = new Account(Guid.NewGuid(), ProviderKind.Codex, "codex-again@secret.test", new Credential("secret-codex-2"));
        store.Add(codexAgain);
        Check(store.State.Companion.SharedAccounts.Contains(codexAgain.Id) && store.State.Companion.AccountIds[codexAgain.Id] == codexOpaque, "Re-added only account of a provider is shared with its old opaque ID");
        var anti4 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-four@secret.test", new Credential("secret-anti-4"));
        store.Add(anti4);
        Check(!store.State.Companion.SharedAccounts.Contains(anti4.Id) && !store.State.Companion.AccountIds.ContainsKey(anti4.Id), "New account beside others of its kind stays private until shared");
        store.Remove(anti4.Id);

        // Revocation returns 401 immediately
        store.Edit(s => s.Companion.PairedDevices.Clear());
        var revokedResp = await http.GetAsync("/companion/v1/snapshot");
        Check(revokedResp.StatusCode == HttpStatusCode.Unauthorized, "Revoked token immediately returns 401");

        // Stalled client disconnects within the 5-second async deadline without leaking sockets/buffers
        using (var stalled = new TcpClient())
        {
            await stalled.ConnectAsync(IPAddress.Loopback, port);
            using var stalledStream = stalled.GetStream();
            var partial = Encoding.ASCII.GetBytes("GET /companion/v1/snapshot HTTP/1.1\r\n");
            await stalledStream.WriteAsync(partial);
            await stalledStream.FlushAsync();

            var readBuf = new byte[16];
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var read = 0;
            try { read = await stalledStream.ReadAsync(readBuf, deadline.Token); }
            catch (IOException) { read = 0; }
            sw.Stop();
            Check(read == 0 && sw.Elapsed < TimeSpan.FromSeconds(7.5), $"Stalled client must disconnect within 5s deadline (elapsed={sw.Elapsed.TotalSeconds:F1}s)");
        }

        // allowPortFallback binds an ephemeral port when the desired port is already occupied
        using (var blocker = new TcpListener(IPAddress.Loopback, 0))
        {
            blocker.Start();
            var occupiedPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
            var fallbackStore = new AccountStore(Path.Combine(rootDir, "companion-fallback"));
            fallbackStore.Edit(s => { s.Companion.Enabled = true; s.Companion.Port = occupiedPort; });
            using var fallbackBridge = new CompanionBridgeServer(fallbackStore, () => statuses, () => now);
            fallbackBridge.Sync(allowPortFallback: true);
            Check(fallbackBridge.IsListening && fallbackBridge.ListeningPort != occupiedPort && fallbackBridge.ListeningPort > 0,
                "allowPortFallback must bind an ephemeral port when desired port is busy");
        }

        // Turning off stops listener
        store.Edit(s => s.Companion.Enabled = false);
        bridge.Sync();
        Check(!bridge.IsListening, "Disabling companion closes the loopback listener");

        // Simulated storage failure during pairing logs error and returns HTTP 500 storage_error
        var errDir = Path.Combine(rootDir, "companion-storage-error");
        var errLogDir = Path.Combine(rootDir, "companion-storage-error-log");
        Directory.CreateDirectory(errDir);
        Directory.CreateDirectory(errLogDir);
        var errPort = FreePort();
        var errStore = new AccountStore(errDir);
        errStore.Edit(s => { s.Companion.Enabled = true; s.Companion.Port = errPort; });
        using (var errBridge = new CompanionBridgeServer(errStore, () => statuses, () => now))
        {
            errBridge.Sync();
            var (errCode, _) = errBridge.StartPairing();
            var errAccountsPath = Path.Combine(errDir, "accounts.dat");
            File.Delete(errAccountsPath);
            Directory.CreateDirectory(errAccountsPath);
            AppLog.LogDirectoryOverride = errLogDir;
            try
            {
                using var errHttp = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{errPort}") };
                var errResp = await errHttp.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{errCode}\"}}", Encoding.UTF8, "application/json"));
                var errBody = await errResp.Content.ReadAsStringAsync();
                Check(errResp.StatusCode == HttpStatusCode.InternalServerError && errBody == """{"error":"storage_error"}""",
                    $"Storage failure during pairing must return HTTP 500 storage_error (got {(int)errResp.StatusCode}: {errBody})");
            }
            finally
            {
                AppLog.LogDirectoryOverride = null;
            }
            Check(errStore.State.Companion.PairedDevices.Count == 0, "Failed pairing must not retain paired device in memory");
            Check(Directory.GetFiles(errDir, "*.tmp").Length == 0, "Failed pairing must not leave orphan .tmp files");
            var errLogPath = Path.Combine(errLogDir, "errors.log");
            Check(File.Exists(errLogPath) && File.ReadAllText(errLogPath).Contains("CompanionBridgePair", StringComparison.Ordinal),
                "Failed pairing must log a CompanionBridgePair error entry");
        }

        // Tailscale Serve discovery + pairing payload checks
        var serveSample = """
        {
          "TCP": { "443": { "HTTPS": true }, "8444": { "HTTPS": true }, "9000": { "HTTPS": false } },
          "Web": {
            "bookfael.tail0d87d.ts.net:443": { "Handlers": { "/": { "Proxy": "http://127.0.0.1:8085" } } },
            "bookfael.tail0d87d.ts.net:8444": { "Handlers": { "/": { "Proxy": "http://127.0.0.1:18736" } } },
            "bookfael.tail0d87d.ts.net:9000": { "Handlers": { "/": { "Proxy": "http://127.0.0.1:18736" } } }
          }
        }
        """;
        Check(TailscaleBridgeHelper.ParseServeHttpsUrlFromJson(serveSample, 18736) == "https://bookfael.tail0d87d.ts.net:8444", "Discovers exact HTTPS Serve route");
        Check(TailscaleBridgeHelper.ParseServeHttpsUrlFromJson(serveSample, 8085) == "https://bookfael.tail0d87d.ts.net", "Omits :443 on default HTTPS port");
        Check(TailscaleBridgeHelper.ChooseFreeHttpsPort(serveSample) == 18736, "Skips already-used 8444 when choosing free port");

        var payload = TailscaleBridgeHelper.BuildPairingPayload("https://bookfael.tail0d87d.ts.net:8444/", "849201");
        Check(payload == "openusage://pair?host=https%3A%2F%2Fbookfael.tail0d87d.ts.net%3A8444&code=849201", "Pairing URI escapes host and code cleanly");

        await RunTailscaleProcessChecksAsync(serveSample);

        // QR encoder structural checks (finder patterns, timing patterns, dark module, quiet-zone bitmap)
        var qr = QrCodeEncoder.Encode(payload);
        Check(qr.Size >= 29 && (qr.Size - 17) % 4 == 0, "QR matrix has valid ISO size");
        Check(qr[0, 0] && !qr[1, 1] && qr[3, 3] && qr[qr.Size - 7, 0] && qr[0, qr.Size - 7], "QR finder patterns intact");
        Check(qr[8, 6] && !qr[9, 6] && qr[6, 8] && !qr[6, 9], "QR timing patterns intact");
        var version = (qr.Size - 17) / 4;
        Check(qr[8, 4 * version + 9], "QR dark module present");
        var bitmap = qr.ToBitmapSource(modulePixels: 4, quietModules: 2);
        Check(bitmap.PixelWidth == (qr.Size + 4) * 4 && bitmap.PixelHeight == bitmap.PixelWidth && bitmap.IsFrozen, "In-memory QR bitmap rendered cleanly");
    }

    internal static async Task RunTailscaleProcessChecksAsync(string serveSample)
    {
        // Concurrent large stderr + stdout must not deadlock pipe buffers
        var dualOutput = await TailscaleBridgeHelper.RunProcessAsync(
            CreateDualOutputProcessStartInfo(),
            TimeSpan.FromSeconds(10));
        Check(dualOutput.ExitCode == 0 && dualOutput.Output is not null && dualOutput.Output.Length == 131072 && dualOutput.Output.All(c => c == 'o'),
            $"Concurrent stdout/stderr process must complete without pipe deadlock (exit={dualOutput.ExitCode}, len={dualOutput.Output?.Length ?? -1})");

        // Hanging process terminates cleanly at the 4-second timeout
        var timeoutWatch = Stopwatch.StartNew();
        var timedOut = await TailscaleBridgeHelper.RunProcessAsync(
            CreateHangingProcessStartInfo(),
            TailscaleBridgeHelper.DefaultProcessTimeout);
        timeoutWatch.Stop();
        Check(timedOut.ExitCode == -1 && timedOut.Output is null &&
              timeoutWatch.Elapsed >= TimeSpan.FromSeconds(3.5) && timeoutWatch.Elapsed < TimeSpan.FromSeconds(7.5),
            $"Hanging process must be killed by 4s timeout (exit={timedOut.ExitCode}, elapsed={timeoutWatch.Elapsed.TotalSeconds:F2}s)");

        // Caller cancellation aborts promptly well before the 4-second timeout
        using (var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250)))
        {
            var cancelWatch = Stopwatch.StartNew();
            var canceled = await TailscaleBridgeHelper.RunProcessAsync(
                CreateHangingProcessStartInfo(),
                TailscaleBridgeHelper.DefaultProcessTimeout,
                cancelCts.Token);
            cancelWatch.Stop();
            Check(canceled.ExitCode == -1 && canceled.Output is null && cancelWatch.Elapsed < TimeSpan.FromSeconds(2.5),
                $"Caller cancellation must terminate process promptly (exit={canceled.ExitCode}, elapsed={cancelWatch.Elapsed.TotalSeconds:F2}s)");
        }

        // EnsureServeHttpsUrlAsync returns CLI-unavailable immediately after a single status call
        var unavailableCalls = new List<string>();
        var unavailable = await TailscaleBridgeHelper.EnsureServeHttpsUrlAsync(18736, (args, _) =>
        {
            unavailableCalls.Add(args);
            return Task.FromResult(new TailscaleBridgeHelper.ProcessRunResult(-1, null));
        });
        Check(!unavailable.Ok && unavailable.Url is null && unavailable.Error == "Tailscale CLI was not found or is not running." &&
              unavailableCalls.Count == 1 && unavailableCalls[0] == "serve status --json",
            $"Unavailable Tailscale CLI must not spawn a second status process (calls={unavailableCalls.Count})");

        // EnsureServeHttpsUrlAsync reuses existing route from a single status call
        var existingCalls = new List<string>();
        var existing = await TailscaleBridgeHelper.EnsureServeHttpsUrlAsync(18736, (args, _) =>
        {
            existingCalls.Add(args);
            return Task.FromResult(new TailscaleBridgeHelper.ProcessRunResult(0, serveSample));
        });
        Check(existing.Ok && existing.Url == "https://bookfael.tail0d87d.ts.net:8444" && existing.Error is null &&
              existingCalls.Count == 1 && existingCalls[0] == "serve status --json",
            $"Existing route discovery must issue only one status call (calls={existingCalls.Count})");

        // EnsureServeHttpsUrlAsync reuses initial status JSON for free port selection without repeating status before serve --bg
        var createCalls = new List<string>();
        var emptyServeJson = """{ "TCP": { "443": { "HTTPS": true } }, "Web": {} }""";
        var created = await TailscaleBridgeHelper.EnsureServeHttpsUrlAsync(18736, (args, _) =>
        {
            createCalls.Add(args);
            return createCalls.Count switch
            {
                1 => Task.FromResult(new TailscaleBridgeHelper.ProcessRunResult(0, emptyServeJson)),
                2 => Task.FromResult(new TailscaleBridgeHelper.ProcessRunResult(0, "")),
                3 => Task.FromResult(new TailscaleBridgeHelper.ProcessRunResult(0, serveSample)),
                _ => throw new InvalidOperationException($"Unexpected extra Tailscale call: {args}")
            };
        });
        Check(created.Ok && created.Url == "https://bookfael.tail0d87d.ts.net:8444" && created.Error is null &&
              createCalls.Count == 3 &&
              createCalls[0] == "serve status --json" &&
              createCalls[1] == "serve --bg --https=8444 http://127.0.0.1:18736" &&
              createCalls[2] == "serve status --json",
            $"Route creation must reuse initial status JSON instead of querying status twice (calls={string.Join(", ", createCalls)})");
    }

    private static ProcessStartInfo CreateDualOutputProcessStartInfo()
    {
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows())
        {
            startInfo.FileName = "powershell.exe";
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add("[Console]::Error.Write('e' * 131072); [Console]::Error.Flush(); [Console]::Out.Write('o' * 131072); [Console]::Out.Flush()");
        }
        else
        {
            startInfo.FileName = "python3";
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("import sys; sys.stderr.write('e'*131072); sys.stderr.flush(); sys.stdout.write('o'*131072); sys.stdout.flush()");
        }
        return startInfo;
    }

    private static ProcessStartInfo CreateHangingProcessStartInfo()
    {
        var startInfo = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows())
        {
            startInfo.FileName = "cmd.exe";
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("ping -n 30 127.0.0.1 >nul");
        }
        else
        {
            startInfo.FileName = "/bin/sh";
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("sleep 30");
        }
        return startInfo;
    }

    internal static void RunFreshnessTtlProjectionChecks(DateTimeOffset now)
    {
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.OneMinute) == TimeSpan.FromMinutes(20), "OneMinute companion TTL must be 20m");
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.FiveMinutes) == TimeSpan.FromMinutes(20), "FiveMinutes companion TTL must be 20m");
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.FifteenMinutes) == TimeSpan.FromMinutes(20), "FifteenMinutes companion TTL must be 20m");
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.ThirtyMinutes) == TimeSpan.FromMinutes(35), "ThirtyMinutes companion TTL must be 35m");
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.Manual) is null, "Manual companion TTL must be null");

        var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "freshness@example.com", new Credential("secret-token"));
        var state = new AppState();
        state.Accounts.Add(account);
        state.Companion.SharedAccounts.Add(account.Id);
        state.Companion.AccountIds[account.Id] = "acc-freshness";

        JsonObject Project(RefreshInterval interval, DateTimeOffset? fetchedAt, string? error = null)
        {
            state.Display.RefreshInterval = interval;
            var map = new Dictionary<Guid, AccountStatus>
            {
                [account.Id] = new AccountStatus
                {
                    FetchedAt = fetchedAt,
                    Error = error,
                    Snapshot = new UsageSnapshot("Max", [new Metric("Session", 82, ResetsAt: now.AddHours(2))])
                }
            };
            return JsonNode.Parse(CompanionSnapshotProjector.BuildJson(state, map, now))!.AsObject();
        }

        static string FirstLimitStatus(JsonObject root) =>
            root["accounts"]!.AsArray()[0]!["limits"]!.AsArray()[0]!["status"]!.GetValue<string>();

        // ThirtyMinutes mode: emits staleTtlSeconds=2100, current at 25m, stale at 36m, stale on provider error
        var thirtyAt25m = Project(RefreshInterval.ThirtyMinutes, now.AddMinutes(-25));
        Check(thirtyAt25m.ContainsKey("staleTtlSeconds") && thirtyAt25m["staleTtlSeconds"]!.GetValue<int>() == 2100,
            "ThirtyMinutes must emit staleTtlSeconds=2100");
        Check(FirstLimitStatus(thirtyAt25m) == "current", "ThirtyMinutes at 25m without error must be current");

        var thirtyAt36m = Project(RefreshInterval.ThirtyMinutes, now.AddMinutes(-36));
        Check(FirstLimitStatus(thirtyAt36m) == "stale", "ThirtyMinutes at 36m must be stale");

        var thirtyWithError = Project(RefreshInterval.ThirtyMinutes, now.AddMinutes(-5), error: "HTTP 500");
        Check(FirstLimitStatus(thirtyWithError) == "stale", "ThirtyMinutes with provider error must be stale");

        // Manual mode: emits staleTtlSeconds=null, current at 2h, stale on provider error, unavailable on null FetchedAt
        var manualAt2h = Project(RefreshInterval.Manual, now.AddHours(-2));
        Check(manualAt2h.ContainsKey("staleTtlSeconds") && manualAt2h["staleTtlSeconds"] is null,
            "Manual mode must emit staleTtlSeconds=null");
        Check(FirstLimitStatus(manualAt2h) == "current", "Manual mode at 2h without error must be current");

        var manualWithError = Project(RefreshInterval.Manual, now.AddMinutes(-5), error: "Network error");
        Check(FirstLimitStatus(manualWithError) == "stale", "Manual mode with provider error must be stale");

        var manualNoFetch = Project(RefreshInterval.Manual, fetchedAt: null);
        Check(FirstLimitStatus(manualNoFetch) == "unavailable", "Manual mode with null FetchedAt must be unavailable");

        // FiveMinutes mode: omits staleTtlSeconds, current at 19m, stale at 21m
        var fiveAt19m = Project(RefreshInterval.FiveMinutes, now.AddMinutes(-19));
        Check(!fiveAt19m.ContainsKey("staleTtlSeconds"), "FiveMinutes must omit staleTtlSeconds");
        Check(FirstLimitStatus(fiveAt19m) == "current", "FiveMinutes at 19m must be current");

        var fiveAt21m = Project(RefreshInterval.FiveMinutes, now.AddMinutes(-21));
        Check(FirstLimitStatus(fiveAt21m) == "stale", "FiveMinutes at 21m must be stale");
    }

    private static async Task<string> ReadSingleHttpResponseAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var total = 0;
        var headerEnd = -1;
        while (headerEnd < 0 && total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total));
            if (read == 0) break;
            total += read;
            for (var i = 0; i <= total - 4; i++)
            {
                if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                {
                    headerEnd = i;
                    break;
                }
            }
        }
        Check(headerEnd >= 0, "Expected HTTP response headers");
        var headerText = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        var contentLength = 0;
        foreach (var line in headerText.Split("\r\n"))
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line["Content-Length:".Length..].Trim(), out var parsed))
                contentLength = parsed;
        }
        var bodyStart = headerEnd + 4;
        while (total - bodyStart < contentLength)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total));
            if (read == 0) break;
            total += read;
        }
        return Encoding.UTF8.GetString(buffer, 0, bodyStart + contentLength);
    }
}
