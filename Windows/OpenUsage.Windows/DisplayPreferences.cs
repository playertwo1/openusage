using System.Globalization;

namespace OpenUsage.Windows;

public enum ColorTheme { System, Light, Dark }
public enum ViewDensity { Comfortable, Compact }
public enum DashboardLayout { Cards, List }
public enum UsageDisplay { Used, Remaining }
public enum ResetDisplay { Countdown, Exact }
public enum AppLanguage { Auto, PtBr, En }
public enum RefreshInterval
{
    Manual = 0,
    OneMinute = 1,
    TwoMinutes = 2,
    FiveMinutes = 5,
    FifteenMinutes = 15,
    ThirtyMinutes = 30,
    Adaptive = 100
}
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
    public AppLanguage Language { get; set; } = AppLanguage.Auto;
    public RefreshInterval RefreshInterval { get; set; } = RefreshInterval.Adaptive;
    public static readonly RefreshInterval[] RefreshIntervalOptions =
    [
        RefreshInterval.Adaptive,
        RefreshInterval.Manual,
        RefreshInterval.OneMinute,
        RefreshInterval.TwoMinutes,
        RefreshInterval.FiveMinutes,
        RefreshInterval.FifteenMinutes,
        RefreshInterval.ThirtyMinutes
    ];
    public bool FavoritesOnly { get; set; }
    public bool HideAccountNames { get; set; }
    public bool UnifyAccounts { get; set; }
    public int TextSize { get; set; } = 100;
    public const int DefaultWarningLeft = 30;
    public const int DefaultCriticalLeft = 15;
    public const int DefaultWorkStartHour = 9;
    public const int DefaultWorkEndHour = 17;
    public const uint DefaultGlobalShortcutModifiers = 0x0003u; // MOD_ALT | MOD_CONTROL
    public const uint DefaultGlobalShortcutKey = 0x55u; // VK_U
    public static readonly int[] WarningOptions = [20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70];
    public static readonly int[] CriticalOptions = [5, 10, 15, 20, 25];
    public static readonly int[] WorkStartHourOptions = [.. Enumerable.Range(0, 24)];
    public static readonly int[] WorkEndHourOptions = [.. Enumerable.Range(1, 24)];
    public int WarningLeft { get; set; } = DefaultWarningLeft;
    public int CriticalLeft { get; set; } = DefaultCriticalLeft;
    public bool WorkScheduleEnabled { get; set; }
    public bool ExcludeWeekends { get; set; } = true;
    public int WorkStartHour { get; set; } = DefaultWorkStartHour;
    public int WorkEndHour { get; set; } = DefaultWorkEndHour;
    public bool GlobalShortcutEnabled { get; set; } = true;
    public uint GlobalShortcutModifiers { get; set; } = DefaultGlobalShortcutModifiers;
    public uint GlobalShortcutKey { get; set; } = DefaultGlobalShortcutKey;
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
    public bool IsDefaultGlobalShortcut => GlobalShortcutEnabled
        && GlobalShortcutModifiers == DefaultGlobalShortcutModifiers
        && GlobalShortcutKey == DefaultGlobalShortcutKey;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Enum.IsDefined(Theme) && Enum.IsDefined(Density) && Enum.IsDefined(Layout)
        && Enum.IsDefined(Usage) && Enum.IsDefined(Reset) && Enum.IsDefined(Language)
        && Enum.IsDefined(RefreshInterval) && TextSize is 100 or 110 or 125
        && WarningLeft is >= 20 and <= 70 && WarningLeft % 5 == 0
        && CriticalLeft is >= 5 and <= 25 && CriticalLeft % 5 == 0
        && CriticalLeft < WarningLeft
        && WorkStartHour is >= 0 and <= 23
        && WorkEndHour is >= 1 and <= 24
        && WorkStartHour < WorkEndHour
        && ((!GlobalShortcutEnabled && GlobalShortcutModifiers == 0 && GlobalShortcutKey == 0)
            || IsValidGlobalShortcut(GlobalShortcutModifiers, GlobalShortcutKey));

    public static bool IsValidGlobalShortcut(uint modifiers, uint key)
        => modifiers != 0 && (modifiers & ~0x000Fu) == 0 && IsAllowedGlobalShortcutKey(key);

    private static bool IsAllowedGlobalShortcutKey(uint key) => key switch
    {
        >= 0x30 and <= 0x39 => true, // 0-9
        >= 0x41 and <= 0x5A => true, // A-Z
        >= 0x60 and <= 0x6F => true, // Numpad
        >= 0x70 and <= 0x87 => true, // F1-F24
        0x20 => true, // Space
        >= 0x21 and <= 0x28 => true, // PageUp..Down
        0x2D or 0x2E => true, // Insert, Delete
        >= 0xBA and <= 0xC0 => true, // OEM punctuation
        >= 0xDB and <= 0xDF => true, // OEM brackets/quotes
        0xE2 => true, // OEM 102
        _ => false
    };

    public static string[] GlobalShortcutTokens(uint modifiers, uint key)
    {
        var tokens = new List<string>(5);
        if ((modifiers & 0x0002u) != 0) tokens.Add("Ctrl");
        if ((modifiers & 0x0001u) != 0) tokens.Add("Alt");
        if ((modifiers & 0x0004u) != 0) tokens.Add("Shift");
        if ((modifiers & 0x0008u) != 0) tokens.Add("Win");
        tokens.Add(FormatVirtualKey(key));
        return [.. tokens];
    }

    private static string FormatVirtualKey(uint key) => key switch
    {
        >= 0x41 and <= 0x5A => ((char)key).ToString(),
        >= 0x30 and <= 0x39 => ((char)key).ToString(),
        >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
        >= 0x60 and <= 0x69 => $"Num{key - 0x60}",
        0x6A => "Num*",
        0x6B => "Num+",
        0x6D => "Num-",
        0x6E => "Num.",
        0x6F => "Num/",
        0x20 => "Space",
        0x21 => "PgUp",
        0x22 => "PgDn",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Ins",
        0x2E => "Del",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        0xE2 => "\\",
        _ => $"0x{key:X2}"
    };

    public void ResetGlobalShortcut()
    {
        GlobalShortcutEnabled = true;
        GlobalShortcutModifiers = DefaultGlobalShortcutModifiers;
        GlobalShortcutKey = DefaultGlobalShortcutKey;
    }

    public TimeSpan? PrimaryRefreshInterval(TimeSpan? adaptiveInterval = null) => PrimaryRefreshInterval(RefreshInterval, adaptiveInterval);

    public TimeSpan? SecondaryRefreshInterval(TimeSpan? adaptiveInterval = null) => SecondaryRefreshInterval(RefreshInterval, adaptiveInterval);

    public bool IsStale(DateTimeOffset fetchedAt, DateTimeOffset now, TimeSpan? effectiveInterval = null)
        => (effectiveInterval ?? PrimaryRefreshInterval()) is { } interval && fetchedAt < now - interval;

    public static TimeSpan? PrimaryRefreshInterval(RefreshInterval interval, TimeSpan? adaptiveInterval = null) => interval switch
    {
        RefreshInterval.Manual => null,
        RefreshInterval.Adaptive => adaptiveInterval ?? AdaptiveRefreshPolicy.MaxInterval,
        RefreshInterval.OneMinute => TimeSpan.FromMinutes(1),
        RefreshInterval.TwoMinutes => TimeSpan.FromMinutes(2),
        RefreshInterval.FiveMinutes => TimeSpan.FromMinutes(5),
        RefreshInterval.FifteenMinutes => TimeSpan.FromMinutes(15),
        RefreshInterval.ThirtyMinutes => TimeSpan.FromMinutes(30),
        _ => null
    };

    public static TimeSpan? SecondaryRefreshInterval(RefreshInterval interval, TimeSpan? adaptiveInterval = null)
        => PrimaryRefreshInterval(interval, adaptiveInterval) is { } primary ? TimeSpan.FromTicks(primary.Ticks / 2) : null;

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

    public void SetWorkStartHour(int value)
    {
        WorkStartHour = Math.Clamp(value, 0, 23);
        if (WorkEndHour <= WorkStartHour) WorkEndHour = Math.Min(24, WorkStartHour + 1);
    }

    public void SetWorkEndHour(int value)
    {
        WorkEndHour = Math.Clamp(value, 1, 24);
        if (WorkStartHour >= WorkEndHour) WorkStartHour = Math.Max(0, WorkEndHour - 1);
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
    public static Metric? Window(IEnumerable<Metric>? metrics, bool weekly, Func<Metric, bool>? usable = null, Func<Metric, bool>? prefer = null)
    {
        var list = metrics?.Where(m => m.Text is null && m.Percent is not null && (usable?.Invoke(m) ?? true)).ToList();
        if (list is null || list.Count == 0) return null;
        var labels = weekly ? WeeklyLabels : SessionLabels;
        if (prefer is not null)
        {
            var preferred = labels.Select(label => list.FirstOrDefault(m => m.Label == label && prefer(m))).FirstOrDefault(m => m is not null);
            if (preferred is not null) return preferred;
        }
        return labels.Select(label => list.FirstOrDefault(m => m.Label == label)).FirstOrDefault(m => m is not null);
    }
    public static string AccountName(Account account, IReadOnlyList<Account> accounts, bool hide, DisplayPreferences? display = null)
    {
        if (!hide) return account.Label;
        var ordinal = 0;
        foreach (var current in accounts.Where(a => a.Kind == account.Kind))
        {
            ordinal++;
            if (current.Id == account.Id) return AppStrings.Format("Metric.AccountOrdinal", display, ordinal);
        }
        return AppStrings.Get("Metric.AccountSingle", display);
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

    public static double? PaceMarkerPosition(WeeklyPace? pace, DisplayPreferences display)
    {
        if (pace is null || !double.IsFinite(pace.Expected) || pace.Expected <= 0 || pace.Expected >= 100)
            return null;
        return display.Usage == UsageDisplay.Remaining ? 100 - pace.Expected : pace.Expected;
    }

    public static string Value(Metric metric, DisplayPreferences display)
    {
        if (metric.Text is not null) return metric.Text;
        var culture = AppStrings.CultureFor(display);
        if (metric.Unit == "percent")
        {
            var value = Math.Clamp(metric.Value, 0, 100);
            return display.Usage == UsageDisplay.Remaining
                ? AppStrings.Format("Metric.PercentLeft", display, (100 - value).ToString("0.#", culture))
                : AppStrings.Format("Metric.PercentUsed", display, value.ToString("0.#", culture));
        }
        if (display.Usage == UsageDisplay.Remaining && metric.Limit is double limit)
        {
            var remaining = Math.Max(0, limit - metric.Value);
            return metric.Unit == "usd"
                ? AppStrings.Format("Metric.UsdLeft", display, remaining.ToString("0.00", culture))
                : AppStrings.Format("Metric.UnitLeft", display, remaining.ToString("0.##", culture), metric.Unit);
        }
        return metric.Display;
    }

    /// <summary>
    /// Formats the duration from <paramref name="start"/> to <paramref name="end"/>, rounded up to the minute,
    /// using the largest non-zero unit and the next one down (e.g., "4h 12m", "3mo 17d", "1y 2mo").
    /// Zero trailing units are omitted.
    /// </summary>
    public static string? FormatDuration(DateTimeOffset start, DateTimeOffset end)
    {
        var seconds = (end - start).TotalSeconds;
        if (!double.IsFinite(seconds) || seconds <= 0) return null;
        var rounded = start.AddMinutes(Math.Ceiling(seconds / 60d));
        var cursor = start;
        var years = 0;
        while (cursor.AddYears(1) <= rounded) { cursor = cursor.AddYears(1); years++; }
        var months = 0;
        while (cursor.AddMonths(1) <= rounded) { cursor = cursor.AddMonths(1); months++; }
        var minutes = (long)Math.Round((rounded - cursor).TotalMinutes);
        var parts = new (long Value, string Unit)[]
        {
            (years, "y"),
            (months, "mo"),
            (minutes / (24 * 60), "d"),
            (minutes % (24 * 60) / 60, "h"),
            (minutes % 60, "m")
        };
        var first = Array.FindIndex(parts, p => p.Value > 0);
        if (first < 0) return null;
        return string.Join(" ", parts.Skip(first).Take(2).Where(p => p.Value > 0).Select(p => $"{p.Value}{p.Unit}"));
    }

    public static string Reset(DateTimeOffset? reset, DisplayPreferences display, DateTimeOffset now)
    {
        if (reset is null) return "";
        if (display.Reset == ResetDisplay.Exact) return reset.Value.ToLocalTime().ToString("ddd, dd MMM · HH:mm", AppStrings.CultureFor(display));
        return FormatDuration(now, reset.Value) is { } duration
            ? AppStrings.Format("Metric.ResetsInDuration", display, duration)
            : AppStrings.Get("Metric.ResetDue", display);
    }
}
