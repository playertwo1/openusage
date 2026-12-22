using System.Reflection;

namespace OpenUsage.Cli;

public static class Program
{
    public const string HelpText = """
        Usage: openusage [provider]

        Print the usage OpenUsage last fetched, as openusage.limits.v1 JSON, and exit. The app refreshes
        on its own schedule; this command never refreshes or signs in.

        provider      An account id (codex@1a2b3c4d) or a provider kind (claude, codex) for every
                      account of that kind. Omit it for every account.

        Options:
          -v, --version
          -h, --help

        Exit codes: 0 printed, 2 bad arguments or unknown provider, 4 nothing fetched yet.
        """;

    public static int Main(string[] args)
        => Run(args, Console.Out, Console.Error);

    public static int Run(
        IReadOnlyList<string> args,
        TextWriter stdout,
        TextWriter stderr,
        string? cachePath = null,
        DateTimeOffset? now = null)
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

            var result = LimitsReader.Read(cachePath, parsed.ProviderId, now);
            stdout.WriteLine(result.Json);
            if (!result.HasSnapshots)
            {
                stderr.WriteLine("openusage: nothing fetched yet; open OpenUsage and add or refresh an account");
                return 4;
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
            stderr.WriteLine($"openusage: {ex.Message}");
            return 4;
        }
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
