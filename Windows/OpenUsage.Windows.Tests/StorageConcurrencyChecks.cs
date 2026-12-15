using System.Text;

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
        RunConcurrentAppLogRotation(rootDir);
    }

    private static void RunConcurrentMutations(string rootDir)
    {
        var dir = Path.Combine(rootDir, "concurrent-store");
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);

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

        var states = new[] { store.State, new AccountStore(dir).State };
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
        var store = new AccountStore(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Fail-Test", new Credential("fail-token"));
        store.Add(account);

        // Validation failure leaves State unchanged and leaves no .tmp files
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
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "Validation failure must not leave .tmp files");

        // Simulated I/O failure during File.Move leaves State unchanged and cleans up its unique .tmp file
        var accountsPath = Path.Combine(dir, "accounts.dat");
        File.Delete(accountsPath);
        Directory.CreateDirectory(accountsPath);
        var ioFailed = false;
        try
        {
            store.Edit(s => s.Notifications = true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ioFailed = true;
        }
        Check(ioFailed, "Simulated I/O failure must throw IOException or UnauthorizedAccessException");
        Check(!store.State.Notifications, "I/O failure must leave State unchanged");
        Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "I/O failure must delete its unique .tmp file");
    }

    private static void RunRecordWeeklyDeduplicationAndMoveMetric(string rootDir)
    {
        var dir = Path.Combine(rootDir, "weekly-dedup-store");
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Dedup-Account", new Credential("dedup-token"));
        store.Add(account);

        var t0 = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var snapshot = new UsageSnapshot("Pro", [new("Session", 20, ResetsAt: t0.AddHours(4)), new("Weekly", 42, ResetsAt: t0.AddDays(5)), new("Sonnet", 10, ResetsAt: t0.AddDays(5))]);
        store.RecordWeekly(account, snapshot, t0);
        Check(store.State.History[account.Id].Count == 1, "Initial weekly sample must be recorded");

        var accountsPath = Path.Combine(dir, "accounts.dat");
        var sentinelTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(accountsPath, sentinelTime);

        // Same percent within 6 hours must not rewrite accounts.dat
        store.RecordWeekly(account, snapshot, t0.AddHours(2));
        Check(File.GetLastWriteTimeUtc(accountsPath) == sentinelTime, "RecordWeekly must skip disk write when percent and 6-hour window are unchanged");
        Check(store.State.History[account.Id].Count == 1, "Deduplicated RecordWeekly must not append a duplicate sample");

        // Past 6 hours must record and rewrite
        store.RecordWeekly(account, snapshot, t0.AddHours(7));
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
