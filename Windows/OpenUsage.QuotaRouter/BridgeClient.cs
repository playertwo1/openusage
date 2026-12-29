using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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
    public async Task<(string Token, string DeviceId, string? HostId)> PairAsync(string code, CancellationToken ct = default)
    {
        using var body = new StringContent(JsonSerializer.Serialize(new { code, label = "quota-router" }), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try { resp = await http.PostAsync(new Uri(baseUrl, "/companion/v1/pair"), body, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { throw new RouterException("bridge_unavailable", "Ponte do OpenUsage indisponível."); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if ((int)resp.StatusCode != 200) throw new RouterException("pair_failed", $"Pareamento recusado (HTTP {(int)resp.StatusCode}). Gere um código novo no app.");
            using var doc = JsonDocument.Parse(text);
            var hostId = doc.RootElement.TryGetProperty("hostId", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
            return (doc.RootElement.GetProperty("token").GetString()!, doc.RootElement.GetProperty("deviceId").GetString()!, hostId);
        }
    }

    /// <summary>Tries the loopback HTTP bridge first and falls back to the local LAN TCP bridge on 127.0.0.1 when HTTP is off/disabled.</summary>
    public async Task<string> GetSnapshotWithFallbackAsync(RouterConfig config, string token, CancellationToken ct = default)
    {
        try
        {
            return await GetSnapshotJsonAsync(token, ct);
        }
        catch (RouterException ex) when (ex.Code is "bridge_unavailable" or "bridge_disabled"
            && config.LanFallback && !string.IsNullOrWhiteSpace(config.HostId) && config.LanPort is >= 1024 and <= 65535)
        {
            var lan = new LanBridgeClient(config.LanPort, http.Timeout);
            return await lan.GetSnapshotJsonAsync(token, config.HostId!, ct: ct);
        }
    }

    internal TimeSpan Timeout => http.Timeout;

    public void Dispose() => http.Dispose();

    /// <summary>Tries the loopback HTTP bridge first and falls back to the local LAN TCP bridge on 127.0.0.1 when HTTP is off/disabled.</summary>
    public static async Task<string> FetchSnapshotWithFallbackAsync(RouterConfig config, string token, CancellationToken ct = default)
    {
        var baseUrl = RequireLoopback(config.BridgeUrl);
        using var client = new BridgeClient(baseUrl);
        return await client.GetSnapshotWithFallbackAsync(config, token, ct);
    }
}

/// <summary>Caches the last working bridge transport (HTTP or local LAN) with automatic bidirectional failover.</summary>
public sealed class BridgeSnapshotFetcher : IDisposable
{
    private readonly RouterConfig config;
    private readonly BridgeClient? ownedClient;
    private readonly Func<string, CancellationToken, Task<string>> fetchHttp;
    private readonly Func<string, CancellationToken, Task<string>> fetchLan;
    private volatile bool preferLan;
    private bool disposed;

    public BridgeSnapshotFetcher(RouterConfig config)
        : this(config, CreateOwnedClient(config), ownsClient: true)
    {
    }

    public BridgeSnapshotFetcher(RouterConfig config, BridgeClient bridgeClient)
        : this(config, bridgeClient ?? throw new ArgumentNullException(nameof(bridgeClient)), ownsClient: false)
    {
    }

    private BridgeSnapshotFetcher(RouterConfig config, BridgeClient bridgeClient, bool ownsClient)
    {
        ArgumentNullException.ThrowIfNull(config);
        BridgeClient.RequireLoopback(config.BridgeUrl);
        this.config = config;
        ownedClient = ownsClient ? bridgeClient : null;
        fetchHttp = bridgeClient.GetSnapshotJsonAsync;
        fetchLan = (token, ct) => new LanBridgeClient(config.LanPort, bridgeClient.Timeout).GetSnapshotJsonAsync(token, config.HostId!, ct: ct);
    }

    public BridgeSnapshotFetcher(
        RouterConfig config,
        Func<string, CancellationToken, Task<string>> fetchHttp,
        Func<string, CancellationToken, Task<string>> fetchLan)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(fetchHttp);
        ArgumentNullException.ThrowIfNull(fetchLan);
        BridgeClient.RequireLoopback(config.BridgeUrl);
        this.config = config;
        this.fetchHttp = fetchHttp;
        this.fetchLan = fetchLan;
    }

    public async Task<string> FetchAsync(string token, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var canUseLan = CanUseLanFallback();
        if (preferLan && canUseLan)
        {
            try
            {
                return await fetchLan(token, ct);
            }
            catch (RouterException ex) when (IsFallbackError(ex))
            {
                preferLan = false;
                return await fetchHttp(token, ct);
            }
        }

        try
        {
            return await fetchHttp(token, ct);
        }
        catch (RouterException ex) when (IsFallbackError(ex) && canUseLan)
        {
            var json = await fetchLan(token, ct);
            preferLan = true;
            return json;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ownedClient?.Dispose();
    }

    private bool CanUseLanFallback() =>
        config.LanFallback && !string.IsNullOrWhiteSpace(config.HostId) && config.LanPort is >= 1024 and <= 65535;

    private static bool IsFallbackError(RouterException ex) =>
        ex.Code is "bridge_unavailable" or "bridge_disabled";

    private static BridgeClient CreateOwnedClient(RouterConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new BridgeClient(BridgeClient.RequireLoopback(config.BridgeUrl));
    }
}

/// <summary>Reads SnapshotV1 over the local OpenUsage LAN protocol (127.0.0.1 only, AES-256-GCM + HMAC-SHA256) when HTTP 18736 is off.</summary>
public sealed class LanBridgeClient(int port = 18737, TimeSpan? timeout = null)
{
    public const string Protocol = "openusage-lan-v1";
    public const int MaxResponseBytes = BridgeClient.MaxResponseBytes;
    private readonly TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(3);

    public async Task<string> GetSnapshotJsonAsync(string token, string hostId, DateTimeOffset? now = null, CancellationToken ct = default)
    {
        if (port is < 1024 or > 65535)
            throw new RouterException("config_invalid", $"lanPort inválida ({port}).");
        if (string.IsNullOrWhiteSpace(hostId))
            throw new RouterException("lan_missing_host_id", "hostId ausente para fallback LAN. Re-pareie com OpenUsage.QuotaRouter pair.");

        var key = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var ts = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var msg = Encoding.UTF8.GetBytes($"{Protocol}|snapshot|{hostId}|{ts.ToString(CultureInfo.InvariantCulture)}|{nonce}");
        var mac = Convert.ToBase64String(HMACSHA256.HashData(key, msg));
        var reqBytes = JsonSerializer.SerializeToUtf8Bytes(new { op = "snapshot", v = 1, hostId, ts, nonce, mac });

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(effectiveTimeout);
        var lct = linkedCts.Token;

        byte[] replyBytes;
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port, lct);
            using var stream = tcp.GetStream();

            var reqHeader = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(reqHeader, (uint)reqBytes.Length);
            await stream.WriteAsync(reqHeader, lct);
            await stream.WriteAsync(reqBytes, lct);
            await stream.FlushAsync(lct);

            var respHeader = new byte[4];
            await stream.ReadExactlyAsync(respHeader, lct);
            var len = BinaryPrimitives.ReadUInt32BigEndian(respHeader);
            if (len == 0 || len > (uint)(MaxResponseBytes * 2))
                throw new RouterException("bridge_too_large", "Resposta da ponte LAN acima do limite.");
            replyBytes = new byte[len];
            await stream.ReadExactlyAsync(replyBytes, lct);
        }
        catch (RouterException) { throw; }
        catch (Exception ex) when (ex is SocketException or IOException or EndOfStreamException or OperationCanceledException)
        {
            throw new RouterException("bridge_unavailable", $"Ponte LAN local do OpenUsage indisponível em 127.0.0.1:{port}.");
        }

        JsonObject root;
        try { root = JsonNode.Parse(replyBytes) as JsonObject ?? throw new RouterException("bridge_error", "Resposta da ponte LAN inválida."); }
        catch (JsonException) { throw new RouterException("bridge_error", "Resposta da ponte LAN não é JSON válido."); }

        if (!SafeJson.TryGetBool(root["ok"], out var ok))
            throw new RouterException("bridge_error", "Resposta da ponte LAN inválida.");

        if (!ok)
        {
            var err = SafeJson.GetString(root["error"]) ?? "unknown";
            throw err switch
            {
                "disabled" => new RouterException("bridge_disabled", "Ponte LAN desligada no OpenUsage."),
                "unauthorized" => new RouterException("bridge_unauthorized", "Credencial do roteador recusada na ponte LAN. Refaça: OpenUsage.QuotaRouter pair."),
                "initializing" => new RouterException("bridge_initializing", "Ponte ainda coletando a primeira leitura; tente de novo em instantes."),
                _ => new RouterException("bridge_error", $"Ponte LAN respondeu erro '{err}'.")
            };
        }

        var ivText = SafeJson.GetString(root["iv"]);
        var dataText = SafeJson.GetString(root["data"]);
        if (string.IsNullOrEmpty(ivText) || string.IsNullOrEmpty(dataText))
            throw new RouterException("bridge_error", "Resposta criptografada da ponte LAN incompleta.");

        byte[] iv, sealedData;
        try
        {
            iv = Convert.FromBase64String(ivText);
            sealedData = Convert.FromBase64String(dataText);
        }
        catch (FormatException) { throw new RouterException("bridge_error", "Payload base64 da ponte LAN inválido."); }

        if (iv.Length != 12 || sealedData.Length < 16 || sealedData.Length - 16 > MaxResponseBytes)
            throw new RouterException("bridge_error", "Tamanho de payload criptografado inválido na ponte LAN.");

        var plain = new byte[sealedData.Length - 16];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(iv, sealedData.AsSpan(0, plain.Length), sealedData.AsSpan(plain.Length), plain, Encoding.UTF8.GetBytes($"{Protocol}|snapshot|{nonce}"));
        }
        catch (CryptographicException)
        {
            throw new RouterException("bridge_unauthorized", "Falha ao autenticar/descriptografar snapshot da ponte LAN.");
        }
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>Router token in Windows Credential Manager (generic credential, current user). Never in files, logs or env.</summary>
public static partial class CredentialStore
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
            unsafe
            {
                fixed (char* target = Target)
                fixed (char* user = "quota-router")
                {
                    var cred = new CREDENTIAL
                    {
                        Type = 1,
                        TargetName = (IntPtr)target,
                        UserName = (IntPtr)user,
                        Persist = 2,
                        CredentialBlob = blob,
                        CredentialBlobSize = (uint)(token.Length * 2)
                    };
                    if (!CredWrite(&cred, 0)) throw new RouterException("credential_write_failed", "Não foi possível gravar no Credential Manager.");
                }
            }
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    public static bool Delete() => CredDelete(Target, 1, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct CREDENTIAL
    {
        public uint Flags; public uint Type; public IntPtr TargetName; public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize; public IntPtr CredentialBlob; public uint Persist;
        public uint AttributeCount; public IntPtr Attributes; public IntPtr TargetAlias; public IntPtr UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredRead(string target, uint type, uint flags, out IntPtr credential);
    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CredWrite(CREDENTIAL* credential, uint flags);
    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDelete(string target, uint type, uint flags);
    [LibraryImport("advapi32.dll")]
    private static partial void CredFree(IntPtr buffer);
}
