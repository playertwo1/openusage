using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpenUsage.Windows;

internal enum CompanionPairingFailure
{
    None,
    TooManyAttempts,
    CodeExpired,
    InvalidCode,
}

internal sealed record CompanionPairingResult(
    bool Succeeded,
    CompanionPairingFailure Failure,
    string? Token = null,
    string? DeviceId = null,
    string? HostId = null)
{
    public static CompanionPairingResult Failed(CompanionPairingFailure failure) => new(false, failure);

    public static CompanionPairingResult Paired(string token, string deviceId, string hostId) =>
        new(true, CompanionPairingFailure.None, token, deviceId, hostId);
}

/// <summary>
/// Thread-safe coordinator for one-time pairing code lifecycle, brute-force lockout tracking,
/// 256-bit token issuance, and device registration shared across companion transports.
/// </summary>
internal sealed class CompanionPairingSession
{
    private const int MaxPairFailures = 5;
    private static readonly TimeSpan PairTtl = TimeSpan.FromMinutes(5);

    private readonly AccountStore store;
    private readonly Func<DateTimeOffset> clock;
    private readonly string channel;
    private readonly Func<CompanionSettings, bool> isEnabled;
    private readonly string disabledMessage;
    private readonly object gate = new();

    private string? pendingCode;
    private DateTimeOffset pendingExpiresAt;
    private int failedAttempts;

    public CompanionPairingSession(
        AccountStore store,
        Func<DateTimeOffset> clock,
        string channel,
        Func<CompanionSettings, bool> isEnabled,
        string disabledMessage)
    {
        this.store = store;
        this.clock = clock;
        this.channel = channel;
        this.isEnabled = isEnabled;
        this.disabledMessage = disabledMessage;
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

    public void Reset()
    {
        lock (gate)
        {
            pendingCode = null;
            pendingExpiresAt = default;
            failedAttempts = 0;
        }
    }

    public CompanionPairingResult CompletePairing(string code, string? label)
    {
        lock (gate)
        {
            if (failedAttempts >= MaxPairFailures)
                return CompanionPairingResult.Failed(CompanionPairingFailure.TooManyAttempts);
            if (pendingCode is null || clock() > pendingExpiresAt)
            {
                pendingCode = null;
                return CompanionPairingResult.Failed(CompanionPairingFailure.CodeExpired);
            }
            var expectedBytes = Encoding.UTF8.GetBytes(pendingCode);
            var actualBytes = Encoding.UTF8.GetBytes(code);
            var matches = expectedBytes.Length == actualBytes.Length
                && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
            if (!matches)
            {
                failedAttempts++;
                if (failedAttempts >= MaxPairFailures)
                {
                    pendingCode = null;
                    return CompanionPairingResult.Failed(CompanionPairingFailure.TooManyAttempts);
                }
                return CompanionPairingResult.Failed(CompanionPairingFailure.InvalidCode);
            }
            pendingCode = null;
            failedAttempts = 0;
        }

        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var tokenHash = CompanionBridgeServer.HashToken(rawToken);
        var device = new CompanionDevice("dev-" + Guid.NewGuid().ToString("N")[..12], tokenHash, clock(), channel, label);
        var hostId = "";
        store.Edit(state =>
        {
            if (!isEnabled(state.Companion)) throw new InvalidOperationException(disabledMessage);
            hostId = state.Companion.EnsureHostId();
            state.Companion.PairedDevices.Add(device);
        });
        return CompanionPairingResult.Paired(rawToken, device.Id, hostId);
    }
}
