using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class DisabledAccountChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("DisabledAccounts: " + message);
    }

    private sealed class CountingHandler(Func<int> onRequest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    private sealed class BlockingHandler(TaskCompletionSource started, TaskCompletionSource release) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await release.Task;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    public static void Run(string directory)
    {
        var dir = Path.Combine(directory, "disabled-accounts");
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var one = new Account(Guid.NewGuid(), ProviderKind.Codex, "One", new Credential("disabled-secret-one"));
        var two = new Account(Guid.NewGuid(), ProviderKind.Codex, "Two", new Credential("disabled-secret-two"));
        store.Add(one); store.Add(two);

        // Legacy accounts.dat JSON without "Disabled" decodes as all enabled.
        var legacy = JsonNode.Parse(JsonSerializer.Serialize(store.State))!.AsObject();
        legacy.Remove("Disabled");
        Check(JsonSerializer.Deserialize<AppState>(legacy.ToJsonString())!.Disabled.Count == 0, "Legacy state defaults to nothing disabled");
        Check(store.IsEnabled(one.Id) && store.IsEnabled(two.Id), "Accounts start enabled");

        store.Edit(s => { s.Hidden.Add(AccountStore.MetricKey(one.Id, "Weekly")); s.MetricOrder[one.Id] = ["Weekly", "Session"]; });
        store.SetCompanionShared(one.Id, true);
        store.SetCompanionShared(two.Id, true);
        store.SetEnabled(one.Id, false);
        var reloaded = new AccountStore(dir);
        Check(!reloaded.IsEnabled(one.Id) && reloaded.IsEnabled(two.Id), "Pause persists across reload");

        // Paused account makes no HTTP request.
        var requests = new ConcurrentDictionary<int, int>();
        var total = 0;
        using var api = new Api(new CountingHandler(() => Interlocked.Increment(ref total)));
        var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
        using var cts = new CancellationTokenSource();
        var coordinator = new AccountRefreshCoordinator(store, new UsageService(api), new ProviderLogin(api), statuses, cts.Token, (_, _) => { }, () => { });
        coordinator.RefreshAsync(force: true, onlyAccountId: one.Id).GetAwaiter().GetResult();
        Check(total == 0 && !statuses.ContainsKey(one.Id), "Paused account must not make HTTP requests or publish status");
        coordinator.RefreshSecondaryAsync().GetAwaiter().GetResult();
        Check(total == 0, "Secondary refresh must skip paused accounts");

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var blockingApi = new Api(new BlockingHandler(started, release)))
        {
            var inFlightStatuses = new ConcurrentDictionary<Guid, AccountStatus>();
            var inFlight = new AccountRefreshCoordinator(store, new UsageService(blockingApi), new ProviderLogin(blockingApi), inFlightStatuses, cts.Token, (_, _) => { }, () => { });
            store.SetEnabled(one.Id, true);
            var refresh = inFlight.RefreshAsync(force: true, onlyAccountId: one.Id);
            started.Task.GetAwaiter().GetResult();
            store.SetEnabled(one.Id, false);
            release.TrySetResult();
            refresh.GetAwaiter().GetResult();
            Check(!inFlightStatuses.TryGetValue(one.Id, out var late) || late.Snapshot is null, "In-flight response after pause is discarded without publishing snapshot");
        }

        // No alerts.
        store.Edit(s => { s.Notifications = true; s.CredentialExpiryAlerts = true; });
        var snapshot = new UsageSnapshot("Pro", [new Metric("Session", 95, ResetsAt: DateTimeOffset.UtcNow.AddHours(1))]);
        Check(new UsageAlertTracker().Evaluate(store, one, snapshot, DateTimeOffset.UtcNow).Count == 0, "Paused account must not alert");
        Check(new UsageAlertTracker().Evaluate(store, two, snapshot, DateTimeOffset.UtcNow).Count > 0, "Enabled account still alerts");
        var expiryTracker = new UsageAlertTracker();
        Check(expiryTracker.EvaluateCredentialExpiry(store, one) is null, "Paused account must not emit credential-expiry alerts");
        Check(expiryTracker.EvaluateCredentialExpiry(store, two) is not null, "Enabled account still emits credential-expiry alerts");

        // Limits cache and Companion snapshot omit the paused account.
        var now = DateTimeOffset.UtcNow;
        var map = new Dictionary<Guid, AccountStatus>
        {
            [one.Id] = new AccountStatus { FetchedAt = now, Snapshot = snapshot },
            [two.Id] = new AccountStatus { FetchedAt = now, Snapshot = snapshot }
        };
        var cache = JsonNode.Parse(new LimitsCacheWriter(dir).Serialize(store.State.Accounts, map, store.State.Display, now, store.State.Disabled))!.ToJsonString();
        Check(!cache.Contains(LimitsCacheWriter.AccountId(one)) && cache.Contains(LimitsCacheWriter.AccountId(two)), "limits-cache omits only the paused account");
        var companion = CompanionSnapshotProjector.BuildJson(store.State, map, now);
        Check(!companion.Contains(store.State.Companion.AccountIds[one.Id]) && companion.Contains(store.State.Companion.AccountIds[two.Id]), "Companion snapshot omits only the paused account");
        var miniRows = MiniRow.Build(store, map);
        Check(miniRows.Count == 1 && miniRows[0].Account.Id == two.Id, "MiniRow.Build must exclude paused accounts with cached snapshots");

        // Resume keeps credentials, order, hidden and sharing.
        var orderBefore = store.State.Accounts.Select(a => a.Id).ToArray();
        store.SetEnabled(one.Id, true);
        Check(store.IsEnabled(one.Id), "Resume enables account");
        Check(store.State.Accounts.Select(a => a.Id).SequenceEqual(orderBefore), "Order survives pause/resume");
        Check(store.State.Accounts.First(a => a.Id == one.Id).Credential.AccessToken == "disabled-secret-one", "Credentials survive pause/resume");
        Check(store.State.Hidden.Contains(AccountStore.MetricKey(one.Id, "Weekly")) && store.State.MetricOrder[one.Id].SequenceEqual(["Weekly", "Session"]), "Hidden and metric order survive");
        Check(store.State.Companion.SharedAccounts.Contains(one.Id), "Companion sharing survives");
        Check(new UsageAlertTracker().Evaluate(store, one, snapshot, now).Count > 0, "Resumed account alerts again");
        store.SetEnabled(one.Id, false);
        store.Remove(one.Id);
        Check(!store.State.Disabled.Contains(one.Id), "Removing an account clears its pause flag");
    }
}
