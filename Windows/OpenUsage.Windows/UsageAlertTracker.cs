namespace OpenUsage.Windows;

public enum UsageAlertSeverity
{
    Success,
    Warning,
    Critical
}

public sealed record UsageAlert(string Title, string Body, UsageAlertSeverity Severity)
{
    public bool Critical => Severity == UsageAlertSeverity.Critical;
}

/// <summary>
/// Evaluates 5h and weekly low-usage and quota-reset notifications per account and reset window,
/// preserving existing 50/40/30/20/10% milestones by default and deduplicating until usage recovers or resets.
/// </summary>
public sealed class UsageAlertTracker
{
    private enum UnusedQuotaStage
    {
        None = 0,
        EarlyWarning = 1,
        LastCall = 2
    }

    private static readonly HashSet<string> MultiDayWindowLabels = new(StringComparer.Ordinal)
    {
        "Weekly",
        "Gemini",
        "Claude Weekly",
        "Monthly",
        "Sonnet",
        "Spark Weekly"
    };

    private readonly Dictionary<string, (int Level, DateTimeOffset? ResetAt, double Remaining)> notified = [];
    private readonly Dictionary<string, (UnusedQuotaStage Stage, DateTimeOffset ResetAt)> unusedQuotaNotified = [];
    private readonly HashSet<Guid> credentialExpiryNotified = [];

    public static int[] Milestones(DisplayPreferences display, NotificationPreferences? preferences = null)
    {
        if (preferences is null || preferences.HasDefaultThresholds)
        {
            if (display.WarningLeft == DisplayPreferences.DefaultWarningLeft
                && display.CriticalLeft == DisplayPreferences.DefaultCriticalLeft)
                return [.. NotificationPreferences.DefaultBuiltInThresholds];
            return NotificationPreferences.DefaultBuiltInThresholds
                .Concat([display.CriticalLeft, display.WarningLeft])
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
        }

        return preferences.BuiltInThresholds
            .Concat(preferences.CustomThresholds)
            .Distinct()
            .OrderBy(x => x)
            .ToArray();
    }

    public static int AlertLevel(double remaining, DisplayPreferences? display = null, NotificationPreferences? preferences = null)
    {
        var milestones = display is null
            ? preferences is null
                ? NotificationPreferences.DefaultBuiltInThresholds
                : preferences.BuiltInThresholds.Concat(preferences.CustomThresholds).Distinct().OrderBy(x => x).ToArray()
            : Milestones(display, preferences);
        return milestones.Cast<int?>().FirstOrDefault(t => remaining <= t) ?? 100;
    }

    public UsageAlert? EvaluateCredentialExpiry(AccountStore store, Account account)
    {
        if (!store.IsEnabled(account.Id) || !store.State.CredentialExpiryAlerts) return null;
        if (!credentialExpiryNotified.Add(account.Id)) return null;
        var display = store.State.Display;
        var title = account.Kind.Name();
        var body = AppStrings.Get(
            account.Kind.UsesApiKey(account.Credential) ? "Alert.CredentialExpiryApiKeyBody" : "Alert.CredentialExpiryOAuthBody",
            display);
        return new UsageAlert(title, body, UsageAlertSeverity.Warning);
    }

    public void ForgetAccount(Guid accountId)
    {
        credentialExpiryNotified.Remove(accountId);
        var prefix = $"{accountId:N}/";
        foreach (var key in notified.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            notified.Remove(key);
        foreach (var key in unusedQuotaNotified.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            unusedQuotaNotified.Remove(key);
    }

    public List<UsageAlert> Evaluate(AccountStore store, Account account, UsageSnapshot snapshot, DateTimeOffset now)
    {
        var alerts = new List<UsageAlert>();
        if (!store.IsEnabled(account.Id)) return alerts;
        credentialExpiryNotified.Remove(account.Id);
        var display = store.State.Display;
        var notificationPrefs = store.State.NotificationPreferences;
        foreach (var (metric, weekly) in new[]
        {
            (MetricPresentation.Window(snapshot.Metrics, false), false),
            (MetricPresentation.Window(snapshot.Metrics, true), true)
        })
        {
            if (metric?.Percent is not double used) continue;
            var remaining = 100 - used;
            var key = AccountStore.MetricKey(account.Id, metric.Label);
            var level = AlertLevel(remaining, display, notificationPrefs);
            var hasPrevious = notified.TryGetValue(key, out var prior);
            // Start a new alert window only once the previous reset has passed and shifted forward,
            // so backward shifts or sliding windows (e.g., OpenCode rolling Session) do not re-fire early.
            var windowRolled = hasPrevious && metric.ResetsAt is not null && prior.ResetAt is not null
                && prior.ResetAt.Value <= now
                && (metric.ResetsAt.Value - prior.ResetAt.Value).TotalMinutes > 5;
            var previous = hasPrevious && !windowRolled ? prior.Level : 100;
            notified[key] = (level, metric.ResetsAt ?? prior.ResetAt, remaining);
            if (store.IsHidden(account, metric)) continue;

            var windowLabel = AppStrings.MetricWindowLabel(metric.Label, display);
            var title = $"{account.Kind.Name()} · {MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display)}";

            var restoredFromDepletion = hasPrevious && prior.Remaining <= 0 && remaining > 0;
            var resetIncreasedQuota = windowRolled && remaining > prior.Remaining;
            if (store.State.ResetNotifications && (restoredFromDepletion || resetIncreasedQuota))
            {
                var resetText = AppStrings.Format("Alert.ResetBody", display, windowLabel, $"{Math.Clamp(remaining, 0, 100):0}");
                alerts.Add(new UsageAlert(title, resetText, UsageAlertSeverity.Success));
            }

            var windowEnabled = weekly ? notificationPrefs.WeeklyWindow : notificationPrefs.SessionWindow;
            if (!store.State.Notifications || !windowEnabled || level >= previous) continue;
            var text = AppStrings.Format("Alert.BodyBase", display, windowLabel, $"{remaining:0}");
            if (weekly && WeeklyPace.From(metric, store.State.History.GetValueOrDefault(account.Id) ?? [], now, display) is { } pace)
                text += pace.RunsOut
                    ? AppStrings.Format("Alert.RunsOutSuffix", display, pace.RunOutDay(display))
                    : AppStrings.Get("Alert.OnPaceSuffix", display);
            alerts.Add(new UsageAlert(title, text, level <= display.CriticalLeft ? UsageAlertSeverity.Critical : UsageAlertSeverity.Warning));
        }
        EvaluateUnusedQuota(store, account, snapshot, now, display, alerts);
        return alerts;
    }

    private static bool IsEligibleMultiDayPercentMetric(Metric metric) =>
        metric.Text is null
        && string.Equals(metric.Unit, "percent", StringComparison.Ordinal)
        && metric.Percent is not null
        && metric.ResetsAt is not null
        && MultiDayWindowLabels.Contains(metric.Label);

    private void EvaluateUnusedQuota(AccountStore store, Account account, UsageSnapshot snapshot, DateTimeOffset now, DisplayPreferences display, List<UsageAlert> alerts)
    {
        string? title = null;
        foreach (var metric in snapshot.Metrics)
        {
            if (!IsEligibleMultiDayPercentMetric(metric)) continue;
            var used = metric.Percent!.Value;
            var remaining = 100 - used;
            var resetsAt = metric.ResetsAt!.Value;
            var key = AccountStore.MetricKey(account.Id, metric.Label);
            var timeUntilReset = resetsAt - now;
            var stage = timeUntilReset <= TimeSpan.Zero ? UnusedQuotaStage.None
                : timeUntilReset <= TimeSpan.FromHours(1) ? UnusedQuotaStage.LastCall
                : timeUntilReset <= TimeSpan.FromHours(24) ? UnusedQuotaStage.EarlyWarning
                : UnusedQuotaStage.None;

            if (!unusedQuotaNotified.TryGetValue(key, out var prior))
            {
                unusedQuotaNotified[key] = (stage, resetsAt);
                continue;
            }

            var rolled = prior.ResetAt <= now && (resetsAt - prior.ResetAt).TotalMinutes > 5;
            var previousStage = rolled ? UnusedQuotaStage.None : prior.Stage;
            var nextStage = stage > previousStage ? stage : previousStage;
            unusedQuotaNotified[key] = (nextStage, resetsAt);

            if (!store.State.UnusedQuotaAlerts || store.IsHidden(account, metric)) continue;
            if (remaining <= 50 || resetsAt <= now || stage <= previousStage) continue;
            if (MetricPresentation.FormatDuration(now, resetsAt) is not { } duration) continue;

            title ??= $"{account.Kind.Name()} · {MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display)}";
            var windowLabel = AppStrings.MetricWindowLabel(metric.Label, display);
            var body = AppStrings.Format("Alert.UnusedQuotaBody", display, windowLabel, duration, $"{Math.Clamp(remaining, 0, 100):0}");
            alerts.Add(new UsageAlert(title, body, UsageAlertSeverity.Warning));
        }
    }
}
