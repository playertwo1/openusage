namespace OpenUsage.Windows;

public enum AmbientHealthSeverity
{
    None = 0,
    Stale = 1,
    Error = 2,
    NeedsReauth = 3
}

public enum AmbientRecoveryKind
{
    OpenPanel = 0,
    SignInAgain = 1,
    RetryAccounts = 2,
    OpenAccounts = 3
}

public sealed record AmbientTrayItem(
    string Text,
    string TooltipSegment,
    AmbientHealthSeverity HealthSeverity,
    AmbientRecoveryKind RecoveryKind,
    Account? TargetAccount = null,
    IReadOnlySet<Guid>? TargetAccountIds = null);

public sealed record AmbientSnapshot(
    IReadOnlyList<MiniRow> Rows,
    IReadOnlyList<AmbientTrayItem> TrayItems,
    string TrayTooltip,
    DateTimeOffset? OldestFetchedAt,
    DateTimeOffset? NewestFetchedAt,
    int StaleRowCount);

/// <summary>
/// Shared projection for all Windows ambient surfaces (Mini Widget, hover flyout, and system tray).
/// Evaluates visibility, FavoritesOnly, UnifyAccounts, per-account health, and staleness with one set of rules.
/// </summary>
public static class AmbientProjection
{
    public const int MaxTrayTooltipLength = 63;

    public static AmbientSnapshot Build(
        AccountStore store,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DateTimeOffset now)
    {
        var rows = BuildRows(store, statuses, now);
        var trayItems = BuildTrayItems(store, statuses, now);
        var tooltip = FormatTrayTooltip(trayItems);

        DateTimeOffset? oldest = null;
        DateTimeOffset? newest = null;
        var staleRows = 0;
        foreach (var row in rows)
        {
            if (row.IsStale) staleRows++;
            if (row.FetchedAt is DateTimeOffset at)
            {
                if (oldest is null || at < oldest) oldest = at;
                if (newest is null || at > newest) newest = at;
            }
        }

        return new AmbientSnapshot(rows, trayItems, tooltip, oldest, newest, staleRows);
    }

    public static List<MiniRow> BuildRows(
        AccountStore store,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DateTimeOffset now)
    {
        var display = store.State.Display;
        var rows = new List<MiniRow>();
        var unified = new HashSet<ProviderKind>();

        bool IsVisibleMetric(Account account, Metric metric)
            => !store.IsHidden(account, metric) && (!display.FavoritesOnly || store.IsPinned(account, metric));

        foreach (var account in store.State.Accounts)
        {
            if (!store.IsEnabled(account.Id)) continue;

            if (display.UnifyAccounts)
            {
                var siblings = store.State.Accounts
                    .Where(a => a.Kind == account.Kind && store.IsEnabled(a.Id))
                    .ToList();
                if (UnifiedAccounts.ShouldUnify(display, siblings.Count))
                {
                    if (!unified.Add(account.Kind)) continue;
                    var group = UnifiedAccounts.Build(
                        siblings,
                        a => statuses.GetValueOrDefault(a.Id),
                        display,
                        IsVisibleMetric,
                        now);
                    if (group is null) continue;

                    var groupSession = MetricPresentation.Window(group.Metrics, false);
                    var groupWeekly = MetricPresentation.Window(group.Metrics, true);
                    var groupHasError = group.ErrorCount > 0 || group.NeedsReauthCount > 0;
                    if (!groupHasError && groupSession is null && groupWeekly is null) continue;

                    var errorSummary = BuildUnifiedErrorSummary(group, display);
                    rows.Add(new MiniRow(
                        group.Accounts[0],
                        MiniRow.ProviderShortCode(group.Kind),
                        groupSession,
                        groupWeekly,
                        null,
                        display,
                        Error: errorSummary,
                        NeedsReauth: group.NeedsReauthCount > 0,
                        FetchedAt: group.OldestFetchedAt,
                        IsStale: group.StaleCount > 0,
                        Unified: group));
                    continue;
                }
            }

            var status = statuses.GetValueOrDefault(account.Id);
            var snapshot = status?.Snapshot;
            var hasError = !string.IsNullOrWhiteSpace(status?.Error) || status?.NeedsReauth == true;
            var needsReauth = status?.NeedsReauth == true;
            var session = MetricPresentation.Window(
                snapshot?.Metrics,
                false,
                m => IsVisibleMetric(account, m),
                m => store.IsPinned(account, m));
            var weekly = MetricPresentation.Window(
                snapshot?.Metrics,
                true,
                m => IsVisibleMetric(account, m),
                m => store.IsPinned(account, m));

            if (!hasError && session is null && weekly is null) continue;

            var fetchedAt = status?.FetchedAt;
            var isStale = fetchedAt is DateTimeOffset fetched && display.IsStale(fetched, now);
            var pace = weekly is null
                ? null
                : WeeklyPace.From(weekly, store.State.History.GetValueOrDefault(account.Id) ?? [], now, display);
            var errorMessage = hasError
                ? (!string.IsNullOrWhiteSpace(status?.Error)
                    ? status.Error
                    : AppStrings.Get(account.Kind.UsesApiKey(account.Credential) ? "Error.ReauthApiKey" : "Error.ReauthOAuth", display))
                : null;

            rows.Add(new MiniRow(
                account,
                MiniRow.ShortName(account, store.State.Accounts),
                session,
                weekly,
                pace,
                display,
                Error: errorMessage,
                NeedsReauth: needsReauth,
                FetchedAt: fetchedAt,
                IsStale: isStale));
        }

        return rows;
    }

    public static List<AmbientTrayItem> BuildTrayItems(
        AccountStore store,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DateTimeOffset now)
    {
        var display = store.State.Display;
        var culture = AppStrings.CultureFor(display);
        var items = new List<AmbientTrayItem>();
        var unified = new HashSet<ProviderKind>();

        foreach (var account in store.State.Accounts)
        {
            if (!store.IsEnabled(account.Id)) continue;

            if (display.UnifyAccounts)
            {
                var siblings = store.State.Accounts
                    .Where(a => a.Kind == account.Kind && store.IsEnabled(a.Id))
                    .ToList();
                if (UnifiedAccounts.ShouldUnify(display, siblings.Count))
                {
                    if (!unified.Add(account.Kind)) continue;
                    var group = UnifiedAccounts.Build(
                        siblings,
                        a => statuses.GetValueOrDefault(a.Id),
                        display,
                        (acc, m) => !store.IsHidden(acc, m) && store.IsPinned(acc, m),
                        now);
                    if (group is null) continue;

                    AddUnifiedTrayItems(items, group, display, culture);
                    continue;
                }
            }

            AddSingleTrayItems(items, store, account, statuses.GetValueOrDefault(account.Id), display, culture, now);
        }

        return items;
    }

    public static string FormatTrayTooltip(IReadOnlyList<AmbientTrayItem> items)
    {
        if (items.Count == 0) return "OpenUsage";

        var segments = new List<string>(items.Count);
        var seenHealthSegments = new HashSet<string>(StringComparer.Ordinal);

        void AppendBySeverity(AmbientHealthSeverity severity, bool deduplicate)
        {
            foreach (var item in items)
            {
                if (item.HealthSeverity != severity) continue;
                if (deduplicate && !seenHealthSegments.Add(item.TooltipSegment)) continue;
                segments.Add(item.TooltipSegment);
            }
        }

        AppendBySeverity(AmbientHealthSeverity.NeedsReauth, deduplicate: true);
        AppendBySeverity(AmbientHealthSeverity.Error, deduplicate: true);
        AppendBySeverity(AmbientHealthSeverity.Stale, deduplicate: false);
        AppendBySeverity(AmbientHealthSeverity.None, deduplicate: false);

        var summary = string.Join(" | ", segments);
        return summary.Length > MaxTrayTooltipLength ? summary[..(MaxTrayTooltipLength - 3)] + "…" : summary;
    }

    internal static string ReauthActionLabel(Account account, DisplayPreferences display)
        => AppStrings.Get(account.Kind.UsesApiKey(account.Credential) ? "Dashboard.Menu.UpdateApiKey" : "Dashboard.Menu.SignInAgain", display);

    internal static string? BuildUnifiedErrorSummary(UnifiedAccountGroup group, DisplayPreferences display)
    {
        if (group.ErrorCount <= 0 && group.NeedsReauthCount <= 0) return null;
        var notes = new List<string>(2)
        {
            AppStrings.Format("Dashboard.UnifiedErrors", display, Math.Max(group.ErrorCount, group.NeedsReauthCount))
        };
        if (group.LoadingCount > 0)
            notes.Add(AppStrings.Format("Dashboard.UnifiedLoading", display, group.LoadingCount));
        return string.Join(" · ", notes);
    }

    private static void AddSingleTrayItems(
        List<AmbientTrayItem> items,
        AccountStore store,
        Account account,
        AccountStatus? status,
        DisplayPreferences display,
        System.Globalization.CultureInfo culture,
        DateTimeOffset now)
    {
        var providerName = account.Kind.Name();
        var accountName = MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display);
        var needsReauth = status?.NeedsReauth == true;
        var hasError = needsReauth || !string.IsNullOrWhiteSpace(status?.Error);
        var isStale = status?.FetchedAt is DateTimeOffset fetched && display.IsStale(fetched, now);

        var errorLabel = needsReauth
            ? AppStrings.Get(account.Kind.UsesApiKey(account.Credential) ? "Tray.Status.UpdateApiKey" : "Tray.Status.SignInAgain", display)
            : hasError
                ? AppStrings.Get("Tray.Status.Error", display)
                : null;
        var staleLabel = isStale
            ? AppStrings.Format("Tray.Status.StaleAt", display, status!.FetchedAt!.Value.ToLocalTime().ToString("HH:mm", culture))
            : null;
        var statusSuffix = JoinNonEmpty(errorLabel, staleLabel);

        var severity = needsReauth
            ? AmbientHealthSeverity.NeedsReauth
            : hasError
                ? AmbientHealthSeverity.Error
                : isStale
                    ? AmbientHealthSeverity.Stale
                    : AmbientHealthSeverity.None;

        var recoveryKind = needsReauth
            ? AmbientRecoveryKind.SignInAgain
            : hasError
                ? AmbientRecoveryKind.RetryAccounts
                : AmbientRecoveryKind.OpenPanel;
        var targetAccount = needsReauth ? account : null;
        var targetIds = !needsReauth && hasError ? new HashSet<Guid> { account.Id } : null;

        var pinned = status?.Snapshot is UsageSnapshot snapshot
            ? store.Ordered(account, snapshot).Where(m => store.IsPinned(account, m)).ToList()
            : [];

        if (pinned.Count > 0)
        {
            foreach (var metric in pinned)
            {
                var baseText = $"{providerName} · {accountName} · {metric.Label}: {MetricPresentation.Value(metric, display)}";
                var menuText = statusSuffix is null ? baseText : $"{baseText} · {statusSuffix}";
                var tooltipSegment = severity switch
                {
                    AmbientHealthSeverity.NeedsReauth or AmbientHealthSeverity.Error => $"{providerName}: {errorLabel}",
                    AmbientHealthSeverity.Stale => $"{providerName} {metric.Label}: {MetricPresentation.Value(metric, display)} ({AppStrings.Get("Dashboard.StaleBadge", display)})",
                    _ => baseText
                };
                items.Add(new AmbientTrayItem(menuText, tooltipSegment, severity, recoveryKind, targetAccount, targetIds));
            }
            return;
        }

        if (hasError)
        {
            var menuText = $"{providerName} · {accountName} · {statusSuffix}";
            var tooltipSegment = $"{providerName}: {errorLabel}";
            items.Add(new AmbientTrayItem(menuText, tooltipSegment, severity, recoveryKind, targetAccount, targetIds));
        }
    }

    private static void AddUnifiedTrayItems(
        List<AmbientTrayItem> items,
        UnifiedAccountGroup group,
        DisplayPreferences display,
        System.Globalization.CultureInfo culture)
    {
        var providerName = group.Kind.Name();
        var groupLabel = AppStrings.Format("Dashboard.UnifiedAccountsCount", display, group.Count);
        var needsReauth = group.NeedsReauthCount > 0;
        var hasError = needsReauth || group.ErrorCount > 0;
        var isStale = group.StaleCount > 0 && group.OldestFetchedAt is not null;

        var errorLabel = needsReauth
            ? (group.NeedsReauthCount == 1
                ? AppStrings.Get(group.NeedsReauthAccounts[0].Kind.UsesApiKey(group.NeedsReauthAccounts[0].Credential) ? "Tray.Status.UpdateApiKey" : "Tray.Status.SignInAgain", display)
                : AppStrings.Format("Dashboard.UnifiedErrors", display, Math.Max(group.ErrorCount, group.NeedsReauthCount)))
            : hasError
                ? AppStrings.Format("Dashboard.UnifiedErrors", display, group.ErrorCount)
                : null;
        var staleLabel = isStale
            ? AppStrings.Format("Tray.Status.StaleAt", display, group.OldestFetchedAt!.Value.ToLocalTime().ToString("HH:mm", culture))
            : null;
        var statusSuffix = JoinNonEmpty(errorLabel, staleLabel);

        var severity = needsReauth
            ? AmbientHealthSeverity.NeedsReauth
            : hasError
                ? AmbientHealthSeverity.Error
                : isStale
                    ? AmbientHealthSeverity.Stale
                    : AmbientHealthSeverity.None;

        var (recoveryKind, targetAccount, targetIds) = group.NeedsReauthCount switch
        {
            1 => (AmbientRecoveryKind.SignInAgain, (Account?)group.NeedsReauthAccounts[0], (IReadOnlySet<Guid>?)null),
            > 1 => (AmbientRecoveryKind.OpenAccounts, (Account?)null, (IReadOnlySet<Guid>?)null),
            _ when hasError => (AmbientRecoveryKind.RetryAccounts, (Account?)null, (IReadOnlySet<Guid>?)group.ErroredAccounts.Select(a => a.Id).ToHashSet()),
            _ => (AmbientRecoveryKind.OpenPanel, (Account?)null, (IReadOnlySet<Guid>?)null)
        };

        if (group.Metrics.Count > 0)
        {
            foreach (var metric in group.Metrics)
            {
                var baseText = $"{providerName} · {groupLabel} · {metric.Label}: {MetricPresentation.Value(metric, display)}";
                var menuText = statusSuffix is null ? baseText : $"{baseText} · {statusSuffix}";
                var tooltipSegment = severity switch
                {
                    AmbientHealthSeverity.NeedsReauth or AmbientHealthSeverity.Error => $"{providerName}: {errorLabel}",
                    AmbientHealthSeverity.Stale => $"{providerName} {metric.Label}: {MetricPresentation.Value(metric, display)} ({AppStrings.Get("Dashboard.StaleBadge", display)})",
                    _ => baseText
                };
                items.Add(new AmbientTrayItem(menuText, tooltipSegment, severity, recoveryKind, targetAccount, targetIds));
            }
            return;
        }

        if (hasError)
        {
            var menuText = $"{providerName} · {groupLabel} · {statusSuffix}";
            var tooltipSegment = $"{providerName}: {errorLabel}";
            items.Add(new AmbientTrayItem(menuText, tooltipSegment, severity, recoveryKind, targetAccount, targetIds));
        }
    }

    private static string? JoinNonEmpty(string? first, string? second)
    {
        if (string.IsNullOrEmpty(first)) return string.IsNullOrEmpty(second) ? null : second;
        if (string.IsNullOrEmpty(second)) return first;
        return $"{first} · {second}";
    }
}
