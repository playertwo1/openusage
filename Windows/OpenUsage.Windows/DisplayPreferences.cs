using System.Globalization;

namespace OpenUsage.Windows;

public enum ColorTheme { System, Light, Dark }
public enum ViewDensity { Comfortable, Compact }
public enum DashboardLayout { Cards, List }
public enum UsageDisplay { Used, Remaining }
public enum ResetDisplay { Countdown, Exact }
[Flags]
public enum MiniDockEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

public sealed class DisplayPreferences
{
    public bool SoftTransparency { get; set; }
    public ColorTheme Theme { get; set; } = ColorTheme.System;
    public ViewDensity Density { get; set; } = ViewDensity.Comfortable;
    public DashboardLayout Layout { get; set; } = DashboardLayout.Cards;
    public UsageDisplay Usage { get; set; } = UsageDisplay.Remaining;
    public ResetDisplay Reset { get; set; } = ResetDisplay.Countdown;
    public bool FavoritesOnly { get; set; }
    public bool HideAccountNames { get; set; }
    public int TextSize { get; set; } = 100;
    public const int DefaultWarningLeft = 30;
    public const int DefaultCriticalLeft = 15;
    public static readonly int[] WarningOptions = [20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70];
    public static readonly int[] CriticalOptions = [5, 10, 15, 20, 25];
    public int WarningLeft { get; set; } = DefaultWarningLeft;
    public int CriticalLeft { get; set; } = DefaultCriticalLeft;
    public bool MiniWidget { get; set; }
    public bool MiniCollapsed { get; set; }
    public bool MiniVertical { get; set; }
    public bool MiniOnTop { get; set; } = true;
    public bool MiniLocked { get; set; }
    public string? MiniMonitor { get; set; }
    // Position inside the monitor's work area, 0 to 1 on each axis; negative means the default corner.
    public double MiniX { get; set; } = -1;
    public double MiniY { get; set; } = -1;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Enum.IsDefined(Theme) && Enum.IsDefined(Density) && Enum.IsDefined(Layout)
        && Enum.IsDefined(Usage) && Enum.IsDefined(Reset) && TextSize is 100 or 110 or 125
        && WarningLeft is >= 20 and <= 70 && WarningLeft % 5 == 0
        && CriticalLeft is >= 5 and <= 25 && CriticalLeft % 5 == 0
        && CriticalLeft < WarningLeft;

    public void SetWarningLeft(int value)
    {
        WarningLeft = SnapStep(value, 20, 70);
        if (CriticalLeft >= WarningLeft) CriticalLeft = Math.Max(5, WarningLeft - 5);
    }

    public void SetCriticalLeft(int value)
    {
        CriticalLeft = SnapStep(value, 5, 25);
        if (WarningLeft <= CriticalLeft) WarningLeft = Math.Min(70, CriticalLeft + 5);
    }

    private static int SnapStep(int value, int min, int max)
    {
        var clamped = Math.Clamp(value, min, max);
        return (clamped - min + 2) / 5 * 5 + min;
    }
}

public static class MetricPresentation
{
    // Fixed identity colour per window; use only changes the number, never the bar or ring.
    public static string BaseTone(string label) => label switch { "Session" or "Gemini 5h" or "Claude 5h" => "S5h", "Weekly" or "Gemini" or "Claude Weekly" => "Swk", _ => "Accent" };
    // Antigravity names its windows per model family; the first one present, in this order, stands for the account.
    private static readonly string[] SessionLabels = ["Session", "Gemini 5h", "Claude 5h"], WeeklyLabels = ["Weekly", "Gemini", "Claude Weekly"];
    public static bool IsWeekly(Metric metric) => WeeklyLabels.Contains(metric.Label);
    public static Metric? Window(IEnumerable<Metric>? metrics, bool weekly, Func<Metric, bool>? usable = null)
    {
        var list = metrics?.Where(m => m.Text is null && m.Percent is not null && (usable?.Invoke(m) ?? true)).ToList();
        return (weekly ? WeeklyLabels : SessionLabels).Select(label => list?.FirstOrDefault(m => m.Label == label)).FirstOrDefault(m => m is not null);
    }
    public static string AccountName(Account account, IReadOnlyList<Account> accounts, bool hide)
    {
        if (!hide) return account.Label;
        var ordinal = 0;
        foreach (var current in accounts.Where(a => a.Kind == account.Kind))
        {
            ordinal++;
            if (current.Id == account.Id) return $"Account {ordinal}";
        }
        return "Account";
    }

    public static string Severity(double? usedPercent, DisplayPreferences display, WeeklyPace? pace = null)
    {
        if (usedPercent is double used)
        {
            var remaining = 100 - used;
            if (remaining <= display.CriticalLeft) return "Danger";
            if (remaining <= display.WarningLeft) return "Warning";
        }
        return pace?.RunsOut == true ? "Warning" : "Foreground";
    }

    public static double? Fill(Metric metric, DisplayPreferences display) => metric.Percent is double used
        ? display.Usage == UsageDisplay.Remaining ? 100 - used : used : null;

    public static string Value(Metric metric, DisplayPreferences display)
    {
        if (metric.Text is not null) return metric.Text;
        if (metric.Unit == "percent")
        {
            var value = Math.Clamp(metric.Value, 0, 100);
            return display.Usage == UsageDisplay.Remaining ? $"{100 - value:0.#}% left" : $"{value:0.#}% used";
        }
        if (display.Usage == UsageDisplay.Remaining && metric.Limit is double limit)
        {
            var remaining = Math.Max(0, limit - metric.Value);
            return metric.Unit == "usd" ? $"${remaining:0.00} left" : $"{remaining:0.##} {metric.Unit} left";
        }
        return metric.Display;
    }

    public static string Reset(DateTimeOffset? reset, DisplayPreferences display, DateTimeOffset now)
    {
        if (reset is null) return "";
        if (display.Reset == ResetDisplay.Exact) return reset.Value.ToLocalTime().ToString("ddd, dd MMM · HH:mm", CultureInfo.CurrentCulture);
        var time = reset.Value - now;
        if (time <= TimeSpan.Zero) return "Reset due";
        return time.TotalDays >= 1 ? $"Resets in {(int)time.TotalDays}d {time.Hours}h"
            : time.TotalHours >= 1 ? $"Resets in {(int)time.TotalHours}h {time.Minutes}m" : $"Resets in {Math.Max(1, time.Minutes)}m";
    }
}
