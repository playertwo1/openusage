using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace OpenUsage.Windows;

/// <summary>
/// Local named-pipe server that lets `openusage --refresh` ask the running app to refresh.
/// Protocol (one line each way): client sends "refresh" or "refresh &lt;provider&gt;";
/// server replies "OK\n" or "ERR &lt;msg&gt;\n". The pipe is restricted to the current user.
/// The CLI duplicates the name derivation (it cannot reference this project); keep both in sync.
/// </summary>
public sealed class CliRefreshPipeServer : IDisposable
{
    private readonly TimeSpan refreshTimeout;
    private const int MaxLineLength = 512;

    private readonly Func<string?, CancellationToken, Task<bool>> onRefresh;
    private readonly string pipeName;
    private readonly CancellationTokenSource cts = new();
    private Task? loop;
    private bool disposed;
    private static readonly int[] RetryDelayMs = [200, 500, 1000, 2000, 5000];

    public CliRefreshPipeServer(Func<string?, CancellationToken, Task<bool>> onRefresh, string? pipeName = null, TimeSpan? refreshTimeout = null)
    {
        this.onRefresh = onRefresh;
        this.pipeName = pipeName ?? PipeNameForCurrentUser();
        this.refreshTimeout = refreshTimeout ?? TimeSpan.FromSeconds(25);
    }

    public static string PipeNameForCurrentUser()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sid));
        return "OpenUsage.Windows.Refresh." + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public void Start()
    {
        if (disposed || loop is not null) return;
        loop = Task.Run(() => RunAsync(cts.Token));
    }

    private NamedPipeServerStream CreateServer()
    {
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User!;
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 4096, security);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateServer();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connected = server;
                server = null;
                failures = 0;
                _ = Task.Run(async () => { await using (connected) await HandleClientAsync(connected, ct).ConfigureAwait(false); }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                server?.Dispose();
                break;
            }
            catch (Exception error)
            {
                server?.Dispose();
                if (ct.IsCancellationRequested) break;
                AppLog.Event($"CliRefreshPipe accept/create failed: {error.GetType().Name}: {error.Message}");
                var delay = RetryDelayMs[Math.Min(failures++, RetryDelayMs.Length - 1)];
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        string reply;
        try
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(5));
            var line = await ReadLineAsync(server, readCts.Token).ConfigureAwait(false);
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || !parts[0].Equals("refresh", StringComparison.OrdinalIgnoreCase))
            {
                reply = "ERR unknown command";
            }
            else
            {
                var provider = parts.Length > 1 ? parts[1].ToLowerInvariant() : null;
                using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                refreshCts.CancelAfter(refreshTimeout);
                reply = await onRefresh(provider, refreshCts.Token).ConfigureAwait(false)
                    ? "OK"
                    : "ERR refresh failed";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            reply = "ERR timeout";
        }
        catch (Exception ex)
        {
            reply = "ERR " + ex.Message.Replace('\r', ' ').Replace('\n', ' ');
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(reply + "\n");
            await server.WriteAsync(bytes, ct).ConfigureAwait(false);
            await server.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Client went away; ignore.
        }
    }

    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new byte[1];
        while (sb.Length < MaxLineLength)
        {
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n == 0 || buf[0] == (byte)'\n') break;
            sb.Append((char)buf[0]);
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        cts.Cancel();
    }
}
