using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OpenUsage.QuotaRouter;

/// <summary>Reads SnapshotV1 from the OpenUsage bridge on loopback only: short timeout, size cap, no redirects.</summary>
public sealed class BridgeClient(Uri baseUrl, TimeSpan? timeout = null) : IDisposable
{
    public const int MaxResponseBytes = 256 * 1024;

    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
    {
        Timeout = timeout ?? TimeSpan.FromSeconds(3),
        MaxResponseContentBufferSize = MaxResponseBytes
    };

    public static Uri RequireLoopback(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
            throw new RouterException("bridge_url_invalid", "bridgeUrl deve ser http://127.0.0.1:<porta>.");
        var loopback = uri.Host == "localhost" || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
        if (!loopback) throw new RouterException("bridge_not_loopback", "bridgeUrl precisa ser loopback; este MVP não lê a ponte pela rede.");
        return uri;
    }

    public async Task<string> GetSnapshotJsonAsync(string token, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, "/companion/v1/snapshot"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SocketException)
        { throw new RouterException("bridge_unavailable", "Ponte do OpenUsage indisponível (app fechado, ponte desligada ou porta diferente)."); }
        using (resp)
        {
            var code = (int)resp.StatusCode;
            if (code is >= 300 and < 400) throw new RouterException("bridge_redirect", "Ponte respondeu com redirecionamento; recusado.");
            if (code == 401) throw new RouterException("bridge_unauthorized", "Credencial do roteador recusada (revogada ou inválida). Refaça: OpenUsage.QuotaRouter pair.");
            if (code == 404) throw new RouterException("bridge_disabled", "Ponte desligada no OpenUsage (Settings → Android Companion).");
            if (code == 503) throw new RouterException("bridge_initializing", "Ponte ainda coletando a primeira leitura; tente de novo em instantes.");
            if (code != 200) throw new RouterException("bridge_error", $"Ponte respondeu HTTP {code}.");
            if (resp.Content.Headers.ContentLength > MaxResponseBytes) throw new RouterException("bridge_too_large", "Resposta da ponte acima do limite.");
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) throw new RouterException("bridge_too_large", "Resposta da ponte acima do limite.");
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }

    /// <summary>Exchanges a one-time pairing code (shown by the OpenUsage app on this notebook) for a dedicated token.</summary>
    public async Task<(string Token, string DeviceId)> PairAsync(string code, CancellationToken ct = default)
    {
        var body = new StringContent(JsonSerializer.Serialize(new { code }), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try { resp = await http.PostAsync(new Uri(baseUrl, "/companion/v1/pair"), body, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { throw new RouterException("bridge_unavailable", "Ponte do OpenUsage indisponível."); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if ((int)resp.StatusCode != 200) throw new RouterException("pair_failed", $"Pareamento recusado (HTTP {(int)resp.StatusCode}). Gere um código novo no app.");
            using var doc = JsonDocument.Parse(text);
            return (doc.RootElement.GetProperty("token").GetString()!, doc.RootElement.GetProperty("deviceId").GetString()!);
        }
    }

    public void Dispose() => http.Dispose();
}

/// <summary>Router token in Windows Credential Manager (generic credential, current user). Never in files, logs or env.</summary>
public static class CredentialStore
{
    public const string Target = "openusage:quota-router";

    public static string? Read()
    {
        if (!CredRead(Target, 1, 0, out var ptr)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0) return null;
            return Marshal.PtrToStringUni(cred.CredentialBlob, (int)cred.CredentialBlobSize / 2);
        }
        finally { CredFree(ptr); }
    }

    public static void Write(string token)
    {
        var blob = Marshal.StringToCoTaskMemUni(token);
        try
        {
            var cred = new CREDENTIAL
            {
                Type = 1, TargetName = Target, UserName = "quota-router", Persist = 2,
                CredentialBlob = blob, CredentialBlobSize = (uint)(token.Length * 2)
            };
            if (!CredWrite(ref cred, 0)) throw new RouterException("credential_write_failed", "Não foi possível gravar no Credential Manager.");
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public static bool Delete() => CredDelete(Target, 1, 0);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags; public uint Type; public string TargetName; public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize; public IntPtr CredentialBlob; public uint Persist;
        public uint AttributeCount; public IntPtr Attributes; public string? TargetAlias; public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
