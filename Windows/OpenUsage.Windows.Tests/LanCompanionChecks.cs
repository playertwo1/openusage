using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class LanCompanionChecks
{
    // Shared vector with the Android LanCompanionClient test, computed independently in Python.
    private const string Token = "lan-test-token-0123456789";
    private const string HostId = "host-lan-test";
    private const long Ts = 1796128860; // 2026-12-01T12:41:00Z
    private const string Nonce = "AAAAAAAAAAAAAAAAAAAAAA==";
    private const string ExpectedMac = "dr4HxRRyhAMU7zzMHRuwjbg4KFTQ8oxqv2VWZ+hIwEA=";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("LanCompanion: " + message);
    }

    private static byte[] Key(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string Mac(string token, string hostId, long ts, string nonce) =>
        Convert.ToBase64String(HMACSHA256.HashData(Key(token), Encoding.UTF8.GetBytes($"openusage-lan-v1|snapshot|{hostId}|{ts}|{nonce}")));

    private static byte[] Request(string hostId, long ts, string nonce, string mac) =>
        Encoding.UTF8.GetBytes(new JsonObject { ["op"] = "snapshot", ["v"] = 1, ["hostId"] = hostId, ["ts"] = ts, ["nonce"] = nonce, ["mac"] = mac }.ToJsonString());

    private static string ErrorOf(byte[] reply) => JsonNode.Parse(reply)!["error"]?.GetValue<string>() ?? "";

    public static void Run(string rootDir)
    {
        var dir = Path.Combine(rootDir, "companion-lan");
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(dir);
        Check(store.State.Companion.LanEnabled, "Same Wi-Fi sharing must default on (it only runs while a companion channel is on)");
        Check(!LanCompanionServer.ShouldRun(store.State.Companion), "Must not listen while every companion channel is off");

        Check(Mac(Token, HostId, Ts, Nonce) == ExpectedMac, "HMAC must match the cross-platform vector");

        var now = DateTimeOffset.FromUnixTimeSeconds(Ts);
        var statuses = new Dictionary<Guid, AccountStatus>();
        using var lan = new LanCompanionServer(store, () => statuses, () => now);
        Check(ErrorOf(lan.HandleRequest(Request(HostId, Ts, Nonce, ExpectedMac))) == "disabled", "Requests must be refused while off");

        store.Edit(s =>
        {
            s.Companion.BluetoothEnabled = true;
            s.Companion.HostId = HostId;
            s.Companion.PairedDevices.Add(new CompanionDevice("dev-lan", Convert.ToHexString(Key(Token)), now, "bluetooth"));
        });
        const string initNonce = "/////////////////////w==";
        Check(ErrorOf(lan.HandleRequest(Request(HostId, Ts, initNonce, Mac(Token, HostId, Ts, initNonce)))) == "initializing",
            "Before initial pass with empty statuses LAN snapshot must return initializing");
        statuses[Guid.NewGuid()] = new AccountStatus { FetchedAt = now };
        const string nonEmptyNonce = "/////////////////////g==";
        var nonEmptyReply = JsonNode.Parse(lan.HandleRequest(Request(HostId, Ts, nonEmptyNonce, Mac(Token, HostId, Ts, nonEmptyNonce))))!;
        Check(nonEmptyReply["ok"]!.GetValue<bool>(), "Non-empty statuses must make LAN snapshot ready before initial pass");
        statuses.Clear();
        lan.MarkInitialPassDone();

        var reply = JsonNode.Parse(lan.HandleRequest(Request(HostId, Ts, Nonce, ExpectedMac)))!;
        Check(reply["ok"]!.GetValue<bool>(), "A paired phone's request must succeed");
        var iv = Convert.FromBase64String(reply["iv"]!.GetValue<string>());
        var sealedData = Convert.FromBase64String(reply["data"]!.GetValue<string>());
        var plain = new byte[sealedData.Length - 16];
        using (var aes = new AesGcm(Key(Token), 16))
            aes.Decrypt(iv, sealedData.AsSpan(0, plain.Length), sealedData.AsSpan(plain.Length), plain, Encoding.UTF8.GetBytes($"openusage-lan-v1|snapshot|{Nonce}"));
        Check(JsonNode.Parse(plain)!["schemaVersion"]!.GetValue<int>() == 1, "Decrypted payload must be the SnapshotV1 contract");
        Check(!Encoding.UTF8.GetString(lan.HandleRequest(Request(HostId, Ts, Nonce, ExpectedMac))).Contains(Token), "Token must never appear in replies");

        Check(ErrorOf(lan.HandleRequest(Request(HostId, Ts, Nonce, ExpectedMac))) == "stale", "Replayed nonce must be rejected");
        const string nonce2 = "AQEBAQEBAQEBAQEBAQEBAQ==";
        Check(ErrorOf(lan.HandleRequest(Request(HostId, Ts - 600, nonce2, Mac(Token, HostId, Ts - 600, nonce2)))) == "stale", "Old timestamps must be rejected");
        Check(ErrorOf(lan.HandleRequest(Request(HostId, Ts, nonce2, Mac("wrong-token-0000000000", HostId, Ts, nonce2)))) == "unauthorized", "Unknown token must be unauthorized");
        Check(ErrorOf(lan.HandleRequest(Request("host-other", Ts, nonce2, Mac(Token, "host-other", Ts, nonce2)))) == "host_mismatch", "Other host ids must be rejected");
        Check(ErrorOf(lan.HandleRequest(Encoding.UTF8.GetBytes("""{"op":"exec"}"""))) == "bad_request", "Only snapshot reads are allowed");

        Check(lan.HandleDiscovery(Encoding.UTF8.GetBytes($$"""{"op":"discover","v":1,"hostId":"{{HostId}}"}""")) is { } here
              && JsonNode.Parse(here)!["port"]!.GetValue<int>() == LanCompanionServer.Port, "Discovery must answer this host's id");
        Check(lan.HandleDiscovery(Encoding.UTF8.GetBytes("""{"op":"discover","v":1,"hostId":"host-other"}""")) is null, "Discovery must stay silent for other host ids");

        store.Edit(s => s.Companion.PairedDevices.Clear());
        const string nonce3 = "AgICAgICAgICAgICAgICAg==";
        Check(ErrorOf(lan.HandleRequest(Request(HostId, Ts, nonce3, Mac(Token, HostId, Ts, nonce3)))) == "unauthorized", "Revoked phones must lose access immediately");

        // Device paired over HTTP bridge preserves optional label and continues working over LAN when HTTP bridge is toggled off.
        using var httpBridge = new CompanionBridgeServer(store, () => statuses, () => now);
        using var portProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        portProbe.Start();
        var httpPort = ((System.Net.IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        store.Edit(s => { s.Companion.Enabled = true; s.Companion.Port = httpPort; });
        httpBridge.Sync();
        httpBridge.MarkInitialPassDone();
        var (pairCode, _) = httpBridge.StartPairing();
        using var httpClient = new System.Net.Http.HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        var pairResp = httpClient.PostAsync("/companion/v1/pair", new StringContent($$"""{"code":"{{pairCode}}","label":"quota-router"}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        Check(pairResp.IsSuccessStatusCode, "HTTP pairing with label must succeed");
        var pairBody = JsonNode.Parse(pairResp.Content.ReadAsStringAsync().GetAwaiter().GetResult())!;
        var httpToken = pairBody["token"]!.GetValue<string>();
        var httpHostId = pairBody["hostId"]!.GetValue<string>();
        Check(store.State.Companion.PairedDevices.Any(d => d.Label == "quota-router"), "Optional pairing label must be stored");

        store.Edit(s => s.Companion.Enabled = false);
        httpBridge.Sync();
        Check(LanCompanionServer.ShouldRun(store.State.Companion), "LAN server must stay enabled when HTTP bridge turns off while LanEnabled is true");
        const string nonce4 = "AwMDAwMDAwMDAwMDAwMDAw==";
        var lanReply = JsonNode.Parse(lan.HandleRequest(Request(httpHostId, Ts, nonce4, Mac(httpToken, httpHostId, Ts, nonce4))))!;
        Check(lanReply["ok"]!.GetValue<bool>(), "HTTP-paired device must work on LAN bridge after HTTP toggle is off");
    }
}
