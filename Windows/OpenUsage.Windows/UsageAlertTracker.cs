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
    private readonly Dictionary<string, (int Level, DateTimeOffset? ResetAt, double Remaining)> notified = [];

    public static int[] Milestones(DisplayPreferences display)
    {
        if (display.WarningLeft == DisplayPreferences.DefaultWarningLeft
            && display.CriticalLeft == DisplayPreferences.DefaultCriticalLeft)
            return [10, 20, 30, 40, 50];
        return new[] { 10, 20, 30, 40, 50, display.CriticalLeft, display.WarningLeft }
            .Distinct().OrderBy(x => x).ToArray();
    }

    public static int AlertLevel(double remaining, DisplayPreferences? display = null)
    {
        var milestones = display is null ? new[] { 10, 20, 30, 40, 50 } : Milestones(display);
        return milestones.Cast<int?>().FirstOrDefault(t => remaining <= t) ?? 100;
    }

    public List<UsageAlert> Evaluate(AccountStore store, Account account, UsageSnapshot snapshot, DateTimeOffset now)
    {
        var alerts = new List<UsageAlert>();
        if (!store.IsEnabled(account.Id)) return alerts;
        var display = store.State.Display;
        foreach (var (metric, weekly) in new[]
        {
            (MetricPresentation.Window(snapshot.Metrics, false), false),
            (MetricPresentation.Window(snapshot.Metrics, true), true)
        })
        {
            if (metric?.Percent is not double used) continue;
            var remaining = 100 - used;
            var key = AccountStore.MetricKey(account.Id, metric.Label);
            var level = AlertLevel(remaining, display);
            var hasPrevious = notified.TryGetValue(key, out var prior);
            var resetChanged = hasPrevious && metric.ResetsAt is not null && prior.ResetAt is not null
                && Math.Abs((metric.ResetsAt.Value - prior.ResetAt.Value).TotalMinutes) > 5;
            // Start a new low-usage alert window only once the previous reset has passed,
            // so sliding windows (e.g., OpenCode rolling Session) do not re-fire early.
            var windowRolled = hasPrevious && metric.ResetsAt is not null && prior.ResetAt is not null
                && prior.ResetAt.Value <= now
                && (metric.ResetsAt.Value - prior.ResetAt.Value).TotalMinutes > 5;
            var previous = hasPrevious && !windowRolled ? prior.Level : 100;
            notified[key] = (level, metric.ResetsAt ?? (resetChanged ? null : prior.ResetAt), remaining);
            if (store.IsHidden(account, metric)) continue;

            var windowLabel = AppStrings.MetricWindowLabel(metric.Label, display);
            var title = $"{account.Kind.Name()} · {MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display)}";

            var restoredFromDepletion = hasPrevious && prior.Remaining <= 0 && remaining > 0;
            var resetIncreasedQuota = resetChanged && remaining > prior.Remaining;
            if (store.State.ResetNotifications && (restoredFromDepletion || resetIncreasedQuota))
            {
                var resetText = AppStrings.Format("Alert.ResetBody", display, windowLabel, $"{Math.Clamp(remaining, 0, 100):0}");
                alerts.Add(new UsageAlert(title, resetText, UsageAlertSeverity.Success));
            }

            if (!store.State.Notifications || level >= previous) continue;
            var text = AppStrings.Format("Alert.BodyBase", display, windowLabel, $"{remaining:0}");
            if (weekly && WeeklyPace.From(metric, store.State.History.GetValueOrDefault(account.Id) ?? [], now) is { } pace)
                text += pace.RunsOut
                    ? AppStrings.Format("Alert.RunsOutSuffix", display, pace.RunOutDay(display))
                    : AppStrings.Get("Alert.OnPaceSuffix", display);
            alerts.Add(new UsageAlert(title, text, level <= display.CriticalLeft ? UsageAlertSeverity.Critical : UsageAlertSeverity.Warning));
        }
        return alerts;
    }
}
