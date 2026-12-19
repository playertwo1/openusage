using System.Security.Cryptography;
using System.Text.Json;

namespace OpenUsage.Windows;

public sealed class AppState
{
    public int Schema { get; set; } = 1;
    public List<Account> Accounts { get; set; } = [];
    public Dictionary<string, bool> Pins { get; set; } = [];
    public HashSet<string> Hidden { get; set; } = [];
    public Dictionary<Guid, List<string>> MetricOrder { get; set; } = [];
    public Dictionary<Guid, DateTimeOffset> RetryAfter { get; set; } = [];
    public bool Notifications { get; set; }
    public DisplayPreferences Display { get; set; } = new();
    public Dictionary<Guid, List<WeekSample>> History { get; set; } = [];
    public CompanionSettings Companion { get; set; } = new();
}

public sealed record WeekSample(DateTimeOffset At, double Percent);

public sealed class AccountStore : IDisposable
{
    public static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenUsage.Windows");
    private readonly Lock gate = new();
    private readonly string path;
    private readonly AutoResetEvent workSignal = new(false);
    private readonly List<(long TargetVersion, TaskCompletionSource Signal)> flushWaiters = [];
    private volatile AppState state;
    private long version;
    private long completedVersion;
    private bool disposed;
    private Thread? writerThread;
    public AppState State => state;
    public Action<Exception>? OnPersistError { get; set; }
    internal Action<int>? OnDiskWrite { get; set; }
    public AccountStore(string? directory = null)
    {
        path = Path.Combine(directory ?? DataDirectory, "accounts.dat");
        state = File.Exists(path) ? Decode(File.ReadAllBytes(path)) : new AppState();
    }

    private static AppState Decode(byte[] bytes)
    {
        var plain = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        try
        {
            var state = JsonSerializer.Deserialize<AppState>(plain) ?? throw new InvalidDataException("The Account File Is Empty.");
            Validate(state);
            return state;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static void Validate(AppState state)
    {
        if (state.Schema != 1 || state.Accounts is null || state.Pins is null || state.Hidden is null || state.MetricOrder is null || state.RetryAfter is null
            || state.History is null || state.Display is null || !state.Display.IsValid
            || state.Companion is null || !state.Companion.IsValid
            || state.Accounts.Select(a => a.Id).Distinct().Count() != state.Accounts.Count
            || state.Accounts.Any(a => a.Id == Guid.Empty || !Enum.IsDefined(a.Kind) || string.IsNullOrWhiteSpace(a.Label)
                || a.Credential is null || !ValidSecret(a.Credential.AccessToken)))
            throw new InvalidDataException("The Account File Has An Unsupported Or Invalid Format.");
    }

    public static bool ValidSecret(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 32768 && !value.Any(char.IsControl);
    public static string MetricKey(Guid id, string label) => $"{id:N}/{label}";
    public bool IsPinned(Account account, Metric metric) => State.Pins.GetValueOrDefault(MetricKey(account.Id, metric.Label), account.Kind.Pinned(metric.Label));
    public bool IsHidden(Account account, Metric metric) => State.Hidden.Contains(MetricKey(account.Id, metric.Label));

    public void Edit(Action<AppState> edit)
    {
        lock (gate)
        {
            EditLocked(edit);
        }
    }

    private static AppState CloneState(AppState source)
    {
        var accounts = new List<Account>(source.Accounts.Count);
        foreach (var account in source.Accounts)
        {
            accounts.Add(account.Credential.Extras is { } extras
                ? account with { Credential = account.Credential with { Extras = new Dictionary<string, string>(extras) } }
                : account);
        }

        var metricOrder = new Dictionary<Guid, List<string>>(source.MetricOrder.Count);
        foreach (var (id, labels) in source.MetricOrder)
            metricOrder[id] = labels is null ? [] : new List<string>(labels);

        var history = new Dictionary<Guid, List<WeekSample>>(source.History.Count);
        foreach (var (id, samples) in source.History)
            history[id] = samples is null ? [] : new List<WeekSample>(samples);

        return new AppState
        {
            Schema = source.Schema,
            Accounts = accounts,
            Pins = new Dictionary<string, bool>(source.Pins),
            Hidden = new HashSet<string>(source.Hidden),
            MetricOrder = metricOrder,
            RetryAfter = new Dictionary<Guid, DateTimeOffset>(source.RetryAfter),
            Notifications = source.Notifications,
            Display = source.Display.Clone(),
            History = history,
            Companion = source.Companion.Clone()
        };
    }

    private void EditLocked(Action<AppState> edit)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var next = CloneState(state);
        edit(next);
        Validate(next);
        state = next;
        version++;
        EnsureWriterStartedLocked();
        workSignal.Set();
    }

    private void EnsureWriterStartedLocked()
    {
        if (writerThread is not null) return;
        writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "AccountStore.Writer"
        };
        writerThread.Start();
    }

    private void WriterLoop()
    {
        while (true)
        {
            AppState snapshot;
            long targetVersion;
            lock (gate)
            {
                if (version <= completedVersion)
                {
                    if (disposed) return;
                    goto wait;
                }
                snapshot = state;
                targetVersion = version;
            }

            try
            {
                PersistSnapshot(snapshot);
            }
            finally
            {
                lock (gate)
                {
                    completedVersion = targetVersion;
                    NotifyFlushWaitersLocked();
                }
            }

            lock (gate)
            {
                if (version > completedVersion) continue;
                if (disposed) return;
            }

        wait:
            workSignal.WaitOne();
        }
    }

    private void PersistSnapshot(AppState snapshot)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temporary = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var plain = JsonSerializer.SerializeToUtf8Bytes(snapshot);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            Directory.CreateDirectory(directory);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            OnDiskWrite?.Invoke(Environment.CurrentManagedThreadId);
        }
        catch (Exception error)
        {
            CleanupTemporary(temporary);
            AppLog.Error("AccountStore.Persist", error);
            try { OnPersistError?.Invoke(error); }
            catch (Exception callbackError) { AppLog.Error("AccountStore.PersistCallback", callbackError); }
        }
        finally
        {
            CleanupTemporary(temporary);
        }
    }

    private static void CleanupTemporary(string temporary)
    {
        try { if (File.Exists(temporary)) File.Delete(temporary); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void NotifyFlushWaitersLocked()
    {
        for (var i = flushWaiters.Count - 1; i >= 0; i--)
        {
            if (flushWaiters[i].TargetVersion <= completedVersion)
            {
                flushWaiters[i].Signal.TrySetResult();
                flushWaiters.RemoveAt(i);
            }
        }
    }

    public void Flush() => FlushAsync().GetAwaiter().GetResult();

    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource signal;
        lock (gate)
        {
            if (completedVersion >= version)
                return Task.CompletedTask;
            signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            flushWaiters.Add((version, signal));
        }
        return cancellationToken.CanBeCanceled ? signal.Task.WaitAsync(cancellationToken) : signal.Task;
    }

    public void Dispose()
    {
        Thread? thread;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            thread = writerThread;
            if (thread is not null) workSignal.Set();
        }
        thread?.Join();
        workSignal.Dispose();
    }

    public void Add(Account account) => Edit(state =>
    {
        var index = state.Accounts.FindLastIndex(a => a.Kind == account.Kind);
        state.Accounts.Insert(index < 0 ? state.Accounts.Count : index + 1, account);
        // A re-login (remove + add) of the only account of a provider must not silently drop it from the companion
        // bridge: it inherits the removed account's sharing and opaque ID, so the quota router map keeps working.
        // Any other new account stays private until the user shares it.
        var companion = state.Companion;
        if (index < 0 && companion.RetiredAccountIds.Remove(account.Kind, out var retired) && !companion.AccountIds.ContainsValue(retired))
        {
            companion.SharedAccounts.Add(account.Id);
            companion.AccountIds[account.Id] = retired;
        }
    });
    private static string NewOpaqueId() => "acc-" + Guid.NewGuid().ToString("N")[..12];
    public void Replace(Account account) => Edit(state =>
    {
        var index = state.Accounts.FindIndex(a => a.Id == account.Id);
        if (index < 0) throw new InvalidOperationException("This Account Has Been Removed.");
        state.Accounts[index] = account;
    });
    public void UpdateCredential(Guid id, ProviderKind expectedKind, Credential credential)
        => UpdateCredential(id, expectedKind, credential, clearRetryAfter: false);

    public void UpdateCredential(Guid id, ProviderKind expectedKind, Credential credential, bool clearRetryAfter) => Edit(state =>
    {
        var index = state.Accounts.FindIndex(a => a.Id == id);
        if (index < 0) throw new InvalidOperationException("This Account Has Been Removed.");
        if (state.Accounts[index].Kind != expectedKind)
            throw new InvalidOperationException("The New Credential Does Not Match This Account's Provider.");
        state.Accounts[index] = state.Accounts[index] with { Credential = credential };
        if (clearRetryAfter) state.RetryAfter.Remove(id);
    });
    public void Rename(Guid id, string label) => Edit(state =>
    {
        var index = state.Accounts.FindIndex(a => a.Id == id);
        if (index < 0) throw new InvalidOperationException("This Account Has Been Removed.");
        state.Accounts[index] = state.Accounts[index] with { Label = label };
    });
    public void Remove(Guid id) => Edit(state =>
    {
        var kind = state.Accounts.FirstOrDefault(a => a.Id == id)?.Kind;
        state.Accounts.RemoveAll(a => a.Id == id);
        foreach (var key in state.Pins.Keys.Where(k => k.StartsWith($"{id:N}/", StringComparison.Ordinal)).ToList()) state.Pins.Remove(key);
        state.Hidden.RemoveWhere(k => k.StartsWith($"{id:N}/", StringComparison.Ordinal));
        state.MetricOrder.Remove(id);
        state.RetryAfter.Remove(id);
        state.History.Remove(id);
        if (state.Companion.SharedAccounts.Remove(id) && state.Companion.AccountIds.Remove(id, out var opaque) && kind is ProviderKind k)
            state.Companion.RetiredAccountIds[k] = opaque;
        else
            state.Companion.AccountIds.Remove(id);
    });
    public void MoveAccount(Guid id, int direction) => Edit(state =>
    {
        var index = state.Accounts.FindIndex(a => a.Id == id);
        if (index < 0) return;
        var other = index + direction;
        if (other >= 0 && other < state.Accounts.Count && state.Accounts[other].Kind == state.Accounts[index].Kind)
            (state.Accounts[index], state.Accounts[other]) = (state.Accounts[other], state.Accounts[index]);
    });
    public void MoveProvider(ProviderKind kind, int direction) => Edit(state =>
    {
        var kinds = state.Accounts.Select(a => a.Kind).Distinct().ToList();
        var index = kinds.IndexOf(kind);
        var other = index + direction;
        if (index < 0 || other < 0 || other >= kinds.Count) return;
        (kinds[index], kinds[other]) = (kinds[other], kinds[index]);
        state.Accounts = kinds.SelectMany(k => state.Accounts.Where(a => a.Kind == k)).ToList();
    });
    // Weekly readings as the provider reported them, kept only for the current week so daily use can be shown.
    public void RecordWeekly(Account account, UsageSnapshot snapshot, DateTimeOffset now)
    {
        if (MetricPresentation.Window(snapshot.Metrics, true, m => m.ResetsAt.HasValue) is not { } weekly || weekly.Percent is not { } percent) return;
        var start = weekly.ResetsAt!.Value.AddDays(-7);
        lock (gate)
        {
            if (!state.Accounts.Any(a => a.Id == account.Id)) return;
            var existing = state.History.GetValueOrDefault(account.Id);
            var current = existing?.Where(s => s.At >= start).ToList() ?? [];
            var last = current.LastOrDefault();
            if (last is not null && last.Percent == percent && now - last.At < TimeSpan.FromHours(6) && existing is not null && current.Count == existing.Count) return;
            EditLocked(next => next.History[account.Id] = [.. current, new WeekSample(now, percent)]);
        }
    }

    public void RecordWeeklyBatch(IEnumerable<(Account Account, UsageSnapshot Snapshot, DateTimeOffset At)> entries)
    {
        var candidates = new List<(Guid AccountId, DateTimeOffset Start, DateTimeOffset At, double Percent)>();
        foreach (var (account, snapshot, at) in entries)
        {
            if (MetricPresentation.Window(snapshot.Metrics, true, m => m.ResetsAt.HasValue) is { } weekly && weekly.Percent is { } percent)
                candidates.Add((account.Id, weekly.ResetsAt!.Value.AddDays(-7), at, percent));
        }
        if (candidates.Count == 0) return;

        lock (gate)
        {
            Dictionary<Guid, List<WeekSample>>? updates = null;
            foreach (var (accountId, start, at, percent) in candidates)
            {
                if (!state.Accounts.Any(a => a.Id == accountId)) continue;
                var existing = updates is not null && updates.TryGetValue(accountId, out var pending)
                    ? pending
                    : state.History.GetValueOrDefault(accountId);
                var current = existing?.Where(s => s.At >= start).ToList() ?? [];
                var last = current.LastOrDefault();
                if (last is not null && last.Percent == percent && at - last.At < TimeSpan.FromHours(6) && existing is not null && current.Count == existing.Count) continue;
                current.Add(new WeekSample(at, percent));
                (updates ??= [])[accountId] = current;
            }
            if (updates is null) return;
            EditLocked(next =>
            {
                foreach (var (accountId, samples) in updates)
                    next.History[accountId] = samples;
            });
        }
    }
    private static IEnumerable<Metric> Ordered(AppState currentState, Account account, UsageSnapshot snapshot)
    {
        var saved = currentState.MetricOrder.GetValueOrDefault(account.Id) ?? [];
        return snapshot.Metrics.OrderBy(m => { var index = saved.IndexOf(m.Label); return index < 0 ? int.MaxValue : index; });
    }
    public IEnumerable<Metric> Ordered(Account account, UsageSnapshot snapshot) => Ordered(State, account, snapshot);
    public void SetCompanionShared(Guid id, bool shared) => Edit(state =>
    {
        if (shared)
        {
            state.Companion.SharedAccounts.Add(id);
            if (!state.Companion.AccountIds.TryGetValue(id, out var opaque) || string.IsNullOrWhiteSpace(opaque))
                state.Companion.AccountIds[id] = NewOpaqueId();
        }
        else
        {
            state.Companion.SharedAccounts.Remove(id);
        }
    });

    public void MoveMetric(Account account, UsageSnapshot snapshot, string label, int direction) => Edit(next =>
    {
        var labels = Ordered(next, account, snapshot).Select(m => m.Label).ToList();
        var index = labels.IndexOf(label);
        var other = index + direction;
        if (index >= 0 && other >= 0 && other < labels.Count) (labels[index], labels[other]) = (labels[other], labels[index]);
        next.MetricOrder[account.Id] = labels;
    });
}
