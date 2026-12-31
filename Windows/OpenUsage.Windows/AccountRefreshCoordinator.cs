using System.Collections.Concurrent;

namespace OpenUsage.Windows;

internal sealed class AccountRefreshCoordinator
{
    private readonly AccountStore store;
    private readonly UsageService usage;
    private readonly ProviderLogin login;
    private readonly ConcurrentDictionary<Guid, AccountStatus> statuses;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> activeRequests = new();
    private readonly ConcurrentDictionary<Guid, RenewGate> renewLocks = new();
    private readonly CancellationToken lifetimeToken;
    private readonly Action<Account, UsageSnapshot> onNotify;
    private readonly Action<Account>? onAuthError;
    private readonly Action onRender;
    private readonly Func<DateTimeOffset> clock;
    private readonly TimeSpan primaryTimeout;
    private readonly TimeSpan secondaryTimeout;
    private readonly TimeSpan offlineRetryDelay;
    private readonly Action? onCacheWrite;
    private readonly Func<TimeSpan?>? effectiveRefreshInterval;

    public AccountRefreshCoordinator(
        AccountStore store,
        UsageService usage,
        ProviderLogin login,
        ConcurrentDictionary<Guid, AccountStatus> statuses,
        CancellationToken lifetimeToken,
        Action<Account, UsageSnapshot> onNotify,
        Action onRender,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? primaryTimeout = null,
        TimeSpan? secondaryTimeout = null,
        Action? onCacheWrite = null,
        TimeSpan? offlineRetryDelay = null,
        Func<TimeSpan?>? effectiveRefreshInterval = null,
        Action<Account>? onAuthError = null)
    {
        this.store = store;
        this.usage = usage;
        this.login = login;
        this.statuses = statuses;
        this.lifetimeToken = lifetimeToken;
        this.onNotify = onNotify;
        this.onAuthError = onAuthError;
        this.onRender = onRender;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.primaryTimeout = primaryTimeout ?? TimeSpan.FromMinutes(2);
        this.secondaryTimeout = secondaryTimeout ?? TimeSpan.FromMinutes(1);
        this.offlineRetryDelay = offlineRetryDelay ?? TimeSpan.FromSeconds(1);
        this.onCacheWrite = onCacheWrite;
        this.effectiveRefreshInterval = effectiveRefreshInterval;
    }

    internal static bool IsOfflineError(Exception error)
    {
        if (error is not HttpRequestException http) return false;
        if (http.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
            return true;
        return http.InnerException is System.Net.Sockets.SocketException sock && sock.SocketErrorCode is
            System.Net.Sockets.SocketError.NetworkUnreachable or
            System.Net.Sockets.SocketError.HostUnreachable or
            System.Net.Sockets.SocketError.NetworkDown or
            System.Net.Sockets.SocketError.ConnectionReset or
            System.Net.Sockets.SocketError.ConnectionAborted or
            System.Net.Sockets.SocketError.HostNotFound;
    }

    public void CancelAccount(Guid accountId)
    {
        if (activeRequests.TryGetValue(accountId, out var active))
        {
            try { active.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (renewLocks.TryRemove(accountId, out var gate))
            gate.ReleaseRef();
    }

    internal bool HasRenewLock(Guid accountId) => renewLocks.ContainsKey(accountId);

    internal SemaphoreSlim? GetRenewSemaphoreForTest(Guid accountId)
        => renewLocks.TryGetValue(accountId, out var gate) ? gate.Semaphore : null;

    public Task RefreshAsync(bool force = false, Guid? onlyAccountId = null)
        => RefreshAsync(force, onlyAccountId is { } id ? new HashSet<Guid> { id } : null);

    public async Task RefreshAsync(bool force, IReadOnlySet<Guid>? onlyAccountIds)
    {
        var uiContext = SynchronizationContext.Current;
        var candidates = store.State.Accounts
            .Where(account => store.IsEnabled(account.Id) && (onlyAccountIds is null || onlyAccountIds.Contains(account.Id)))
            .ToArray();
        var weeklyBatch = new ConcurrentQueue<(Account Account, UsageSnapshot Snapshot, DateTimeOffset At)>();
        var tasks = new Task[candidates.Length];
        for (var i = 0; i < candidates.Length; i++)
            tasks[i] = RefreshAccountAsync(candidates[i], force, uiContext, weeklyBatch);
        await Task.WhenAll(tasks).ConfigureAwait(false);
        if (!weeklyBatch.IsEmpty && !lifetimeToken.IsCancellationRequested)
        {
            if (uiContext is not null && SynchronizationContext.Current == uiContext)
                await Task.Run(() => FlushWeeklyBatch(weeklyBatch)).ConfigureAwait(false);
            else
                FlushWeeklyBatch(weeklyBatch);
        }
        if (onCacheWrite is not null && !lifetimeToken.IsCancellationRequested)
        {
            if (uiContext is not null && SynchronizationContext.Current == uiContext)
                await Task.Run(WriteLimitsCache).ConfigureAwait(false);
            else
                WriteLimitsCache();
        }
    }

    public async Task RefreshSecondaryAsync()
    {
        var uiContext = SynchronizationContext.Current;
        var candidates = store.State.Accounts
            .Where(a => a.Kind == ProviderKind.Claude && store.IsEnabled(a.Id))
            .ToArray();
        if (candidates.Length == 0) return;
        var tasks = new Task<bool>[candidates.Length];
        for (var i = 0; i < candidates.Length; i++)
            tasks[i] = RefreshSecondaryAccountAsync(candidates[i], uiContext);
        var updated = await Task.WhenAll(tasks).ConfigureAwait(false);
        if (onCacheWrite is not null && !lifetimeToken.IsCancellationRequested && updated.Any(changed => changed))
        {
            if (uiContext is not null && SynchronizationContext.Current == uiContext)
                await Task.Run(WriteLimitsCache).ConfigureAwait(false);
            else
                WriteLimitsCache();
        }
    }

    private async Task RefreshAccountAsync(
        Account original,
        bool force,
        SynchronizationContext? uiContext,
        ConcurrentQueue<(Account Account, UsageSnapshot Snapshot, DateTimeOffset At)> weeklyBatch)
    {
        if (lifetimeToken.IsCancellationRequested) return;
        var account = store.State.Accounts.FirstOrDefault(a => a.Id == original.Id);
        if (account is null || !store.IsEnabled(account.Id)) return;
        var now = clock();
        if (!statuses.TryGetValue(account.Id, out var state))
        {
            statuses[account.Id] = state = new AccountStatus();
            if (store.State.RetryAfter.TryGetValue(account.Id, out var saved) && saved > now)
            {
                state.RetryAfter = saved;
                state.Error = AppStrings.Format("Main.RateLimitWaiting", store.State.Display, saved.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(store.State.Display)));
            }
        }
        if (state.RetryAfter > now) return;
        if (!force && state.FetchedAt is DateTimeOffset fetchedAt)
        {
            var interval = effectiveRefreshInterval is not null
                ? effectiveRefreshInterval()
                : store.State.Display.PrimaryRefreshInterval();
            if (interval is null || fetchedAt > now - interval.Value) return;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        activeRequests[account.Id] = timeout;
        timeout.CancelAfter(primaryTimeout);
        try
        {
            var credential = account.Credential;
            string? renewalWarning = null;
            if (ProviderLogin.NeedsRefresh(account.Kind, credential, clock()))
            {
                try { credential = await RenewAsync(account, timeout.Token).ConfigureAwait(false); }
                catch (Exception error) when (account.Kind == ProviderKind.Cursor && credential.ExpiresAt > clock()
                    && !timeout.IsCancellationRequested && error is ProviderException or HttpRequestException or TaskCanceledException)
                {
                    AppLog.Error("EarlyTokenRenewal", error, account.Id);
                    renewalWarning = AppStrings.Get("Main.EarlyRenewalWarning", store.State.Display);
                }
            }
            UsageSnapshot snapshot;
            var offlineAttempts = 0;
            while (true)
            {
                try { snapshot = await usage.FetchAsync(account.Kind, credential, timeout.Token, force, account.Id).ConfigureAwait(false); break; }
                catch (ProviderException error) when (error.StatusCode == 401 && credential.RefreshToken is not null)
                {
                    var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
                    if (latest is null) return;
                    credential = await RenewAsync(latest, timeout.Token).ConfigureAwait(false);
                    snapshot = await usage.FetchAsync(account.Kind, credential, timeout.Token, force, account.Id).ConfigureAwait(false);
                    break;
                }
                catch (Exception error) when (offlineAttempts < 2 && IsOfflineError(error) && !timeout.IsCancellationRequested && !lifetimeToken.IsCancellationRequested)
                {
                    offlineAttempts++;
                    AppLog.Error($"Refresh offline retry {offlineAttempts}", error, account.Id);
                    await Task.Delay(offlineRetryDelay, timeout.Token).ConfigureAwait(false);
                }
            }
            if (!store.State.Accounts.Any(a => a.Id == account.Id) || !store.IsEnabled(account.Id)) return;
            var completedAt = clock();
            state.Snapshot = snapshot;
            state.FetchedAt = completedAt;
            state.Error = renewalWarning;
            state.NeedsReauth = false;
            state.RetryAfter = null;
            if (MetricPresentation.Window(snapshot.Metrics, true, m => m.ResetsAt.HasValue)?.Percent is not null)
                weeklyBatch.Enqueue((account, snapshot, completedAt));
            await InvokeOnContextAsync(uiContext, () => onNotify(account, snapshot), lifetimeToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (lifetimeToken.IsCancellationRequested) return;
            if (error is OperationCanceledException && !store.State.Accounts.Any(a => a.Id == account.Id)) return;
            AppLog.Error("Refresh", error, account.Id);
            state.Error = MainForm.ErrorMessage(account, error, store.State.Display);
            state.NeedsReauth = MainForm.IsReauthError(error);
            if (error is ProviderException { StatusCode: 429 } limited) SaveBackoff(account, state, limited);
            if (state.NeedsReauth && onAuthError is not null && store.State.Accounts.Any(a => a.Id == account.Id) && store.IsEnabled(account.Id))
            {
                try { await InvokeOnContextAsync(uiContext, () => onAuthError(account), lifetimeToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested) { }
            }
        }
        finally
        {
            activeRequests.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(account.Id, timeout));
        }
        if (!lifetimeToken.IsCancellationRequested)
        {
            try { await InvokeOnContextAsync(uiContext, onRender, lifetimeToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested) { }
        }
    }

    private async Task<bool> RefreshSecondaryAccountAsync(Account original, SynchronizationContext? uiContext)
    {
        if (lifetimeToken.IsCancellationRequested) return false;
        var account = store.State.Accounts.FirstOrDefault(a => a.Id == original.Id);
        if (account is null || !store.IsEnabled(account.Id) || !statuses.TryGetValue(account.Id, out var state) || state.RetryAfter > clock()) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        activeRequests[account.Id] = timeout;
        timeout.CancelAfter(secondaryTimeout);
        try
        {
            var credential = account.Credential;
            if (ProviderLogin.NeedsRefresh(account.Kind, credential, clock()))
            {
                credential = await RenewAsync(account, timeout.Token).ConfigureAwait(false);
                if (!store.State.Accounts.Any(a => a.Id == account.Id)) return false;
            }
            UsageSnapshot? snapshot;
            try { snapshot = await usage.RefreshSecondaryAsync(account.Kind, credential, timeout.Token, account.Id).ConfigureAwait(false); }
            catch (ProviderException error) when (error.StatusCode == 401 && credential.RefreshToken is not null)
            {
                var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
                if (latest is null) return false;
                credential = await RenewAsync(latest, timeout.Token).ConfigureAwait(false);
                if (!store.State.Accounts.Any(a => a.Id == account.Id)) return false;
                snapshot = await usage.RefreshSecondaryAsync(account.Kind, credential, timeout.Token, account.Id).ConfigureAwait(false);
            }
            if (snapshot is not null && store.State.Accounts.Any(a => a.Id == account.Id) && store.IsEnabled(account.Id))
            {
                state.Snapshot = snapshot;
                return true;
            }
            return false;
        }
        catch (Exception error)
        {
            if (lifetimeToken.IsCancellationRequested) return false;
            if (error is OperationCanceledException && !store.State.Accounts.Any(a => a.Id == account.Id)) return false;
            AppLog.Error("SecondaryRefresh", error, account.Id);
            state.Error = MainForm.ErrorMessage(account, error, store.State.Display);
            state.NeedsReauth = MainForm.IsReauthError(error);
            if (error is ProviderException { StatusCode: 429 } limited) SaveBackoff(account, state, limited);
            if (state.NeedsReauth && onAuthError is not null && store.State.Accounts.Any(a => a.Id == account.Id) && store.IsEnabled(account.Id))
            {
                try { await InvokeOnContextAsync(uiContext, () => onAuthError(account), lifetimeToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested) { }
            }
            return false;
        }
        finally
        {
            activeRequests.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(account.Id, timeout));
        }
    }

    private void FlushWeeklyBatch(ConcurrentQueue<(Account Account, UsageSnapshot Snapshot, DateTimeOffset At)> weeklyBatch)
    {
        try
        {
            store.RecordWeeklyBatch(weeklyBatch);
        }
        catch (Exception error)
        {
            AppLog.Error("RecordWeeklyBatch", error);
        }
    }

    private void WriteLimitsCache()
    {
        try
        {
            onCacheWrite?.Invoke();
        }
        catch (Exception error)
        {
            AppLog.Error("LimitsCache", error);
        }
    }

    private static async Task InvokeOnContextAsync(SynchronizationContext? context, Action action, CancellationToken ct)
    {
        if (context is null || SynchronizationContext.Current == context)
        {
            action();
            return;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = ct.CanBeCanceled ? ct.Register(() => tcs.TrySetCanceled(ct)) : default;
        context.Post(_ =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, null);
        await tcs.Task.ConfigureAwait(false);
    }

    private void SaveBackoff(Account account, AccountStatus state, ProviderException error)
    {
        state.RetryAfter = error.RetryAfter
            ?? (error.RetryAfterDelay is { } delay ? clock() + delay : clock().AddMinutes(account.Kind == ProviderKind.Claude ? 60 : 5));
        try
        {
            if (store.State.Accounts.Any(a => a.Id == account.Id))
            {
                store.Edit(s =>
                {
                    if (s.Accounts.Any(a => a.Id == account.Id)) s.RetryAfter[account.Id] = state.RetryAfter.Value;
                });
            }
        }
        catch (Exception saveError)
        {
            AppLog.Error("SaveBackoff", saveError, account.Id);
            state.Error += AppStrings.Get("Main.BackoffSaveFailed", store.State.Display);
        }
    }

    internal async Task<Credential> RenewAsync(Account account, CancellationToken ct)
    {
        var gate = AcquireRenewGate(account.Id);
        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var current = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
                if (current is null) return account.Credential;
                if (!CredentialsMatch(current.Credential, account.Credential)) return current.Credential;

                var credential = await login.RefreshAsync(current.Kind, current.Credential, ct).ConfigureAwait(false);

                var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
                if (latest is null) return credential;
                if (!CredentialsMatch(latest.Credential, current.Credential)) return latest.Credential;

                try { store.UpdateCredential(account.Id, current.Kind, credential); }
                catch (InvalidOperationException) when (!store.State.Accounts.Any(a => a.Id == account.Id)) { }
                return credential;
            }
            finally
            {
                gate.Release();
            }
        }
        finally
        {
            gate.ReleaseRef();
        }
    }

    private RenewGate AcquireRenewGate(Guid accountId)
    {
        while (true)
        {
            if (renewLocks.TryGetValue(accountId, out var existing))
            {
                if (existing.TryAddRef()) return existing;
                renewLocks.TryRemove(new KeyValuePair<Guid, RenewGate>(accountId, existing));
                continue;
            }

            var created = new RenewGate();
            if (renewLocks.TryAdd(accountId, created))
            {
                if (created.TryAddRef()) return created;
                renewLocks.TryRemove(new KeyValuePair<Guid, RenewGate>(accountId, created));
                continue;
            }

            created.ReleaseRef();
        }
    }

    private sealed class RenewGate : IDisposable
    {
        private readonly SemaphoreSlim semaphore = new(1, 1);
        private int refCount = 1;
        private int disposed;

        public SemaphoreSlim Semaphore => semaphore;

        public bool TryAddRef()
        {
            while (true)
            {
                var current = Volatile.Read(ref refCount);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref refCount, current + 1, current) == current)
                    return true;
            }
        }

        public void ReleaseRef()
        {
            if (Interlocked.Decrement(ref refCount) == 0)
                Dispose();
        }

        public Task WaitAsync(CancellationToken ct) => semaphore.WaitAsync(ct);

        public void Release() => semaphore.Release();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                semaphore.Dispose();
        }
    }

    private static bool CredentialsMatch(Credential a, Credential b) =>
        string.Equals(a.AccessToken, b.AccessToken, StringComparison.Ordinal)
        && string.Equals(a.RefreshToken, b.RefreshToken, StringComparison.Ordinal);
}
