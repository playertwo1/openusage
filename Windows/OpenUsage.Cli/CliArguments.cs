namespace OpenUsage.Cli;

public sealed record CliArguments(string? ProviderId, bool ShowHelp, bool ShowVersion)
{
    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        string? providerId = null;
        var showHelp = false;
        var showVersion = false;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "-h" or "--help":
                    showHelp = true;
                    break;
                case "-v" or "--version":
                    showVersion = true;
                    break;
                default:
                    if (arg.StartsWith('-'))
                        throw new CliUsageException($"Unknown option: {arg}");
                    if (providerId is not null)
                        throw new CliUsageException("Only one provider can be requested at a time.");
                    providerId = arg.ToLowerInvariant();
                    break;
            }
        }

        return new CliArguments(providerId, showHelp, showVersion);
    }
}

public sealed class CliUsageException(string message) : Exception(message);
