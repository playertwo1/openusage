using System.Diagnostics;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

/// <summary>
/// Discovers (and optionally registers without altering existing routes) the tailnet-only
/// Tailscale Serve HTTPS URL forwarding to the local OpenUsage loopback bridge.
/// </summary>
public static class TailscaleBridgeHelper
{
    public static string BuildPairingPayload(string httpsHostUrl, string code) =>
        $"openusage://pair?host={Uri.EscapeDataString(httpsHostUrl.Trim().TrimEnd('/'))}&code={Uri.EscapeDataString(code.Trim())}";

    public static string? FindServeHttpsUrl(int localPort)
    {
        var json = RunTailscale("serve status --json");
        return json is null ? null : ParseServeHttpsUrlFromJson(json, localPort);
    }

    public static (bool Ok, string? Url, string? Error) EnsureServeHttpsUrl(int localPort)
    {
        var existing = FindServeHttpsUrl(localPort);
        if (existing is not null) return (true, existing, null);

        var serveJson = RunTailscale("serve status --json");
        if (serveJson is null)
            return (false, null, "Tailscale CLI was not found or is not running.");

        var chosenPort = ChooseFreeHttpsPort(serveJson);
        if (chosenPort is null)
            return (false, null, "No free HTTPS Serve port was found on this Tailscale node.");

        var output = RunTailscale($"serve --bg --https={chosenPort.Value} http://127.0.0.1:{localPort}", out var exitCode);
        if (exitCode != 0)
            return (false, null, string.IsNullOrWhiteSpace(output) ? "Failed to configure Tailscale Serve." : output.Trim());

        var created = FindServeHttpsUrl(localPort);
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

    private static string? RunTailscale(string arguments) => RunTailscale(arguments, out var code) is { } output && code == 0 ? output : null;

    private static string? RunTailscale(string arguments, out int exitCode)
    {
        exitCode = -1;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("tailscale", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null) return null;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(4000))
            {
                try { process.Kill(true); } catch { }
                return null;
            }
            exitCode = process.ExitCode;
            return exitCode == 0 ? stdout : (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
        }
        catch
        {
            return null;
        }
    }
}
