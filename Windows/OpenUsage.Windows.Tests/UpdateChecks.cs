using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using C = System.Windows.Controls;

namespace OpenUsage.Windows;

public static class UpdateChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Updates: " + message);
    }

    public static void Run(string directory)
    {
        CheckTagAndVersionParsing();
        CheckReleaseFilteringAndEtagCaching();
        CheckRateLimitAndOfflineStates();
        CheckTrustedHostAndRedirectEnforcement();
        CheckSha256VerificationAndSilentInstall(directory);
        CheckInstallerProcessTrackingAndDisposal(directory);
        CheckStaleInstallerPruning(directory);
        CheckMainFormInstallerRecoveryOnSta(directory);
        CheckInstalledVsPortableDetection();
        CheckStorePersistence(directory);
        CheckUpdateUiOnSta(directory);
    }

    private static void CheckTagAndVersionParsing()
    {
        Check(WindowsUpdateService.TryParseWindowsTag("windows-v0.2.14", out var v14) && v14 == new SemVer(0, 2, 14),
            "Must parse valid windows-v0.2.14 tag");
        Check(WindowsUpdateService.TryParseWindowsTag("windows-v1.10.3", out var v1103) && v1103 == new SemVer(1, 10, 3),
            "Must parse multi-digit windows-v tag");
        Check(!WindowsUpdateService.TryParseWindowsTag("v0.7.5", out _), "Must reject macOS v* tag");
        Check(!WindowsUpdateService.TryParseWindowsTag("android-v0.2.14", out _), "Must reject android-v* tag");
        Check(!WindowsUpdateService.TryParseWindowsTag("windows-v0.2.14-beta.1", out _), "Must reject prerelease tag");
        Check(!WindowsUpdateService.TryParseWindowsTag("windows-v0.2", out _), "Must reject two-part tag");
        Check(!WindowsUpdateService.TryParseWindowsTag("", out _), "Must reject empty tag");

        Check(WindowsUpdateService.TryParseVersion("0.2.13", out var v13) && v13 == new SemVer(0, 2, 13), "Must parse 3-part version");
        Check(WindowsUpdateService.TryParseVersion("0.2.13.0", out var v13Four) && v13Four == new SemVer(0, 2, 13), "Must parse 4-part assembly version");
        Check(WindowsUpdateService.TryParseVersion("0.2.13+abc123", out var v13Meta) && v13Meta == new SemVer(0, 2, 13), "Must strip build metadata");

        Check(v14 > v13, "0.2.14 must be greater than 0.2.13");
        Check(new SemVer(0, 3, 0) > new SemVer(0, 2, 99), "Minor bump must outrank higher patch");
        Check(new SemVer(1, 0, 0) > new SemVer(0, 99, 99), "Major bump must outrank higher minor");
        Check(!(v13 > v13Four), "Equal versions must not compare as newer");
    }

    private static void CheckReleaseFilteringAndEtagCaching()
    {
        var requests = new List<HttpRequestMessage>();
        var releasesJson = """
            [
              {
                "tag_name": "v0.7.9",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/v0.7.9",
                "body": "macOS release",
                "assets": []
              },
              {
                "tag_name": "windows-v0.2.16",
                "draft": true,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.16",
                "body": "Draft release",
                "assets": []
              },
              {
                "tag_name": "windows-v0.2.15-beta.1",
                "draft": false,
                "prerelease": true,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.15-beta.1",
                "body": "Beta release",
                "assets": []
              },
              {
                "tag_name": "windows-v0.2.12",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.12",
                "body": "Older release",
                "assets": []
              },
              {
                "tag_name": "windows-v0.2.14",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
                "body": "- Native updater\n- Checksum verification",
                "assets": [
                  {
                    "name": "OpenUsage-Setup-x64.exe",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe"
                  },
                  {
                    "name": "SHA256SUMS.txt",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt"
                  }
                ]
              }
            ]
            """;

        var callCount = 0;
        using var service = new WindowsUpdateService(
            new UpdateTestHandler(req =>
            {
                requests.Add(req);
                callCount++;
                Check(req.Headers.Authorization is null, "Updater must never send Authorization header");
                Check(!req.Headers.Contains("Cookie"), "Updater must never send Cookie header");
                if (callCount == 1)
                {
                    var response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releasesJson, Encoding.UTF8, "application/json")
                    };
                    response.Headers.ETag = new EntityTagHeaderValue("\"etag-v14\"");
                    return response;
                }
                Check(req.Headers.TryGetValues("If-None-Match", out var ifNoneMatch) && ifNoneMatch.Contains("\"etag-v14\""),
                    "Second check must send cached If-None-Match ETag header");
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            }),
            currentVersion: "0.2.13");

        var first = service.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(first.Kind == UpdateCheckKind.UpdateAvailable, $"Expected UpdateAvailable, got {first.Kind}");
        Check(first.Release is { TagName: "windows-v0.2.14" } && first.Release.Version == new SemVer(0, 2, 14),
            "Must pick highest stable windows-v* release and skip drafts/prereleases/macOS tags");
        Check(first.Release!.ReleaseNotes.Contains("Native updater", StringComparison.Ordinal), "Must preserve release notes");
        Check(first.Release.InstallerAssetName == WindowsUpdateService.InstallerAssetName,
            "Unversioned installer release must record OpenUsage-Setup-x64.exe as InstallerAssetName");
        Check(service.CachedEtag == "\"etag-v14\"", "Must cache response ETag");
        Check(!first.FromCache, "First check must not be marked FromCache");

        var second = service.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(second.Kind == UpdateCheckKind.UpdateAvailable && second.FromCache && second.Release?.TagName == "windows-v0.2.14",
            "304 Not Modified must reuse cached release");

        using var currentService = new WindowsUpdateService(
            new UpdateTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(releasesJson, Encoding.UTF8, "application/json")
            }),
            currentVersion: "0.2.14");
        var upToDate = currentService.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(upToDate.Kind == UpdateCheckKind.UpToDate, "Equal running version must report UpToDate");

        // CI-published versioned installer asset
        var versionedReleaseJson = """
            [
              {
                "tag_name": "windows-v0.2.14",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
                "body": "CI release",
                "assets": [
                  {
                    "name": "OpenUsage-Windows-x64-v0.2.14.zip",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Windows-x64-v0.2.14.zip"
                  },
                  {
                    "name": "OpenUsage-windows-x64-v0.2.14.exe",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-windows-x64-v0.2.14.exe"
                  },
                  {
                    "name": "OpenUsage-Setup-x64-v0.2.14.exe",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64-v0.2.14.exe"
                  },
                  {
                    "name": "SHA256SUMS.txt",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt"
                  }
                ]
              }
            ]
            """;
        var versionedRelease = WindowsUpdateService.ParseLatestWindowsRelease(versionedReleaseJson);
        Check(versionedRelease is not null, "Must parse CI release with versioned installer asset");
        Check(versionedRelease!.InstallerDownloadUrl == "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64-v0.2.14.exe",
            "Must match versioned OpenUsage-Setup-x64-v0.2.14.exe installer asset");
        Check(versionedRelease.InstallerAssetName == "OpenUsage-Setup-x64-v0.2.14.exe",
            "Must record matched versioned InstallerAssetName");

        // Precedence when both unversioned and versioned installer assets exist (unversioned listed first)
        var bothAssetsReleaseJson = """
            [
              {
                "tag_name": "windows-v0.2.14",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
                "body": "Dual release",
                "assets": [
                  {
                    "name": "OpenUsage-Setup-x64.exe",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe"
                  },
                  {
                    "name": "OpenUsage-Setup-x64-v0.2.14.exe",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64-v0.2.14.exe"
                  },
                  {
                    "name": "SHA256SUMS.txt",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt"
                  }
                ]
              }
            ]
            """;
        var bothAssetsRelease = WindowsUpdateService.ParseLatestWindowsRelease(bothAssetsReleaseJson);
        Check(bothAssetsRelease is not null
            && bothAssetsRelease.InstallerDownloadUrl == "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64-v0.2.14.exe"
            && bothAssetsRelease.InstallerAssetName == "OpenUsage-Setup-x64-v0.2.14.exe",
            "Must prefer versioned installer asset when both versioned and unversioned assets exist");

        // Unrelated portable .exe assets must not be matched as the installer
        var portableOnlyReleaseJson = """
            [
              {
                "tag_name": "windows-v0.2.14",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
                "body": "Portable only release",
                "assets": [
                  {
                    "name": "OpenUsage-windows-x64-v0.2.14.exe",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-windows-x64-v0.2.14.exe"
                  },
                  {
                    "name": "SHA256SUMS.txt",
                    "browser_download_url": "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt"
                  }
                ]
              }
            ]
            """;
        var portableOnlyRelease = WindowsUpdateService.ParseLatestWindowsRelease(portableOnlyReleaseJson);
        Check(portableOnlyRelease is not null
            && portableOnlyRelease.InstallerDownloadUrl is null
            && portableOnlyRelease.InstallerAssetName is null,
            "Must not match unrelated portable .exe assets as the installer");
    }

    private static void CheckRateLimitAndOfflineStates()
    {
        using var rateLimited403 = new WindowsUpdateService(
            new UpdateTestHandler(_ =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Forbidden);
                resp.Headers.Add("X-RateLimit-Remaining", "0");
                resp.Headers.Add("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds().ToString());
                return resp;
            }),
            currentVersion: "0.2.13");
        var res403 = rateLimited403.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(res403.Kind == UpdateCheckKind.RateLimited && res403.RateLimitResetAt.HasValue,
            "HTTP 403 with X-RateLimit-Remaining: 0 must report RateLimited");

        using var rateLimited429 = new WindowsUpdateService(
            new UpdateTestHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)),
            currentVersion: "0.2.13");
        var res429 = rateLimited429.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(res429.Kind == UpdateCheckKind.RateLimited, "HTTP 429 must report RateLimited");

        using var offline = new WindowsUpdateService(
            new UpdateTestHandler(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "dns")),
            currentVersion: "0.2.13");
        var resOffline = offline.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(resOffline.Kind == UpdateCheckKind.Offline, "HttpRequestException must report Offline");
    }

    private static void CheckTrustedHostAndRedirectEnforcement()
    {
        Check(WindowsUpdateService.IsTrustedUpdateUrl("https://api.github.com/repos/playertwo1/openusage/releases"), "api.github.com HTTPS must be trusted");
        Check(WindowsUpdateService.IsTrustedUpdateUrl("https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe"), "github.com HTTPS must be trusted");
        Check(WindowsUpdateService.IsTrustedUpdateUrl("https://objects.githubusercontent.com/some/asset"), "objects.githubusercontent.com HTTPS must be trusted");
        Check(WindowsUpdateService.IsTrustedUpdateUrl("https://release-assets.githubusercontent.com/some/asset"), "release-assets.githubusercontent.com HTTPS must be trusted");
        Check(!WindowsUpdateService.IsTrustedUpdateUrl("http://github.com/playertwo1/openusage/releases"), "HTTP must be rejected");
        Check(!WindowsUpdateService.IsTrustedUpdateUrl("https://evil.example.com/OpenUsage-Setup-x64.exe"), "Untrusted host must be rejected");
        Check(!WindowsUpdateService.IsTrustedUpdateUrl("https://github.com.evil.example/asset"), "Lookalike host must be rejected");

        // Redirect to untrusted host must be rejected before requesting the untrusted host.
        var untrustedHit = false;
        using var badRedirectService = new WindowsUpdateService(
            new UpdateTestHandler(req =>
            {
                if (req.RequestUri!.Host == "evil.example.com")
                {
                    untrustedHit = true;
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://evil.example.com/malicious.exe");
                return redirect;
            }),
            currentVersion: "0.2.13");
        var badRedirectResult = badRedirectService.CheckForUpdatesAsync().GetAwaiter().GetResult();
        Check(badRedirectResult.Kind == UpdateCheckKind.Error && !untrustedHit,
            "Redirect to untrusted host must fail without contacting untrusted host");
    }

    private static void CheckSha256VerificationAndSilentInstall(string directory)
    {
        // Multi-chunk payload (> 81920 bytes) to exercise streaming single-pass SHA-256 across multiple read buffers.
        var payload = new byte[200_000];
        for (var i = 0; i < payload.Length; i++)
            payload[i] = (byte)((i * 31 + 17) & 0xFF);
        var expectedHex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var wrongHex = new string('a', 64);

        Check(WindowsUpdateService.TryParseSha256Sums($"{expectedHex}  OpenUsage-Setup-x64.exe\n", "OpenUsage-Setup-x64.exe", out var parsedHash)
            && Convert.ToHexString(parsedHash).Equals(expectedHex, StringComparison.OrdinalIgnoreCase),
            "Must parse standard two-space SHA256SUMS.txt entry");
        Check(WindowsUpdateService.TryParseSha256Sums($"{expectedHex}  OpenUsage-Setup-x64-v0.2.14.exe\n", "OpenUsage-Setup-x64-v0.2.14.exe", out var versionedParsedHash)
            && Convert.ToHexString(versionedParsedHash).Equals(expectedHex, StringComparison.OrdinalIgnoreCase),
            "Must parse versioned installer SHA256SUMS.txt entry");
        Check(WindowsUpdateService.TryParseSha256Sums($"{expectedHex.ToUpperInvariant()} *./OpenUsage-Setup-x64.exe\r\n", "OpenUsage-Setup-x64.exe", out _),
            "Must parse uppercase binary-mode path-prefixed SHA256SUMS.txt entry");
        Check(!WindowsUpdateService.TryParseSha256Sums($"{expectedHex}  OpenUsage.exe\n", "OpenUsage-Setup-x64.exe", out _),
            "Must return false when target file is missing from SHA256SUMS.txt");

        var updatesDir = Path.Combine(directory, "updates-valid");
        Directory.CreateDirectory(updatesDir);
        var staleExePath = Path.Combine(updatesDir, "OpenUsage-Setup-x64-0.2.12.exe");
        var staleTmpPath = Path.Combine(updatesDir, "OpenUsage-Setup-x64-0.2.12.deadbeef.tmp");
        var unrelatedPath = Path.Combine(updatesDir, "keep.txt");
        File.WriteAllText(staleExePath, "stale installer");
        File.WriteAllText(staleTmpPath, "stale temp");
        File.WriteAllText(unrelatedPath, "keep");

        string? launchedPath = null;
        string? launchedArgs = null;
        var stages = new List<UpdateInstallStage>();
        var release = new UpdateRelease(
            "windows-v0.2.14",
            new SemVer(0, 2, 14),
            "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
            "Release notes",
            "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe",
            "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt");

        // 1. Valid match (with redirect to objects.githubusercontent.com), stale cleanup, stage order, and byte-exact payload
        using (var validService = new WindowsUpdateService(
            new UpdateTestHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{expectedHex}  OpenUsage-Setup-x64.exe\n") };
                if (req.RequestUri.Host == "github.com")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://objects.githubusercontent.com/release/OpenUsage-Setup-x64.exe");
                    return redirect;
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }),
            currentVersion: "0.2.13",
            updatesDirectory: updatesDir,
            launchInstaller: (path, args) => { launchedPath = path; launchedArgs = args; }))
        {
            var install = validService.DownloadAndInstallAsync(release, stages.Add).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.Launched, $"Valid checksum must launch installer, got {install.Kind}");
            Check(launchedPath is not null && File.Exists(launchedPath), "Verified installer file must exist when launched");
            Check(File.ReadAllBytes(launchedPath!).SequenceEqual(payload), "Downloaded installer bytes must match streamed payload");
            Check(launchedArgs == WindowsUpdateService.SilentInstallerArguments, $"Unexpected silent args: {launchedArgs}");
            Check(!File.Exists(staleExePath), "Stale OpenUsage-Setup-x64-*.exe installer must be pruned before download");
            Check(!File.Exists(staleTmpPath), "Stale .tmp file must be pruned before download");
            Check(File.Exists(unrelatedPath), "Unrelated files in updates directory must not be deleted");
            Check(Directory.GetFiles(updatesDir, "*.tmp").Length == 0, "No .tmp files should remain after verified move");
            Check(stages.SequenceEqual([
                UpdateInstallStage.DownloadingChecksums,
                UpdateInstallStage.DownloadingInstaller,
                UpdateInstallStage.VerifyingChecksum,
                UpdateInstallStage.LaunchingInstaller
            ]), $"Unexpected install stage order: {string.Join(", ", stages)}");

            // Direct startup cleanup must prune verified installer and any leftover .tmp while keeping unrelated files.
            var leftoverTmpPath = Path.Combine(updatesDir, "leftover.tmp");
            File.WriteAllText(leftoverTmpPath, "leftover");
            validService.CleanupOldFiles();
            Check(!File.Exists(launchedPath!), "CleanupOldFiles must prune old OpenUsage-Setup-x64-*.exe installers");
            Check(!File.Exists(leftoverTmpPath), "CleanupOldFiles must prune leftover .tmp files");
            Check(File.Exists(unrelatedPath), "CleanupOldFiles must preserve unrelated files");
        }

        // CleanupOldFiles on a non-existent directory must be a safe no-op.
        using (var missingDirService = new WindowsUpdateService(
            new UpdateTestHandler(_ => throw new Exception("Should not issue HTTP request during cleanup")),
            currentVersion: "0.2.13",
            updatesDirectory: Path.Combine(directory, "updates-nonexistent")))
        {
            missingDirService.CleanupOldFiles();
        }

        // 2. Checksum mismatch must delete temp file and refuse launch
        var mismatchDir = Path.Combine(directory, "updates-mismatch");
        var mismatchLaunched = false;
        var mismatchStages = new List<UpdateInstallStage>();
        using (var mismatchService = new WindowsUpdateService(
            new UpdateTestHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{wrongHex}  OpenUsage-Setup-x64.exe\n") };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }),
            currentVersion: "0.2.13",
            updatesDirectory: mismatchDir,
            launchInstaller: (_, _) => mismatchLaunched = true))
        {
            var install = mismatchService.DownloadAndInstallAsync(release, mismatchStages.Add).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.ChecksumMismatch, $"Expected ChecksumMismatch, got {install.Kind}");
            Check(!mismatchLaunched, "Installer must never launch on checksum mismatch");
            Check(Directory.GetFiles(mismatchDir).Length == 0, "Temporary installer file must be deleted on checksum mismatch");
            Check(mismatchStages.SequenceEqual([
                UpdateInstallStage.DownloadingChecksums,
                UpdateInstallStage.DownloadingInstaller,
                UpdateInstallStage.VerifyingChecksum
            ]), $"Unexpected mismatch stage order: {string.Join(", ", mismatchStages)}");
        }

        // 3. Missing entry in SHA256SUMS.txt must refuse download/launch
        var missingEntryLaunched = false;
        using (var missingEntryService = new WindowsUpdateService(
            new UpdateTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{expectedHex}  OtherFile.exe\n") }),
            currentVersion: "0.2.13",
            updatesDirectory: Path.Combine(directory, "updates-missing-entry"),
            launchInstaller: (_, _) => missingEntryLaunched = true))
        {
            var install = missingEntryService.DownloadAndInstallAsync(release).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.MissingChecksum && !missingEntryLaunched,
                "Missing SHA256SUMS entry must refuse launch");
        }

        // 4. Missing SHA256SUMS.txt asset URL must refuse launch
        var noSumsRelease = release with { ChecksumsDownloadUrl = null };
        using (var noSumsService = new WindowsUpdateService(
            new UpdateTestHandler(_ => throw new Exception("Should not issue HTTP request when checksum URL is missing")),
            currentVersion: "0.2.13",
            updatesDirectory: Path.Combine(directory, "updates-no-sums"),
            launchInstaller: (_, _) => throw new Exception("Should not launch without checksums")))
        {
            var install = noSumsService.DownloadAndInstallAsync(noSumsRelease).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.MissingChecksum, "Missing SHA256SUMS.txt asset must return MissingChecksum");
        }

        // 5. Versioned CI installer asset with matching SHA256SUMS.txt entry
        var versionedUpdatesDir = Path.Combine(directory, "updates-versioned");
        string? versionedLaunchedPath = null;
        var versionedRelease = new UpdateRelease(
            "windows-v0.2.14",
            new SemVer(0, 2, 14),
            "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
            "Release notes",
            "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64-v0.2.14.exe",
            "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt",
            InstallerAssetName: "OpenUsage-Setup-x64-v0.2.14.exe");

        using (var versionedService = new WindowsUpdateService(
            new UpdateTestHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $"{wrongHex}  OpenUsage-Setup-x64.exe\n{expectedHex}  OpenUsage-Setup-x64-v0.2.14.exe\n")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }),
            currentVersion: "0.2.13",
            updatesDirectory: versionedUpdatesDir,
            launchInstaller: (path, _) => versionedLaunchedPath = path))
        {
            var install = versionedService.DownloadAndInstallAsync(versionedRelease).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.Launched,
                $"Versioned installer checksum must match and launch, got {install.Kind}");
            Check(versionedLaunchedPath is not null && File.Exists(versionedLaunchedPath),
                "Verified versioned installer file must exist when launched");
        }

        // 6. Versioned installer URL with null InstallerAssetName falls back to URL filename segment
        var urlFallbackDir = Path.Combine(directory, "updates-versioned-url-fallback");
        var versionedReleaseWithoutAssetName = versionedRelease with { InstallerAssetName = null };
        using (var urlFallbackService = new WindowsUpdateService(
            new UpdateTestHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{expectedHex}  OpenUsage-Setup-x64-v0.2.14.exe\n")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            }),
            currentVersion: "0.2.13",
            updatesDirectory: urlFallbackDir,
            launchInstaller: (_, _) => { }))
        {
            var install = urlFallbackService.DownloadAndInstallAsync(versionedReleaseWithoutAssetName).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.Launched,
                $"Null InstallerAssetName must resolve filename from InstallerDownloadUrl, got {install.Kind}");
        }

        // 7. Versioned installer asset must fail with MissingChecksum if SHA256SUMS.txt only lists unversioned filename
        using (var versionedMissingSumService = new WindowsUpdateService(
            new UpdateTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{expectedHex}  OpenUsage-Setup-x64.exe\n")
            }),
            currentVersion: "0.2.13",
            updatesDirectory: Path.Combine(directory, "updates-versioned-missing-sum"),
            launchInstaller: (_, _) => throw new Exception("Should not launch when versioned checksum entry is missing")))
        {
            var install = versionedMissingSumService.DownloadAndInstallAsync(versionedRelease).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.MissingChecksum,
                $"Versioned asset without matching versioned SHA256SUMS entry must return MissingChecksum, got {install.Kind}");
        }
    }

    private static void CheckInstallerProcessTrackingAndDisposal(string directory)
    {
        var payload = Encoding.UTF8.GetBytes("fake-inno-setup-installer-binary-payload-v0.2.14");
        var expectedHex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var release = CreateSampleRelease();

        // 1. Null Process.Start return must throw and map to LaunchFailed.
        var threwOnNull = false;
        try
        {
            _ = WindowsUpdateService.LaunchInstallerProcess(
                "OpenUsage-Setup-x64.exe",
                WindowsUpdateService.SilentInstallerArguments,
                CancellationToken.None,
                _ => null);
        }
        catch (InvalidOperationException)
        {
            threwOnNull = true;
        }
        Check(threwOnNull, "LaunchInstallerProcess must throw InvalidOperationException when Process.Start returns null");

        using (var nullStartService = new WindowsUpdateService(
            CreateDownloadHandler(expectedHex, payload),
            currentVersion: "0.2.13",
            updatesDirectory: Path.Combine(directory, "updates-null-launch"),
            launchInstallerAsync: (path, args, ct) => WindowsUpdateService.LaunchInstallerProcess(path, args, ct, _ => null)))
        {
            var install = nullStartService.DownloadAndInstallAsync(release).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.LaunchFailed && install.InstallerExitTask is null,
                $"Null Process.Start must return LaunchFailed without an exit task, got {install.Kind}");
        }

        // 2. Exit code 0 and non-zero exit code must be observed and dispose the tracked Process handle.
        foreach (var expectedCode in new[] { 0, 5 })
        {
            Process? captured = null;
            bool? usedShellExecute = null;
            var exitTask = WindowsUpdateService.LaunchInstallerProcess(
                "cmd.exe",
                $"/c exit {expectedCode}",
                CancellationToken.None,
                psi =>
                {
                    usedShellExecute = psi.UseShellExecute;
                    captured = Process.Start(psi);
                    return captured;
                });

            var actualCode = exitTask.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            Check(usedShellExecute == false, "Installer launch must set UseShellExecute = false");
            Check(actualCode == expectedCode, $"Expected installer exit code {expectedCode}, got {actualCode}");
            Check(captured is not null && IsProcessDisposed(captured),
                $"Tracked Process handle must be disposed after exit code {expectedCode}");
        }

        // 3. Canceling the monitor token while the installer is still running must stop waiting and dispose the Process handle.
        Process? runningProcess = null;
        int? runningPid = null;
        using var cts = new CancellationTokenSource();
        try
        {
            var waitTask = WindowsUpdateService.LaunchInstallerProcess(
                "ping.exe",
                "-n 30 127.0.0.1",
                cts.Token,
                psi =>
                {
                    psi.CreateNoWindow = true;
                    runningProcess = Process.Start(psi);
                    runningPid = runningProcess?.Id;
                    return runningProcess;
                });

            cts.Cancel();
            var canceled = false;
            try
            {
                waitTask.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            Check(canceled, "Canceling lifetime token must cancel the installer exit wait");
            Check(runningProcess is not null && IsProcessDisposed(runningProcess),
                "Tracked Process handle must be disposed when exit monitoring is canceled");
        }
        finally
        {
            if (runningPid is { } pid)
            {
                try
                {
                    using var orphan = Process.GetProcessById(pid);
                    orphan.Kill(entireProcessTree: true);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
        }
    }

    private static void CheckStaleInstallerPruning(string directory)
    {
        var updatesDir = Path.Combine(directory, "updates-prune");
        Directory.CreateDirectory(updatesDir);

        var staleExeOld = Path.Combine(updatesDir, "OpenUsage-Setup-x64-0.2.12.exe");
        var staleExePrev = Path.Combine(updatesDir, "OpenUsage-Setup-x64-0.2.13.exe");
        var staleTmp = Path.Combine(updatesDir, "OpenUsage-Setup-x64-0.2.13.abcd.tmp");
        var unrelated = Path.Combine(updatesDir, "keep-me.txt");
        File.WriteAllText(staleExeOld, "old-installer");
        File.WriteAllText(staleExePrev, "prev-installer");
        File.WriteAllText(staleTmp, "temp-installer");
        File.WriteAllText(unrelated, "unrelated");

        var payload = Encoding.UTF8.GetBytes("fake-inno-setup-installer-binary-payload-v0.2.14");
        var expectedHex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var release = CreateSampleRelease();

        // 1. CheckForUpdatesAsync must prune stale OpenUsage-Setup-x64-*.exe and *.tmp files.
        using (var checkService = new WindowsUpdateService(
            new UpdateTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            }),
            currentVersion: "0.2.14",
            updatesDirectory: updatesDir))
        {
            var check = checkService.CheckForUpdatesAsync().GetAwaiter().GetResult();
            Check(check.Kind == UpdateCheckKind.UpToDate, $"Expected UpToDate, got {check.Kind}");
            Check(!File.Exists(staleExeOld) && !File.Exists(staleExePrev),
                "CheckForUpdatesAsync must prune stale OpenUsage-Setup-x64-*.exe files");
            Check(!File.Exists(staleTmp), "CheckForUpdatesAsync must prune stale *.tmp files");
            Check(File.Exists(unrelated), "CleanupOldFiles must not delete unrelated files");
        }

        // 2. DownloadAndInstallAsync must prune prior OpenUsage-Setup-x64-*.exe before saving the new installer.
        File.WriteAllText(staleExePrev, "prev-installer-again");
        File.WriteAllText(staleTmp, "temp-installer-again");
        using (var downloadService = new WindowsUpdateService(
            CreateDownloadHandler(expectedHex, payload),
            currentVersion: "0.2.13",
            updatesDirectory: updatesDir,
            launchInstaller: (_, _) => { }))
        {
            var install = downloadService.DownloadAndInstallAsync(release).GetAwaiter().GetResult();
            Check(install.Kind == UpdateInstallKind.Launched, $"Expected Launched, got {install.Kind}");
            Check(!File.Exists(staleExePrev) && !File.Exists(staleTmp),
                "DownloadAndInstallAsync must prune prior installer binaries and temp files");
            Check(install.InstallerPath is not null && File.Exists(install.InstallerPath),
                "Newly downloaded installer must remain on disk for launch");
            Check(File.Exists(unrelated), "Download cleanup must preserve unrelated files");
        }
    }

    private static void CheckMainFormInstallerRecoveryOnSta(string directory)
    {
        var payload = Encoding.UTF8.GetBytes("fake-inno-setup-installer-binary-payload-v0.2.14");
        var expectedHex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var release = CreateSampleRelease();

        StaSyncContext.RunAsync(async () =>
        {
            // 1. Non-zero early exit transitions LaunchingInstaller -> LaunchFailed and unlocks controls.
            {
                var store = new AccountStore(Path.Combine(directory, "mainform-nonzero"));
                store.Edit(s => s.Display.Language = AppLanguage.En);
                using var api = CreateNoopApi();
                var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var exitTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var service = new WindowsUpdateService(
                    CreateDownloadHandler(expectedHex, payload),
                    currentVersion: "0.2.13",
                    updatesDirectory: Path.Combine(directory, "mainform-nonzero-updates"),
                    launchInstallerAsync: (_, _, _) =>
                    {
                        launched.TrySetResult();
                        return exitTcs.Task;
                    });
                using var form = new MainForm(store, api, background: true, updateService: service, isInstalledCopy: true, installerExitTimeout: TimeSpan.FromSeconds(5));
                form.Shell.Navigate("Settings", SettingsTab.Updates);
                form.Shell.Measure(new System.Windows.Size(440, 900));
                form.Shell.Arrange(new Rect(0, 0, 440, 900));
                form.Shell.UpdateLayout();

                var installTask = form.InstallUpdateAsync(release);
                await launched.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(form.UpdateUiState.Status == UpdateUiStatus.LaunchingInstaller && form.UpdateUiState.IsBusy,
                    "Form must enter busy LaunchingInstaller state while installer is running");

                var checkButton = Descendants(form.Shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Check for Updates");
                var installButton = Descendants(form.Shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Install Update");
                Check(!checkButton.IsEnabled && !installButton.IsEnabled,
                    "Update controls must be disabled while LaunchingInstaller");

                exitTcs.TrySetResult(1);
                await installTask;
                Check(form.UpdateUiState.Status == UpdateUiStatus.LaunchFailed && !form.UpdateUiState.IsBusy,
                    $"Non-zero installer exit must recover to LaunchFailed, got {form.UpdateUiState.Status}");
                Check(checkButton.IsEnabled && installButton.IsEnabled,
                    "Update controls must re-enable after non-zero installer exit recovery");
            }

            // 2. Exit code 0 without closing the app transitions LaunchingInstaller -> UpdateAvailable and unlocks controls.
            {
                var store = new AccountStore(Path.Combine(directory, "mainform-zero"));
                store.Edit(s => s.Display.Language = AppLanguage.En);
                using var api = CreateNoopApi();
                var exitTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var service = new WindowsUpdateService(
                    CreateDownloadHandler(expectedHex, payload),
                    currentVersion: "0.2.13",
                    updatesDirectory: Path.Combine(directory, "mainform-zero-updates"),
                    launchInstallerAsync: (_, _, _) => exitTcs.Task);
                using var form = new MainForm(store, api, background: true, updateService: service, isInstalledCopy: true, installerExitTimeout: TimeSpan.FromSeconds(5));
                form.Shell.Navigate("Settings", SettingsTab.Updates);
                form.Shell.Measure(new System.Windows.Size(440, 900));
                form.Shell.Arrange(new Rect(0, 0, 440, 900));
                form.Shell.UpdateLayout();

                exitTcs.TrySetResult(0);
                await form.InstallUpdateAsync(release);
                Check(form.UpdateUiState.Status == UpdateUiStatus.UpdateAvailable && !form.UpdateUiState.IsBusy,
                    $"Zero exit without app shutdown must recover to UpdateAvailable, got {form.UpdateUiState.Status}");
                var checkButton = Descendants(form.Shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Check for Updates");
                var installButton = Descendants(form.Shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Install Update");
                Check(checkButton.IsEnabled && installButton.IsEnabled,
                    "Update controls must re-enable after exit code 0 recovery");
            }

            // 3. Stalled installer expires bounded timeout -> recovers to LaunchFailed and unlocks controls.
            {
                var store = new AccountStore(Path.Combine(directory, "mainform-timeout"));
                store.Edit(s => s.Display.Language = AppLanguage.En);
                using var api = CreateNoopApi();
                var neverExits = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var service = new WindowsUpdateService(
                    CreateDownloadHandler(expectedHex, payload),
                    currentVersion: "0.2.13",
                    updatesDirectory: Path.Combine(directory, "mainform-timeout-updates"),
                    launchInstallerAsync: (_, _, _) => neverExits.Task);
                using var form = new MainForm(store, api, background: true, updateService: service, isInstalledCopy: true, installerExitTimeout: TimeSpan.FromMilliseconds(80));
                form.Shell.Navigate("Settings", SettingsTab.Updates);
                form.Shell.Measure(new System.Windows.Size(440, 900));
                form.Shell.Arrange(new Rect(0, 0, 440, 900));
                form.Shell.UpdateLayout();

                await form.InstallUpdateAsync(release);
                Check(form.UpdateUiState.Status == UpdateUiStatus.LaunchFailed && !form.UpdateUiState.IsBusy,
                    $"Timed-out installer must recover to LaunchFailed, got {form.UpdateUiState.Status}");
                var checkButton = Descendants(form.Shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Check for Updates");
                var installButton = Descendants(form.Shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Install Update");
                Check(checkButton.IsEnabled && installButton.IsEnabled,
                    "Update controls must re-enable after timeout recovery");
            }

            // 4. Disposing MainForm while waiting cancels lifetime token cleanly without touching disposed UI.
            {
                var store = new AccountStore(Path.Combine(directory, "mainform-dispose"));
                store.Edit(s => s.Display.Language = AppLanguage.En);
                using var api = CreateNoopApi();
                var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var ctCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var service = new WindowsUpdateService(
                    CreateDownloadHandler(expectedHex, payload),
                    currentVersion: "0.2.13",
                    updatesDirectory: Path.Combine(directory, "mainform-dispose-updates"),
                    launchInstallerAsync: (_, _, ct) =>
                    {
                        launched.TrySetResult();
                        return WaitUntilCanceledAsync(ct, () => ctCanceled.TrySetResult());
                    });
                var form = new MainForm(store, api, background: true, updateService: service, isInstalledCopy: true, installerExitTimeout: TimeSpan.FromSeconds(30));
                var installTask = form.InstallUpdateAsync(release);
                await launched.Task.WaitAsync(TimeSpan.FromSeconds(5));
                form.Dispose();
                await installTask.WaitAsync(TimeSpan.FromSeconds(5));
                await ctCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(ctCanceled.Task.IsCompletedSuccessfully, "Disposing MainForm must cancel installer monitoring token");
            }
        }).GetAwaiter().GetResult();
    }

    private static async Task<int> WaitUntilCanceledAsync(CancellationToken ct, Action onCanceled)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        }
        catch (OperationCanceledException)
        {
            onCanceled();
            throw;
        }
    }

    private static bool IsProcessDisposed(Process process)
    {
        try
        {
            _ = process.HasExited;
            return false;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            return true;
        }
    }

    private static UpdateRelease CreateSampleRelease() => new(
        "windows-v0.2.14",
        new SemVer(0, 2, 14),
        "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
        "Release notes",
        "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe",
        "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt");

    private static UpdateTestHandler CreateDownloadHandler(string expectedHex, byte[] payload) => new(req =>
    {
        if (req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{expectedHex}  OpenUsage-Setup-x64.exe\n") };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
    });

    private static Api CreateNoopApi() => new(new UpdateTestHandler(_ =>
        new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }));

    private static void CheckInstalledVsPortableDetection()
    {
        Check(!WindowsIntegration.IsInstalledViaInnoSetup(uninstallKeyExists: false, null, @"C:\Users\alice\Downloads\OpenUsage.exe"),
            "Missing Inno Setup uninstall registry key must be detected as portable");
        Check(WindowsIntegration.IsInstalledViaInnoSetup(uninstallKeyExists: true, @"C:\Users\alice\AppData\Local\Programs\OpenUsage\", @"C:\Users\alice\AppData\Local\Programs\OpenUsage\OpenUsage.exe"),
            "Matching InstallLocation and process directory must be detected as installed");
        Check(!WindowsIntegration.IsInstalledViaInnoSetup(uninstallKeyExists: true, @"C:\Users\alice\AppData\Local\Programs\OpenUsage\", @"C:\Users\alice\Downloads\OpenUsage.exe"),
            "Portable exe running outside InstallLocation must be detected as portable");
        Check(WindowsIntegration.IsInstalledViaInnoSetup(uninstallKeyExists: true, null, @"C:\Users\alice\AppData\Local\Programs\OpenUsage\OpenUsage.exe"),
            "Existing uninstall key without InstallLocation value must be detected as installed");
    }

    private static void CheckStorePersistence(string directory)
    {
        var storeDir = Path.Combine(directory, "updates-store");
        var store = new AccountStore(storeDir);
        Check(store.State.Updates.AutoCheck, "AutoCheck must default to true");
        Check(store.State.Updates.LastCheckedAt is null && store.State.Updates.SnoozedTag is null,
            "LastCheckedAt and SnoozedTag must default to null");

        var checkedAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        store.Edit(s =>
        {
            s.Updates.AutoCheck = false;
            s.Updates.LastCheckedAt = checkedAt;
            s.Updates.SnoozedTag = "windows-v0.2.14";
        });

        var reloaded = new AccountStore(storeDir);
        Check(!reloaded.State.Updates.AutoCheck, "AutoCheck=false must persist across restarts");
        Check(reloaded.State.Updates.LastCheckedAt == checkedAt, "LastCheckedAt must persist across restarts");
        Check(reloaded.State.Updates.SnoozedTag == "windows-v0.2.14", "SnoozedTag must persist across restarts");
    }

    private static void CheckUpdateUiOnSta(string directory)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckUpdateUi(Path.Combine(directory, "updates-ui")); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    private static void CheckUpdateUi(string directory)
    {
        var store = new AccountStore(directory);
        store.Edit(s => s.Display.Language = AppLanguage.En);
        var shell = new ShellView(store, launchAtLogin: false);

        var release = new UpdateRelease(
            "windows-v0.2.14",
            new SemVer(0, 2, 14),
            "https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14",
            "- In-app updater\n- Checksum verification",
            "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe",
            "https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/SHA256SUMS.txt");

        // Installed copy: clicking Update on the banner opens Settings directly on the Updates tab with Install Update visible at top.
        shell.SetUpdateState(new UpdateUiState(UpdateUiStatus.UpdateAvailable, "0.2.13", IsInstalledCopy: true, release));
        shell.Measure(new System.Windows.Size(440, 900));
        shell.UpdateLayout();
        var bannerUpdateButton = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Update");
        bannerUpdateButton.RaiseEvent(new RoutedEventArgs(C.Button.ClickEvent));
        shell.Measure(new System.Windows.Size(440, 900));
        shell.UpdateLayout();

        Check(shell.CurrentSettingsTab == SettingsTab.Updates, "Clicking Update on the banner must open Settings directly on the Updates tab");
        var updatesScroll = Descendants(shell).OfType<C.ScrollViewer>().First();
        Check(updatesScroll.VerticalOffset == 0, "Updates tab must start at the top with zero vertical scrolling");
        var texts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(texts.Contains("Updates"), "Settings must render Updates group in English");
        Check(texts.Contains("v0.2.13"), "Settings must display current version");
        Check(texts.Contains("Update Available"), "Banner must render Update Available title");
        Check(texts.Any(t => t.Contains("In-app updater", StringComparison.Ordinal)), "Settings must render release notes preview");

        var autoToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Check Automatically");
        Check(autoToggle.IsChecked == true, "Check Automatically toggle must start checked");
        autoToggle.IsChecked = false;
        Check(!new AccountStore(directory).State.Updates.AutoCheck, "Toggling Check Automatically must persist in accounts.dat");

        var installButton = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Install Update");
        Check(installButton.Visibility == Visibility.Visible, "Install Update button must be visible for installed copy");

        // Snooze banner
        var snoozeButton = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Snooze update notice for OpenUsage 0.2.14");
        snoozeButton.RaiseEvent(new RoutedEventArgs(C.Button.ClickEvent));
        Check(new AccountStore(directory).State.Updates.SnoozedTag == "windows-v0.2.14", "Clicking Later must persist SnoozedTag");

        // Portable copy: offers Open Release Page instead of Install Update
        string? openedUrl = null;
        shell.OpenReleasePageRequested += url => openedUrl = url;
        store.Edit(s => s.Updates.SnoozedTag = null);
        shell.SetUpdateState(new UpdateUiState(UpdateUiStatus.UpdateAvailable, "0.2.13", IsInstalledCopy: false, release));
        shell.Measure(new System.Windows.Size(440, 900));
        shell.UpdateLayout();
        var portableInstall = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Install Update");
        Check(portableInstall.Visibility == Visibility.Collapsed, "Portable copy must hide Install Update button");
        var openReleaseButton = Descendants(shell).OfType<C.Button>().First(b => AutomationProperties.GetName(b) == "Open Release Page" && b.Visibility == Visibility.Visible);
        openReleaseButton.RaiseEvent(new RoutedEventArgs(C.Button.ClickEvent));
        Check(openedUrl == release.ReleaseUrl, "Portable Open Release Page button must open release URL");

        // Portuguese localization preserves the active Updates tab on in-page reload
        store.Edit(s => s.Display.Language = AppLanguage.PtBr);
        shell.Navigate("Settings");
        shell.Measure(new System.Windows.Size(440, 900));
        shell.UpdateLayout();
        Check(shell.CurrentSettingsTab == SettingsTab.Updates, "Reloading Settings must preserve the active Updates tab");
        var ptTexts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(ptTexts.Contains("Atualizações"), "Settings must render Atualizações group in pt-BR");
        Check(ptTexts.Contains("Verificar automaticamente"), "Settings must render Verificar automaticamente in pt-BR");

        // Tray Check for Updates menu item routes directly to the Updates tab
        var trayStore = new AccountStore(Path.Combine(directory, "tray-updates"));
        trayStore.Edit(s => s.Display.Language = AppLanguage.En);
        using var trayUpdateService = new WindowsUpdateService(
            new UpdateTestHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            }),
            currentVersion: "0.2.14");
        using var api = new Api();
        using var form = new MainForm(trayStore, api, background: true, updateService: trayUpdateService, isInstalledCopy: true);
        form.Render();
        var checkUpdatesItem = form.TrayMenu.Items.OfType<System.Windows.Forms.ToolStripItem>()
            .Single(item => item.Text == AppStrings.Get("Main.Tray.CheckForUpdates", trayStore.State.Display));
        checkUpdatesItem.PerformClick();
        var formShell = (ShellView)form.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
        Check(formShell.CurrentSettingsTab == SettingsTab.Updates, "Tray Check for Updates must navigate directly to the Updates tab");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class UpdateTestHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private sealed class StaSyncContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try { queue.Add((d, state)); }
            catch (InvalidOperationException) when (queue.IsAddingCompleted) { }
        }

        public static Task RunAsync(Func<Task> body)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var ctx = new StaSyncContext();
                SetSynchronizationContext(ctx);
                Task task;
                try { task = body(); }
                catch (Exception ex) { tcs.SetException(ex); return; }
                task.ContinueWith(_ => ctx.queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (callback, state) in ctx.queue.GetConsumingEnumerable())
                    callback(state);
                try { task.GetAwaiter().GetResult(); tcs.SetResult(); }
                catch (Exception ex) { tcs.SetException(ex); }
            })
            { IsBackground = true, Name = "UpdateChecksSta" };
            if (OperatingSystem.IsWindows())
                thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }
    }
}
