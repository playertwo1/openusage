using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public readonly record struct SemVer(int Major, int Minor, int Patch) : IComparable<SemVer>
{
    public int CompareTo(SemVer other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0) return major;
        var minor = Minor.CompareTo(other.Minor);
        if (minor != 0) return minor;
        return Patch.CompareTo(other.Patch);
    }

    public static bool operator >(SemVer left, SemVer right) => left.CompareTo(right) > 0;
    public static bool operator <(SemVer left, SemVer right) => left.CompareTo(right) < 0;
    public static bool operator >=(SemVer left, SemVer right) => left.CompareTo(right) >= 0;
    public static bool operator <=(SemVer left, SemVer right) => left.CompareTo(right) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

public sealed record UpdateRelease(
    string TagName,
    SemVer Version,
    string ReleaseUrl,
    string ReleaseNotes,
    string? InstallerDownloadUrl,
    string? ChecksumsDownloadUrl,
    DateTimeOffset? PublishedAt = null,
    string? InstallerAssetName = null);

public enum UpdateCheckKind
{
    UpToDate,
    UpdateAvailable,
    RateLimited,
    Offline,
    Error
}

public sealed record UpdateCheckResult(
    UpdateCheckKind Kind,
    string CurrentVersion,
    UpdateRelease? Release = null,
    DateTimeOffset? CheckedAt = null,
    DateTimeOffset? RateLimitResetAt = null,
    string? ErrorMessage = null,
    bool FromCache = false);

public enum UpdateInstallKind
{
    Launched,
    ChecksumMismatch,
    MissingChecksum,
    MissingAsset,
    DownloadFailed,
    LaunchFailed
}

public sealed record UpdateInstallResult(
    UpdateInstallKind Kind,
    string? InstallerPath = null,
    string? ErrorMessage = null,
    Task<int>? InstallerExitTask = null);

public enum UpdateInstallStage
{
    DownloadingChecksums,
    DownloadingInstaller,
    VerifyingChecksum,
    LaunchingInstaller
}

public sealed class WindowsUpdateService : IDisposable
{
    public const string ReleasesApiUrl = "https://api.github.com/repos/playertwo1/openusage/releases?per_page=20";
    public const string ReleasesPageUrl = "https://github.com/playertwo1/openusage/releases";
    public const string InstallerAssetName = "OpenUsage-Setup-x64.exe";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";
    public const string SilentInstallerArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
    public const string WindowsTagPrefix = "windows-v";

    private const int MaxRedirects = 5;

    private static readonly HashSet<string> TrustedGitHubHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private readonly HttpClient client;
    private readonly string currentVersionString;
    private readonly SemVer currentVersion;
    private readonly string updatesDirectory;
    private readonly Func<string, string, CancellationToken, Task<int>?> launchInstaller;
    private readonly Lock cacheGate = new();
    private string? cachedEtag;
    private UpdateRelease? cachedLatestRelease;

    public string CurrentVersion => currentVersionString;
    internal string? CachedEtag { get { lock (cacheGate) return cachedEtag; } }

    public WindowsUpdateService(
        HttpMessageHandler? handler = null,
        string? currentVersion = null,
        string? updatesDirectory = null,
        Action<string, string>? launchInstaller = null,
        Func<string, string, CancellationToken, Task<int>?>? launchInstallerAsync = null)
    {
        client = handler is null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            : new HttpClient(handler);
        client.Timeout = TimeSpan.FromMinutes(3);

        var resolvedVersion = currentVersion ?? ReadAssemblyVersion();
        currentVersionString = TryParseVersion(resolvedVersion, out var parsed)
            ? parsed.ToString()
            : resolvedVersion;
        this.currentVersion = parsed;

        client.DefaultRequestHeaders.UserAgent.ParseAdd($"OpenUsage/{currentVersionString}");
        this.updatesDirectory = updatesDirectory ?? Path.Combine(AccountStore.DataDirectory, "updates");
        this.launchInstaller = launchInstallerAsync
            ?? (launchInstaller is not null
                ? (path, args, _) =>
                {
                    launchInstaller(path, args);
                    return null;
                }
        : DefaultLaunchInstaller);
    }

    public static string ReadAssemblyVersion()
    {
        var assembly = typeof(WindowsUpdateService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseVersion(informational, out var infoVer))
            return infoVer.ToString();
        var version = assembly.GetName().Version;
        if (version is not null)
            return new SemVer(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build)).ToString();
        return "0.0.0";
    }

    public static bool TryParseWindowsTag(string? tag, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(tag)) return false;
        if (!tag.StartsWith(WindowsTagPrefix, StringComparison.Ordinal)) return false;
        var rest = tag[WindowsTagPrefix.Length..];
        if (rest.Contains('-') || rest.Contains('+')) return false;
        return TryParseStrictThreePartVersion(rest, out version);
    }

    public static bool TryParseVersion(string? text, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cleaned = text.Trim();
        if (cleaned.StartsWith(WindowsTagPrefix, StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[WindowsTagPrefix.Length..];
        else if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];
        var plus = cleaned.IndexOf('+');
        if (plus >= 0) cleaned = cleaned[..plus];
        if (cleaned.Contains('-')) return false;
        var parts = cleaned.Split('.');
        if (parts.Length is < 3 or > 4) return false;
        if (parts.Length == 4 && (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var rev) || rev != 0))
            return false;
        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            && Set(major, minor, patch, out version);
    }

    private static bool TryParseStrictThreePartVersion(string text, out SemVer version)
    {
        version = default;
        var parts = text.Split('.');
        if (parts.Length != 3) return false;
        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            && Set(major, minor, patch, out version);
    }

    private static bool Set(int major, int minor, int patch, out SemVer version)
    {
        version = new SemVer(major, minor, patch);
        return true;
    }

    public static bool IsTrustedUpdateUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && TrustedGitHubHosts.Contains(uri.Host);
    }

    public static Uri ValidateUpdateUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("Refusing to download from an invalid update URL.");
        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to download an update over an insecure URL.");
        if (!TrustedGitHubHosts.Contains(uri.Host))
            throw new InvalidOperationException("Refusing to download an update from an untrusted host.");
        return uri;
    }

    public static string VersionedInstallerAssetName(SemVer version) => $"OpenUsage-Setup-x64-v{version}.exe";

    internal static string ResolveInstallerAssetName(UpdateRelease release)
    {
        if (!string.IsNullOrWhiteSpace(release.InstallerAssetName))
            return release.InstallerAssetName.Trim();

        if (!string.IsNullOrWhiteSpace(release.InstallerDownloadUrl)
            && Uri.TryCreate(release.InstallerDownloadUrl, UriKind.Absolute, out var uri))
        {
            var fileName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(fileName))
                return fileName;
        }

        return InstallerAssetName;
    }

    public static bool TryParseSha256Sums(string? content, string fileName, out byte[] expectedHash)
    {
        expectedHash = [];
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(fileName))
            return false;

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            var split = trimmed.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (split.Length != 2) continue;
            var hex = split[0].Trim();
            var entryName = split[1].Trim().TrimStart('*');
            var baseName = Path.GetFileName(entryName.Replace('\\', '/'));
            if (!string.Equals(baseName, fileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (hex.Length != 64) return false;
            try
            {
                expectedHash = Convert.FromHexString(hex);
                return expectedHash.Length == 32;
            }
            catch (FormatException)
            {
                return false;
            }
        }
        return false;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        CleanupOldFiles();
        try
        {
            string? etag;
            lock (cacheGate) etag = cachedEtag;

            using var response = await SendTrustedGetAsync(
                ReleasesApiUrl,
                accept: "application/vnd.github+json",
                etag: etag,
                completionOption: HttpCompletionOption.ResponseContentRead,
                ct: ct);

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                UpdateRelease? cached;
                lock (cacheGate) cached = cachedLatestRelease;
                return BuildCheckResult(cached, now, fromCache: true);
            }

            if (IsRateLimited(response))
            {
                return new UpdateCheckResult(
                    UpdateCheckKind.RateLimited,
                    currentVersionString,
                    CheckedAt: now,
                    RateLimitResetAt: ParseRateLimitReset(response));
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckKind.Error,
                    currentVersionString,
                    CheckedAt: now,
                    ErrorMessage: $"HTTP {(int)response.StatusCode}");
            }

            var jsonText = await response.Content.ReadAsStringAsync(ct);
            var latest = ParseLatestWindowsRelease(jsonText);

            var newEtag = response.Headers.ETag?.ToString();
            if (string.IsNullOrWhiteSpace(newEtag) && response.Headers.TryGetValues("ETag", out var etagValues))
                newEtag = etagValues.FirstOrDefault();

            lock (cacheGate)
            {
                if (!string.IsNullOrWhiteSpace(newEtag))
                    cachedEtag = newEtag;
                cachedLatestRelease = latest;
            }

            return BuildCheckResult(latest, now, fromCache: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            AppLog.Error("UpdateCheck", ex);
            return new UpdateCheckResult(UpdateCheckKind.Offline, currentVersionString, CheckedAt: now);
        }
        catch (Exception ex)
        {
            AppLog.Error("UpdateCheck", ex);
            return new UpdateCheckResult(UpdateCheckKind.Error, currentVersionString, CheckedAt: now, ErrorMessage: ex.GetType().Name);
        }
    }

    public static UpdateRelease? ParseLatestWindowsRelease(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText)) return null;
        if (JsonNode.Parse(jsonText) is not JsonArray releases) return null;

        UpdateRelease? best = null;
        foreach (var item in releases)
        {
            if (item is not JsonObject obj) continue;
            if (obj["draft"].Bool() == true) continue;
            if (obj["prerelease"].Bool() == true) continue;

            var tag = obj["tag_name"].Text();
            if (!TryParseWindowsTag(tag, out var version)) continue;

            var htmlUrl = obj["html_url"].Text();
            var releaseUrl = IsTrustedUpdateUrl(htmlUrl)
                ? htmlUrl!
                : $"{ReleasesPageUrl}/tag/{Uri.EscapeDataString(tag!)}";

            var notes = (obj["body"].Text() ?? string.Empty).Trim();
            var publishedAt = obj["published_at"].Date();

            var versionedInstallerAssetName = VersionedInstallerAssetName(version);
            string? versionedInstallerUrl = null;
            string? versionedInstallerName = null;
            string? fallbackInstallerUrl = null;
            string? fallbackInstallerName = null;
            string? checksumsUrl = null;
            if (obj["assets"] is JsonArray assets)
            {
                foreach (var assetNode in assets)
                {
                    if (assetNode is not JsonObject asset) continue;
                    var name = asset["name"].Text();
                    var downloadUrl = asset["browser_download_url"].Text();
                    if (string.IsNullOrWhiteSpace(name) || !IsTrustedUpdateUrl(downloadUrl)) continue;
                    if (string.Equals(name, versionedInstallerAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        versionedInstallerUrl = downloadUrl;
                        versionedInstallerName = name;
                    }
                    else if (string.Equals(name, InstallerAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackInstallerUrl = downloadUrl;
                        fallbackInstallerName = name;
                    }
                    else if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                        checksumsUrl = downloadUrl;
                }
            }

            var installerUrl = versionedInstallerUrl ?? fallbackInstallerUrl;
            var matchedInstallerAssetName = versionedInstallerUrl is not null
                ? versionedInstallerName
                : fallbackInstallerName;

            var candidate = new UpdateRelease(
                tag!,
                version,
                releaseUrl,
                notes,
                installerUrl,
                checksumsUrl,
                publishedAt,
                matchedInstallerAssetName);
            if (best is null || candidate.Version > best.Version)
                best = candidate;
        }

        return best;
    }

    public async Task<UpdateInstallResult> DownloadAndInstallAsync(
        UpdateRelease release,
        Action<UpdateInstallStage>? onStageChanged = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.InstallerDownloadUrl) || !IsTrustedUpdateUrl(release.InstallerDownloadUrl))
            return new UpdateInstallResult(UpdateInstallKind.MissingAsset);

        if (string.IsNullOrWhiteSpace(release.ChecksumsDownloadUrl) || !IsTrustedUpdateUrl(release.ChecksumsDownloadUrl))
            return new UpdateInstallResult(UpdateInstallKind.MissingChecksum);

        byte[] expectedHash;
        try
        {
            onStageChanged?.Invoke(UpdateInstallStage.DownloadingChecksums);
            using var sumResponse = await SendTrustedGetAsync(
                release.ChecksumsDownloadUrl,
                accept: null,
                etag: null,
                completionOption: HttpCompletionOption.ResponseContentRead,
                ct: ct);
            if (!sumResponse.IsSuccessStatusCode)
                return new UpdateInstallResult(UpdateInstallKind.MissingChecksum, ErrorMessage: $"HTTP {(int)sumResponse.StatusCode}");

            var expectedAssetName = ResolveInstallerAssetName(release);
            var sumContent = await sumResponse.Content.ReadAsStringAsync(ct);
            if (!TryParseSha256Sums(sumContent, expectedAssetName, out expectedHash))
                return new UpdateInstallResult(UpdateInstallKind.MissingChecksum);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("UpdateChecksums", ex);
            return new UpdateInstallResult(UpdateInstallKind.MissingChecksum, ErrorMessage: ex.GetType().Name);
        }

        Directory.CreateDirectory(updatesDirectory);
        CleanupOldFiles();

        var tempPath = Path.Combine(updatesDirectory, $"OpenUsage-Setup-x64-{release.Version}.{Guid.NewGuid():N}.tmp");
        var finalPath = Path.Combine(updatesDirectory, $"OpenUsage-Setup-x64-{release.Version}.exe");
        try
        {
            onStageChanged?.Invoke(UpdateInstallStage.DownloadingInstaller);
            byte[] actualHash;
            using (var installerResponse = await SendTrustedGetAsync(
                release.InstallerDownloadUrl,
                accept: "application/octet-stream",
                etag: null,
                completionOption: HttpCompletionOption.ResponseHeadersRead,
                ct: ct))
            {
                if (!installerResponse.IsSuccessStatusCode)
                    return new UpdateInstallResult(UpdateInstallKind.DownloadFailed, ErrorMessage: $"HTTP {(int)installerResponse.StatusCode}");

                await using var networkStream = await installerResponse.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    int bytesRead;
                    while ((bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, 81920), ct)) > 0)
                    {
                        hasher.AppendData(buffer, 0, bytesRead);
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                await fileStream.FlushAsync(ct);
                actualHash = hasher.GetHashAndReset();
            }

            onStageChanged?.Invoke(UpdateInstallStage.VerifyingChecksum);

            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                TryDeleteFile(tempPath);
                AppLog.Event($"UpdateChecksumMismatch tag={release.TagName}");
                return new UpdateInstallResult(UpdateInstallKind.ChecksumMismatch);
            }

            File.Move(tempPath, finalPath, overwrite: true);
            onStageChanged?.Invoke(UpdateInstallStage.LaunchingInstaller);
            try
            {
                var exitTask = launchInstaller(finalPath, SilentInstallerArguments, ct);
                AppLog.Event($"UpdateInstallerLaunched tag={release.TagName}");
                return new UpdateInstallResult(UpdateInstallKind.Launched, InstallerPath: finalPath, InstallerExitTask: exitTask);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Error("UpdateLaunch", ex);
                return new UpdateInstallResult(UpdateInstallKind.LaunchFailed, ErrorMessage: ex.GetType().Name);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            AppLog.Error("UpdateDownload", ex);
            return new UpdateInstallResult(UpdateInstallKind.DownloadFailed, ErrorMessage: ex.GetType().Name);
        }
    }

    private UpdateCheckResult BuildCheckResult(UpdateRelease? latest, DateTimeOffset checkedAt, bool fromCache)
    {
        if (latest is not null && latest.Version > currentVersion)
            return new UpdateCheckResult(UpdateCheckKind.UpdateAvailable, currentVersionString, latest, checkedAt, FromCache: fromCache);
        return new UpdateCheckResult(UpdateCheckKind.UpToDate, currentVersionString, latest, checkedAt, FromCache: fromCache);
    }

    private async Task<HttpResponseMessage> SendTrustedGetAsync(
        string url,
        string? accept,
        string? etag,
        HttpCompletionOption completionOption,
        CancellationToken ct)
    {
        var currentUri = ValidateUpdateUrl(url);
        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (!string.IsNullOrWhiteSpace(accept))
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            if (redirect == 0 && !string.IsNullOrWhiteSpace(etag))
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);

            var response = await client.SendAsync(request, completionOption, ct);
            if (IsRedirect(response.StatusCode) && response.Headers.Location is { } location)
            {
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                response.Dispose();
                currentUri = ValidateUpdateUrl(nextUri.AbsoluteUri);
                continue;
            }
            return response;
        }

        throw new InvalidOperationException("Too many redirects while fetching update.");
    }

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MovedPermanently or
        HttpStatusCode.Found or
        HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or
        HttpStatusCode.PermanentRedirect;

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return true;
        if (response.StatusCode == HttpStatusCode.Forbidden
            && response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
            && remaining.Any(v => string.Equals(v.Trim(), "0", StringComparison.Ordinal)))
            return true;
        return false;
    }

    private static DateTimeOffset? ParseRateLimitReset(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is { } retry)
        {
            if (retry.Delta is { } delta) return DateTimeOffset.UtcNow + delta;
            if (retry.Date is { } date) return date;
        }
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
            && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix))
        {
            try { return DateTimeOffset.FromUnixTimeSeconds(unix); }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        return null;
    }

    public void CleanupOldFiles()
    {
        if (!Directory.Exists(updatesDirectory)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(updatesDirectory, "*.tmp"))
                TryDeleteFile(file);
            foreach (var file in Directory.EnumerateFiles(updatesDirectory, "OpenUsage-Setup-x64-*.exe"))
                TryDeleteFile(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static Task<int> DefaultLaunchInstaller(string installerPath, string arguments, CancellationToken ct)
        => LaunchInstallerProcess(installerPath, arguments, ct, Process.Start);

    internal static Task<int> LaunchInstallerProcess(
        string installerPath,
        string arguments,
        CancellationToken ct,
        Func<ProcessStartInfo, Process?> startProcess)
    {
        var process = startProcess(new ProcessStartInfo(installerPath, arguments) { UseShellExecute = false })
            ?? throw new InvalidOperationException("Installer process failed to start.");
        return MonitorInstallerProcessAsync(process, ct);
    }

    private static async Task<int> MonitorInstallerProcessAsync(Process process, CancellationToken ct)
    {
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
        finally
        {
            process.Dispose();
        }
    }

    public void Dispose() => client.Dispose();
}
