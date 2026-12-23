using System.IO.Pipes;
using System.Text;
using OpenUsage.Windows;

public static class CliRefreshPipeChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception("CliRefreshPipe: " + message);
    }

    private static async Task<string> RequestAsync(string pipeName)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        var bytes = Encoding.UTF8.GetBytes("refresh\n");
        await client.WriteAsync(bytes);
        var response = new StringBuilder();
        var one = new byte[1];
        while (await client.ReadAsync(one) != 0 && one[0] != (byte)'\n') response.Append((char)one[0]);
        return response.ToString();
    }

    public static void Run()
    {
        var okName = "OpenUsage.Tests." + Guid.NewGuid().ToString("N");
        using (var server = new CliRefreshPipeServer((_, _) => Task.FromResult(true), okName))
        {
            server.Start();
            Check(RequestAsync(okName).GetAwaiter().GetResult() == "OK", "successful refresh roundtrip");
        }

        var failName = "OpenUsage.Tests." + Guid.NewGuid().ToString("N");
        using (var server = new CliRefreshPipeServer((_, _) => Task.FromResult(false), failName))
        {
            server.Start();
            Check(RequestAsync(failName).GetAwaiter().GetResult() == "ERR refresh failed", "failed refresh returns ERR");
        }

        var timeoutName = "OpenUsage.Tests." + Guid.NewGuid().ToString("N");
        using (var server = new CliRefreshPipeServer(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return true; }, timeoutName, TimeSpan.FromMilliseconds(150)))
        {
            server.Start();
            var started = DateTime.UtcNow;
            Check(RequestAsync(timeoutName).GetAwaiter().GetResult() == "ERR timeout", "refresh timeout returns ERR");
            Check(DateTime.UtcNow - started < TimeSpan.FromSeconds(2), "refresh timeout is honored promptly");
        }
    }
}
