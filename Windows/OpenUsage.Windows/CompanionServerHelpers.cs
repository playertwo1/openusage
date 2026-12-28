using System.Diagnostics.CodeAnalysis;
using System.Net.Sockets;

namespace OpenUsage.Windows;

internal static class CompanionServerHelpers
{
    public static async Task RunAcceptLoopAsync(
        TcpListener tcp,
        Func<TcpClient, CancellationToken, Task> handleClient,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await tcp.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = handleClient(client, ct);
        }
    }
}

/// <summary>
/// Thread-safe readiness gate and snapshot JSON builder shared across companion transports.
/// </summary>
internal sealed class CompanionSnapshotGate
{
    private readonly AccountStore store;
    private readonly Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<TimeSpan?>? effectiveRefreshInterval;
    private readonly object gate = new();

    private bool initialPassReady;

    public CompanionSnapshotGate(
        AccountStore store,
        Func<IReadOnlyDictionary<Guid, AccountStatus>> statusProvider,
        Func<DateTimeOffset> clock,
        Func<TimeSpan?>? effectiveRefreshInterval = null)
    {
        this.store = store;
        this.statusProvider = statusProvider;
        this.clock = clock;
        this.effectiveRefreshInterval = effectiveRefreshInterval;
    }

    public void MarkInitialPassDone()
    {
        lock (gate) initialPassReady = true;
    }

    public bool TryBuildJson([NotNullWhen(true)] out string? json, DateTimeOffset? now = null)
    {
        bool ready;
        lock (gate) ready = initialPassReady;
        var statuses = statusProvider();
        if (!ready && statuses.Count == 0)
        {
            json = null;
            return false;
        }

        json = CompanionSnapshotProjector.BuildJson(store.State, statuses, now ?? clock(), effectiveRefreshInterval?.Invoke());
        return true;
    }
}
