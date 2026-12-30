using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OpenUsage.Windows;

internal sealed class LoopbackLogin : IDisposable
{
    private readonly TcpListener listener;
    private readonly string state;
    private readonly string path;
    private readonly DisplayPreferences? display;
    public string RedirectUri { get; }
    public LoopbackLogin(string state, int port = 0, string path = "/callback", DisplayPreferences? display = null)
    {
        this.state = state; this.path = path; this.display = display;
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start(4);
        RedirectUri = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}{path}";
    }
    public async Task<string> WaitForCodeAsync(CancellationToken ct)
    {
        while (true)
        {
            using var connection = await listener.AcceptTcpClientAsync(ct);
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            var stream = connection.GetStream();
            var buffer = new byte[16384];
            var length = 0;
            try
            {
                while (length < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(length), requestTimeout.Token);
                    if (read == 0) break;
                    length += read;
                    if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }
            var request = Encoding.ASCII.GetString(buffer, 0, length);
            var requestLine = request.Split("\r\n", 2)[0].Split(' ');
            if (!request.Contains("\r\n\r\n", StringComparison.Ordinal) || requestLine.Length != 3 || requestLine[0] != "GET")
            {
                await ReplyAsync(stream, 400, "Loopback.InvalidRequest", ct); continue;
            }
            if (!requestLine[1].StartsWith('/') || requestLine[1].StartsWith("//") ||
                !Uri.TryCreate("http://localhost" + requestLine[1], UriKind.Absolute, out var uri) || uri.AbsolutePath != path)
            {
                await ReplyAsync(stream, 404, "Loopback.NotFound", ct); continue;
            }
            try
            {
                var values = ProviderLogin.Query(uri.Query);
                if (values.GetValueOrDefault("state") != state)
                {
                    await ReplyAsync(stream, 400, "Loopback.StateMismatch", ct); continue;
                }
                if (values.ContainsKey("error"))
                {
                    await ReplyAsync(stream, 400, "Loopback.AuthDenied", ct);
                    throw new ProviderException("Authorization was denied in the browser.", messageKey: "Error.Login.BrowserDenied");
                }
                var code = ProviderLogin.ParseAuthorizationCode(uri.AbsoluteUri, state);
                await ReplyAsync(stream, 200, "Loopback.Complete", ct);
                return code;
            }
            catch (ProviderException error) when (error.MessageKey != "Error.Login.BrowserDenied")
            {
                await ReplyAsync(stream, 400, "Loopback.InvalidResponse", ct);
            }
        }
    }
    internal static string BuildCallbackHtml(string messageKey, DisplayPreferences? display)
    {
        var lang = AppStrings.ResolveLanguage(display?.Language ?? AppLanguage.Auto);
        var message = AppStrings.Get(messageKey, display);
        return $"<!doctype html><html lang=\"{lang}\"><meta charset=\"utf-8\"><title>OpenUsage</title><p>{message}</p></html>";
    }
    private async Task ReplyAsync(NetworkStream stream, int status, string messageKey, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(BuildCallbackHtml(messageKey, display));
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        try { await stream.WriteAsync(header, ct); await stream.WriteAsync(body, ct); }
        catch (IOException) { /* A closed browser tab does not discard an accepted code. */ }
    }
    public void Dispose() => listener.Stop();
}
