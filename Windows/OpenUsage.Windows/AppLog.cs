namespace OpenUsage.Windows;

internal static class AppLog
{
    public static void Error(string operation, Exception error, Guid? account = null)
    {
        // Log only classifications; exception messages can contain provider secrets or response data.
        Write($"{DateTimeOffset.UtcNow:O} {operation} account={account} type={error.GetType().Name} status={(error as ProviderException)?.StatusCode}\n");
    }
    // Lifecycle lines (start, exit reason) tell an app that was closed or killed apart from one that crashed.
    public static void Event(string message) => Write($"{DateTimeOffset.UtcNow:O} {message}\n");
    private static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(AccountStore.DataDirectory);
            var path = Path.Combine(AccountStore.DataDirectory, "errors.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".previous", true);
            File.AppendAllText(path, line);
        }
        catch (Exception loggingError) when (loggingError is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.WriteLine($"OpenUsage Could Not Write Its Error Log ({loggingError.GetType().Name})."); }
    }
    public static string Friendly(Exception error, DisplayPreferences? display = null) => error switch
    {
        ProviderException => error.Message,
        HttpRequestException => AppStrings.Get("Error.HttpRequest", display),
        OperationCanceledException => AppStrings.Get("Error.Timeout", display),
        IOException or UnauthorizedAccessException => AppStrings.Get("Error.Storage", display),
        System.Security.Cryptography.CryptographicException => AppStrings.Get("Error.Crypto", display),
        _ => AppStrings.Get("Error.Generic", display)
    };
}
