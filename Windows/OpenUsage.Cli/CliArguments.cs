namespace OpenUsage.Cli;

public enum OutputFormat
{
    Text,
    Json
}

public sealed record CliArguments(
    string? ProviderId,
    bool ShowHelp,
    bool ShowVersion,
    bool Refresh = false,
    OutputFormat? Format = null,
    bool Pretty = false)
{
    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        string? providerId = null;
        var showHelp = false;
        var showVersion = false;
        var refresh = false;
        OutputFormat? format = null;
        var pretty = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h" or "--help":
                    showHelp = true;
                    break;
                case "-v" or "--version":
                    showVersion = true;
                    break;
                case "--refresh":
                    refresh = true;
                    break;
                case "--pretty":
                    pretty = true;
                    break;
                case "--format":
                    if (i + 1 >= args.Count)
                        throw new CliUsageException("Missing value for --format. Expected 'text' or 'json'.");
                    format = ParseFormat(args[++i]);
                    break;
                default:
                    if (arg.StartsWith("--format=", StringComparison.Ordinal))
                    {
                        format = ParseFormat(arg["--format=".Length..]);
                        break;
                    }
                    if (arg.StartsWith('-'))
                        throw new CliUsageException($"Unknown option: {arg}");
                    if (providerId is not null)
                        throw new CliUsageException("Only one provider can be requested at a time.");
                    providerId = arg.ToLowerInvariant();
                    break;
            }
        }

        if (pretty && format == OutputFormat.Text)
            throw new CliUsageException("--pretty cannot be used with --format text.");

        return new CliArguments(providerId, showHelp, showVersion, refresh, format, pretty);
    }

    private static OutputFormat ParseFormat(string value)
    {
        if (string.Equals(value, "text", StringComparison.OrdinalIgnoreCase))
            return OutputFormat.Text;
        if (string.Equals(value, "json", StringComparison.OrdinalIgnoreCase))
            return OutputFormat.Json;
        throw new CliUsageException($"Invalid value for --format: '{value}'. Expected 'text' or 'json'.");
    }
}

public sealed class CliUsageException(string message) : Exception(message);
