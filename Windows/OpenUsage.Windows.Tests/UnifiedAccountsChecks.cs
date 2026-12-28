namespace OpenUsage.Windows;

public static class UnifiedAccountsChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("UnifiedAccounts: " + message);
    }

    private static Account Acc(string label) => new(Guid.NewGuid(), ProviderKind.Claude, label, new Credential("t-" + label));

    private static AccountStatus Ok(string? plan, params Metric[] metrics)
        => new() { Snapshot = new UsageSnapshot(plan, metrics) };

    private static UnifiedAccountGroup? Build(DisplayPreferences display, params (Account Account, AccountStatus? Status)[] items)
        => UnifiedAccounts.Build(items.Select(i => i.Account).ToList(), a => items.First(i => i.Account.Id == a.Id).Status, display);

    public static void Run()
    {
        var on = new DisplayPreferences { UnifyAccounts = true };
        Check(!new DisplayPreferences().UnifyAccounts, "Default must be off");

        var a = Acc("A"); var b = Acc("B");

        // One account, or the switch off, never unifies.
        Check(Build(on, (a, Ok("Max", new Metric("Session", 10)))) is null, "Single account must not unify");
        Check(Build(new DisplayPreferences(), (a, Ok("Max")), (b, Ok("Max"))) is null, "Switch off must not unify");

        // Percentages average, each capped at 100.
        var pct = Build(on,
            (a, Ok("Max", new Metric("Session", 150))),
            (b, Ok("Max", new Metric("Session", 50))))!;
        Check(Math.Abs(pct.Metrics.Single(m => m.Label == "Session").Value - 75) < 1e-9, "Percent must average with per-account cap");
        Check(pct.Count == 2, "Count must be 2");

        // Limits: sum of Value capped at own Limit, and sum of Limits.
        var lim = Build(on,
            (a, Ok(null, new Metric("Credits", 30, 20, "count"))),
            (b, Ok(null, new Metric("Credits", 5, 10, "count"))))!;
        var credits = lim.Metrics.Single();
        Check(credits.Value == 25 && credits.Limit == 30, "Limits must sum with per-account cap");

        // Balances sum per unit and never mix currencies/units.
        var bal = Build(on,
            (a, Ok(null, new Metric("Balance", 3.5, null, "usd"), new Metric("Balance", 2, null, "resets"))),
            (b, Ok(null, new Metric("Balance", 1.5, null, "usd"), new Metric("Balance", 1, null, "resets"))))!;
        Check(bal.Metrics.Count == 2, "Different units must stay separate");
        Check(bal.Metrics.Single(m => m.Unit == "usd").Value == 5, "Usd balances must sum");
        Check(bal.Metrics.Single(m => m.Unit == "resets").Value == 3, "Resets must sum");
        Check(bal.Metrics.All(m => m.Limit is null), "Balances must have no limit");

        // Paused accounts are excluded by the caller; with one enabled left nothing unifies.
        var dir = Path.Combine(Path.GetTempPath(), "OpenUsage-Unify-" + Guid.NewGuid());
        var store = new AccountStore(dir);
        store.Add(a); store.Add(b);
        store.SetEnabled(b.Id, false);
        var enabled = store.State.Accounts.Where(x => store.IsEnabled(x.Id)).ToList();
        Check(!UnifiedAccounts.ShouldUnify(on, enabled.Count), "Paused account must not count toward unification");
        store.SetEnabled(b.Id, true);

        // Shared plan only when equal.
        Check(Build(on, (a, Ok("Max")), (b, Ok("Max")))!.Plan == "Max", "Equal plans must be shared");
        Check(Build(on, (a, Ok("Max")), (b, Ok("Pro")))!.Plan is null, "Different plans must not be shared");

        // Errors and loading accounts stay counted.
        var mixed = Build(on, (a, Ok("Max", new Metric("Session", 40))), (b, new AccountStatus { Error = "boom" }))!;
        Check(mixed.Count == 2 && mixed.ErrorCount == 1, "Errored account must stay counted");
        var loading = Build(on, (a, Ok("Max", new Metric("Session", 40))), (b, null))!;
        Check(loading.LoadingCount == 1 && loading.Count == 2, "Loading account must stay counted");

        // Errors, reauth, and staleness metadata stay tracked for unified recovery.
        var now = new DateTimeOffset(2026, 4, 20, 12, 0, 0, TimeSpan.Zero);
        var staleDisplay = new DisplayPreferences { UnifyAccounts = true, RefreshInterval = RefreshInterval.FiveMinutes };
        var staleGroup = UnifiedAccounts.Build(
            [a, b],
            acc => acc.Id == a.Id
                ? new AccountStatus { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 40)]), FetchedAt = now.AddMinutes(-20) }
                : new AccountStatus { Error = "expired", NeedsReauth = true, FetchedAt = now.AddMinutes(-2) },
            staleDisplay,
            now: now)!;
        Check(staleGroup.ErrorCount == 1 && staleGroup.ErroredAccounts.Count == 1 && staleGroup.ErroredAccounts[0].Id == b.Id,
            "ErroredAccounts must capture errored accounts");
        Check(staleGroup.NeedsReauthCount == 1 && staleGroup.NeedsReauthAccounts[0].Id == b.Id,
            "NeedsReauthAccounts must capture reauth accounts");
        Check(staleGroup.OldestFetchedAt == now.AddMinutes(-20) && staleGroup.StaleCount == 1,
            "OldestFetchedAt and StaleCount must reflect stale accounts");

        // Setting persists in AccountStore.
        store.Edit(s => s.Display.UnifyAccounts = true);
        Check(new AccountStore(dir).State.Display.UnifyAccounts, "UnifyAccounts must persist");
        try { Directory.Delete(dir, true); } catch { }
    }
}
