using System.Security.Cryptography;
using System.Text.Json;

namespace OpenUsage.Windows;

public sealed class AppState
{
    public int Schema { get; set; } = 1;
    public List<Account> Accounts { get; set; } = [];
    public Dictionary<string, bool> Pins { get; set; } = [];
    public HashSet<string> Hidden { get; set; } = [];
    // Paused accounts keep credentials, order and preferences but are not refreshed, alerted or exported.
    public HashSet<Guid> Disabled { get; set; } = [];
    public Dictionary<Guid, List<string>> MetricOrder { get; set; } = [];
    public Dictionary<Guid, DateTimeOffset> RetryAfter { get; set; } = [];
    public bool Notifications { get; set; }
    public NotificationPreferences NotificationPreferences { get; set; } = new();
    public bool ResetNotifications { get; set; }
    public bool UnusedQuotaAlerts { get; set; }
    public bool CredentialExpiryAlerts { get; set; }
    public DisplayPreferences Display { get; set; } = new();
    public Dictionary<Guid, List<WeekSample>> History { get; set; } = [];
    public CompanionSettings Companion { get; set; } = new();
    public UpdatePreferences Updates { get; set; } = new();
}

public sealed class NotificationPreferences
{
    public static readonly int[] DefaultBuiltInThresholds = [10, 20, 30, 40, 50];

    public bool SessionWindow { get; set; } = true;
    public bool WeeklyWindow { get; set; } = true;
    public List<int> BuiltInThresholds { get; set; } = [.. DefaultBuiltInThresholds];
    public List<int> CustomThresholds { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid =>
        BuiltInThresholds is not null
        && CustomThresholds is not null
        && BuiltInThresholds.All(t => DefaultBuiltInThresholds.Contains(t))
        && BuiltInThresholds.Distinct().Count() == BuiltInThresholds.Count
        && CustomThresholds.All(t => t is >= 1 and <= 99)
        && CustomThresholds.Distinct().Count() == CustomThresholds.Count;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesDefaultThresholds =>
        CustomThresholds.Count == 0
        && BuiltInThresholds.Count == DefaultBuiltInThresholds.Length
        && DefaultBuiltInThresholds.All(t => BuiltInThresholds.Contains(t));

    public int[] EffectiveThresholds()
        => BuiltInThresholds.Concat(CustomThresholds).Distinct().OrderBy(x => x).ToArray();
}

public sealed class UpdatePreferences
{
    public bool AutoCheck { get; set; } = true;
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string? SnoozedTag { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => SnoozedTag is null || (SnoozedTag.Length <= 128 && !SnoozedTag.Any(char.IsControl));
}

public sealed record WeekSample(DateTimeOffset At, double Percent);

public sealed class AccountStore
{
    public static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenUsage.Windows");
    private readonly Lock gate = new();
    private readonly string path;
    private volatile AppState state;
    public AppState State => state;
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
        if (state.Schema != 1 || state.Accounts is null || state.Pins is null || state.Hidden is null || state.Disabled is null || state.MetricOrder is null || state.RetryAfter is null
            || state.History is null || state.Display is null || !state.Display.IsValid
            || state.NotificationPreferences is null || !state.NotificationPreferences.IsValid
            || state.Companion is null || !state.Companion.IsValid
            || state.Updates is null || !state.Updates.IsValid
            || state.Accounts.Select(a => a.Id).Distinct().Count() != state.Accounts.Count
            || state.Accounts.Any(a => a.Id == Guid.Empty || !Enum.IsDefined(a.Kind) || string.IsNullOrWhiteSpace(a.Label)
                || a.Credential is null || !ValidSecret(a.Credential.AccessToken)))
            throw new InvalidDataException("The Account File Has An Unsupported Or Invalid Format.");
    }

    public static bool ValidSecret(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 32768 && !value.Any(char.IsControl);
    public static string MetricKey(Guid id, string label) => $"{id:N}/{label}";
    public bool IsPinned(Account account, Metric metric) => State.Pins.GetValueOrDefault(MetricKey(account.Id, metric.Label), account.Kind.Pinned(metric.Label));
    public bool IsEnabled(Guid accountId) => !State.Disabled.Contains(accountId);
    public void SetEnabled(Guid accountId, bool enabled) => Edit(state =>
    {
        if (!state.Accounts.Any(a => a.Id == accountId)) throw new InvalidOperationException("This Account Has Been Removed.");
        if (enabled) state.Disabled.Remove(accountId); else state.Disabled.Add(accountId);
    });
    public bool IsHidden(Account account, Metric metric) => State.Hidden.Contains(MetricKey(account.Id, metric.Label));

    public void Edit(Action<AppState> edit)
    {
        lock (gate)
        {
            EditLocked(edit);
        }
    }

    private void EditLocked(Action<AppState> edit)
    {
        var cloneBytes = JsonSerializer.SerializeToUtf8Bytes(state);
        AppState next;
        try { next = JsonSerializer.Deserialize<AppState>(cloneBytes)!; }
        finally { CryptographicOperations.ZeroMemory(cloneBytes); }
        edit(next);
        Validate(next);
        var plain = JsonSerializer.SerializeToUtf8Bytes(next);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            state = next;
            OnDiskWrite?.Invoke(Environment.CurrentManagedThreadId);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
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
    public void UpdateCredential(Guid id, ProviderKind expectedKind, Credential credential) => Edit(state =>
    {
        var index = state.Accounts.FindIndex(a => a.Id == id);
        if (index < 0) throw new InvalidOperationException("This Account Has Been Removed.");
        if (state.Accounts[index].Kind != expectedKind)
            throw new InvalidOperationException("The New Credential Does Not Match This Account's Provider.");
        state.Accounts[index] = state.Accounts[index] with { Credential = credential };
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
        state.Disabled.Remove(id);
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
