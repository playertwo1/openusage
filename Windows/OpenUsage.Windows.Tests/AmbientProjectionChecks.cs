namespace OpenUsage.Windows;

public static class AmbientProjectionChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("AmbientProjection: " + message);
    }

    public static void Run(string directory)
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        CheckNullSnapshotErrorsAndReauth(Path.Combine(directory, "ambient-errors"), now);
        CheckPerAccountStalenessAndTransitions(Path.Combine(directory, "ambient-stale"), now);
        CheckFavoritesOnlyAndUnifyParity(Path.Combine(directory, "ambient-prefs"), now);
        CheckTrayTooltipPriorityAndLength(Path.Combine(directory, "ambient-tooltip"), now);
        CheckRenderSignatureInvalidation(Path.Combine(directory, "ambient-signatures"), now);
        CheckAdaptiveEffectiveIntervalAndParity(Path.Combine(directory, "ambient-adaptive"), now);
    }

    private static void CheckNullSnapshotErrorsAndReauth(string directory, DateTimeOffset now)
    {
        var store = new AccountStore(directory);
        store.Edit(s => s.Display.Language = AppLanguage.En);

        var oauthFailed = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work Claude", new Credential("tok-1"));
        var oauthReauth = new Account(Guid.NewGuid(), ProviderKind.Codex, "Personal Codex", new Credential("tok-2"));
        var apiKeyReauth = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Router Key", new Credential("sk-or-1"));
        var pausedErrored = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Paused Cursor", new Credential("tok-3"));
        store.Add(oauthFailed);
        store.Add(oauthReauth);
        store.Add(apiKeyReauth);
        store.Add(pausedErrored);
        store.SetEnabled(pausedErrored.Id, false);

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [oauthFailed.Id] = new() { Snapshot = null, Error = "Could not reach the provider.", NeedsReauth = false },
            [oauthReauth.Id] = new() { Snapshot = null, Error = "Your sign-in has expired.", NeedsReauth = true },
            [apiKeyReauth.Id] = new()
            {
                Snapshot = new UsageSnapshot("Payg", [new Metric("Balance", 12, Unit: "usd")]),
                Error = "Your API key was rejected.",
                NeedsReauth = true,
                FetchedAt = now
            },
            [pausedErrored.Id] = new() { Snapshot = null, Error = "Paused failure", NeedsReauth = true }
        };

        var snapshot = AmbientProjection.Build(store, statuses, now);
        Check(snapshot.Rows.Count == 3, $"Expected 3 enabled errored rows, got {snapshot.Rows.Count}");
        Check(!snapshot.Rows.Any(r => r.Account.Id == pausedErrored.Id), "Paused errored account must stay excluded");

        var failedRow = snapshot.Rows.Single(r => r.Account.Id == oauthFailed.Id);
        Check(failedRow.HasError && !failedRow.NeedsReauth && !failedRow.HasUsageMetrics, "Initial fetch error without snapshot must stay visible");

        var reauthRow = snapshot.Rows.Single(r => r.Account.Id == oauthReauth.Id);
        Check(reauthRow.HasError && reauthRow.NeedsReauth && !reauthRow.HasUsageMetrics, "OAuth 401 without snapshot must stay visible");

        var apiKeyRow = snapshot.Rows.Single(r => r.Account.Id == apiKeyReauth.Id);
        Check(apiKeyRow.HasError && apiKeyRow.NeedsReauth && !apiKeyRow.HasUsageMetrics, "API key account without 5h/weekly windows must stay visible when reauth is required");

        // Tray items must include all three enabled errored accounts with direct recovery metadata.
        Check(snapshot.TrayItems.Count == 3, $"Expected 3 tray items, got {snapshot.TrayItems.Count}");
        var failedTray = snapshot.TrayItems.Single(i => i.Text.Contains("Work Claude"));
        Check(failedTray.RecoveryKind == AmbientRecoveryKind.RetryAccounts
            && failedTray.TargetAccountIds is { Count: 1 } && failedTray.TargetAccountIds.Contains(oauthFailed.Id)
            && failedTray.HealthSeverity == AmbientHealthSeverity.Error,
            "Transient fetch error tray item must trigger RetryAccounts for that account");

        var reauthTray = snapshot.TrayItems.Single(i => i.Text.Contains("Personal Codex"));
        Check(reauthTray.RecoveryKind == AmbientRecoveryKind.SignInAgain
            && reauthTray.TargetAccount?.Id == oauthReauth.Id
            && reauthTray.Text.Contains("Sign in again")
            && reauthTray.HealthSeverity == AmbientHealthSeverity.NeedsReauth,
            "OAuth reauth tray item must trigger SignInAgain with Sign in again status");

        var apiKeyTray = snapshot.TrayItems.Single(i => i.Text.Contains("Router Key"));
        Check(apiKeyTray.RecoveryKind == AmbientRecoveryKind.SignInAgain
            && apiKeyTray.TargetAccount?.Id == apiKeyReauth.Id
            && apiKeyTray.Text.Contains("Update API key")
            && apiKeyTray.HealthSeverity == AmbientHealthSeverity.NeedsReauth,
            "API key reauth tray item must trigger SignInAgain with Update API key status");
    }

    private static void CheckPerAccountStalenessAndTransitions(string directory, DateTimeOffset now)
    {
        var store = new AccountStore(directory);
        store.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
        });

        var staleAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Stale Claude", new Credential("tok-s"));
        var freshAccount = new Account(Guid.NewGuid(), ProviderKind.Codex, "Fresh Codex", new Credential("tok-f"));
        store.Add(staleAccount);
        store.Add(freshAccount);

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [staleAccount.Id] = new()
            {
                Snapshot = new UsageSnapshot("Max", [new Metric("Session", 30), new Metric("Weekly", 40)]),
                FetchedAt = now.AddMinutes(-10)
            },
            [freshAccount.Id] = new()
            {
                Snapshot = new UsageSnapshot("Pro", [new Metric("Session", 20), new Metric("Weekly", 25)]),
                FetchedAt = now.AddMinutes(-1)
            }
        };

        var ambient = AmbientProjection.Build(store, statuses, now);
        var staleRow = ambient.Rows.Single(r => r.Account.Id == staleAccount.Id);
        var freshRow = ambient.Rows.Single(r => r.Account.Id == freshAccount.Id);
        Check(staleRow.IsStale && !freshRow.IsStale, "Stale account must be marked stale while fresh sibling stays unmarked");
        Check(ambient.StaleRowCount == 1, "AmbientSnapshot must count exactly one stale row");

        var (headerText, headerBrush, headerBold) = MiniFlyoutView.BuildHeaderFreshness(ambient.Rows, ambient.NewestFetchedAt, store.State.Display);
        Check(headerText == "Week · 1 out of date" && headerBrush == "Warning" && headerBold,
            $"Flyout header must surface stale summary instead of newest timestamp, got: {headerText}");

        var staleTrayItems = ambient.TrayItems.Where(i => i.Text.Contains("Stale Claude")).ToList();
        var freshTrayItems = ambient.TrayItems.Where(i => i.Text.Contains("Fresh Codex")).ToList();
        Check(staleTrayItems.Count == 2 && staleTrayItems.All(i => i.Text.Contains("Out of date (") && i.HealthSeverity == AmbientHealthSeverity.Stale),
            "Stale provider tray items must include Out of date timestamp");
        Check(freshTrayItems.Count == 2 && freshTrayItems.All(i => !i.Text.Contains("Out of date") && i.HealthSeverity == AmbientHealthSeverity.None),
            "Fresh provider tray items must remain unmarked");

        // When both accounts are fresh at different minutes, flyout header shows timestamp range.
        statuses[staleAccount.Id].FetchedAt = now.AddMinutes(-3);
        var mixedFresh = AmbientProjection.Build(store, statuses, now);
        Check(mixedFresh.StaleRowCount == 0, "Both accounts within 5m must be fresh");
        var (rangeText, rangeBrush, _) = MiniFlyoutView.BuildHeaderFreshness(mixedFresh.Rows, mixedFresh.NewestFetchedAt, store.State.Display);
        Check(rangeText.Contains("–") && rangeBrush == "Muted", $"Fresh accounts at different minutes must show range, got: {rangeText}");

        // Advancing time past refresh interval transitions the older account to stale.
        var later = AmbientProjection.Build(store, statuses, now.AddMinutes(4));
        Check(later.Rows.Single(r => r.Account.Id == staleAccount.Id).IsStale
            && !later.Rows.Single(r => r.Account.Id == freshAccount.Id).IsStale,
            "Advancing timestamp past RefreshInterval must transition older account to stale");

        // Manual refresh mode must never mark accounts stale.
        store.Edit(s => s.Display.RefreshInterval = RefreshInterval.Manual);
        var manual = AmbientProjection.Build(store, statuses, now.AddHours(3));
        Check(manual.StaleRowCount == 0 && manual.Rows.All(r => !r.IsStale), "Manual refresh interval must never mark rows stale");
    }

    private static void CheckFavoritesOnlyAndUnifyParity(string directory, DateTimeOffset now)
    {
        var store = new AccountStore(directory);
        store.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
        });

        var claude1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude A", new Credential("tok-c1"));
        var claude2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude B", new Credential("tok-c2"));
        var codex = new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex One", new Credential("tok-x1"));
        store.Add(claude1);
        store.Add(claude2);
        store.Add(codex);

        // Unpin all Codex metrics, and unpin Weekly on Claude A so FavoritesOnly hides unstarred metrics.
        store.Edit(s =>
        {
            s.Pins[AccountStore.MetricKey(codex.Id, "Session")] = false;
            s.Pins[AccountStore.MetricKey(codex.Id, "Weekly")] = false;
            s.Pins[AccountStore.MetricKey(claude1.Id, "Weekly")] = false;
            s.Display.FavoritesOnly = true;
        });

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [claude1.Id] = new()
            {
                Snapshot = new UsageSnapshot("Max", [new Metric("Session", 20), new Metric("Weekly", 50)]),
                FetchedAt = now.AddMinutes(-12)
            },
            [claude2.Id] = new()
            {
                Snapshot = null,
                Error = "Your sign-in has expired.",
                NeedsReauth = true,
                FetchedAt = now.AddMinutes(-1)
            },
            [codex.Id] = new()
            {
                Snapshot = new UsageSnapshot("Pro", [new Metric("Session", 10), new Metric("Weekly", 20)]),
                FetchedAt = now
            }
        };

        var favOnly = AmbientProjection.Build(store, statuses, now);
        Check(!favOnly.Rows.Any(r => r.Account.Id == codex.Id), "FavoritesOnly must omit healthy account with no starred windows");
        var c1Row = favOnly.Rows.Single(r => r.Account.Id == claude1.Id);
        Check(c1Row.Session is not null && c1Row.Weekly is null, "FavoritesOnly must include only starred windows");
        Check(favOnly.Rows.Any(r => r.Account.Id == claude2.Id && r.NeedsReauth), "FavoritesOnly must still keep errored/reauth accounts visible");

        // Enable UnifyAccounts: Claude A + Claude B unify into one row preserving error/reauth/stale metadata.
        store.Edit(s => s.Display.UnifyAccounts = true);
        var unified = AmbientProjection.Build(store, statuses, now);
        Check(unified.Rows.Count == 1, $"Expected 1 unified Claude row under FavoritesOnly + UnifyAccounts, got {unified.Rows.Count}");
        var uRow = unified.Rows[0];
        Check(uRow.IsUnified && uRow.Unified!.Count == 2 && uRow.ErrorCount == 1 && uRow.NeedsReauthCount == 1
            && uRow.IsStale && uRow.FetchedAt == now.AddMinutes(-12) && uRow.Session is not null && uRow.Weekly is null,
            "Unified ambient row must preserve count, error/reauth targets, oldest fetch timestamp, staleness, and FavoritesOnly filter");
        var uTray = unified.TrayItems.Single();
        Check(uTray.RecoveryKind == AmbientRecoveryKind.SignInAgain && uTray.TargetAccount?.Id == claude2.Id,
            "Unified tray item with single reauth account must target that account directly");

        // Two reauth accounts in unified group -> OpenAccounts recovery.
        statuses[claude1.Id].Error = "expired";
        statuses[claude1.Id].NeedsReauth = true;
        var multiReauth = AmbientProjection.Build(store, statuses, now);
        Check(multiReauth.Rows[0].NeedsReauthCount == 2, "Unified row must count both reauth accounts");
        Check(multiReauth.TrayItems.All(i => i.RecoveryKind == AmbientRecoveryKind.OpenAccounts),
            "Unified tray item with multiple reauth accounts must route to OpenAccounts");

        // Transient error only in unified group -> RetryAccounts targeting only errored ID.
        statuses[claude1.Id].Error = null;
        statuses[claude1.Id].NeedsReauth = false;
        statuses[claude2.Id].NeedsReauth = false;
        statuses[claude2.Id].Error = "timeout";
        var unifiedTransient = AmbientProjection.Build(store, statuses, now);
        Check(unifiedTransient.TrayItems.All(i => i.RecoveryKind == AmbientRecoveryKind.RetryAccounts
            && i.TargetAccountIds is { Count: 1 } && i.TargetAccountIds.Contains(claude2.Id)),
            "Unified tray item with transient error must retry only errored account IDs");
    }

    private static void CheckTrayTooltipPriorityAndLength(string directory, DateTimeOffset now)
    {
        var store = new AccountStore(directory);
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.RefreshInterval = RefreshInterval.FiveMinutes; });

        Check(AmbientProjection.FormatTrayTooltip([]) == "OpenUsage", "Empty tray items must format tooltip as OpenUsage");

        var healthy = new Account(Guid.NewGuid(), ProviderKind.Codex, "A Very Long Healthy Workspace Account Name", new Credential("tok-h"));
        var stale = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Stale Workspace Account", new Credential("tok-s"));
        var errored = new Account(Guid.NewGuid(), ProviderKind.Claude, "Errored Claude", new Credential("tok-e"));
        var reauth = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Expired Router", new Credential("sk-r"));
        store.Add(healthy);
        store.Add(stale);
        store.Add(errored);
        store.Add(reauth);

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [healthy.Id] = new() { Snapshot = new UsageSnapshot("Pro", [new Metric("Session", 10), new Metric("Weekly", 20)]), FetchedAt = now },
            [stale.Id] = new() { Snapshot = new UsageSnapshot("Pro", [new Metric("Cursor Models", 40)]), FetchedAt = now.AddMinutes(-20) },
            [errored.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 30), new Metric("Weekly", 50)]), Error = "timeout", FetchedAt = now },
            [reauth.Id] = new() { Snapshot = null, Error = "rejected", NeedsReauth = true }
        };

        var ambient = AmbientProjection.Build(store, statuses, now);
        Check(ambient.TrayTooltip.Length <= AmbientProjection.MaxTrayTooltipLength,
            $"Tray tooltip exceeded 63 chars ({ambient.TrayTooltip.Length}): {ambient.TrayTooltip}");
        Check(ambient.TrayTooltip.StartsWith("OpenRouter: Update API key | Claude: Error", StringComparison.Ordinal),
            $"Tray tooltip must prioritize reauth then error and deduplicate repeated error segments, got: {ambient.TrayTooltip}");
    }

    private static void CheckRenderSignatureInvalidation(string directory, DateTimeOffset now)
    {
        var store = new AccountStore(directory);
        store.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
        });

        var a1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "One", new Credential("tok-1"));
        var a2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Two", new Credential("tok-2"));
        store.Add(a1);
        store.Add(a2);

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 20), new Metric("Weekly", 30)]), FetchedAt = now },
            [a2.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 40), new Metric("Weekly", 50)]), FetchedAt = now }
        };

        string MiniSig(DateTimeOffset at) => MiniWidgetForm.BuildContentSignature(AmbientProjection.BuildRows(store, statuses, at), store.State.Display, MiniDockEdges.None, 96);
        string TraySig(DateTimeOffset at) => MainForm.BuildTraySignature(store.State.Display, AmbientProjection.BuildTrayItems(store, statuses, at));

        var baseMini = MiniSig(now);
        var baseTray = TraySig(now);
        Check(MiniSig(now) == baseMini && TraySig(now) == baseTray, "Unchanged state must produce identical signatures");

        // Error change invalidates both signatures.
        statuses[a1.Id].Error = "timeout";
        var errMini = MiniSig(now);
        var errTray = TraySig(now);
        Check(errMini != baseMini && errTray != baseTray, "Error state change must invalidate Mini and Tray signatures");

        // Reauth flag change invalidates both signatures.
        statuses[a1.Id].NeedsReauth = true;
        var reauthMini = MiniSig(now);
        var reauthTray = TraySig(now);
        Check(reauthMini != errMini && reauthTray != errTray, "NeedsReauth change must invalidate Mini and Tray signatures");

        statuses[a1.Id].Error = null;
        statuses[a1.Id].NeedsReauth = false;

        // Staleness transition invalidates both signatures.
        var freshMini = MiniSig(now.AddMinutes(2));
        var freshTray = TraySig(now.AddMinutes(2));
        Check(freshMini == baseMini && freshTray == baseTray, "Within fresh window signatures must remain stable");
        var staleMini = MiniSig(now.AddMinutes(6));
        var staleTray = TraySig(now.AddMinutes(6));
        Check(staleMini != baseMini && staleTray != baseTray, "Staleness transition must invalidate Mini and Tray signatures");

        // FavoritesOnly toggle invalidates both signatures.
        store.Edit(s => s.Display.FavoritesOnly = true);
        var favMini = MiniSig(now);
        var favTray = TraySig(now);
        Check(favMini != baseMini && favTray != baseTray, "FavoritesOnly toggle must invalidate Mini and Tray signatures");

        // UnifyAccounts toggle invalidates both signatures.
        store.Edit(s => s.Display.UnifyAccounts = true);
        var unifyMini = MiniSig(now);
        var unifyTray = TraySig(now);
        Check(unifyMini != favMini && unifyTray != favTray, "UnifyAccounts toggle must invalidate Mini and Tray signatures");
    }

    private static void CheckAdaptiveEffectiveIntervalAndParity(string directory, DateTimeOffset now)
    {
        var store = new AccountStore(directory);
        store.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.RefreshInterval = RefreshInterval.Adaptive;
            s.Display.HideAccountNames = true;
        });

        var a1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Secret One", new Credential("tok-1"));
        var a2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Secret Two", new Credential("tok-2"));
        var a3 = new Account(Guid.NewGuid(), ProviderKind.Codex, "Secret Three", new Credential("tok-3"));
        store.Add(a1);
        store.Add(a2);
        store.Add(a3);

        var fetchedAt = now.AddMinutes(-10);
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 20), new Metric("Weekly", 30)]), FetchedAt = fetchedAt },
            [a2.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 40), new Metric("Weekly", 50)]), FetchedAt = fetchedAt },
            [a3.Id] = new() { Snapshot = new UsageSnapshot("Pro", [new Metric("Session", 10), new Metric("Weekly", 15)]), FetchedAt = fetchedAt }
        };

        // At 10m age: fresh under 15m effective interval, stale under 3m effective interval.
        var freshBuild = AmbientProjection.Build(store, statuses, now, TimeSpan.FromMinutes(15));
        var freshRows = AmbientProjection.BuildRows(store, statuses, now, TimeSpan.FromMinutes(15));
        var freshTray = AmbientProjection.BuildTrayItems(store, statuses, now, TimeSpan.FromMinutes(15));
        Check(freshBuild.Rows.All(r => !r.IsStale), "10m snapshot must be fresh under 15m adaptive effective interval");
        Check(freshBuild.TrayItems.All(t => t.HealthSeverity != AmbientHealthSeverity.Stale), "10m tray items must be fresh under 15m adaptive effective interval");
        Check(freshBuild.Rows.Select(r => r.Short).SequenceEqual(freshRows.Select(r => r.Short)), "Build and BuildRows must match short names");
        Check(freshBuild.TrayItems.Select(t => t.Text).SequenceEqual(freshTray.Select(t => t.Text)), "Build and BuildTrayItems must match tray items");
        Check(freshBuild.TrayItems.All(t => !t.Text.Contains("Secret", StringComparison.Ordinal)), "Hidden account names must use ordinals in tray items");

        var staleBuild = AmbientProjection.Build(store, statuses, now, TimeSpan.FromMinutes(3));
        Check(staleBuild.Rows.All(r => r.IsStale), "10m snapshot must be stale under 3m adaptive effective interval");
        Check(staleBuild.TrayItems.All(t => t.HealthSeverity == AmbientHealthSeverity.Stale), "10m tray items must be stale under 3m adaptive effective interval");

        // Unified mode respects effectiveInterval too.
        store.Edit(s => s.Display.UnifyAccounts = true);
        var unifiedFresh = AmbientProjection.Build(store, statuses, now, TimeSpan.FromMinutes(15));
        var unifiedStale = AmbientProjection.Build(store, statuses, now, TimeSpan.FromMinutes(3));
        Check(unifiedFresh.Rows.All(r => !r.IsStale && r.StaleCount == 0), "Unified rows must be fresh under 15m adaptive effective interval");
        Check(unifiedStale.Rows.All(r => r.IsStale), "Unified rows must be stale under 3m adaptive effective interval");
    }
}
