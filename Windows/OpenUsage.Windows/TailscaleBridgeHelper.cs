using System.Diagnostics;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>
/// Discovers (and optionally registers without altering existing routes) the tailnet-only
/// Tailscale Serve HTTPS URL forwarding to the local OpenUsage loopback bridge.
/// </summary>
public static class TailscaleBridgeHelper
{
    internal readonly record struct ProcessRunResult(int ExitCode, string? Output);

    internal delegate Task<ProcessRunResult> ProcessRunner(string arguments, CancellationToken cancellationToken);

    internal static readonly TimeSpan DefaultProcessTimeout = TimeSpan.FromSeconds(4);

    public static string BuildPairingPayload(string httpsHostUrl, string code) =>
        $"openusage://pair?host={Uri.EscapeDataString(httpsHostUrl.Trim().TrimEnd('/'))}&code={Uri.EscapeDataString(code.Trim())}";

    public static string? FindServeHttpsUrl(int localPort) =>
        FindServeHttpsUrlAsync(localPort).GetAwaiter().GetResult();

    public static Task<string?> FindServeHttpsUrlAsync(int localPort, CancellationToken cancellationToken = default) =>
        FindServeHttpsUrlAsync(localPort, RunTailscaleAsync, cancellationToken);

    internal static async Task<string?> FindServeHttpsUrlAsync(
        int localPort,
        ProcessRunner runner,
        CancellationToken cancellationToken = default)
    {
        var result = await runner("serve status --json", cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0 && result.Output is not null
            ? ParseServeHttpsUrlFromJson(result.Output, localPort)
            : null;
    }

    public static (bool Ok, string? Url, string? Error) EnsureServeHttpsUrl(int localPort) =>
        EnsureServeHttpsUrlAsync(localPort).GetAwaiter().GetResult();

    public static Task<(bool Ok, string? Url, string? Error)> EnsureServeHttpsUrlAsync(
        int localPort,
        CancellationToken cancellationToken = default) =>
        EnsureServeHttpsUrlAsync(localPort, RunTailscaleAsync, cancellationToken);

    internal static async Task<(bool Ok, string? Url, string? Error)> EnsureServeHttpsUrlAsync(
        int localPort,
        ProcessRunner runner,
        CancellationToken cancellationToken = default)
    {
        var statusResult = await runner("serve status --json", cancellationToken).ConfigureAwait(false);
        if (statusResult.ExitCode != 0 || statusResult.Output is null)
            return (false, null, "Tailscale CLI was not found or is not running.");

        var existing = ParseServeHttpsUrlFromJson(statusResult.Output, localPort);
        if (existing is not null)
            return (true, existing, null);

        var chosenPort = ChooseFreeHttpsPort(statusResult.Output);
        if (chosenPort is null)
            return (false, null, "No free HTTPS Serve port was found on this Tailscale node.");

        if (cancellationToken.IsCancellationRequested)
            return (false, null, "Tailscale CLI was not found or is not running.");

        var serveResult = await runner($"serve --bg --https={chosenPort.Value} http://127.0.0.1:{localPort}", cancellationToken).ConfigureAwait(false);
        if (serveResult.ExitCode != 0)
            return (false, null, string.IsNullOrWhiteSpace(serveResult.Output) ? "Failed to configure Tailscale Serve." : serveResult.Output.Trim());

        var created = await FindServeHttpsUrlAsync(localPort, runner, cancellationToken).ConfigureAwait(false);
        return created is not null
            ? (true, created, null)
            : (false, null, "Tailscale Serve updated, but HTTPS URL was not detected. Check Tailscale HTTPS certificates.");
    }

    public static string? ParseServeHttpsUrlFromJson(string json, int localPort)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch { return null; }

        if (root is not JsonObject obj) return null;
        var tcp = obj["TCP"] as JsonObject;
        var web = obj["Web"] as JsonObject;
        if (web is null) return null;

        string[] targets = [$"http://127.0.0.1:{localPort}", $"http://localhost:{localPort}"];

        foreach (var (hostPort, entry) in web)
        {
            if (entry is not JsonObject webEntry) continue;
            if (webEntry["Handlers"]?["/"]?["Proxy"]?.GetValue<string>() is not string proxy) continue;

            var cleanProxy = proxy.TrimEnd('/');
            if (!targets.Contains(cleanProxy, StringComparer.OrdinalIgnoreCase)) continue;

            var colon = hostPort.LastIndexOf(':');
            if (colon <= 0 || colon >= hostPort.Length - 1) continue;
            var host = hostPort[..colon];
            var port = hostPort[(colon + 1)..];
            if (tcp?[port]?["HTTPS"]?.GetValue<bool>() != true) continue;

            return port == "443" ? $"https://{host}" : $"https://{host}:{port}";
        }
        return null;
    }

    public static int? ChooseFreeHttpsPort(string serveStatusJson)
    {
        JsonObject? tcp = null;
        try { tcp = JsonNode.Parse(serveStatusJson)?["TCP"] as JsonObject; }
        catch { return 8444; }

        int[] candidates = [8444, 18736, 8445, 8446, 8447, 8448, 8449, 8450];
        foreach (var port in candidates)
        {
            if (tcp is null || !tcp.ContainsKey(port.ToString())) return port;
        }
        return null;
    }

    internal static Task<ProcessRunResult> RunTailscaleAsync(
        string arguments,
        CancellationToken cancellationToken = default) =>
        RunProcessAsync(
            new ProcessStartInfo("tailscale", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
            DefaultProcessTimeout,
            cancellationToken);

    internal static async Task<ProcessRunResult> RunProcessAsync(
        ProcessStartInfo startInfo,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return new ProcessRunResult(-1, null);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return new ProcessRunResult(-1, null);

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(timeout);
            var token = linkedCts.Token;

            var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
            var stderrTask = process.StandardError.ReadToEndAsync(token);
            var waitTask = process.WaitForExitAsync(token);

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask, waitTask).ConfigureAwait(false);
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                await ObserveQuietlyAsync(stdoutTask).ConfigureAwait(false);
                await ObserveQuietlyAsync(stderrTask).ConfigureAwait(false);
                await ObserveQuietlyAsync(waitTask).ConfigureAwait(false);
                return new ProcessRunResult(-1, null);
            }

            var exitCode = process.ExitCode;
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            var output = exitCode == 0 ? stdout : (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
            return new ProcessRunResult(exitCode, output);
        }
        catch
        {
            return new ProcessRunResult(-1, null);
        }
    }

    private static async Task ObserveQuietlyAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch { }
    }
}
