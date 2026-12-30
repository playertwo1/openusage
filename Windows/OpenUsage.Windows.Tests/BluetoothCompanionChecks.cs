using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class BluetoothCompanionChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("BluetoothCompanion: " + message);
    }

    private sealed class FakeBluetoothPeripheralHost : IBluetoothPeripheralHost
    {
        public bool Supported { get; set; } = true;
        public bool IsAdvertising { get; private set; }
        public Guid? AdvertisedServiceUuid { get; private set; }
        public Func<BluetoothSessionContext, byte[], CancellationToken, Task<BluetoothControlReply>>? Handler { get; private set; }

        public Task<BluetoothAvailability> CheckAvailabilityAsync(CancellationToken ct = default) =>
            Task.FromResult(Supported
                ? new BluetoothAvailability(true, null)
                : new BluetoothAvailability(false, BluetoothCompanionServer.UnavailableMessage));

        public Task StartAdvertisingAsync(
            Guid serviceUuid,
            Guid controlUuid,
            Guid dataUuid,
            Func<BluetoothSessionContext, byte[], CancellationToken, Task<BluetoothControlReply>> onControlWrite,
            CancellationToken ct = default)
        {
            if (!Supported) throw new InvalidOperationException(BluetoothCompanionServer.UnavailableMessage);
            AdvertisedServiceUuid = serviceUuid;
            Handler = onControlWrite;
            IsAdvertising = true;
            return Task.CompletedTask;
        }

        public Task StopAdvertisingAsync()
        {
            IsAdvertising = false;
            Handler = null;
            return Task.CompletedTask;
        }

        public void Dispose() => IsAdvertising = false;
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public static void Run(string rootDir) => RunAsync(rootDir).GetAwaiter().GetResult();

    private static async Task RunAsync(string rootDir)
    {
        var dir = Path.Combine(rootDir, "companion-ble");
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        Check(!store.State.Companion.BluetoothEnabled, "Bluetooth sharing must start disabled by default");

        var now = DateTimeOffset.Parse("2026-12-01T12:41:00Z");
        var statuses = new Dictionary<Guid, AccountStatus>();
        var fakeHost = new FakeBluetoothPeripheralHost();
        using var ble = new BluetoothCompanionServer(store, () => statuses, fakeHost, () => now);

        // Disabled by default -> no advertising
        await ble.SyncAsync();
        Check(!ble.IsAdvertising, "BLE must not advertise when disabled");

        // Unsupported peripheral role -> friendly message, no advertising, Tailscale unaffected
        fakeHost.Supported = false;
        var port = FreePort();
        store.Edit(s => { s.Companion.Enabled = true; s.Companion.Port = port; s.Companion.BluetoothEnabled = true; });
        using var httpBridge = new CompanionBridgeServer(store, () => statuses, () => now);
        httpBridge.Sync();
        var unavailable = await ble.SyncAsync();
        Check(!unavailable.IsSupported && unavailable.Message == "Bluetooth indisponível neste PC", "Unsupported peripheral must return friendly unavailable message");
        Check(!ble.IsAdvertising && httpBridge.IsListening, "Unsupported BLE must not break Tailscale HTTP bridge");

        // Enable supported BLE peripheral
        fakeHost.Supported = true;
        var available = await ble.SyncAsync();
        Check(available.IsSupported && ble.IsAdvertising && fakeHost.AdvertisedServiceUuid == BluetoothCompanionServer.ServiceUuid,
            "BLE must advertise technical OpenUsage service UUID");

        var secureSession = new BluetoothSessionContext("sess-1", 100, IsEncryptedAndAuthenticated: true);
        var insecureSession = new BluetoothSessionContext("sess-2", 100, IsEncryptedAndAuthenticated: false);

        // Reject unencrypted/unauthenticated link
        var unencrypted = await ble.HandleControlWriteAsync(insecureSession, Encoding.UTF8.GetBytes("""{"op":"snapshot","token":"abc"}"""));
        Check(JsonNode.Parse(unencrypted.ControlPayload)!["error"]!.GetValue<string>() == "unencrypted_link",
            "Unencrypted BLE session must be rejected");

        // Reject unknown commands (read-only)
        var unsupportedOp = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes("""{"op":"exec","cmd":"whoami"}"""));
        Check(JsonNode.Parse(unsupportedOp.ControlPayload)!["error"]!.GetValue<string>() == "unsupported_op",
            "Non-readonly operations must be rejected");

        // Short pairing window expiry + lockout
        var (firstCode, _) = ble.StartPairing();
        for (var i = 0; i < 4; i++)
        {
            var bad = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes("""{"op":"pair","code":"000000"}"""));
            Check(JsonNode.Parse(bad.ControlPayload)!["error"]!.GetValue<string>() == "invalid_code", "Invalid BLE code rejected");
        }
        var locked = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes("""{"op":"pair","code":"000000"}"""));
        Check(JsonNode.Parse(locked.ControlPayload)!["error"]!.GetValue<string>() == "too_many_attempts", "Fifth failure locks pairing");
        var afterLock = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"pair\",\"code\":\"{firstCode}\"}}"));
        Check(JsonNode.Parse(afterLock.ControlPayload)!["error"]!.GetValue<string>() == "too_many_attempts", "Locked pairing rejects original code");

        var (expiredCode, _) = ble.StartPairing();
        now = now.AddMinutes(6);
        var expReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"pair\",\"code\":\"{expiredCode}\"}}"));
        Check(JsonNode.Parse(expReply.ControlPayload)!["error"]!.GetValue<string>() == "code_expired", "Expired BLE code rejected");
        now = now.AddMinutes(-6);

        // Cancelling pairing (used by "revoke all") rejects the pending code while Bluetooth stays on
        var (cancelledCode, _) = ble.StartPairing();
        ble.CancelPairing();
        var cancelReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"pair\",\"code\":\"{cancelledCode}\"}}"));
        Check(JsonNode.Parse(cancelReply.ControlPayload)!["error"]!.GetValue<string>() == "code_expired", "Cancelled BLE code rejected");

        // Pair via HTTP and BLE -> MUST return identical HostId
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var (httpCode, _) = httpBridge.StartPairing();
        var httpPairResp = await http.PostAsync("/companion/v1/pair", new StringContent($"{{\"code\":\"{httpCode}\"}}", Encoding.UTF8, "application/json"));
        var httpPairJson = JsonNode.Parse(await httpPairResp.Content.ReadAsStringAsync())!;
        var httpHostId = httpPairJson["hostId"]!.GetValue<string>();
        Check(!string.IsNullOrWhiteSpace(httpHostId), "HTTP pair must return stable hostId");

        var (bleCode, _) = ble.StartPairing();
        var blePairReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"pair\",\"code\":\"{bleCode}\",\"deviceName\":\"Galaxy S25\"}}"));
        var blePairJson = JsonNode.Parse(blePairReply.ControlPayload)!;
        Check(blePairJson["ok"]!.GetValue<bool>(), "Valid BLE pairing succeeds");
        var bleToken = blePairJson["token"]!.GetValue<string>();
        var bleHostId = blePairJson["hostId"]!.GetValue<string>();
        var bleDeviceId = blePairJson["deviceId"]!.GetValue<string>();
        Check(bleHostId == httpHostId, "HTTP and BLE must share exact authenticated HostId");

        // Unknown client rejected
        var unknownReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes("""{"op":"snapshot","token":"unknown-token"}"""));
        Check(JsonNode.Parse(unknownReply.ControlPayload)!["error"]!.GetValue<string>() == "unauthorized", "Unknown BLE client must be rejected");

        // Host mismatch rejected
        var mismatchReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"snapshot\",\"token\":\"{bleToken}\",\"hostId\":\"host-other\"}}"));
        Check(JsonNode.Parse(mismatchReply.ControlPayload)!["error"]!.GetValue<string>() == "host_mismatch", "Host mismatch must be rejected");

        // Initializing before initial pass when statuses are empty
        var initReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"snapshot\",\"token\":\"{bleToken}\",\"hostId\":\"{bleHostId}\"}}"));
        Check(JsonNode.Parse(initReply.ControlPayload)!["error"]!.GetValue<string>() == "initializing", "Before initial pass with empty statuses BLE snapshot must return initializing");

        // Fixture: 2 Claude + 3 Antigravity (plus 1 unshared account that must NOT appear)
        var claude1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "claude-1@secret.test", new Credential("secret-cl-1"));
        var claude2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "claude-2@secret.test", new Credential("secret-cl-2"));
        var anti1 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-1@secret.test", new Credential("secret-ag-1"));
        var anti2 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-2@secret.test", new Credential("secret-ag-2"));
        var anti3 = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "anti-3@secret.test", new Credential("secret-ag-3"));
        var unshared = new Account(Guid.NewGuid(), ProviderKind.Codex, "private@secret.test", new Credential("secret-private"));
        foreach (var acc in new[] { claude1, claude2, anti1, anti2, anti3, unshared }) store.Add(acc);
        foreach (var acc in new[] { claude1, claude2, anti1, anti2, anti3 }) store.SetCompanionShared(acc.Id, true);

        var observed = now.AddMinutes(-2);
        statuses[claude1.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Max 5x", [new("Session", 81, ResetsAt: now.AddHours(2)), new("Weekly", 44, ResetsAt: now.AddDays(3))]) };
        statuses[claude2.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Max", [new("Session", 29, ResetsAt: now.AddHours(3))]) };
        statuses[anti1.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Pro", [new("Gemini 5h", 35, ResetsAt: now.AddHours(2))]) };
        statuses[anti2.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Ultra", [new("Gemini 5h", 64, ResetsAt: now.AddHours(2)), new("Claude 5h", 77, ResetsAt: now.AddHours(2))]) };
        statuses[anti3.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Pro", [new("Gemini 5h", 12, ResetsAt: now.AddHours(2)), new("Argon", 9, ResetsAt: now.AddDays(4))]) };
        statuses[unshared.Id] = new AccountStatus { FetchedAt = observed, Snapshot = new("Private", [new("Session", 99)]) };
        using (var bleBeforePass = new BluetoothCompanionServer(store, () => statuses, new FakeBluetoothPeripheralHost(), () => now))
        {
            var readyReply = await bleBeforePass.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"snapshot\",\"token\":\"{bleToken}\",\"hostId\":\"{bleHostId}\"}}"));
            Check(JsonNode.Parse(readyReply.ControlPayload)!["ok"]!.GetValue<bool>(), "Non-empty statuses must make BLE snapshot ready before initial pass");
        }
        ble.MarkInitialPassDone();

        // Snapshot read with small MTU to force multi-chunk framing
        var snapReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"snapshot\",\"token\":\"{bleToken}\",\"hostId\":\"{bleHostId}\",\"mtu\":80}}"));
        var manifest = JsonNode.Parse(snapReply.ControlPayload)!;
        Check(manifest["ok"]!.GetValue<bool>(), "Authorized BLE snapshot succeeds");
        var version = manifest["version"]!.GetValue<uint>();
        var totalBytes = manifest["totalBytes"]!.GetValue<int>();
        var totalChunks = manifest["totalChunks"]!.GetValue<int>();
        var expectedSha = manifest["sha256"]!.GetValue<string>();
        Check(snapReply.ControlPayload.Length <= BluetoothCompanionServer.DefaultMtu - 3, "Control manifest fits inside a single ATT notification at DefaultMtu");
        Check(version == 1 && totalChunks > 3 && snapReply.DataFrames.Count == totalChunks, "Snapshot is frozen and chunked according to MTU");

        // Reassemble & verify every frame header
        using var assembled = new MemoryStream();
        for (var i = 0; i < snapReply.DataFrames.Count; i++)
        {
            var frame = snapReply.DataFrames[i];
            Check(BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(0, 4)) == version, "Frozen version constant across chunks");
            Check(BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(4, 2)) == i, "Chunk index strictly sequential");
            Check(BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(6, 2)) == totalChunks, "Total chunks consistent");
            Check(BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(8, 4)) == totalBytes, "Total bytes consistent");
            assembled.Write(frame, BluetoothCompanionServer.ChunkHeaderBytes, frame.Length - BluetoothCompanionServer.ChunkHeaderBytes);
        }
        var rawBytes = assembled.ToArray();
        Check(rawBytes.Length == totalBytes, "Reassembled length matches manifest");
        Check(Convert.ToHexString(SHA256.HashData(rawBytes)).ToLowerInvariant() == expectedSha, "Reassembled SHA-256 matches manifest");

        var rawJson = Encoding.UTF8.GetString(rawBytes);
        Check(!rawJson.Contains("secret-") && !rawJson.Contains("@") && !rawJson.Contains("private"), "BLE snapshot never leaks secrets, emails, or unshared accounts");
        var accountsArr = JsonNode.Parse(rawJson)!["accounts"]!.AsArray();
        Check(accountsArr.Count == 5, "Exactly 2 Claude + 3 Antigravity exported");
        Check(accountsArr.Count(a => a!["provider"]!.GetValue<string>() == "claude") == 2, "2 Claude accounts preserved without mixing");
        Check(accountsArr.Count(a => a!["provider"]!.GetValue<string>() == "antigravity") == 3, "3 Antigravity accounts preserved without mixing");
        Check(accountsArr.Select(a => a!["accountId"]!.GetValue<string>()).Distinct().Count() == 5, "All 5 accounts have distinct opaque IDs");

        // Second read increments frozen snapshot version
        var snapReply2 = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"snapshot\",\"token\":\"{bleToken}\",\"hostId\":\"{bleHostId}\",\"mtu\":185}}"));
        Check(JsonNode.Parse(snapReply2.ControlPayload)!["version"]!.GetValue<uint>() == 2, "Frozen snapshot version increments monotonically");

        // 256 KiB cap enforcement & cancellation
        var oversized = new byte[BluetoothCompanionServer.MaxPayloadBytes + 1];
        var threwOversized = false;
        try { BluetoothCompanionServer.BuildChunkFrames(1, oversized, 185); } catch (InvalidOperationException) { threwOversized = true; }
        Check(threwOversized, "Chunk builder enforces 256 KiB cap");

        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        var threwCancel = false;
        try { BluetoothCompanionServer.BuildChunkFrames(1, rawBytes, 80, cancelledCts.Token); } catch (OperationCanceledException) { threwCancel = true; }
        Check(threwCancel, "Chunk builder respects CancellationToken");

        // Per-device revocation immediately rejects revoked BLE device without revoking HTTP device
        ble.RevokeDevice(bleDeviceId);
        var revokedReply = await ble.HandleControlWriteAsync(secureSession, Encoding.UTF8.GetBytes($"{{\"op\":\"snapshot\",\"token\":\"{bleToken}\",\"hostId\":\"{bleHostId}\"}}"));
        Check(JsonNode.Parse(revokedReply.ControlPayload)!["error"]!.GetValue<string>() == "unauthorized", "Revoked BLE device immediately rejected");
        Check(store.State.Companion.PairedDevices.Count == 1 && store.State.Companion.PairedDevices[0].Channel == "https",
            "Per-device revocation keeps other paired devices intact");

        // Turning off Bluetooth stops advertising
        store.Edit(s => s.Companion.BluetoothEnabled = false);
        await ble.SyncAsync();
        Check(!ble.IsAdvertising, "Disabling Bluetooth stops GATT advertising");

        await CheckWinRtPeripheralHostCtsLifecycleAsync();
    }

    private static async Task CheckWinRtPeripheralHostCtsLifecycleAsync()
    {
        using var host = new WinRtBluetoothPeripheralHost();

        Check(host.TryCreateTransferCtsForTest() is null, "Transfer CTS must be null when host is not advertising");

        var preCanceled = new CancellationTokenSource();
        preCanceled.Cancel();
        host.AttachHostCtsForTest(preCanceled);
        Check(host.TryCreateTransferCtsForTest() is null, "Transfer CTS must be null when hostCts is already canceled");
        await host.StopAdvertisingAsync();

        var disposedExceptions = 0;
        var unexpectedExceptions = 0;
        for (var round = 0; round < 50; round++)
        {
            host.AttachHostCtsForTest(new CancellationTokenSource());
            using var startGate = new ManualResetEventSlim(false);
            var linkedTokens = new System.Collections.Concurrent.ConcurrentBag<CancellationTokenSource>();

            var linkWorkers = Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
            {
                _ = worker;
                startGate.Wait();
                for (var i = 0; i < 40; i++)
                {
                    try
                    {
                        var cts = host.TryCreateTransferCtsForTest();
                        if (cts is not null)
                        {
                            _ = cts.Token.IsCancellationRequested;
                            linkedTokens.Add(cts);
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        Interlocked.Increment(ref disposedExceptions);
                    }
                    catch
                    {
                        Interlocked.Increment(ref unexpectedExceptions);
                    }
                }
            })).ToArray();

            var stopTask = Task.Run(async () =>
            {
                startGate.Wait();
                await host.StopAdvertisingAsync();
            });

            startGate.Set();
            await Task.WhenAll(linkWorkers.Append(stopTask));

            foreach (var cts in linkedTokens)
            {
                Check(cts.IsCancellationRequested, "Linked transfer CTS must be canceled after StopAdvertisingAsync");
                cts.Dispose();
            }
        }

        Check(disposedExceptions == 0, $"Concurrent stop during write produced {disposedExceptions} ObjectDisposedException(s)");
        Check(unexpectedExceptions == 0, $"Concurrent stop during write produced {unexpectedExceptions} unexpected exception(s)");
    }
}
