using System.Text.Json.Nodes;
using OpenUsage.Cli;
using CliApp = OpenUsage.Cli.Program;

var tempDir = Path.Combine(Path.GetTempPath(), "OpenUsage-Cli-Tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempDir);

try
{
    void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("CLI: " + message);
    }

    // 1. Argument parsing
    var emptyArgs = CliArguments.Parse([]);
    Check(emptyArgs.ProviderId is null && !emptyArgs.ShowHelp && !emptyArgs.ShowVersion, "Empty args");

    var helpArgs = CliArguments.Parse(["--help"]);
    Check(helpArgs.ShowHelp, "--help flag");

    var shortHelpArgs = CliArguments.Parse(["-h"]);
    Check(shortHelpArgs.ShowHelp, "-h flag");

    var versionArgs = CliArguments.Parse(["--version"]);
    Check(versionArgs.ShowVersion, "--version flag");

    var shortVersionArgs = CliArguments.Parse(["-v"]);
    Check(shortVersionArgs.ShowVersion, "-v flag");

    var providerArgs = CliArguments.Parse(["Codex@1A2B3C4D"]);
    Check(providerArgs.ProviderId == "codex@1a2b3c4d", "Provider argument must normalize to lowercase");

    // 2. Invalid flags / multiple positional arguments -> exit code 2
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["--bogus"], stdout, stderr);
        Check(code == 2, "Unknown option must return exit code 2");
        Check(stdout.ToString().Length == 0, "Unknown option must not write to stdout");
        Check(stderr.ToString().Contains("Unknown option: --bogus"), "Unknown option must explain error on stderr");
    }

    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["claude", "codex"], stdout, stderr);
        Check(code == 2, "Multiple providers must return exit code 2");
        Check(stderr.ToString().Contains("Only one provider"), "Multiple providers must report usage error");
    }

    // 3. Help and version output -> exit code 0
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["--help"], stdout, stderr);
        var help = stdout.ToString();
        Check(code == 0 && help.Contains("Usage: openusage [--refresh] [--format <text|json>] [--pretty] [provider]") && stderr.ToString().Length == 0, "--help output");
        Check(help.Contains("--format <text|json>") && help.Contains("--pretty"), "--help must document --format and --pretty");
    }

    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["-v"], stdout, stderr);
        Check(code == 0 && stdout.ToString().Trim().StartsWith("openusage ", StringComparison.Ordinal) && stderr.ToString().Length == 0, "-v output");
    }

    // 4. Missing cache file -> prints empty envelope + stderr hint + exit code 4
    var missingCache = Path.Combine(tempDir, "does-not-exist.json");
    var readNow = DateTimeOffset.Parse("2026-07-13T01:40:00.000Z");
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([], stdout, stderr, missingCache, readNow);
        Check(code == 4, "Missing cache must exit with code 4");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", "Empty envelope must carry schema");
        Check(doc["generatedAt"]?.GetValue<string>() == "2026-07-13T01:40:00.000Z", "Empty envelope must carry generatedAt");
        Check(doc["providers"]!.AsObject().Count == 0, "Empty envelope must have empty providers");
        Check(doc["errors"]!.AsArray().Count == 0, "Empty envelope must have empty errors");
        Check(stderr.ToString().Contains("nothing fetched yet"), "Missing cache must print hint to stderr");
    }

    // 5. Known kind with missing cache -> exit code 4; unknown kind -> exit code 2
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["claude"], stdout, stderr, missingCache, readNow);
        Check(code == 4, "Known provider kind with no cached snapshot must exit with code 4");
        Check(JsonNode.Parse(stdout.ToString())!["providers"]!.AsObject().Count == 0, "Must print empty envelope");
    }

    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["notaprovider"], stdout, stderr, missingCache, readNow);
        Check(code == 2, "Unknown provider must exit with code 2");
        Check(stdout.ToString().Length == 0, "Unknown provider must not print envelope to stdout");
        Check(stderr.ToString().Contains("Unknown provider: notaprovider"), "Unknown provider error message");
    }

    // 5b. Valid account ID with missing cache -> exit code 4; malformed account IDs -> exit code 2
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["codex@1a2b3c4d"], stdout, stderr, missingCache, readNow);
        Check(code == 4, "Valid account ID with missing cache must exit with code 4");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", "Empty envelope must carry schema for valid account ID");
        Check(doc["providers"]!.AsObject().Count == 0, "Empty envelope must have empty providers for valid account ID");
        Check(stderr.ToString().Contains("nothing fetched yet"), "Valid account ID with missing cache must print hint to stderr");
    }

    foreach (var malformed in new[] { "codex@", "@1a2b3c4d", "codex@a@b", "notaprovider@1a2b3c4d" })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([malformed], stdout, stderr, missingCache, readNow);
        Check(code == 2, $"Malformed account ID '{malformed}' must exit with code 2 on missing cache");
        Check(stdout.ToString().Length == 0, $"Malformed account ID '{malformed}' must not print envelope");
    }

    // 5c. Corrupt cache files -> valid empty JSON envelope + recovery hint + exit code 5
    foreach (var (name, content) in new[]
    {
        ("truncated.json", "{\"schema\":\"openusage.limits.v1\",\"providers\":{"),
        ("non-object-root.json", "[1, 2, 3]"),
        ("non-object-providers.json", "{\"schema\":\"openusage.limits.v1\",\"providers\":[]}")
    })
    {
        var corruptPath = Path.Combine(tempDir, name);
        File.WriteAllText(corruptPath, content);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([], stdout, stderr, corruptPath, readNow);
        Check(code == 5, $"Corrupt cache ({name}) must exit with code 5");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", $"Corrupt cache ({name}) must print valid empty envelope");
        Check(doc["providers"]!.AsObject().Count == 0, $"Corrupt cache ({name}) must have empty providers");
        Check(stderr.ToString().Contains("corrupt", StringComparison.OrdinalIgnoreCase), $"Corrupt cache ({name}) must write recovery hint to stderr");
        Check(!stderr.ToString().Contains("JsonException", StringComparison.OrdinalIgnoreCase), $"Corrupt cache ({name}) must not leak raw JsonException");

        // Malformed filter against corrupt cache must still exit 2.
        var badOut = new StringWriter();
        var badErr = new StringWriter();
        Check(CliApp.Run(["codex@"], badOut, badErr, corruptPath, readNow) == 2 && badOut.ToString().Length == 0,
            $"Malformed filter on corrupt cache ({name}) must exit 2");
    }

    // Help text documents exit code 5
    Check(CliApp.HelpText.Contains("5 corrupt or unreadable cache", StringComparison.Ordinal), "HelpText must document exit code 5");

    // 6. Populated cache: filtering, order preservation, and live staleness recomputation
    var cachePath = Path.Combine(tempDir, "limits-cache.json");
    File.WriteAllText(cachePath, """
        {
          "schema": "openusage.limits.v1",
          "generatedAt": "2026-07-13T01:40:00.000Z",
          "providers": {
            "codex@1a2b3c4d": {
              "displayName": "ChatGPT",
              "plan": "Pro 200",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {
                "session": {
                  "kind": "consumption",
                  "unit": "percent",
                  "used": 42,
                  "limit": 100,
                  "remaining": 58,
                  "utilization": 0.42
                }
              }
            },
            "claude@aaaa1111": {
              "displayName": "Claude",
              "plan": "Max 5x",
              "fetchedAt": "2026-07-13T01:30:00.000Z",
              "expiresAt": "2026-07-13T01:35:00.000Z",
              "stale": false,
              "resources": {
                "session": {
                  "kind": "consumption",
                  "unit": "percent",
                  "used": 10,
                  "limit": 100,
                  "remaining": 90,
                  "utilization": 0.1
                }
              }
            },
            "codex@deadbeef": {
              "displayName": "ChatGPT",
              "plan": "Plus",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {}
            }
          },
          "errors": []
        }
        """);

    // 6a. All providers: order preserved, staleness recomputed at readNow (01:40:00Z)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([], stdout, stderr, cachePath, readNow);
        Check(code == 0 && stderr.ToString().Length == 0, "Populated cache must exit 0 with empty stderr");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        var providers = doc["providers"]!.AsObject();
        var keys = providers.Select(kv => kv.Key).ToArray();
        Check(keys.SequenceEqual(["codex@1a2b3c4d", "claude@aaaa1111", "codex@deadbeef"]), "Provider order must be preserved");
        Check(providers["codex@1a2b3c4d"]!["stale"]?.GetValue<bool>() == false, "Fresh provider must stay stale=false");
        Check(providers["claude@aaaa1111"]!["stale"]?.GetValue<bool>() == true, "Expired provider must flip to stale=true at read time");
    }

    // 6b. Filter by kind -> returns all matching accounts in order
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["codex"], stdout, stderr, cachePath, readNow);
        Check(code == 0, "Kind filter must exit 0");
        var providers = JsonNode.Parse(stdout.ToString())!["providers"]!.AsObject();
        Check(providers.Select(kv => kv.Key).SequenceEqual(["codex@1a2b3c4d", "codex@deadbeef"]), "Kind filter must return both codex accounts in order");
    }

    // 6c. Filter by exact account ID -> returns single account
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["codex@1a2b3c4d"], stdout, stderr, cachePath, readNow);
        Check(code == 0, "Exact ID filter must exit 0");
        var providers = JsonNode.Parse(stdout.ToString())!["providers"]!.AsObject();
        Check(providers.Select(kv => kv.Key).SequenceEqual(["codex@1a2b3c4d"]), "Exact ID filter must return only requested account");
    }

    // 6d. Read later when all providers are expired -> all stale=true
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var later = DateTimeOffset.Parse("2026-07-13T02:00:00.000Z");
        var code = CliApp.Run(["codex@1a2b3c4d"], stdout, stderr, cachePath, later);
        Check(code == 0, "Stale cache must still exit 0");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["generatedAt"]?.GetValue<string>() == "2026-07-13T02:00:00.000Z", "generatedAt must reflect read time");
        Check(doc["providers"]!["codex@1a2b3c4d"]!["stale"]?.GetValue<bool>() == true, "Provider must become stale once expiresAt passes");
    }

    // 6e. Filter by unknown exact ID -> exit 2
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["codex@00000000"], stdout, stderr, cachePath, readNow);
        Check(code == 2, "Unknown account ID must exit 2");
    }

    // 6f. Amp and Capy filters across missing, corrupt, and populated caches
    foreach (var filter in new[] { "amp", "capy", "amp@1a2b3c4d", "capy@deadbeef" })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([filter], stdout, stderr, missingCache, readNow);
        Check(code == 4, $"Filter '{filter}' with missing cache must exit 4");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", $"Filter '{filter}' missing cache must print valid envelope");
        Check(doc["providers"]!.AsObject().Count == 0, $"Filter '{filter}' missing cache must have empty providers");
    }

    foreach (var malformed in new[] { "amp@", "capy@a@b", "notaprovider@1a2b3c4d" })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([malformed], stdout, stderr, missingCache, readNow);
        Check(code == 2 && stdout.ToString().Length == 0, $"Malformed filter '{malformed}' on missing cache must exit 2");
    }

    var corruptAmpCapyPath = Path.Combine(tempDir, "corrupt-amp-capy.json");
    File.WriteAllText(corruptAmpCapyPath, "{\"schema\":\"openusage.limits.v1\",\"providers\":{");
    foreach (var filter in new[] { "amp", "capy", "amp@1a2b3c4d", "capy@deadbeef" })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([filter], stdout, stderr, corruptAmpCapyPath, readNow);
        Check(code == 5, $"Filter '{filter}' with corrupt cache must exit 5");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", $"Filter '{filter}' corrupt cache must print valid envelope");
        Check(doc["providers"]!.AsObject().Count == 0, $"Filter '{filter}' corrupt cache must have empty providers");
    }

    foreach (var malformed in new[] { "amp@", "capy@a@b", "notaprovider@1a2b3c4d" })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([malformed], stdout, stderr, corruptAmpCapyPath, readNow);
        Check(code == 2 && stdout.ToString().Length == 0, $"Malformed filter '{malformed}' on corrupt cache must exit 2");
    }

    // Known kinds amp/capy missing from a populated cache -> exit 4 (not exit 2)
    foreach (var kind in new[] { "amp", "capy" })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([kind], stdout, stderr, cachePath, readNow);
        Check(code == 4, $"Known kind '{kind}' absent from populated cache must exit 4");
        Check(JsonNode.Parse(stdout.ToString())!["providers"]!.AsObject().Count == 0, $"Absent '{kind}' must print empty providers");
    }

    var ampCapyCachePath = Path.Combine(tempDir, "limits-cache-amp-capy.json");
    File.WriteAllText(ampCapyCachePath, """
        {
          "schema": "openusage.limits.v1",
          "generatedAt": "2026-07-13T01:40:00.000Z",
          "providers": {
            "amp@1a2b3c4d": {
              "displayName": "Amp",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {}
            },
            "capy@deadbeef": {
              "displayName": "Capy",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {}
            }
          },
          "errors": []
        }
        """);

    foreach (var (filter, expectedKey) in new[]
    {
        ("amp", "amp@1a2b3c4d"),
        ("amp@1a2b3c4d", "amp@1a2b3c4d"),
        ("capy", "capy@deadbeef"),
        ("capy@deadbeef", "capy@deadbeef")
    })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([filter], stdout, stderr, ampCapyCachePath, readNow);
        Check(code == 0 && stderr.ToString().Length == 0, $"Populated cache filter '{filter}' must exit 0");
        var providers = JsonNode.Parse(stdout.ToString())!["providers"]!.AsObject();
        Check(providers.Select(kv => kv.Key).SequenceEqual([expectedKey]), $"Populated cache filter '{filter}' must return '{expectedKey}'");
    }

    // 6g. Non-string expiresAt values mark only the affected entry stale without crashing
    var malformedExpiresPath = Path.Combine(tempDir, "limits-cache-malformed-expires.json");
    File.WriteAllText(malformedExpiresPath, """
        {
          "schema": "openusage.limits.v1",
          "generatedAt": "2026-07-13T01:40:00.000Z",
          "providers": {
            "codex@valid001": {
              "displayName": "ChatGPT",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {}
            },
            "amp@num00001": {
              "displayName": "Amp",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": 1783907070,
              "stale": false,
              "resources": {}
            },
            "capy@bool0001": {
              "displayName": "Capy",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": false,
              "stale": false,
              "resources": {}
            },
            "claude@obj00001": {
              "displayName": "Claude",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": { "at": "2026-07-13T01:44:30.000Z" },
              "stale": false,
              "resources": {}
            },
            "cursor@arr00001": {
              "displayName": "Cursor",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": ["2026-07-13T01:44:30.000Z"],
              "stale": false,
              "resources": {}
            }
          },
          "errors": []
        }
        """);

    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([], stdout, stderr, malformedExpiresPath, readNow);
        Check(code == 0 && stderr.ToString().Length == 0, "Non-string expiresAt must return exit 0 with empty stderr");
        var doc = JsonNode.Parse(stdout.ToString())!.AsObject();
        Check(doc["schema"]?.GetValue<string>() == "openusage.limits.v1", "Non-string expiresAt must emit valid envelope");
        var providers = doc["providers"]!.AsObject();
        Check(providers["codex@valid001"]!["stale"]?.GetValue<bool>() == false, "Valid sibling provider must stay stale=false");
        Check(providers["amp@num00001"]!["stale"]?.GetValue<bool>() == true, "Numeric expiresAt must mark entry stale=true");
        Check(providers["capy@bool0001"]!["stale"]?.GetValue<bool>() == true, "Boolean expiresAt must mark entry stale=true");
        Check(providers["claude@obj00001"]!["stale"]?.GetValue<bool>() == true, "Object expiresAt must mark entry stale=true");
        Check(providers["cursor@arr00001"]!["stale"]?.GetValue<bool>() == true, "Array expiresAt must mark entry stale=true");
    }

    // 7. --refresh
    Check(CliArguments.Parse(["--refresh"]) is { Refresh: true, ProviderId: null }, "--refresh parsing");
    {
        var a = CliArguments.Parse(["--refresh", "Codex"]);
        Check(a.Refresh && a.ProviderId == "codex", "--refresh codex parsing");
    }
    Check(!CliArguments.Parse(["codex"]).Refresh, "Refresh defaults to false");

    // 7b. Pipe absent -> exit 3
    var pipeEnv = CliApp.RefreshPipeEnvVar;
    Environment.SetEnvironmentVariable(pipeEnv, "OpenUsage.Tests.Missing." + Guid.NewGuid().ToString("N"));
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["--refresh"], stdout, stderr, missingCache, readNow);
        Check(code == 3, "Missing pipe must exit 3");
        Check(stderr.ToString().Contains("not running"), "Missing pipe must explain on stderr");
    }

    // 7c. Real roundtrip with a fake server
    async Task<(int Code, string Received, string Out)> Roundtrip(string reply, string[] args, string cache)
    {
        var name = "OpenUsage.Tests." + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(pipeEnv, name);
        using var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1);
        var received = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            var sb = new System.Text.StringBuilder();
            var b = new byte[1];
            while (await server.ReadAsync(b) > 0 && b[0] != (byte)'\n') sb.Append((char)b[0]);
            var r = System.Text.Encoding.UTF8.GetBytes(reply + "\n");
            await server.WriteAsync(r);
            await server.FlushAsync();
            return sb.ToString();
        });
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await Task.Run(() => CliApp.Run(args, stdout, stderr, cache, readNow));
        return (code, await received, stdout.ToString() + stderr.ToString());
    }

    {
        var r = await Roundtrip("OK", ["--refresh"], missingCache);
        Check(r.Received == "refresh", "Roundtrip must send 'refresh'");
        Check(r.Code == 4, "OK then missing cache must exit 4");
    }
    {
        var r = await Roundtrip("OK", ["--refresh", "codex"], cachePath);
        Check(r.Received == "refresh codex", "Roundtrip must send provider");
        Check(r.Code == 0 && r.Out.Contains("openusage.limits.v1"), "OK then cache must exit 0 and print");
    }
    {
        var r = await Roundtrip("ERR boom", ["--refresh"], cachePath);
        Check(r.Code == 3 && r.Out.Contains("boom"), "ERR reply must exit 3");
    }

    // 7d. Stalled pipe server times out and returns exit 3
    {
        var name = "OpenUsage.Tests.Stall." + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(pipeEnv, name);
        using var server = new System.IO.Pipes.NamedPipeServerStream(
            name, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous);
        using var releaseServer = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(releaseServer.Token);
            var b = new byte[64];
            try { _ = await server.ReadAsync(b, releaseServer.Token); } catch (OperationCanceledException) { }
            try { await Task.Delay(Timeout.Infinite, releaseServer.Token); } catch (OperationCanceledException) { }
        });
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await Task.Run(() => CliApp.Run(["--refresh"], stdout, stderr, cachePath, readNow, refreshTimeoutMs: 250));
        releaseServer.Cancel();
        try { await serverTask; } catch { }
        Check(code == 3, $"Stalled pipe must exit 3, got {code}");
        Check(stderr.ToString().Contains("timed out"), $"Stalled pipe must explain timeout on stderr, got: {stderr}");
    }
    Environment.SetEnvironmentVariable(pipeEnv, null);

    // 8. --format and --pretty argument parsing and validation
    Check(CliArguments.Parse(["--format", "text"]) is { Format: OutputFormat.Text, Pretty: false }, "--format text parsing");
    Check(CliArguments.Parse(["--format=text"]) is { Format: OutputFormat.Text, Pretty: false }, "--format=text parsing");
    Check(CliArguments.Parse(["--format", "JSON"]) is { Format: OutputFormat.Json, Pretty: false }, "--format JSON case-insensitive parsing");
    Check(CliArguments.Parse(["--format=json", "--pretty"]) is { Format: OutputFormat.Json, Pretty: true }, "--format=json --pretty parsing");
    Check(CliArguments.Parse(["--pretty", "codex"]) is { Format: null, Pretty: true, ProviderId: "codex" }, "--pretty with provider parsing");

    foreach (var badArgs in new string[][]
    {
        ["--format"],
        ["--format="],
        ["--format", "yaml"],
        ["--format=toon"],
        ["--pretty", "--format", "text"],
        ["--format=text", "--pretty"]
    })
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(badArgs, stdout, stderr, cachePath, readNow);
        Check(code == 2, $"Invalid format combination '{string.Join(' ', badArgs)}' must exit 2");
        Check(stdout.ToString().Length == 0, $"Invalid format combination '{string.Join(' ', badArgs)}' must not write to stdout");
        Check(stderr.ToString().Length > 0, $"Invalid format combination '{string.Join(' ', badArgs)}' must write error to stderr");
    }

    // 9. Pretty JSON output and non-interactive compact JSON default
    {
        var compactOut = new StringWriter();
        var compactErr = new StringWriter();
        var compactCode = CliApp.Run(["--format", "json"], compactOut, compactErr, cachePath, readNow, isInteractive: true);
        Check(compactCode == 0 && compactErr.ToString().Length == 0, "--format json in interactive terminal must exit 0");
        var compactText = compactOut.ToString().TrimEnd('\r', '\n');
        Check(!compactText.Contains('\n'), "Compact JSON must be single-line");
        Check(JsonNode.Parse(compactText)!["schema"]?.GetValue<string>() == "openusage.limits.v1", "Compact JSON must be valid envelope");

        var prettyOut = new StringWriter();
        var prettyErr = new StringWriter();
        var prettyCode = CliApp.Run(["--pretty"], prettyOut, prettyErr, cachePath, readNow, isInteractive: false);
        Check(prettyCode == 0 && prettyErr.ToString().Length == 0, "--pretty must exit 0");
        var prettyText = prettyOut.ToString().TrimEnd('\r', '\n');
        Check(prettyText.Contains('\n') && prettyText.Contains("  \"schema\": \"openusage.limits.v1\""), "--pretty must indent JSON");
        Check(JsonNode.Parse(prettyText)!["providers"]!.AsObject().Count == 3, "--pretty output must parse to full envelope");

        // --pretty in an interactive terminal implies JSON instead of text
        var ttyPrettyOut = new StringWriter();
        var ttyPrettyErr = new StringWriter();
        var ttyPrettyCode = CliApp.Run(["--pretty"], ttyPrettyOut, ttyPrettyErr, cachePath, readNow, isInteractive: true);
        Check(ttyPrettyCode == 0 && ttyPrettyErr.ToString().Length == 0, "--pretty on interactive TTY must exit 0");
        Check(JsonNode.Parse(ttyPrettyOut.ToString())!["schema"]?.GetValue<string>() == "openusage.limits.v1", "--pretty on interactive TTY must output JSON");
        Check(ttyPrettyOut.ToString().TrimEnd('\r', '\n').Contains('\n'), "--pretty on interactive TTY must be indented");
    }

    // 10. Interactive TTY default -> human-readable text output, stale markers, empty resources
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([], stdout, stderr, cachePath, readNow, isInteractive: true);
        Check(code == 0 && stderr.ToString().Length == 0, "Interactive TTY default must exit 0 with empty stderr");
        var text = stdout.ToString();
        Check(!text.TrimStart().StartsWith('{'), "Interactive TTY default must render text, not JSON");
        Check(text.Contains("ChatGPT (codex@1a2b3c4d) - Pro 200"), "Text output must show displayName, account id, and plan");
        Check(!text.Contains("ChatGPT (codex@1a2b3c4d) - Pro 200 [stale]"), "Fresh provider must not have [stale] marker");
        Check(text.Contains("Claude (claude@aaaa1111) - Max 5x [stale]"), "Stale provider must include [stale] marker");
        Check(text.Contains("42% used (58% remaining)"), "Text output must format bounded percent consumption");
        Check(text.Contains("ChatGPT (codex@deadbeef) - Plus") && text.Contains("(no resources)"), "Provider with empty resources must render (no resources)");
    }

    // 11. Rich resources in text mode: bounded/unbounded consumption, balance, usd, requests, resetsAt
    var richCachePath = Path.Combine(tempDir, "rich-limits-cache.json");
    File.WriteAllText(richCachePath, """
        {
          "schema": "openusage.limits.v1",
          "generatedAt": "2026-07-13T01:40:00.000Z",
          "providers": {
            "codex@1a2b3c4d": {
              "displayName": "ChatGPT",
              "plan": "Pro 200",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {
                "session": {
                  "kind": "consumption",
                  "unit": "percent",
                  "used": 42,
                  "limit": 100,
                  "remaining": 58,
                  "utilization": 0.42,
                  "resetsAt": "2026-07-13T06:00:00.000Z",
                  "windowSeconds": 18000
                },
                "credits": {
                  "kind": "balance",
                  "unit": "credits",
                  "available": 821
                }
              }
            },
            "cursor@2222bbbb": {
              "displayName": "Cursor",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {
                "requests": {
                  "kind": "consumption",
                  "unit": "requests",
                  "used": 120,
                  "limit": 500,
                  "remaining": 380,
                  "utilization": 0.24
                },
                "onDemand": {
                  "kind": "consumption",
                  "unit": "usd",
                  "used": 12.5
                }
              }
            },
            "openrouter@3333cccc": {
              "displayName": "OpenRouter",
              "fetchedAt": "2026-07-13T01:39:30.000Z",
              "expiresAt": "2026-07-13T01:44:30.000Z",
              "stale": false,
              "resources": {
                "balance": {
                  "kind": "balance",
                  "unit": "usd",
                  "available": 19.75
                }
              }
            }
          },
          "errors": []
        }
        """);

    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["--format=text"], stdout, stderr, richCachePath, readNow, isInteractive: false);
        Check(code == 0 && stderr.ToString().Length == 0, "--format=text must exit 0");
        var text = stdout.ToString();
        Check(text.Contains("session  42% used (58% remaining)  resets 2026-07-13T06:00:00.000Z"), "Text must include resetsAt when present");
        Check(text.Contains("credits  821 credits available"), "Text must format balance with unit");
        Check(text.Contains("Cursor (cursor@2222bbbb)") && !text.Contains("Cursor (cursor@2222bbbb) -"), "Missing plan must not emit trailing dash");
        Check(text.Contains("requests  120 / 500 requests used (380 remaining)"), "Text must format bounded non-percent consumption");
        Check(text.Contains("onDemand  $12.50 used"), "Text must format unbounded usd consumption without inventing limit/remaining");
        Check(text.Contains("balance  $19.75 available"), "Text must format usd balance");
    }

    // 12. Empty and corrupt caches in text mode omit raw JSON on stdout, preserving exit codes & stderr hints
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["--format", "text"], stdout, stderr, missingCache, readNow);
        Check(code == 4, "Missing cache in text mode must exit 4");
        Check(stdout.ToString().Length == 0, "Missing cache in text mode must not write raw JSON to stdout");
        Check(stderr.ToString().Contains("nothing fetched yet"), "Missing cache in text mode must preserve stderr hint");
    }

    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run([], stdout, stderr, missingCache, readNow, isInteractive: true);
        Check(code == 4 && stdout.ToString().Length == 0 && stderr.ToString().Contains("nothing fetched yet"),
            "Missing cache on interactive TTY must exit 4 with empty stdout and stderr hint");
    }

    {
        var corruptPath = Path.Combine(tempDir, "truncated.json");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(["--format", "text"], stdout, stderr, corruptPath, readNow);
        Check(code == 5, "Corrupt cache in text mode must exit 5");
        Check(stdout.ToString().Length == 0, "Corrupt cache in text mode must not write raw JSON to stdout");
        Check(stderr.ToString().Contains("corrupt", StringComparison.OrdinalIgnoreCase), "Corrupt cache in text mode must preserve stderr hint");

        // Corrupt cache with --pretty still writes indented empty JSON envelope
        var prettyOut = new StringWriter();
        var prettyErr = new StringWriter();
        var prettyCode = CliApp.Run(["--pretty"], prettyOut, prettyErr, corruptPath, readNow, isInteractive: true);
        Check(prettyCode == 5, "Corrupt cache with --pretty must exit 5");
        Check(prettyOut.ToString().TrimEnd('\r', '\n').Contains('\n'), "Corrupt cache with --pretty must write indented JSON envelope");
        Check(JsonNode.Parse(prettyOut.ToString())!["providers"]!.AsObject().Count == 0, "Corrupt cache with --pretty must have empty providers");
    }

    Console.WriteLine("PASS: OpenUsage.Cli Argument Parsing, Filtering, Staleness, Formatting And Exit Code Checks");
}
finally
{
    if (Directory.Exists(tempDir))
        Directory.Delete(tempDir, recursive: true);
}
