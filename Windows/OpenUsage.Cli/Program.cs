using System.Reflection;

namespace OpenUsage.Cli;

public static class Program
{
    public const string HelpText = """
        Usage: openusage [--refresh] [--format <text|json>] [--pretty] [provider]

        Print the usage OpenUsage last fetched and exit. Interactive terminals default to readable text
        output; redirected or piped stdout defaults to compact openusage.limits.v1 JSON. The app refreshes
        on its own schedule; this command never signs in. With --refresh it first asks the running
        Windows app (over a local named pipe) to refresh, then prints the updated cache.

        provider      An account id (codex@1a2b3c4d) or a provider kind (claude, codex) for every
                      account of that kind. Omit it for every account.

        Options:
          --refresh             Ask the running app to refresh first (exit 3 if it is not running).
          --format <text|json>  Output format: text or json (default: text in a terminal, json when piped).
          --pretty              Pretty-print JSON output (implies --format json; cannot be used with --format text).
          -v, --version
          -h, --help

        Exit codes: 0 printed, 2 bad arguments or unknown provider, 3 app not running or refresh failed, 4 nothing fetched yet, 5 corrupt or unreadable cache.
        """;

    public static int Main(string[] args)
        => Run(args, Console.Out, Console.Error, isInteractive: !Console.IsOutputRedirected);

    public static int Run(
        IReadOnlyList<string> args,
        TextWriter stdout,
        TextWriter stderr,
        string? cachePath = null,
        DateTimeOffset? now = null,
        bool isInteractive = false,
        int? refreshTimeoutMs = null)
    {
        try
        {
            var parsed = CliArguments.Parse(args);
            if (parsed.ShowHelp)
            {
                stdout.WriteLine(HelpText);
                return 0;
            }

            if (parsed.ShowVersion)
            {
                stdout.WriteLine($"openusage {ResolveVersion()}");
                return 0;
            }

            if (parsed.Refresh)
            {
                var error = RequestRefresh(parsed.ProviderId, refreshTimeoutMs ?? RefreshTimeoutMs);
                if (error is not null)
                {
                    stderr.WriteLine($"openusage: {error}");
                    return 3;
                }
            }

            var format = parsed.Format
                ?? (isInteractive && !parsed.Pretty ? OutputFormat.Text : OutputFormat.Json);

            var result = LimitsReader.Read(cachePath, parsed.ProviderId, now, pretty: parsed.Pretty);
            if (format == OutputFormat.Json)
            {
                stdout.WriteLine(result.Json);
            }

            if (result.IsCorrupt)
            {
                stderr.WriteLine("openusage: limits cache is corrupt; open OpenUsage or run 'openusage --refresh' to rebuild it");
                return 5;
            }
            if (!result.HasSnapshots)
            {
                stderr.WriteLine("openusage: nothing fetched yet; open OpenUsage and add or refresh an account");
                return 4;
            }

            if (format == OutputFormat.Text)
            {
                stdout.WriteLine(LimitsTextFormatter.Format(result.Envelope));
            }

            return 0;
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"openusage: {ex.Message}");
            stderr.WriteLine("Run 'openusage --help' for usage.");
            return 2;
        }
        catch (UnknownProviderException ex)
        {
            stderr.WriteLine($"openusage: {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"openusage: could not read limits cache: {ex.Message}");
            return 5;
        }
    }

    /// <summary>Env var that overrides the pipe name. For isolated tests only.</summary>
    public const string RefreshPipeEnvVar = "OPENUSAGE_REFRESH_PIPE";
    private const int RefreshTimeoutMs = 30_000;

    // Must match CliRefreshPipeServer.PipeNameForCurrentUser in OpenUsage.Windows.
    public static string RefreshPipeName()
    {
        var overridden = Environment.GetEnvironmentVariable(RefreshPipeEnvVar);
        if (!string.IsNullOrWhiteSpace(overridden)) return overridden;
        var sid = OperatingSystem.IsWindows()
            ? System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName
            : Environment.UserName;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sid));
        return "OpenUsage.Windows.Refresh." + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    /// <summary>Returns null on success, otherwise a user-facing error.</summary>
    private static string? RequestRefresh(string? providerId, int timeoutMs)
    {
        const string notRunning = "OpenUsage is not running; start the app and try again";
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(
                ".", RefreshPipeName(), System.IO.Pipes.PipeDirection.InOut,
                System.IO.Pipes.PipeOptions.CurrentUserOnly | System.IO.Pipes.PipeOptions.Asynchronous);
            client.Connect(2_000);
            using var cts = new CancellationTokenSource(timeoutMs);
            var command = providerId is null ? "refresh\n" : $"refresh {providerId}\n";
            var bytes = System.Text.Encoding.UTF8.GetBytes(command);
            client.WriteAsync(bytes, cts.Token).AsTask().GetAwaiter().GetResult();
            client.FlushAsync(cts.Token).GetAwaiter().GetResult();

            var response = ReadLine(client, cts.Token).Trim();
            if (response == "OK") return null;
            return response.StartsWith("ERR", StringComparison.Ordinal)
                ? $"refresh failed: {response[3..].Trim()}"
                : "refresh failed: unexpected response from OpenUsage";
        }
        catch (TimeoutException) { return notRunning; }
        catch (OperationCanceledException) { return "refresh timed out waiting for OpenUsage"; }
        catch (IOException) { return notRunning; }
        catch (UnauthorizedAccessException) { return notRunning; }
    }

    private static string ReadLine(Stream stream, CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder();
        var buf = new byte[1];
        while (sb.Length < 512)
        {
            var read = stream.ReadAsync(buf, 0, 1, ct).GetAwaiter().GetResult();
            if (read == 0 || buf[0] == (byte)'\n') break;
            sb.Append((char)buf[0]);
        }
        return sb.ToString();
    }

    private static string ResolveVersion()
    {
        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "(development build)";
    }
}
