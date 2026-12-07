using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace OpenUsage.Windows;

public sealed record BluetoothAvailability(bool IsSupported, string? Message);

public sealed record BluetoothSessionContext(
    string SessionId,
    int Mtu,
    bool IsEncryptedAndAuthenticated);

public sealed record BluetoothControlReply(
    byte[] ControlPayload,
    IReadOnlyList<byte[]> DataFrames);

public interface IBluetoothPeripheralHost : IDisposable
{
    bool IsAdvertising { get; }
    Task<BluetoothAvailability> CheckAvailabilityAsync(CancellationToken ct = default);
    Task StartAdvertisingAsync(
        Guid serviceUuid,
        Guid controlUuid,
        Guid dataUuid,
        Func<BluetoothSessionContext, byte[], CancellationToken, Task<BluetoothControlReply>> onControlWrite,
        CancellationToken ct = default);
    Task StopAdvertisingAsync();
}

/// <summary>
/// WinRT BLE GATT peripheral host for Windows 10 19041+.
/// Advertises only the technical OpenUsage service UUID and requires authenticated, encrypted GATT links.
/// </summary>
public sealed class WinRtBluetoothPeripheralHost : IBluetoothPeripheralHost
{
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(10);
    private readonly object gate = new();
    private GattServiceProvider? provider;
    private GattLocalCharacteristic? controlCharacteristic;
    private GattLocalCharacteristic? dataCharacteristic;
    private Func<BluetoothSessionContext, byte[], CancellationToken, Task<BluetoothControlReply>>? handler;
    private CancellationTokenSource? hostCts;
    private bool advertising;

    public bool IsAdvertising { get { lock (gate) return advertising; } }

    public async Task<BluetoothAvailability> CheckAvailabilityAsync(CancellationToken ct = default)
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct);
            if (adapter is null || !adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
                return new BluetoothAvailability(false, BluetoothCompanionServer.UnavailableMessage);
            return new BluetoothAvailability(true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Error("BluetoothAvailability", ex);
            return new BluetoothAvailability(false, BluetoothCompanionServer.UnavailableMessage);
        }
    }

    public async Task StartAdvertisingAsync(
        Guid serviceUuid,
        Guid controlUuid,
        Guid dataUuid,
        Func<BluetoothSessionContext, byte[], CancellationToken, Task<BluetoothControlReply>> onControlWrite,
        CancellationToken ct = default)
    {
        await StopAdvertisingAsync();

        var availability = await CheckAvailabilityAsync(ct);
        if (!availability.IsSupported)
            throw new InvalidOperationException(availability.Message ?? BluetoothCompanionServer.UnavailableMessage);

        var created = await GattServiceProvider.CreateAsync(serviceUuid).AsTask(ct);
        if (created.Error != BluetoothError.Success || created.ServiceProvider is null)
            throw new InvalidOperationException(BluetoothCompanionServer.UnavailableMessage);

        var serviceProvider = created.ServiceProvider;
        var controlParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Write | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionAndAuthenticationRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionAndAuthenticationRequired,
        };
        var dataParams = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.EncryptionAndAuthenticationRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionAndAuthenticationRequired,
        };

        var controlCreated = await serviceProvider.Service.CreateCharacteristicAsync(controlUuid, controlParams).AsTask(ct);
        var dataCreated = await serviceProvider.Service.CreateCharacteristicAsync(dataUuid, dataParams).AsTask(ct);
        if (controlCreated.Error != BluetoothError.Success || controlCreated.Characteristic is null
            || dataCreated.Error != BluetoothError.Success || dataCreated.Characteristic is null)
        {
            throw new InvalidOperationException(BluetoothCompanionServer.UnavailableMessage);
        }

        lock (gate)
        {
            provider = serviceProvider;
            controlCharacteristic = controlCreated.Characteristic;
            dataCharacteristic = dataCreated.Characteristic;
            handler = onControlWrite;
            hostCts = new CancellationTokenSource();
        }

        controlCreated.Characteristic.WriteRequested += OnControlWriteRequested;
        serviceProvider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsDiscoverable = true,
            IsConnectable = true,
        });

        lock (gate) advertising = true;
    }

    public Task StopAdvertisingAsync()
    {
        GattServiceProvider? oldProvider;
        GattLocalCharacteristic? oldControl;
        CancellationTokenSource? oldCts;
        lock (gate)
        {
            oldProvider = provider;
            oldControl = controlCharacteristic;
            oldCts = hostCts;
            provider = null;
            controlCharacteristic = null;
            dataCharacteristic = null;
            handler = null;
            hostCts = null;
            advertising = false;
        }

        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        if (oldControl is not null)
        {
            try { oldControl.WriteRequested -= OnControlWriteRequested; } catch { }
        }
        if (oldProvider is not null)
        {
            try { oldProvider.StopAdvertising(); } catch { }
        }
        return Task.CompletedTask;
    }

    private async void OnControlWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        using var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            if (request is null) return;

            var length = request.Value?.Length ?? 0;
            var payload = new byte[length];
            if (length > 0 && request.Value is not null)
            {
                using var reader = DataReader.FromBuffer(request.Value);
                reader.ReadBytes(payload);
            }

            Func<BluetoothSessionContext, byte[], CancellationToken, Task<BluetoothControlReply>>? localHandler;
            GattLocalCharacteristic? localControl;
            GattLocalCharacteristic? localData;
            CancellationToken hostToken;
            lock (gate)
            {
                localHandler = handler;
                localControl = controlCharacteristic;
                localData = dataCharacteristic;
                hostToken = hostCts?.Token ?? CancellationToken.None;
            }

            if (localHandler is null || localControl is null || localData is null)
            {
                if (request.Option == GattWriteOption.WriteWithResponse)
                    request.RespondWithProtocolError(GattProtocolError.RequestNotSupported);
                return;
            }

            if (request.Option == GattWriteOption.WriteWithResponse)
                request.Respond();

            var mtu = Math.Max(23, (int)args.Session.MaxPduSize);
            var isProtected = sender.WriteProtectionLevel == GattProtectionLevel.EncryptionAndAuthenticationRequired
                && localData.ReadProtectionLevel == GattProtectionLevel.EncryptionAndAuthenticationRequired;
            var sessionId = args.Session.DeviceId?.Id ?? "winrt-session";
            var ctx = new BluetoothSessionContext(sessionId, mtu, isProtected);

            using var transferCts = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
            transferCts.CancelAfter(TransferTimeout);
            var reply = await localHandler(ctx, payload, transferCts.Token);

            await NotifyClientAsync(localControl, args.Session, reply.ControlPayload, transferCts.Token);
            foreach (var frame in reply.DataFrames)
            {
                transferCts.Token.ThrowIfCancellationRequested();
                await NotifyClientAsync(localData, args.Session, frame, transferCts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("BluetoothGattWrite", ex);
        }
    }

    private static async Task NotifyClientAsync(
        GattLocalCharacteristic characteristic,
        GattSession session,
        byte[] bytes,
        CancellationToken ct)
    {
        var client = characteristic.SubscribedClients.FirstOrDefault(c => c.Session.DeviceId?.Id == session.DeviceId?.Id);
        if (client is null) return;
        using var writer = new DataWriter();
        writer.WriteBytes(bytes);
        var buffer = writer.DetachBuffer();
        await characteristic.NotifyValueAsync(buffer, client).AsTask(ct);
    }

    public void Dispose() => StopAdvertisingAsync().GetAwaiter().GetResult();
}

/// <summary>
/// Read-only BLE GATT companion server sharing CompanionSnapshotProjector and AccountStatus state.
/// Disabled by default; enforces encrypted/authenticated sessions, short pairing window, per-device
/// revocable authorization bound to HostId, frozen snapshot versions, and 256 KiB MTU-chunked transfer.
/// </summary>
public sealed class BluetoothCompanionServer : IDisposable
{
    public static readonly Guid ServiceUuid = Guid.Parse("8f3c0001-6d4e-4b2a-9c1d-5e7f8a9b0c1d");
    public static readonly Guid ControlCharacteristicUuid = Guid.Parse("8f3c0002-6d4e-4b2a-9c1d-5e7f8a9b0c1d");
    public static readonly Guid DataCharacteristicUuid = Guid.Parse("8f3c0003-6d4e-4b2a-9c1d-5e7f8a9b0c1d");
    public const string UnavailableMessage = "Bluetooth indisponível neste PC";
    public const int MaxPayloadBytes = 256 * 1024;
    public const int ChunkHeaderBytes = 12;
    public const int DefaultMtu = 517;
    private const int MaxPairFailures = 5;
    private static readonly TimeSpan PairTtl = TimeSpan.FromMinutes(5);

    private readonly AccountStore store;
    private readonly Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider;
    private readonly IBluetoothPeripheralHost host;
    private readonly Func<DateTimeOffset> clock;
    private readonly object gate = new();

    private bool initialPassReady;
    private string? pendingCode;
    private DateTimeOffset pendingExpiresAt;
    private int failedAttempts;
    private uint snapshotVersion;
    private BluetoothAvailability lastAvailability = new(true, null);

    public BluetoothCompanionServer(
        AccountStore store,
        Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider,
        IBluetoothPeripheralHost? host = null,
        Func<DateTimeOffset>? clock = null)
    {
        this.store = store;
        this.statusProvider = statusProvider;
        this.host = host ?? new WinRtBluetoothPeripheralHost();
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsAdvertising => host.IsAdvertising;
    public BluetoothAvailability LastAvailability { get { lock (gate) return lastAvailability; } }

    public void MarkInitialPassDone()
    {
        lock (gate) initialPassReady = true;
    }

    public async Task<BluetoothAvailability> CheckAvailabilityAsync(CancellationToken ct = default)
    {
        var result = await host.CheckAvailabilityAsync(ct);
        lock (gate) lastAvailability = result;
        return result;
    }

    public (string Code, DateTimeOffset ExpiresAt) StartPairing()
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var expires = clock().Add(PairTtl);
        lock (gate)
        {
            pendingCode = code;
            pendingExpiresAt = expires;
            failedAttempts = 0;
        }
        return (code, expires);
    }

    public async Task<BluetoothAvailability> SyncAsync(CancellationToken ct = default)
    {
        if (!store.State.Companion.BluetoothEnabled)
        {
            lock (gate)
            {
                pendingCode = null;
                failedAttempts = 0;
            }
            await host.StopAdvertisingAsync();
            return LastAvailability;
        }

        var availability = await CheckAvailabilityAsync(ct);
        if (!availability.IsSupported)
        {
            await host.StopAdvertisingAsync();
            return availability;
        }

        if (string.IsNullOrWhiteSpace(store.State.Companion.HostId))
            store.Edit(state => state.Companion.EnsureHostId());

        if (!host.IsAdvertising)
        {
            await host.StartAdvertisingAsync(
                ServiceUuid,
                ControlCharacteristicUuid,
                DataCharacteristicUuid,
                HandleControlWriteAsync,
                ct);
        }
        return availability;
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            pendingCode = null;
            failedAttempts = 0;
        }
        return host.StopAdvertisingAsync();
    }

    public void RevokeDevice(string deviceId)
    {
        store.Edit(state => state.Companion.PairedDevices.RemoveAll(d => string.Equals(d.Id, deviceId, StringComparison.Ordinal)));
    }

    public Task<BluetoothControlReply> HandleControlWriteAsync(
        BluetoothSessionContext session,
        byte[] payload,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!store.State.Companion.BluetoothEnabled)
            return Task.FromResult(ErrorReply("control", "disabled"));

        if (!session.IsEncryptedAndAuthenticated)
            return Task.FromResult(ErrorReply("control", "unencrypted_link"));

        if (payload.Length == 0 || payload.Length > 4096)
            return Task.FromResult(ErrorReply("control", "bad_request"));

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject;
        }
        catch (JsonException)
        {
            return Task.FromResult(ErrorReply("control", "invalid_json"));
        }

        var op = root?["op"].Text()?.Trim().ToLowerInvariant();
        return op switch
        {
            "pair" => Task.FromResult(HandlePair(root!)),
            "snapshot" => Task.FromResult(HandleSnapshot(session, root!, ct)),
            "abort" => Task.FromResult(OkControlReply(new { ok = true, op = "abort" })),
            _ => Task.FromResult(ErrorReply(op ?? "unknown", "unsupported_op")),
        };
    }

    private BluetoothControlReply HandlePair(JsonObject root)
    {
        var code = root["code"].Text()?.Trim();
        if (string.IsNullOrEmpty(code)) return ErrorReply("pair", "missing_code");
        var rawLabel = root["deviceName"].Text()?.Trim();
        var sanitizedLabel = string.IsNullOrWhiteSpace(rawLabel)
            ? "Android"
            : new string(rawLabel.Where(ch => !char.IsControl(ch)).Take(48).ToArray()).Trim();
        if (string.IsNullOrEmpty(sanitizedLabel)) sanitizedLabel = "Android";

        lock (gate)
        {
            if (failedAttempts >= MaxPairFailures)
                return ErrorReply("pair", "too_many_attempts");
            if (pendingCode is null || clock() > pendingExpiresAt)
            {
                pendingCode = null;
                return ErrorReply("pair", "code_expired");
            }
            var expected = Encoding.UTF8.GetBytes(pendingCode);
            var actual = Encoding.UTF8.GetBytes(code);
            if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
            {
                failedAttempts++;
                if (failedAttempts >= MaxPairFailures) pendingCode = null;
                return ErrorReply("pair", failedAttempts >= MaxPairFailures ? "too_many_attempts" : "invalid_code");
            }
            pendingCode = null;
            failedAttempts = 0;
        }

        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var tokenHash = CompanionBridgeServer.HashToken(rawToken);
        var device = new CompanionDevice("dev-" + Guid.NewGuid().ToString("N")[..12], tokenHash, clock(), "bluetooth", sanitizedLabel);
        var hostId = "";
        store.Edit(state =>
        {
            if (!state.Companion.BluetoothEnabled) throw new InvalidOperationException("Bluetooth Sharing Disabled.");
            hostId = state.Companion.EnsureHostId();
            state.Companion.PairedDevices.Add(device);
        });
        return OkControlReply(new { ok = true, op = "pair", hostId, deviceId = device.Id, token = rawToken });
    }

    private BluetoothControlReply HandleSnapshot(BluetoothSessionContext session, JsonObject root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var token = root["token"].Text()?.Trim() ?? "";
        if (!CompanionBridgeServer.IsAuthorizedToken(store.State.Companion.PairedDevices, token))
            return ErrorReply("snapshot", "unauthorized");

        var expectedHostId = store.State.Companion.HostId;
        var requestedHostId = root["hostId"].Text()?.Trim();
        if (!string.IsNullOrEmpty(requestedHostId)
            && !string.Equals(requestedHostId, expectedHostId, StringComparison.Ordinal))
        {
            return ErrorReply("snapshot", "host_mismatch");
        }

        bool ready;
        lock (gate) ready = initialPassReady;
        var statuses = statusProvider();
        if (!ready && statuses.Count == 0)
            return ErrorReply("snapshot", "initializing");

        var json = CompanionSnapshotProjector.BuildJson(store.State, statuses, clock());
        var payloadBytes = Encoding.UTF8.GetBytes(json);
        if (payloadBytes.Length > MaxPayloadBytes)
            return ErrorReply("snapshot", "payload_too_large");

        var requestedMtu = root["mtu"].Number() is double m ? (int)Math.Round(m) : session.Mtu;
        var effectiveMtu = Math.Min(session.Mtu > 0 ? session.Mtu : DefaultMtu, requestedMtu > 0 ? requestedMtu : DefaultMtu);
        var version = unchecked((uint)Interlocked.Increment(ref snapshotVersion));
        var frames = BuildChunkFrames(version, payloadBytes, effectiveMtu, ct);
        var chunkSize = EffectiveChunkPayloadSize(effectiveMtu);
        var sha256 = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();

        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            ok = true,
            op = "snapshot",
            hostId = expectedHostId,
            version,
            totalBytes = payloadBytes.Length,
            chunkSize,
            totalChunks = frames.Count,
            sha256,
        });
        return new BluetoothControlReply(manifest, frames);
    }

    public static int EffectiveChunkPayloadSize(int mtu) => Math.Clamp(mtu - 3 - ChunkHeaderBytes, 20, 496);

    public static List<byte[]> BuildChunkFrames(uint version, byte[] payload, int mtu, CancellationToken ct = default)
    {
        if (payload.Length > MaxPayloadBytes)
            throw new InvalidOperationException("Snapshot payload exceeds 256 KiB.");

        var chunkSize = EffectiveChunkPayloadSize(mtu);
        var totalChunks = Math.Max(1, (payload.Length + chunkSize - 1) / chunkSize);
        if (totalChunks > ushort.MaxValue)
            throw new InvalidOperationException("Chunk count exceeds protocol limit.");

        var frames = new List<byte[]>(totalChunks);
        for (var index = 0; index < totalChunks; index++)
        {
            ct.ThrowIfCancellationRequested();
            var offset = index * chunkSize;
            var sliceLen = Math.Min(chunkSize, Math.Max(0, payload.Length - offset));
            var frame = new byte[ChunkHeaderBytes + sliceLen];
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0, 4), version);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4, 2), (ushort)index);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6, 2), (ushort)totalChunks);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8, 4), (uint)payload.Length);
            if (sliceLen > 0)
                System.Buffer.BlockCopy(payload, offset, frame, ChunkHeaderBytes, sliceLen);
            frames.Add(frame);
        }
        return frames;
    }

    private static BluetoothControlReply OkControlReply(object payload) =>
        new(JsonSerializer.SerializeToUtf8Bytes(payload), []);

    private static BluetoothControlReply ErrorReply(string op, string error) =>
        new(JsonSerializer.SerializeToUtf8Bytes(new { ok = false, op, error }), []);

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
        host.Dispose();
    }
}
