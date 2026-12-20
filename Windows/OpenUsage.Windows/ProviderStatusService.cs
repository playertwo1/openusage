using System.Collections.Concurrent;

namespace OpenUsage.Windows;

internal sealed class ProviderStatusService
{
    internal const int MaxFeedBytes = 1024 * 1024;
    private readonly Func<IEnumerable<ProviderKind>> configuredProviders;
    private readonly Func<bool> isEnabled;
    private readonly Api api;
    private readonly ConcurrentDictionary<ProviderKind, ProviderStatusSnapshot> statuses;
    private readonly CancellationToken lifetimeToken;
    private readonly Action onRender;
    private readonly Func<DateTimeOffset> clock;
    private readonly TimeSpan requestTimeout;
    private int polling;

    public ProviderStatusService(
        AccountStore store,
        Api api,
        ConcurrentDictionary<ProviderKind, ProviderStatusSnapshot> statuses,
        CancellationToken lifetimeToken,
        Action onRender,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? requestTimeout = null)
        : this(
            () => store.State.Accounts.Select(a => a.Kind),
            () => store.State.Display.CheckProviderStatus,
            api,
            statuses,
            lifetimeToken,
            onRender,
            clock,
            requestTimeout)
    {
    }

    internal ProviderStatusService(
        Func<IEnumerable<ProviderKind>> configuredProviders,
        Func<bool> isEnabled,
        Api api,
        ConcurrentDictionary<ProviderKind, ProviderStatusSnapshot> statuses,
        CancellationToken lifetimeToken,
        Action onRender,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? requestTimeout = null)
    {
        this.configuredProviders = configuredProviders;
        this.isEnabled = isEnabled;
        this.api = api;
        this.statuses = statuses;
        this.lifetimeToken = lifetimeToken;
        this.onRender = onRender;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(10);
    }

    public async Task PollAsync(CancellationToken ct = default)
    {
        if (lifetimeToken.IsCancellationRequested || ct.IsCancellationRequested) return;
        if (Interlocked.CompareExchange(ref polling, 1, 0) != 0) return;

        var uiContext = SynchronizationContext.Current;
        try
        {
            if (!isEnabled())
            {
                if (!statuses.IsEmpty)
                {
                    statuses.Clear();
                    await InvokeOnContextAsync(uiContext, onRender, lifetimeToken).ConfigureAwait(false);
                }
                return;
            }

            var activeKinds = configuredProviders().Distinct().ToHashSet();
            var removedAny = false;
            foreach (var existing in statuses.Keys.ToArray())
            {
                if (!activeKinds.Contains(existing))
                    removedAny |= statuses.TryRemove(existing, out _);
            }

            var targets = activeKinds
                .Select(kind => (Kind: kind, Feed: kind.StatusFeed()))
                .Where(item => item.Feed is not null)
                .ToArray();

            if (targets.Length == 0)
            {
                if (removedAny && !lifetimeToken.IsCancellationRequested)
                    await InvokeOnContextAsync(uiContext, onRender, lifetimeToken).ConfigureAwait(false);
                return;
            }

            var changed = removedAny ? 1 : 0;
            var tasks = new Task[targets.Length];
            for (var i = 0; i < targets.Length; i++)
            {
                var (kind, feed) = targets[i];
                tasks[i] = FetchProviderAsync(kind, feed!, ct, () => Interlocked.Exchange(ref changed, 1));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);

            if (Volatile.Read(ref changed) != 0 && !lifetimeToken.IsCancellationRequested)
            {
                try { await InvokeOnContextAsync(uiContext, onRender, lifetimeToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested) { }
            }
        }
        finally
        {
            Volatile.Write(ref polling, 0);
        }
    }

    private async Task FetchProviderAsync(ProviderKind kind, ProviderStatusFeed feed, CancellationToken ct, Action markChanged)
    {
        if (lifetimeToken.IsCancellationRequested || ct.IsCancellationRequested) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken, ct);
        timeout.CancelAfter(requestTimeout);
        try
        {
            // Strictly public read-only GET with zero credentials or account headers.
            var json = await api.GetAsync(feed.FeedUrl, token: null, headers: null, ct: timeout.Token, maxResponseBytes: MaxFeedBytes).ConfigureAwait(false);
            var snapshot = ProviderStatusParser.Parse(kind, feed, json, clock());
            if (!isEnabled() || !configuredProviders().Contains(kind)) return;
            statuses[kind] = snapshot;
            markChanged();
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested || ct.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            AppLog.Error($"ProviderStatus.{kind}", error);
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
}
