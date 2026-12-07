namespace OpenUsage.Windows;

public sealed record UsageAlert(string Title, string Body, bool Critical);

/// <summary>
/// Evaluates 5h and weekly low-usage notifications per account and reset window, preserving
/// existing 50/40/30/20/10% milestones by default and deduplicating until usage recovers or resets.
/// </summary>
public sealed class UsageAlertTracker
{
    private readonly Dictionary<string, (int Level, DateTimeOffset? ResetAt)> notified = [];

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
        var display = store.State.Display;
        foreach (var (metric, weekly) in new[]
        {
            (MetricPresentation.Window(snapshot.Metrics, false), false),
            (MetricPresentation.Window(snapshot.Metrics, true), true)
        })
        {
            if (metric?.Percent is not double used) continue;
            var key = AccountStore.MetricKey(account.Id, metric.Label);
            var level = AlertLevel(100 - used, display);
            var hasPrevious = notified.TryGetValue(key, out var prior);
            var resetChanged = hasPrevious && metric.ResetsAt is not null && prior.ResetAt is not null
                && Math.Abs((metric.ResetsAt.Value - prior.ResetAt.Value).TotalMinutes) > 5;
            var previous = hasPrevious && !resetChanged ? prior.Level : 100;
            notified[key] = (level, metric.ResetsAt ?? (resetChanged ? null : prior.ResetAt));
            if (!store.State.Notifications || store.IsHidden(account, metric) || level >= previous) continue;
            var windowLabel = AppStrings.MetricWindowLabel(metric.Label, display);
            var text = AppStrings.Format("Alert.BodyBase", display, windowLabel, $"{100 - used:0}");
            if (weekly && WeeklyPace.From(metric, store.State.History.GetValueOrDefault(account.Id) ?? [], now) is { } pace)
                text += pace.RunsOut
                    ? AppStrings.Format("Alert.RunsOutSuffix", display, pace.RunOutDay(display))
                    : AppStrings.Get("Alert.OnPaceSuffix", display);
            var title = $"{account.Kind.Name()} · {MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display)}";
            alerts.Add(new UsageAlert(title, text, level <= display.CriticalLeft));
        }
        return alerts;
    }
}
