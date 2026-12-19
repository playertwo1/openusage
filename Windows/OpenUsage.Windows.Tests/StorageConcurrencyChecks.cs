using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenUsage.Windows;

public static class StorageConcurrencyChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("StorageConcurrency: " + message);
    }

    public static void Run(string rootDir)
    {
        RunConcurrentMutations(rootDir);
        RunFailedEditChecks(rootDir);
        RunRecordWeeklyDeduplicationAndMoveMetric(rootDir);
        RunRecordWeeklyBatchChecks(rootDir);
        RunUiThreadOffloadCoalescingAndBenchmark(rootDir);
        RunDisposeFlushesPendingWrites(rootDir);
        RunConcurrentAppLogRotation(rootDir);
    }

    private static void RunConcurrentMutations(string rootDir)
    {
        var dir = Path.Combine(rootDir, "concurrent-store");
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(dir);

        const int editCount = 40;
        const int replaceCount = 40;
        const int weeklyCount = 40;

        var replaceAccounts = new Account[replaceCount];
        for (var i = 0; i < replaceCount; i++)
        {
            replaceAccounts[i] = new Account(Guid.NewGuid(), ProviderKind.Codex, $"Replace-{i}", new Credential($"initial-token-{i}"));
            store.Add(replaceAccounts[i]);
        }

        var weeklyAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Weekly-Account", new Credential("weekly-token"));
        store.Add(weeklyAccount);

        var now = DateTimeOffset.UtcNow;
        var weekReset = now.AddDays(5);
        using var startGate = new ManualResetEventSlim(false);
        var tasks = new List<Task>(editCount + replaceCount + weeklyCount);

        for (var i = 0; i < editCount; i++)
        {
            var index = i;
            tasks.Add(Task.Run(() =>
            {
                startGate.Wait();
                store.Edit(s => s.Hidden.Add($"concurrent-metric-{index}"));
            }));
        }

        for (var i = 0; i < replaceCount; i++)
        {
            var index = i;
            var target = replaceAccounts[index];
            tasks.Add(Task.Run(() =>
            {
                startGate.Wait();
                store.Replace(target with { Credential = new Credential($"rotated-token-{index}") });
            }));
        }

        for (var i = 0; i < weeklyCount; i++)
        {
            var index = i;
            var snapshot = new UsageSnapshot("Pro", [new("Weekly", index + 1, ResetsAt: weekReset)]);
            var sampleTime = now.AddMinutes(index);
            tasks.Add(Task.Run(() =>
            {
                startGate.Wait();
                store.RecordWeekly(weeklyAccount, snapshot, sampleTime);
            }));
        }

        startGate.Set();
        Task.WhenAll(tasks).GetAwaiter().GetResult();
        store.Flush();

        using var reloaded = new AccountStore(dir);
        var states = new[] { store.State, reloaded.State };
        foreach (var current in states)
        {
            for (var i = 0; i < editCount; i++)
                Check(current.Hidden.Contains($"concurrent-metric-{i}"), $"Missing concurrent Edit update {i}");

            for (var i = 0; i < replaceCount; i++)
            {
                var saved = current.Accounts.FirstOrDefault(a => a.Id == replaceAccounts[i].Id);
                Check(saved is not null && saved.Credential.AccessToken == $"rotated-token-{i}", $"Missing concurrent Replace update {i}");
            }

            Check(current.History.TryGetValue(weeklyAccount.Id, out var history) && history.Count == weeklyCount,
                $"Expected {weeklyCount} weekly samples, found {current.History.GetValueOrDefault(weeklyAccount.Id)?.Count ?? 0}");
            var percents = history!.Select(s => (int)s.Percent).OrderBy(p => p).ToArray();
            Check(percents.SequenceEqual(Enumerable.Range(1, weeklyCount)), "Missing distinct RecordWeekly percentages");
        }

        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "No orphan .tmp files may remain after concurrent edits");
    }

    private static void RunFailedEditChecks(string rootDir)
    {
        var dir = Path.Combine(rootDir, "failed-edit-store");
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Fail-Test", new Credential("fail-token"));
        store.Add(account);
        store.Flush();

        var accountsPath = Path.Combine(dir, "accounts.dat");
        var lastGoodBytes = File.ReadAllBytes(accountsPath);

        // Validation failure throws synchronously, leaves State and accounts.dat unchanged, and leaves no .tmp files
        var validationFailed = false;
        try
        {
            store.Edit(s => { s.Display.WarningLeft = 20; s.Display.CriticalLeft = 20; });
        }
        catch (InvalidDataException)
        {
            validationFailed = true;
        }
        Check(validationFailed, "Invalid Edit must throw InvalidDataException");
        Check(store.State.Display.IsValid, "Validation failure must leave State unchanged");
        store.Flush();
        Check(File.ReadAllBytes(accountsPath).SequenceEqual(lastGoodBytes), "Validation failure must leave accounts.dat unchanged");
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "Validation failure must not leave .tmp files");

        // Simulated I/O failure during File.Move logs via AppLog.Error, invokes OnPersistError, and cleans up its unique .tmp file
        var logDir = Path.Combine(dir, "logs");
        var previousLogDir = AppLog.LogDirectoryOverride;
        AppLog.LogDirectoryOverride = logDir;
        Exception? persistError = null;
        store.OnPersistError = error => persistError = error;
        try
        {
            File.Delete(accountsPath);
            Directory.CreateDirectory(accountsPath);
            store.Edit(s => s.Notifications = true);
            store.Flush();
        }
        finally
        {
            AppLog.LogDirectoryOverride = previousLogDir;
            store.OnPersistError = null;
            if (Directory.Exists(accountsPath)) Directory.Delete(accountsPath);
        }

        Check(persistError is IOException or UnauthorizedAccessException,
            $"Simulated File.Move failure must invoke OnPersistError with IOException or UnauthorizedAccessException, saw {persistError?.GetType().Name ?? "null"}");
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "I/O failure must delete its unique .tmp file");
        var logPath = Path.Combine(logDir, "errors.log");
        Check(File.Exists(logPath) && File.ReadAllText(logPath).Contains("AccountStore.Persist", StringComparison.Ordinal),
            "Background persistence failure must be logged via AppLog.Error");
    }

    private static void RunRecordWeeklyDeduplicationAndMoveMetric(string rootDir)
    {
        var dir = Path.Combine(rootDir, "weekly-dedup-store");
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Dedup-Account", new Credential("dedup-token"));
        store.Add(account);

        var t0 = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var snapshot = new UsageSnapshot("Pro", [new("Session", 20, ResetsAt: t0.AddHours(4)), new("Weekly", 42, ResetsAt: t0.AddDays(5)), new("Sonnet", 10, ResetsAt: t0.AddDays(5))]);
        store.RecordWeekly(account, snapshot, t0);
        store.Flush();
        Check(store.State.History[account.Id].Count == 1, "Initial weekly sample must be recorded");

        var accountsPath = Path.Combine(dir, "accounts.dat");
        var sentinelTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(accountsPath, sentinelTime);

        // Same percent within 6 hours must not rewrite accounts.dat
        store.RecordWeekly(account, snapshot, t0.AddHours(2));
        store.Flush();
        Check(File.GetLastWriteTimeUtc(accountsPath) == sentinelTime, "RecordWeekly must skip disk write when percent and 6-hour window are unchanged");
        Check(store.State.History[account.Id].Count == 1, "Deduplicated RecordWeekly must not append a duplicate sample");

        // Past 6 hours must record and rewrite
        store.RecordWeekly(account, snapshot, t0.AddHours(7));
        store.Flush();
        Check(File.GetLastWriteTimeUtc(accountsPath) > sentinelTime, "RecordWeekly must write once 6-hour window elapses");
        Check(store.State.History[account.Id].Count == 2, "RecordWeekly past 6-hour window must append sample");

        // MoveMetric computes order from cloned state
        store.MoveMetric(account, snapshot, "Weekly", -1);
        Check(store.State.MetricOrder[account.Id].SequenceEqual(["Weekly", "Session", "Sonnet"]), "MoveMetric must reorder metrics using cloned state");

        // RecordWeekly must not re-add history for a removed account
        store.Remove(account.Id);
        store.RecordWeekly(account, snapshot, t0.AddHours(14));
        Check(!store.State.History.ContainsKey(account.Id), "RecordWeekly must ignore removed accounts");
    }

    private static void RunRecordWeeklyBatchChecks(string rootDir)
    {
        var dir = Path.Combine(rootDir, "weekly-batch-store");
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(dir);
        var a1 = new Account(Guid.NewGuid(), ProviderKind.Codex, "Batch-1", new Credential("batch-token-1"));
        var a2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Batch-2", new Credential("batch-token-2"));
        var removed = new Account(Guid.NewGuid(), ProviderKind.OpenCode, "Batch-Removed", new Credential("batch-token-removed"));
        store.Add(a1);
        store.Add(a2);
        store.Add(removed);
        store.Remove(removed.Id);
        store.Flush();

        var writes = 0;
        store.OnDiskWrite = _ => Interlocked.Increment(ref writes);

        var t0 = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var snap1 = new UsageSnapshot("Pro", [new("Weekly", 30, ResetsAt: t0.AddDays(5))]);
        var snap2 = new UsageSnapshot("Max", [new("Weekly", 55, ResetsAt: t0.AddDays(5))]);
        var nonWeekly = new UsageSnapshot("Pro", [new("Session", 15, ResetsAt: t0.AddHours(4))]);

        store.RecordWeeklyBatch([(a1, snap1, t0), (a2, snap2, t0), (removed, snap1, t0), (a1, nonWeekly, t0)]);
        store.Flush();
        Check(writes == 1, $"RecordWeeklyBatch must persist multiple accounts in 1 disk write, saw {writes}");
        Check(store.State.History[a1.Id].Count == 1 && store.State.History[a1.Id][0].Percent == 30, "Batch must record a1 weekly sample");
        Check(store.State.History[a2.Id].Count == 1 && store.State.History[a2.Id][0].Percent == 55, "Batch must record a2 weekly sample");
        Check(!store.State.History.ContainsKey(removed.Id), "RecordWeeklyBatch must skip removed accounts");
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "RecordWeeklyBatch must leave no orphan .tmp files");

        var accountsPath = Path.Combine(dir, "accounts.dat");
        var sentinelTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(accountsPath, sentinelTime);
        writes = 0;

        // Same percentages within 6 hours must skip disk write entirely
        store.RecordWeeklyBatch([(a1, snap1, t0.AddHours(2)), (a2, snap2, t0.AddHours(2))]);
        store.Flush();
        Check(writes == 0 && File.GetLastWriteTimeUtc(accountsPath) == sentinelTime,
            "RecordWeeklyBatch must skip disk write when all samples deduplicate");

        // Past 6 hours for a1 only must write once and update only a1
        store.RecordWeeklyBatch([(a1, snap1, t0.AddHours(7)), (a2, snap2, t0.AddHours(2))]);
        store.Flush();
        Check(writes == 1 && File.GetLastWriteTimeUtc(accountsPath) > sentinelTime,
            "RecordWeeklyBatch must write once when at least one account has a new sample");
        Check(store.State.History[a1.Id].Count == 2 && store.State.History[a2.Id].Count == 1,
            "RecordWeeklyBatch must append only for accounts past deduplication window");
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "RecordWeeklyBatch must leave no orphan .tmp files after update");
    }

    private static void RunUiThreadOffloadCoalescingAndBenchmark(string rootDir)
    {
        var dir = Path.Combine(rootDir, "ui-offload-coalesce");
        Directory.CreateDirectory(dir);
        using var store = new AccountStore(dir);
        var now = DateTimeOffset.Parse("2026-12-19T00:00:00Z");

        var accounts = Enumerable.Range(0, 10)
            .Select(i => new Account(Guid.NewGuid(), ProviderKind.Codex, $"Account-{i}", new Credential($"tok-{i}", $"ref-{i}", now.AddHours(4), new() { ["account_identity"] = $"id-{i}" })))
            .ToArray();
        store.Edit(s =>
        {
            foreach (var account in accounts)
            {
                s.Accounts.Add(account);
                s.History[account.Id] = Enumerable.Range(0, 20)
                    .Select(h => new WeekSample(now.AddHours(-h * 6), (h * 4) % 100))
                    .ToList();
                s.RetryAfter[account.Id] = now.AddMinutes(30);
            }
        });
        store.Flush();

        // Baseline: synchronous 3-pass JSON + DPAPI + flushToDisk + File.Move on calling thread
        const int benchIterations = 20;
        var baselinePath = Path.Combine(dir, "baseline.dat");
        var baselineState = store.State;
        var swBaseline = Stopwatch.StartNew();
        for (var i = 0; i < benchIterations; i++)
        {
            var cloneBytes = JsonSerializer.SerializeToUtf8Bytes(baselineState);
            AppState next;
            try { next = JsonSerializer.Deserialize<AppState>(cloneBytes)!; }
            finally { CryptographicOperations.ZeroMemory(cloneBytes); }
            next.Display.FavoritesOnly = (i & 1) == 0;
            var plain = JsonSerializer.SerializeToUtf8Bytes(next);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            var tmp = Path.Combine(dir, $"baseline.{Guid.NewGuid():N}.tmp");
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(flushToDisk: true);
            }
            File.Move(tmp, baselinePath, overwrite: true);
            baselineState = next;
        }
        swBaseline.Stop();
        var baselineAvgMs = swBaseline.Elapsed.TotalMilliseconds / benchIterations;

        // Post-fix: UI-thread edits must never execute OnDiskWrite on the UI thread, return in sub-ms, and coalesce overlapping writes.
        var writeThreadIds = new ConcurrentQueue<int>();
        using var firstWriteEntered = new ManualResetEventSlim(false);
        using var allowFirstWriteToFinish = new ManualResetEventSlim(false);
        var writes = 0;
        store.OnDiskWrite = threadId =>
        {
            writeThreadIds.Enqueue(threadId);
            if (Interlocked.Increment(ref writes) == 1)
            {
                firstWriteEntered.Set();
                allowFirstWriteToFinish.Wait(TimeSpan.FromSeconds(5));
            }
        };

        int uiThreadId = -1;
        double postFixAvgMs = 0;
        Exception? uiFailure = null;
        var uiThread = new Thread(() =>
        {
            try
            {
                uiThreadId = Environment.CurrentManagedThreadId;
                // First edit kicks off writer; hold first write briefly to verify deterministic coalescing of burst.
                store.Edit(s => s.Display.FavoritesOnly = true);
                Check(firstWriteEntered.Wait(TimeSpan.FromSeconds(5)), "Background writer must start promptly after first edit");

                var swPostFix = Stopwatch.StartNew();
                for (var i = 0; i < benchIterations; i++)
                    store.Edit(s => s.Display.FavoritesOnly = (i & 1) == 0);
                swPostFix.Stop();
                postFixAvgMs = swPostFix.Elapsed.TotalMilliseconds / benchIterations;

                // Combined SignInAgain-style atomic credential update + RetryAfter removal
                var reauthTarget = accounts[0];
                store.UpdateCredential(reauthTarget.Id, reauthTarget.Kind, new Credential("reauth-access", "reauth-refresh"), clearRetryAfter: true);

                // Concurrent background burst while UI edits continue
                var bgTask = Task.Run(() =>
                {
                    for (var i = 0; i < 10; i++)
                    {
                        var idx = i;
                        store.Edit(s => s.Pins[$"burst/{idx}"] = true);
                    }
                });
                for (var i = 0; i < 10; i++)
                {
                    var idx = i;
                    store.Edit(s => s.Hidden.Add($"ui-burst/{idx}"));
                }
                bgTask.GetAwaiter().GetResult();

                allowFirstWriteToFinish.Set();
                store.Flush();
            }
            catch (Exception error)
            {
                allowFirstWriteToFinish.Set();
                uiFailure = error;
            }
        });
        uiThread.Start();
        uiThread.Join();
        if (uiFailure is not null) throw new Exception("UI-thread offload check failed", uiFailure);

        const int totalEdits = 1 + benchIterations + 1 + 10 + 10;
        Console.WriteLine($"BENCHMARK AccountStore.Edit: baseline={baselineAvgMs:F3}ms/edit, post_fix={postFixAvgMs:F4}ms/edit, writes={writes}/{totalEdits}");
        Check(postFixAvgMs < 1.0, $"UI-thread AccountStore.Edit must return in sub-millisecond memory time, saw {postFixAvgMs:F3}ms/edit");
        Check(writeThreadIds.All(id => id != uiThreadId), "OnDiskWrite must never execute on the UI thread");
        Check(writes >= 2 && writes < totalEdits, $"Coalesced burst of {totalEdits} edits must produce strictly fewer disk writes, saw {writes}");
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "Coalesced burst must leave zero orphan .tmp files");

        using var reloaded = new AccountStore(dir);
        var updatedAccount = reloaded.State.Accounts.First(a => a.Id == accounts[0].Id);
        Check(updatedAccount.Credential.AccessToken == "reauth-access" && !reloaded.State.RetryAfter.ContainsKey(accounts[0].Id),
            "UpdateCredential(clearRetryAfter: true) must atomically persist credential and remove RetryAfter");
        for (var i = 0; i < 10; i++)
        {
            Check(reloaded.State.Pins.GetValueOrDefault($"burst/{i}"), $"Missing coalesced background pin burst/{i}");
            Check(reloaded.State.Hidden.Contains($"ui-burst/{i}"), $"Missing coalesced UI hidden ui-burst/{i}");
        }
    }

    private static void RunDisposeFlushesPendingWrites(string rootDir)
    {
        var dir = Path.Combine(rootDir, "dispose-flush-store");
        Directory.CreateDirectory(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Exit-Flush", new Credential("exit-token"));
        using (var store = new AccountStore(dir))
        {
            store.Add(account);
            store.Edit(s => s.Display.Theme = ColorTheme.Dark);
        }

        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "AccountStore.Dispose must leave zero orphan .tmp files");
        using var reloaded = new AccountStore(dir);
        Check(reloaded.State.Accounts.Any(a => a.Id == account.Id && a.Credential.AccessToken == "exit-token")
            && reloaded.State.Display.Theme == ColorTheme.Dark,
            "AccountStore.Dispose must flush all pending edits to accounts.dat before returning");
    }

    private static void RunConcurrentAppLogRotation(string rootDir)
    {
        var logDir = Path.Combine(rootDir, "applog-concurrent");
        Directory.CreateDirectory(logDir);

        const int totalEntries = 100;
        var expected = new string[totalEntries];
        for (var i = 0; i < totalEntries; i++)
            expected[i] = $"entry-{i:D4}-{new string('x', 38)}";

        // 100 lines * 50 bytes = 5000 bytes; threshold 3000 triggers exactly one rotation so .previous + errors.log contain all 100 entries.
        using var startGate = new ManualResetEventSlim(false);
        var tasks = new Task[totalEntries];
        for (var i = 0; i < totalEntries; i++)
        {
            var line = expected[i] + "\n";
            tasks[i] = Task.Run(() =>
            {
                startGate.Wait();
                AppLog.WriteToDirectory(logDir, line, maxBytes: 3000);
            });
        }

        startGate.Set();
        Task.WhenAll(tasks).GetAwaiter().GetResult();

        var logPath = Path.Combine(logDir, "errors.log");
        var previousPath = logPath + ".previous";
        Check(File.Exists(logPath) && File.Exists(previousPath), "Concurrent AppLog writes must rotate to errors.log.previous");

        var actual = File.ReadAllLines(previousPath, Encoding.UTF8)
            .Concat(File.ReadAllLines(logPath, Encoding.UTF8))
            .Where(line => !string.IsNullOrEmpty(line))
            .OrderBy(line => line, StringComparer.Ordinal)
            .ToArray();
        Check(actual.Length == totalEntries && actual.SequenceEqual(expected, StringComparer.Ordinal),
            $"Concurrent AppLog rotation must retain all {totalEntries} entries without drops or corruption (found {actual.Length})");
    }
}
