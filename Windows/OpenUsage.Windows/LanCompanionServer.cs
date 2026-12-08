using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>
/// Same-Wi-Fi transport for already paired Android companions. A UDP responder answers discovery
/// for this host's HostId only; a TCP endpoint serves the snapshot encrypted with AES-256-GCM under
/// K = SHA-256(token), so the token never crosses the network and only paired phones can read it.
/// Requests carry an HMAC over a fresh timestamp and nonce; replays are rejected.
/// </summary>
public sealed class LanCompanionServer : IDisposable
{
    public const int Port = 18737;
    public const string Protocol = "openusage-lan-v1";
    public const int MaxRequestBytes = 4096;
    public const int MaxResponseBytes = 512 * 1024;
    private static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(2);

    private readonly AccountStore store;
    private readonly Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider;
    private readonly Func<DateTimeOffset> clock;
    private readonly int port;
    private readonly bool loopbackOnly;
    private readonly object gate = new();
    private readonly Dictionary<string, DateTimeOffset> seenNonces = new(StringComparer.Ordinal);

    private TcpListener? listener;
    private UdpClient? udp;
    private CancellationTokenSource? cts;
    private bool initialPassReady;

    public LanCompanionServer(
        AccountStore store,
        Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider,
        Func<DateTimeOffset>? clock = null,
        int port = Port,
        bool loopbackOnly = false)
    {
        this.store = store;
        this.statusProvider = statusProvider;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.port = port;
        this.loopbackOnly = loopbackOnly;
    }

    public bool IsListening { get { lock (gate) return listener is not null; } }

    public static bool ShouldRun(CompanionSettings settings) =>
        settings.LanEnabled && (settings.Enabled || settings.BluetoothEnabled || settings.PairedDevices.Count > 0);

    public void MarkInitialPassDone()
    {
        lock (gate) initialPassReady = true;
    }

    public void Sync()
    {
        lock (gate)
        {
            if (!ShouldRun(store.State.Companion)) { StopCore(); return; }
            if (listener is not null) return;
            if (string.IsNullOrWhiteSpace(store.State.Companion.HostId))
                store.Edit(state => state.Companion.EnsureHostId());
            var bindAddress = loopbackOnly ? IPAddress.Loopback : IPAddress.Any;
            var tcp = new TcpListener(bindAddress, port);
            var responder = loopbackOnly ? null : new UdpClient(AddressFamily.InterNetwork);
            try
            {
                tcp.Start();
                responder?.Client.Bind(new IPEndPoint(bindAddress, port));
            }
            catch
            {
                try { tcp.Stop(); } catch { }
                responder?.Dispose();
                throw;
            }
            listener = tcp;
            udp = responder;
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(tcp, ct), ct);
            if (responder is not null) _ = Task.Run(() => DiscoveryLoopAsync(responder, ct), ct);
        }
    }

    public void Stop()
    {
        lock (gate) StopCore();
    }

    private void StopCore()
    {
        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        try { udp?.Dispose(); } catch { }
        cts?.Dispose();
        cts = null;
        listener = null;
        udp = null;
    }

    private async Task DiscoveryLoopAsync(UdpClient responder, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try { packet = await responder.ReceiveAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            try
            {
                var reply = HandleDiscovery(packet.Buffer);
                if (reply is not null) await responder.SendAsync(reply, packet.RemoteEndPoint, ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { break; }
            catch (Exception ex) { AppLog.Error("LanCompanionDiscovery", ex); }
        }
    }

    public byte[]? HandleDiscovery(byte[] payload)
    {
        if (payload.Length is 0 or > 512 || !ShouldRun(store.State.Companion)) return null;
        JsonObject? root;
        try { root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject; }
        catch (JsonException) { return null; }
        if (root?["op"].Text() != "discover") return null;
        var hostId = store.State.Companion.HostId;
        if (string.IsNullOrEmpty(hostId) || !string.Equals(root["hostId"].Text(), hostId, StringComparison.Ordinal)) return null;
        return JsonSerializer.SerializeToUtf8Bytes(new { op = "here", v = 1, hostId, port });
    }

    private async Task AcceptLoopAsync(TcpListener tcp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await tcp.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                using var stream = client.GetStream();
                var header = new byte[4];
                await stream.ReadExactlyAsync(header, timeout.Token);
                var length = BinaryPrimitives.ReadUInt32BigEndian(header);
                if (length is 0 or > MaxRequestBytes)
                {
                    await WriteFrameAsync(stream, Error("bad_request"), timeout.Token);
                    return;
                }
                var body = new byte[length];
                await stream.ReadExactlyAsync(body, timeout.Token);
                await WriteFrameAsync(stream, HandleRequest(body), timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException or OperationCanceledException or SocketException) { }
            catch (Exception ex) { AppLog.Error("LanCompanionRequest", ex); }
        }
    }

    public byte[] HandleRequest(byte[] body)
    {
        var settings = store.State.Companion;
        if (!ShouldRun(settings)) return Error("disabled");

        JsonObject? root;
        try { root = JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject; }
        catch (JsonException) { return Error("bad_request"); }
        if (root is null || root["op"].Text() != "snapshot") return Error("bad_request");

        var hostId = root["hostId"].Text() ?? "";
        var nonce = root["nonce"].Text() ?? "";
        var macText = root["mac"].Text() ?? "";
        if (root["ts"].Number() is not double tsValue || nonce.Length is < 16 or > 64 || macText.Length is 0 or > 128)
            return Error("bad_request");
        var ts = (long)tsValue;
        if (!string.Equals(hostId, settings.HostId, StringComparison.Ordinal)) return Error("host_mismatch");

        byte[] mac;
        try { mac = Convert.FromBase64String(macText); }
        catch (FormatException) { return Error("bad_request"); }

        var now = clock();
        if (Math.Abs(now.ToUnixTimeSeconds() - ts) > MaxSkew.TotalSeconds) return Error("stale");

        var message = Encoding.UTF8.GetBytes($"{Protocol}|snapshot|{hostId}|{ts.ToString(CultureInfo.InvariantCulture)}|{nonce}");
        byte[]? key = null;
        foreach (var device in settings.PairedDevices)
        {
            byte[] candidate;
            try { candidate = Convert.FromHexString(device.TokenHash); }
            catch (FormatException) { continue; }
            var expected = HMACSHA256.HashData(candidate, message);
            if (expected.Length == mac.Length && CryptographicOperations.FixedTimeEquals(expected, mac)) key ??= candidate;
        }
        if (key is null) return Error("unauthorized");

        lock (gate)
        {
            foreach (var old in seenNonces.Where(kv => now - kv.Value > MaxSkew * 2).Select(kv => kv.Key).ToList())
                seenNonces.Remove(old);
            if (!seenNonces.TryAdd(nonce, now)) return Error("stale");
        }

        bool ready;
        lock (gate) ready = initialPassReady;
        var statuses = statusProvider();
        if (!ready && statuses.Count == 0) return Error("initializing");

        var json = Encoding.UTF8.GetBytes(CompanionSnapshotProjector.BuildJson(store.State, statuses, now));
        if (json.Length > BluetoothCompanionServer.MaxPayloadBytes) return Error("payload_too_large");

        var iv = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[json.Length + 16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(iv, json, cipher.AsSpan(0, json.Length), cipher.AsSpan(json.Length), Encoding.UTF8.GetBytes($"{Protocol}|snapshot|{nonce}"));
        return JsonSerializer.SerializeToUtf8Bytes(new { ok = true, op = "snapshot", iv = Convert.ToBase64String(iv), data = Convert.ToBase64String(cipher) });
    }

    private static byte[] Error(string error) => JsonSerializer.SerializeToUtf8Bytes(new { ok = false, op = "snapshot", error });

    private static async Task WriteFrameAsync(NetworkStream stream, byte[] payload, CancellationToken ct)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payload.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose() => Stop();
}
